using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Guests;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.FrontDesk;
using Property = Pms.Domain.Properties.Property;
using B = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.FrontDesk;

/// <summary>Check-in pre-checks and the check-in itself (doc 1(a), 1(d)), shared by the check-in endpoint and walk-ins.</summary>
internal sealed class CheckInService(
    IPmsDbContext db, ICurrentUser user, IDateTimeProvider clock, IBusinessDateProvider businessDates, IPermissionService permissions,
    DeskRooms deskRooms, IReservationBilling billing, FolioService folios, IPaymentGateway gateway, IRoomStatusHook roomHook, StayFees fees)
{
    private sealed record Facts(Property Property, DateOnly BusinessDate, Dictionary<Guid, DeskRoom> Rooms, Dictionary<Guid, string> TypeCodes,
        List<CheckInGuestDto> Guests, List<CheckInLineDto> Lines, decimal DepositRequired, decimal DepositHeld, decimal DepositApplied,
        bool HasPreAuth, string Booker, string? Company);

    private async Task<Facts> FactsAsync(R.Reservation res, CancellationToken ct)
    {
        var property = await db.Properties.SingleAsync(p => p.Id == res.PropertyId, ct);
        var businessDate = await businessDates.GetBusinessDateAsync(res.PropertyId, ct);
        var lines = res.ActiveRooms.OrderBy(l => l.LineNumber).ToList();
        var roomIds = lines.Where(l => l.AssignedRoomId != null).Select(l => l.AssignedRoomId!.Value).ToList();
        var desk = roomIds.Count == 0 ? [] : (await deskRooms.LoadAsync(businessDate, businessDate, ct, roomIds)).ToDictionary(d => d.Room.Id);
        var typeCodes = await db.RoomTypes.ToDictionaryAsync(t => t.Id, t => t.Code, ct);

        var guestIds = lines.SelectMany(l => l.Guests.Select(g => g.GuestId)).Append(res.BookerGuestId).Distinct().ToList();
        var names = await db.Guests.Where(g => guestIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => (g.FirstName + " " + g.LastName).Trim(), ct);
        var docs = await db.GuestIdentityDocuments.Where(d => guestIds.Contains(d.GuestId) && d.IsActive).ToListAsync(ct);
        var requirement = property.IdRequirement;

        var guests = new List<CheckInGuestDto>();
        var lineDtos = new List<CheckInLineDto>();
        foreach (var l in lines)
        {
            var named = l.Guests.OrderByDescending(g => g.IsPrimary).Select(g => g.GuestId).ToList();
            var (required, unnamed) = IdRules.RequiredFor(requirement, l.Adults, named);
            foreach (var g in named)
                guests.Add(new CheckInGuestDto(l.Id, l.LineNumber, g, names.GetValueOrDefault(g, "?"), named.IndexOf(g) == 0, required.Contains(g),
                    docs.Where(d => d.GuestId == g).OrderByDescending(d => d.ExpiryDate).Select(d =>
                    {
                        var counts = IdRules.Counts(d.IsActive, d.ExpiryDate, d.ImageBlobName != null, property.RequireIdScan, businessDate);
                        var why = counts ? null : d.ExpiryDate < businessDate ? "Expired" : "No scan";
                        return new IdDocumentOption(d.Id, d.Type.Map<IdentityDocumentType>(), d.IssuingCountryCode, d.MaskedNumber, d.ExpiryDate,
                            d.ImageBlobName != null, counts, why);
                    }).ToList()));
            var room = l.AssignedRoomId is { } rid ? desk.GetValueOrDefault(rid) : null;
            lineDtos.Add(new CheckInLineDto(l.Id, l.LineNumber, l.RoomTypeId, typeCodes.GetValueOrDefault(l.RoomTypeId, "?"), l.AssignedRoomId,
                room?.Room.RoomNumber, room?.Room.HousekeepingState.Map<HousekeepingState>(), l.Adults, l.Children, unnamed));
        }

        var deposits = await db.AdvanceDepositEntries.Where(e => e.ReservationId == res.Id).ToListAsync(ct);
        var applied = -deposits.Where(e => e.Kind == B.DepositEntryKind.AppliedToFolio).Sum(e => e.Amount);
        var held = deposits.Sum(e => e.Amount);
        var now = clock.UtcNow;
        var hasPreAuth = await db.PaymentAuthorizations.AnyAsync(a => a.ReservationId == res.Id && a.Status == AuthorizationStatus.Authorized && a.ExpiresAtUtc > now, ct);
        var company = res.CompanyId is { } c ? await db.CompanyProfiles.Where(x => x.Id == c).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
        return new Facts(property, businessDate, desk, typeCodes, guests, lineDtos, res.DepositDue.Amount.Amount, held, applied, hasPreAuth,
            names.GetValueOrDefault(res.BookerGuestId, "?"), company);
    }

    /// <summary>Every pre-check, passed or failed. <paramref name="request"/> null means "what would happen" for the check-in screen.</summary>
    private List<PreCheckItem> Checks(R.Reservation res, Facts f, CheckInRequest? request, bool preAuthNow)
    {
        var list = new List<PreCheckItem>();
        void Add(string code, string title, bool ok, string? message, bool overridable = false) =>
            list.Add(new PreCheckItem(code, title, ok, ok ? null : message, overridable));

        Add(FrontDeskErrorCodes.InvalidStatus, "Reservation is confirmed", res.Status == R.ReservationStatus.Confirmed,
            $"A {res.Status} reservation cannot be checked in.");
        Add(FrontDeskErrorCodes.NotArrivalDate, "Arrives today", res.Arrival == f.BusinessDate,
            res.Arrival > f.BusinessDate ? $"The arrival date is {res.Arrival:yyyy-MM-dd}; change the dates first." : $"The arrival date {res.Arrival:yyyy-MM-dd} has passed.");
        var zone = PropertyClock.Zone(f.Property);
        var local = NoShowRules.Local(clock.UtcNow, zone);
        var early = DateOnly.FromDateTime(local) <= res.Arrival && TimeOnly.FromDateTime(local) < f.Property.CheckInTime;
        Add(FrontDeskErrorCodes.TooEarly, "Check-in time", !early || f.Property.AllowEarlyCheckIn,
            $"Check-in starts at {f.Property.CheckInTime:HH\\:mm}; early check-in is switched off.");

        var unassigned = f.Lines.Where(l => l.RoomId is null).Select(l => $"room {l.LineNumber} ({l.RoomTypeCode})").ToList();
        Add(FrontDeskErrorCodes.RoomNotAssigned, "Rooms assigned", unassigned.Count == 0, $"Assign a room to {string.Join(", ", unassigned)}.");
        var unavailable = f.Lines.Where(l => l.RoomId is { } r && f.Rooms.TryGetValue(r, out var d)
                                             && (d.OutOfOrder || (d.Occupied && d.OccupiedByReservationId != res.Id)))
            .Select(l => $"{l.RoomNumber} ({(f.Rooms[l.RoomId!.Value].OutOfOrder ? "out of order" : "occupied")})").ToList();
        Add(FrontDeskErrorCodes.RoomUnavailable, "Rooms vacant and in order", unavailable.Count == 0, $"Room {string.Join(", ", unavailable)} cannot be used.");
        var dirty = f.Lines.Where(l => l.RoomId is { } r && f.Rooms.TryGetValue(r, out var d) && !d.OutOfOrder && !d.Occupied && !d.Ready)
            .Select(l => l.RoomNumber).ToList();
        Add(FrontDeskErrorCodes.RoomNotReady, "Rooms ready", dirty.Count == 0 || request?.Force == true,
            $"Room {string.Join(", ", dirty)} is not clean yet. Check in anyway with force (and a reason).", overridable: true);

        var verified = request?.VerifiedDocuments ?? [];
        var missing = new List<string>();
        foreach (var g in f.Guests.Where(g => g.Required))
        {
            var ok = request is null
                ? g.Documents.Any(d => d.Counts)
                : verified.Any(v => v.GuestId == g.GuestId && g.Documents.Any(d => d.DocumentId == v.DocumentId && d.Counts));
            if (!ok) missing.Add(g.Name);
        }
        var unnamed = f.Lines.Sum(l => l.UnnamedAdults);
        var idMessage = string.Join(" ", new[]
        {
            missing.Count > 0 ? $"A valid identity document{(f.Property.RequireIdScan ? " with a scan" : "")} is needed for {string.Join(", ", missing)}." : null,
            unnamed > 0 ? $"Name the other {unnamed} adult{(unnamed == 1 ? "" : "s")} and record their documents." : null,
        }.Where(x => x is not null));
        Add(FrontDeskErrorCodes.IdRequired, "Identity documents", missing.Count == 0 && unnamed == 0, idMessage);

        var guaranteed = GuaranteeRules.IsSatisfied(res.Guarantee, f.DepositRequired, f.DepositHeld + f.DepositApplied, res.CompanyId is not null,
            f.HasPreAuth || preAuthNow);
        Add(FrontDeskErrorCodes.GuaranteeRequired, "Guarantee", guaranteed,
            $"Take the required deposit ({f.DepositRequired:0.00} {res.CurrencyCode}, {f.DepositHeld + f.DepositApplied:0.00} received) or a card pre-authorisation.");
        return list;
    }

    public async Task<CheckInReport> ReportAsync(R.Reservation res, CancellationToken ct)
    {
        var f = await FactsAsync(res, ct);
        var checks = Checks(res, f, null, false);
        var stayBalance = res.Total.Amount - f.DepositHeld - f.DepositApplied;
        return new CheckInReport(res.Id, res.ConfirmationNumber, res.Status.Map<ReservationStatus>(), f.Booker, f.Company, res.Arrival, res.Departure,
            f.BusinessDate, checks.All(c => c.Passed || c.Overridable), checks, f.Lines, f.Guests, f.Property.IdRequirement.Map<IdRequirement>(),
            f.Property.RequireIdScan, res.Guarantee.Map<GuaranteeType>(), f.DepositRequired, f.DepositHeld, f.DepositApplied, f.HasPreAuth,
            GuaranteeRules.DefaultPreAuthorization(stayBalance, f.Property.IncidentalHoldPerNight, res.Nights), res.Total.Amount, res.CurrencyCode,
            StayFees.Dto(fees.EarlyCheckIn(f.Property, res), res.CurrencyCode));
    }

    /// <summary>Runs the pre-checks and checks in. Inside the caller's transaction; saves.</summary>
    public async Task<CheckInResponse> CheckInAsync(R.Reservation res, CheckInRequest request, bool walkIn, CancellationToken ct)
    {
        await folios.Locks.LockReservationAsync(res.Id, ct);
        var roomIds = res.ActiveRooms.Where(l => l.AssignedRoomId != null).Select(l => l.AssignedRoomId!.Value).ToList();
        await folios.Locks.LockRoomsAsync(roomIds, ct);
        if (request.Force)
        {
            if (!await permissions.HasPermissionAsync(Permissions.FrontDesk.RoomAssign, ct)) throw new ForbiddenAccessException(Permissions.FrontDesk.RoomAssign);
            if (string.IsNullOrWhiteSpace(request.ForceReason))
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(CheckInRequest.ForceReason), "Give the reason for checking in to a room that is not ready.")]);
        }
        var f = await FactsAsync(res, ct);
        var failed = Checks(res, f, request, request.PreAuthorization is not null).Where(c => !c.Passed).ToList();
        if (failed.Count > 0) throw PreCheckFailedException.From(failed);

        var now = clock.UtcNow;
        var list = await folios.OpenReservationFoliosAsync(res, null, ct);
        await db.SaveChangesAsync(ct);
        var applied = await billing.ApplyDepositsAsync(res, ct);

        Guid? authId = null;
        if (request.PreAuthorization is { } pa)
        {
            var folio = list.OrderBy(x => res.Rooms.Single(r => r.Id == x.ReservationRoomId).LineNumber).First();
            var stayBalance = res.Total.Amount - f.DepositHeld - f.DepositApplied;
            var amount = pa.Amount ?? GuaranteeRules.DefaultPreAuthorization(stayBalance, f.Property.IncidentalHoldPerNight, res.Nights);
            var result = await gateway.AuthorizeAsync(new GatewayChargeRequest(pa.CardToken.Trim(), amount, res.CurrencyCode, res.ConfirmationNumber), ct);
            if (!result.Approved) throw new PaymentDeclinedException(result.DeclineReason ?? "The card was declined.");
            var auth = new PaymentAuthorization(res.PropertyId, res.Id, folio.Id, 1, result.Reference!, result.CardBrand, result.CardLast4, amount,
                res.CurrencyCode, now.AddDays(PaymentAuthorization.DefaultValidityDays));
            db.PaymentAuthorizations.Add(auth);
            authId = auth.Id;
        }

        res.CheckIn(f.BusinessDate);
        var zone = PropertyClock.Zone(f.Property);
        var local = NoShowRules.Local(now, zone);
        var early = TimeOnly.FromDateTime(local) < f.Property.CheckInTime && DateOnly.FromDateTime(local) <= res.Arrival;
        var overrides = request.Force ? JsonSerializer.Serialize(new[] { new { check = FrontDeskErrorCodes.RoomNotReady, reason = request.ForceReason!.Trim() } }) : null;
        var record = new CheckInRecord(res.PropertyId, res.Id, now, user.ActorId,
            JsonSerializer.Serialize(request.VerifiedDocuments.Select(v => new { guestId = v.GuestId, documentId = v.DocumentId })), overrides, early, walkIn);
        db.CheckInRecords.Add(record);
        var suggestion = fees.EarlyCheckIn(f.Property, res);
        var fee = suggestion is null && request.Fee is null ? 0m
            : await fees.DecideAsync(suggestion, request.Fee, request.FeeWaiverReason, nameof(CheckInRequest.Fee), nameof(CheckInRequest.FeeWaiverReason), ct);
        await fees.PostAsync(res, B.SystemCodeKeys.EarlyCheckInFee, fee, $"Early check-in {TimeOnly.FromDateTime(local):HH\\:mm}", ct);
        record.SetFee(fee, fee < (suggestion?.Amount ?? 0m) ? request.FeeWaiverReason : null);
        foreach (var roomId in roomIds) await roomHook.OnCheckedInAsync(roomId, ct);
        await db.SaveChangesAsync(ct);
        return new CheckInResponse(res.Id, list.Select(x => x.Id).ToList(), applied, authId);
    }

    public async Task<RegistrationCard> RegistrationCardAsync(R.Reservation res, CancellationToken ct)
    {
        var p = await db.Properties.SingleAsync(x => x.Id == res.PropertyId, ct);
        var lines = res.ActiveRooms.OrderBy(l => l.LineNumber).ToList();
        var roomIds = lines.Where(l => l.AssignedRoomId != null).Select(l => l.AssignedRoomId!.Value).ToList();
        var numbers = await db.Rooms.Where(r => roomIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.RoomNumber, ct);
        var codes = await db.RoomTypes.ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        var guestIds = lines.SelectMany(l => l.Guests.OrderByDescending(g => g.IsPrimary).Select(g => g.GuestId)).Distinct().ToList();
        if (guestIds.Count == 0) guestIds.Add(res.BookerGuestId);
        var guests = await db.Guests.Where(g => guestIds.Contains(g.Id)).ToListAsync(ct);
        var docs = await db.GuestIdentityDocuments.Where(d => guestIds.Contains(d.GuestId) && d.IsActive).ToListAsync(ct);
        var company = res.CompanyId is { } c ? await db.CompanyProfiles.Where(x => x.Id == c).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
        var companyPays = company is not null && res.Guarantee is R.GuaranteeType.Company or R.GuaranteeType.TravelAgent;
        var nightly = res.Nights == 0 ? 0m : Math.Round(res.Total.Amount / res.Nights, 2, MidpointRounding.AwayFromZero);
        string? Join(params string?[] parts) => parts.Where(x => !string.IsNullOrWhiteSpace(x)).ToList() is { Count: > 0 } l ? string.Join(", ", l) : null;
        return new RegistrationCard(p.LegalName ?? p.Name, Join(p.AddressLine1, p.AddressLine2, p.Postcode, p.City, p.State, p.CountryCode), p.Phone,
            res.ConfirmationNumber, res.Arrival, res.Departure, res.Nights,
            string.Join(", ", lines.Select(l => $"{(l.AssignedRoomId is { } r ? numbers.GetValueOrDefault(r, "?") : "not assigned")} ({codes.GetValueOrDefault(l.RoomTypeId, "?")})")),
            companyPays ? "As agreed" : $"{res.CurrencyCode} {nightly:#,##0.00} per night average, {res.CurrencyCode} {res.Total.Amount:#,##0.00} in total",
            guestIds.Select(id => guests.SingleOrDefault(g => g.Id == id)).Where(g => g is not null).Select(g =>
            {
                var d = docs.Where(x => x.GuestId == g!.Id).OrderByDescending(x => x.ExpiryDate).FirstOrDefault();
                return new RegistrationCardGuest($"{g!.FirstName} {g.LastName}".Trim(), Join(g.AddressLine1, g.City, g.CountryCode), g.NationalityCode,
                    d is null ? null : $"{d.Type} {d.MaskedNumber} ({d.IssuingCountryCode})");
            }).ToList(),
            company, p.RegistrationTerms, NoShowRules.Local(clock.UtcNow, PropertyClock.Zone(p)));
    }
}

// ---------- Endpoints ----------

public sealed record GetCheckInReportQuery(Guid ReservationId) : IRequest<CheckInReport>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.Read;
}

public sealed record GetRegistrationCardQuery(Guid ReservationId) : IRequest<byte[]>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.Read;
}

public sealed record CheckInCommand(Guid ReservationId, CheckInRequest Data) : IRequest<CheckInResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.CheckIn;
}

internal sealed class CheckInCommandValidator : AbstractValidator<CheckInCommand>
{
    public CheckInCommandValidator()
    {
        RuleFor(x => x.Data.VerifiedDocuments).Must(v => v.Count <= 60).OverridePropertyName(nameof(CheckInRequest.VerifiedDocuments));
        RuleFor(x => x.Data.ForceReason).MaximumLength(500).OverridePropertyName(nameof(CheckInRequest.ForceReason));
        RuleFor(x => x.Data.PreAuthorization!.CardToken).NotEmpty().MaximumLength(128).When(x => x.Data.PreAuthorization is not null)
            .WithMessage("A pre-authorisation needs a card token from the payment terminal.").OverridePropertyName("PreAuthorization.CardToken");
        RuleFor(x => x.Data.PreAuthorization!.Amount).GreaterThan(0m).LessThanOrEqualTo(10_000_000m)
            .When(x => x.Data.PreAuthorization?.Amount is not null).OverridePropertyName("PreAuthorization.Amount");
    }
}

internal sealed class CheckInHandlers(IPmsDbContext db, CheckInService service, ITransactionRunner tx, IFrontDeskPdfRenderer pdf)
    : IRequestHandler<GetCheckInReportQuery, CheckInReport>, IRequestHandler<CheckInCommand, CheckInResponse>, IRequestHandler<GetRegistrationCardQuery, byte[]>
{
    public async Task<CheckInReport> Handle(GetCheckInReportQuery request, CancellationToken cancellationToken) =>
        await service.ReportAsync(await ReservationLoader.LoadAsync(db, request.ReservationId, cancellationToken, tracking: false), cancellationToken);

    public Task<CheckInResponse> Handle(CheckInCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct => await service.CheckInAsync(await ReservationLoader.LoadAsync(db, request.ReservationId, ct), request.Data, walkIn: false, ct),
            cancellationToken);

    public async Task<byte[]> Handle(GetRegistrationCardQuery request, CancellationToken cancellationToken) =>
        pdf.RenderRegistrationCard(await service.RegistrationCardAsync(
            await ReservationLoader.LoadAsync(db, request.ReservationId, cancellationToken, tracking: false), cancellationToken));
}
