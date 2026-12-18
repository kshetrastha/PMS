using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Guests;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Integrations;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using B = Pms.Domain.Billing;
using D = Pms.Domain.Integrations;
using G = Pms.Domain.Guests;
using Q = Pms.Domain.Rates.Pricing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Integrations;

// Internet booking engine (doc 9(d)): a public API used by the hotel's website with a publishable interface key (bound to one property).
// Only rate plans marked "Sold on IBE" are offered. Prices are guaranteed by a signed quote for 15 minutes; bookings have source IBE.

internal static class IbeRules
{
    public const int MaxNights = 30;
    public const int MaxDaysAhead = 500;
    public static readonly TimeSpan QuoteLifetime = TimeSpan.FromMinutes(15);

    /// <summary>The quote the guest saw: signed with the server's HMAC key, so it cannot be altered, and short-lived.</summary>
    public sealed record QuoteToken(Guid P, DateOnly A, DateOnly D, Guid T, Guid R, int Ad, int Ch, decimal Total, DateTime Exp);

    public static string Sign(ISensitiveDataProtector protector, QuoteToken token)
    {
        var json = Base64Url(JsonSerializer.SerializeToUtf8Bytes(token));
        return json + "." + protector.Hash("ibe-quote:" + json);
    }

    public static QuoteToken Read(ISensitiveDataProtector protector, string quoteId, Guid propertyId, DateTime now)
    {
        var parts = quoteId.Split('.');
        if (parts.Length != 2) throw Invalid();
        var expected = Encoding.ASCII.GetBytes(protector.Hash("ibe-quote:" + parts[0]));
        if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(parts[1]))) throw Invalid();
        QuoteToken? token;
        try { token = JsonSerializer.Deserialize<QuoteToken>(FromBase64Url(parts[0])); }
        catch (Exception ex) when (ex is JsonException or FormatException) { throw Invalid(); }
        if (token is null || token.P != propertyId) throw Invalid();
        if (token.Exp < now) throw new DomainException("This price has expired. Search again.", "quote_expired");
        return token;
    }

    private static DomainException Invalid() => new("This quote is not valid. Search again.", "quote_invalid");

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    public static string ManageHash(string token) => IntegrationSecurity.Sha256Hex(token.Trim());

}

internal sealed class IbeStayValidator<T> : AbstractValidator<T>
{
    public IbeStayValidator(Func<T, DateOnly> arrival, Func<T, DateOnly> departure, Func<T, int> adults, Func<T, int> children)
    {
        RuleFor(x => departure(x)).Must((x, d) => d > arrival(x)).WithMessage("Departure must be after arrival.")
            .Must((x, d) => d.DayNumber - arrival(x).DayNumber <= IbeRules.MaxNights).WithMessage($"At most {IbeRules.MaxNights} nights.")
            .OverridePropertyName("Departure");
        RuleFor(x => adults(x)).InclusiveBetween(1, 10).OverridePropertyName("Adults");
        RuleFor(x => children(x)).InclusiveBetween(0, 10).OverridePropertyName("Children");
    }
}

/// <summary>Quotes plans sold on the IBE (general plans only, never channel-only ones).</summary>
internal sealed class IbeQuoter(IPmsDbContext db, PricingDataLoader loader, IAvailabilityService availability)
{
    public async Task<List<Domain.Rates.RatePlan>> PlansAsync(DateOnly arrival, CancellationToken ct) =>
        await db.RatePlans.AsNoTracking().Include(p => p.RoomTypes)
            .Where(p => p.IsActive && p.SoldOnIbe && p.ChannelId == null && (p.ValidFrom == null || p.ValidFrom <= arrival) && (p.ValidTo == null || p.ValidTo >= arrival))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Code).ToListAsync(ct);

    public async Task<Q.RateQuote?> QuoteAsync(Guid propertyId, Guid planId, Domain.Rooms.RoomType type, DateOnly arrival, DateOnly departure, int adults,
        int children, CancellationToken ct)
    {
        var ctx = await loader.LoadAsync(propertyId, planId, [type.Id], arrival, departure, withTaxes: true, ct);
        var t = ctx.RoomTypes.FirstOrDefault(x => x.Id == type.Id);
        return t is null ? null : Q.RateCalculator.Quote(ctx.For(t), new Q.QuoteInput(arrival, departure, adults, children));
    }

    public async Task<int> AvailableAsync(Guid propertyId, Guid typeId, DateOnly arrival, DateOnly departure, CancellationToken ct)
    {
        var calc = await availability.LoadAsync(propertyId, arrival, departure.AddDays(-1), [typeId], null, ct);
        return Math.Max(0, calc.MinSellable(typeId, arrival, departure, R.SellContext.General));
    }
}

// ---------- Availability ----------

public sealed record IbeAvailabilityQuery(IbeAvailabilityRequest Data) : IRequest<IbeAvailabilityResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Ibe;
}

internal sealed class IbeAvailabilityQueryValidator : AbstractValidator<IbeAvailabilityQuery>
{
    public IbeAvailabilityQueryValidator() =>
        RuleFor(x => x.Data).SetValidator(new IbeStayValidator<IbeAvailabilityRequest>(d => d.Arrival, d => d.Departure, d => d.Adults, d => d.Children));
}

internal sealed class IbeAvailabilityQueryHandler(IPmsDbContext db, ICurrentUser user, IbeQuoter quoter, IAvailabilityService availability,
    IBusinessDateProvider businessDates) : IRequestHandler<IbeAvailabilityQuery, IbeAvailabilityResponse>
{
    public async Task<IbeAvailabilityResponse> Handle(IbeAvailabilityQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var d = request.Data;
        var today = await businessDates.GetBusinessDateAsync(p, cancellationToken);
        if (d.Arrival < today || d.Arrival > today.AddDays(IbeRules.MaxDaysAhead))
            throw new DomainException("Choose an arrival date from today.", "arrival_out_of_range");
        var property = await db.Properties.AsNoTracking().Where(x => x.Id == p).Select(x => new { x.Name, x.CurrencyCode }).SingleAsync(cancellationToken);
        var types = await db.RoomTypes.AsNoTracking().Where(t => t.IsActive && t.MaxAdults >= d.Adults && t.MaxOccupancy >= d.Adults + d.Children)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Code).ToListAsync(cancellationToken);
        var calc = await availability.LoadAsync(p, d.Arrival, d.Departure.AddDays(-1), types.Select(t => t.Id).ToList(), null, cancellationToken);
        var plans = await quoter.PlansAsync(d.Arrival, cancellationToken);
        var nights = d.Departure.DayNumber - d.Arrival.DayNumber;
        var options = new List<IbeRoomTypeOption>();
        foreach (var t in types)
        {
            var available = Math.Max(0, calc.MinSellable(t.Id, d.Arrival, d.Departure, R.SellContext.General));
            if (available == 0) continue;
            var rates = new List<IbeRateOption>();
            foreach (var plan in plans.Where(pl => pl.RoomTypes.Any(r => r.RoomTypeId == t.Id)))
            {
                var q = await quoter.QuoteAsync(p, plan.Id, t, d.Arrival, d.Departure, d.Adults, d.Children, cancellationToken);
                if (q is not { Sellable: true }) continue;
                rates.Add(new IbeRateOption(plan.Id, plan.Code, plan.Name, q.Total, Math.Round(q.Total / nights, 2, MidpointRounding.AwayFromZero),
                    q.Deposit?.Amount ?? 0m, q.Cancellation?.PolicyName, q.Cancellation?.FreeUntilUtc));
            }
            if (rates.Count > 0) options.Add(new IbeRoomTypeOption(t.Id, t.Code, t.Name, t.Description, t.MaxOccupancy, available, rates));
        }
        return new IbeAvailabilityResponse(property.Name, property.CurrencyCode, d.Arrival, d.Departure, nights, options);
    }
}

// ---------- Quote ----------

public sealed record IbeQuoteCommand(IbeQuoteRequest Data) : IRequest<IbeQuoteResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Ibe;
}

internal sealed class IbeQuoteCommandValidator : AbstractValidator<IbeQuoteCommand>
{
    public IbeQuoteCommandValidator()
    {
        RuleFor(x => x.Data).SetValidator(new IbeStayValidator<IbeQuoteRequest>(d => d.Arrival, d => d.Departure, d => d.Adults, d => d.Children));
        RuleFor(x => x.Data.RoomTypeId).NotEmpty().OverridePropertyName(nameof(IbeQuoteRequest.RoomTypeId));
        RuleFor(x => x.Data.RatePlanId).NotEmpty().OverridePropertyName(nameof(IbeQuoteRequest.RatePlanId));
    }
}

internal sealed class IbeQuoteCommandHandler(IPmsDbContext db, ICurrentUser user, IbeQuoter quoter, ISensitiveDataProtector protector, IDateTimeProvider clock)
    : IRequestHandler<IbeQuoteCommand, IbeQuoteResponse>
{
    public async Task<IbeQuoteResponse> Handle(IbeQuoteCommand request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var d = request.Data;
        var type = await db.RoomTypes.AsNoTracking().SingleOrDefaultAsync(t => t.Id == d.RoomTypeId && t.IsActive, cancellationToken)
                   ?? throw new NotFoundException("Room type", d.RoomTypeId);
        var plans = await quoter.PlansAsync(d.Arrival, cancellationToken);
        if (plans.All(x => x.Id != d.RatePlanId)) throw new NotFoundException("Rate", d.RatePlanId);
        var q = await quoter.QuoteAsync(p, d.RatePlanId, type, d.Arrival, d.Departure, d.Adults, d.Children, cancellationToken);
        if (q is not { Sellable: true }) throw new DomainException("This rate is not available for these dates.", "rate_not_available");
        if (await quoter.AvailableAsync(p, type.Id, d.Arrival, d.Departure, cancellationToken) < 1)
            throw new DomainException("No rooms of this type are left for these dates.", "sold_out");
        var expires = clock.UtcNow.Add(IbeRules.QuoteLifetime);
        var id = IbeRules.Sign(protector, new IbeRules.QuoteToken(p, d.Arrival, d.Departure, type.Id, d.RatePlanId, d.Adults, d.Children, q.Total, expires));
        return new IbeQuoteResponse(id, expires, q.CurrencyCode, q.Nights.Select(n => new IbeNight(n.Date, n.Total)).ToList(), q.Total,
            q.TotalTaxes - q.TotalTaxesAddedOnTop, q.Deposit?.Amount ?? 0m, q.Cancellation?.PolicyName, q.Cancellation?.FreeUntilUtc);
    }
}

// ---------- Book ----------

public sealed record IbeBookCommand(IbeBookingRequest Data) : IRequest<IbeBookingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Ibe;
}

internal sealed class IbeBookCommandValidator : AbstractValidator<IbeBookCommand>
{
    public IbeBookCommandValidator()
    {
        RuleFor(x => x.Data.QuoteId).NotEmpty().MaximumLength(2000).OverridePropertyName(nameof(IbeBookingRequest.QuoteId));
        RuleFor(x => x.Data.Guest).NotNull().OverridePropertyName(nameof(IbeBookingRequest.Guest));
        RuleFor(x => x.Data.Guest.FirstName).NotEmpty().MaximumLength(100).OverridePropertyName("Guest.FirstName");
        RuleFor(x => x.Data.Guest.LastName).NotEmpty().MaximumLength(100).OverridePropertyName("Guest.LastName");
        RuleFor(x => x.Data.Guest.Email).NotEmpty().EmailAddress().MaximumLength(254).OverridePropertyName("Guest.Email");
        RuleFor(x => x.Data.Guest.Phone).MaximumLength(30).OverridePropertyName("Guest.Phone");
        RuleFor(x => x.Data.Guest.CountryCode).Matches("^[A-Za-z]{2}$").When(x => x.Data.Guest?.CountryCode is not null).OverridePropertyName("Guest.CountryCode");
        RuleFor(x => x.Data.SpecialRequests).MaximumLength(1000).OverridePropertyName(nameof(IbeBookingRequest.SpecialRequests));
        RuleFor(x => x.Data.PaymentToken).MaximumLength(256).OverridePropertyName(nameof(IbeBookingRequest.PaymentToken));
    }
}

internal sealed class IbeBookCommandHandler(IPmsDbContext db, ICurrentUser user, InboxGate inbox, ISensitiveDataProtector protector, IDateTimeProvider clock,
    ReservationCreator creator, IConfirmationNumberGenerator numbers, IPaymentGateway gateway, FolioService folios, IntegrationSecrets secrets,
    IBusinessDateProvider businessDates) : IRequestHandler<IbeBookCommand, IbeBookingResponse>
{
    public async Task<IbeBookingResponse> Handle(IbeBookCommand request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var d = request.Data;
        CardDataGuard.EnsureNone(d);
        var quote = IbeRules.Read(protector, d.QuoteId.Trim(), p, clock.UtcNow);
        await GuestLookups.EnsureDefaultsAsync(db, p, cancellationToken);
        var number = await numbers.NextAsync(p, cancellationToken);
        var manageToken = IbeRules.Base64Url(RandomNumberGenerator.GetBytes(24));
        // One quote books once: a double click or a retry returns the first booking (the manage token is shown only then).
        var message = new InboundMessage(D.IntegrationKind.Ibe, $"client:{user.ActorId:N}", null, user.ActorId, IntegrationSecurity.Sha256Hex(d.QuoteId.Trim()),
            "ibe.booking", d with { PaymentToken = d.PaymentToken is null ? null : "***" });
        return await inbox.RunAsync(message, (_, ct) => BookAsync(p, quote, d, number, manageToken, ct), cancellationToken);
    }

    private async Task<IbeBookingResponse> BookAsync(Guid propertyId, IbeRules.QuoteToken quote, IbeBookingRequest d, string number, string manageToken,
        CancellationToken ct)
    {
        var guestId = await GuestAsync(propertyId, d.Guest, ct);
        var source = await db.SourcesOfBusiness.Where(s => s.Code == "IBE").Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        var create = new CreateReservationRequest
        {
            BookerGuestId = guestId, Arrival = quote.A, Departure = quote.D, SourceOfBusinessId = source,
            Rooms = [new ReservationRoomRequest(null, quote.T, quote.R, quote.Ad, quote.Ch)],
            SpecialRequests = string.IsNullOrWhiteSpace(d.SpecialRequests) ? null : d.SpecialRequests.Trim(),
            Guarantee = string.IsNullOrWhiteSpace(d.PaymentToken) ? GuaranteeType.None : GuaranteeType.CardOnFile,
            ExpectedTotal = quote.Total, Status = ReservationStatus.Confirmed,
        };
        var res = await creator.CreateAsync(propertyId, number, create, ct); // no overbooking or override reasons: the guest gets what is sellable
        res.SetManageTokenHash(IbeRules.ManageHash(manageToken));

        var deposit = res.DepositDue.Amount.Amount;
        var paid = 0m;
        if (!string.IsNullOrWhiteSpace(d.PaymentToken))
        {
            var token = d.PaymentToken.Trim();
            GatewayResult? authorised = null;
            if (deposit > 0m)
            {
                var details = await BillingPayments.ChargeAsync(gateway, B.PaymentMethod.Card, deposit, res.CurrencyCode, token, res.ConfirmationNumber, ct);
                db.AdvanceDepositEntries.Add(B.AdvanceDepositEntry.Received(res.Id, deposit, res.CurrencyCode, details, "IBE deposit", await folios.ContextAsync(ct)));
                paid = deposit;
                authorised = new GatewayResult(true, details.GatewayReference, details.AuthorizationCode, details.CardBrand, details.CardLast4, null);
            }
            await db.SaveChangesAsync(ct); // the reservation first: it and its guarantee card reference each other
            var card = new D.StoredCard(propertyId, guestId, res.Id, "ibe", secrets.Encrypt(token, propertyId), authorised?.CardBrand, authorised?.CardLast4,
                null, null, $"{d.Guest.FirstName} {d.Guest.LastName}".Trim());
            db.StoredCards.Add(card);
            res.SetGuaranteeCard(card.Id);
        }
        else if (deposit > 0m)
        {
            throw new DomainException("This rate needs a deposit: add a card.", "deposit_required");
        }
        await db.SaveChangesAsync(ct);
        return new IbeBookingResponse(res.ConfirmationNumber, manageToken, res.Status.ToString(), res.Total.Amount, res.CurrencyCode, paid);
    }

    private async Task<Guid> GuestAsync(Guid propertyId, IbeGuest g, CancellationToken ct)
    {
        var email = g.Email.Trim().ToLowerInvariant();
        if (await db.Guests.Where(x => x.Email == email && x.IsActive).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct) is { } found) return found;
        var guest = new G.Guest(propertyId, g.FirstName.Trim(), g.LastName.Trim());
        var phones = string.IsNullOrWhiteSpace(g.Phone) ? [] : new[] { (G.PhoneType.Mobile, g.Phone.Trim(), true) };
        guest.SetContact(email, phones, false);
        if (g.CountryCode is { Length: 2 } cc) guest.SetPersonal(cc.ToUpperInvariant(), null, null, await businessDates.GetBusinessDateAsync(propertyId, ct));
        db.Guests.Add(guest);
        await db.SaveChangesAsync(ct); // the reservation builder reads the booker from the database (same transaction)
        return guest.Id;
    }
}

// ---------- Manage: look up and cancel ----------

internal static class IbeManage
{
    public static async Task<R.Reservation> FindAsync(IPmsDbContext db, IbeManageRequest m, CancellationToken ct, bool tracking = false)
    {
        var number = m.ConfirmationNumber.Trim();
        var id = await db.Reservations.Where(r => r.ConfirmationNumber == number && r.ManageTokenHash != null)
            .Select(r => new { r.Id, r.ManageTokenHash }).SingleOrDefaultAsync(ct);
        var hash = Encoding.ASCII.GetBytes(IbeRules.ManageHash(m.ManageToken));
        // Same answer whether the number or the token is wrong (no probing of confirmation numbers).
        if (id is null || !CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(id.ManageTokenHash!)))
            throw new NotFoundException("Booking", number);
        return await ReservationLoader.LoadAsync(db, id.Id, ct, tracking);
    }
}

internal sealed class IbeManageValidator : AbstractValidator<IbeManageRequest>
{
    public IbeManageValidator()
    {
        RuleFor(x => x.ConfirmationNumber).NotEmpty().MaximumLength(32);
        RuleFor(x => x.ManageToken).NotEmpty().MaximumLength(100);
    }
}

public sealed record IbeLookupQuery(IbeManageRequest Data) : IRequest<IbeBookingSummary>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Ibe;
}

internal sealed class IbeLookupQueryValidator : AbstractValidator<IbeLookupQuery>
{
    public IbeLookupQueryValidator() => RuleFor(x => x.Data).SetValidator(new IbeManageValidator());
}

internal sealed class IbeLookupQueryHandler(IPmsDbContext db) : IRequestHandler<IbeLookupQuery, IbeBookingSummary>
{
    public async Task<IbeBookingSummary> Handle(IbeLookupQuery request, CancellationToken cancellationToken)
    {
        var res = await IbeManage.FindAsync(db, request.Data, cancellationToken);
        var room = res.Rooms.OrderBy(r => r.LineNumber).First();
        var type = await db.RoomTypes.AsNoTracking().Where(t => t.Id == room.RoomTypeId).Select(t => t.Name).SingleAsync(cancellationToken);
        var plan = await db.RatePlans.AsNoTracking().Where(t => t.Id == room.RatePlanId).Select(t => t.Name).SingleAsync(cancellationToken);
        var guest = await db.Guests.AsNoTracking().Where(g => g.Id == res.BookerGuestId).Select(g => g.FirstName + " " + g.LastName).SingleAsync(cancellationToken);
        return new IbeBookingSummary(res.ConfirmationNumber, res.Status.ToString(), res.Arrival, res.Departure, type, plan, guest, res.Total.Amount,
            res.CurrencyCode, room.CancellationPolicyName, room.FreeCancellationUntilUtc);
    }
}

public sealed record IbeCancelCommand(IbeManageRequest Data) : IRequest<IbeCancelResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Ibe;
}

internal sealed class IbeCancelCommandValidator : AbstractValidator<IbeCancelCommand>
{
    public IbeCancelCommandValidator() => RuleFor(x => x.Data).SetValidator(new IbeManageValidator());
}

/// <summary>The guest cancels online: the hotel's cancellation policy applies (penalty posted, deposit kept against it), as at the desk.</summary>
internal sealed class IbeCancelCommandHandler(IPmsDbContext db, ICurrentUser user, ITransactionRunner tx, IBusinessDateProvider businessDates,
    BookingService booking, IReservationBilling billing, WaitlistMatcher waitlist) : IRequestHandler<IbeCancelCommand, IbeCancelResponse>
{
    public async Task<IbeCancelResponse> Handle(IbeCancelCommand request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var result = await tx.RunAsync(async ct =>
        {
            var res = await IbeManage.FindAsync(db, request.Data, ct, tracking: true);
            if (res.Status == R.ReservationStatus.Cancelled) return new IbeCancelResponse(res.ConfirmationNumber, "Cancelled", 0m, res.CurrencyCode);
            if (res.Status is not (R.ReservationStatus.Confirmed or R.ReservationStatus.Tentative or R.ReservationStatus.OnHold))
                throw new DomainException("This booking can no longer be cancelled online; please contact the hotel.", "not_cancellable_online");
            var now = booking.Now;
            var rooms = res.ActiveRooms.ToList();
            var wasConfirmed = res.Status == R.ReservationStatus.Confirmed;
            var penalty = res.Cancel("Cancelled by the guest online", now, await businessDates.GetBusinessDateAsync(p, ct));
            foreach (var t in rooms.Select(r => r.RoomTypeId).Distinct())
                InventoryChanges.Record(db, p, t, res.Arrival, res.Departure, "Reservation cancelled", now);
            if (wasConfirmed && penalty.Amount > 0m)
                await billing.PostPenaltiesAsync(res, rooms.ToDictionary(r => r.Id, r => r.CancellationPenaltyAt(now).Amount), noShow: false, ct);
            await db.SaveChangesAsync(ct);
            return new IbeCancelResponse(res.ConfirmationNumber, "Cancelled", wasConfirmed ? penalty.Amount : 0m, res.CurrencyCode);
        }, cancellationToken);
        await waitlist.MatchAsync(p, cancellationToken);
        return result;
    }
}
