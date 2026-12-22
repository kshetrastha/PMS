using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.FrontDesk;
using Pms.Application.Features.Guests;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Billing;
using Pms.Contracts.Guests;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Contracts.StayView;
using Pms.Domain.Common;
using Pms.Domain.Rates;
using Pms.Domain.Rates.Pricing;
using D = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.StayView;

internal static class StayRoomRules
{
    public const int MaxRooms = R.Reservation.MaxRooms;

    public static void Rooms<T>(AbstractValidator<T> v, Func<T, List<StayRoomRequest>> get)
    {
        v.RuleFor(x => get(x)).NotEmpty().WithMessage("Add at least one room.")
            .Must(r => r.Count <= MaxRooms).WithMessage($"At most {MaxRooms} rooms at a time.")
            .Must(r => r.Where(x => x.RoomId is not null).GroupBy(x => x.RoomId).All(g => g.Count() == 1)).WithMessage("A room is listed twice.")
            .OverridePropertyName(nameof(StayBookingRequest.Rooms));
        v.RuleForEach(x => get(x)).ChildRules(r =>
        {
            r.RuleFor(x => x.RoomTypeId).NotEmpty();
            r.RuleFor(x => x.Adults).InclusiveBetween(1, 20);
            r.RuleFor(x => x.Children).InclusiveBetween(0, 20);
        }).OverridePropertyName(nameof(StayBookingRequest.Rooms));
    }

    public static void Dates<T>(AbstractValidator<T> v, Func<T, DateOnly> arrival, Func<T, DateOnly> departure) =>
        v.RuleFor(x => departure(x)).GreaterThan(x => arrival(x)).WithMessage("Departure must be after arrival.")
            .Must((x, d) => d.DayNumber - arrival(x).DayNumber <= R.Reservation.MaxNights).WithMessage($"A stay can be at most {R.Reservation.MaxNights} nights.")
            .OverridePropertyName(nameof(StayBookingRequest.Departure));
}

// ---------- Rates for the form ----------

/// <summary>What each rate plan costs for these rooms and dates. Plans that cannot be sold are listed last with the reason.</summary>
public sealed record GetStayRatesQuery(StayRatesRequest Data) : IRequest<IReadOnlyList<StayRateOption>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Create;
}

internal sealed class GetStayRatesQueryValidator : AbstractValidator<GetStayRatesQuery>
{
    public GetStayRatesQueryValidator()
    {
        StayRoomRules.Rooms(this, x => x.Data.Rooms);
        StayRoomRules.Dates(this, x => x.Data.Arrival, x => x.Data.Departure);
    }
}

internal sealed class GetStayRatesQueryHandler(IPmsDbContext db, ICurrentUser user, IRateQuoteService quotes) : IRequestHandler<GetStayRatesQuery, IReadOnlyList<StayRateOption>>
{
    public async Task<IReadOnlyList<StayRateOption>> Handle(GetStayRatesQuery request, CancellationToken ct)
    {
        var d = request.Data;
        var propertyId = user.RequireProperty();
        var typeIds = d.Rooms.Select(r => r.RoomTypeId).Distinct().ToList();
        var comp = d.Kind == StayBookingKind.Complimentary;
        var plans = await db.RatePlans.AsNoTracking()
            .Where(p => p.IsActive && (p.RoomUse == RoomUse.Complimentary) == comp && typeIds.All(t => p.RoomTypes.Any(x => x.RoomTypeId == t)))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Code).Select(p => new { p.Id, p.Code, p.Name, Standard = p.Type == RatePlanType.Bar }).ToListAsync(ct);
        var result = new List<StayRateOption>();
        foreach (var p in plans)
        {
            decimal total = 0m;
            var currency = "";
            var problems = new List<string>();
            foreach (var g in d.Rooms.GroupBy(r => (r.RoomTypeId, r.Adults, r.Children)))
            {
                var quote = await quotes.QuoteAsync(propertyId, g.Key.RoomTypeId, p.Id, d.Arrival, d.Departure, g.Key.Adults, g.Key.Children, null, ct);
                total += quote.Total * g.Count();
                currency = quote.CurrencyCode;
                problems.AddRange(quote.Violations.Select(v => v.Message));
            }
            result.Add(new StayRateOption(p.Id, p.Code, p.Name, total, currency, problems.Count == 0 ? null : string.Join(" ", problems.Distinct()), p.Standard));
        }
        return result.OrderBy(o => o.Problem is not null).ToList();
    }
}

// ---------- Create ----------

/// <summary>
/// A booking made on the calendar: guest, booking and room in one transaction. A group makes one booking per room, so each room checks in, pays and
/// leaves on its own. All of them go through <see cref="ReservationCreator"/>, the same service the channel manager interface uses.
/// </summary>
public sealed record CreateStayBookingCommand(StayBookingRequest Data) : IRequest<StayBookingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Create;
}

internal sealed class CreateStayBookingCommandValidator : AbstractValidator<CreateStayBookingCommand>
{
    public CreateStayBookingCommandValidator(IPmsDbContext db)
    {
        StayRoomRules.Rooms(this, x => x.Data.Rooms);
        StayRoomRules.Dates(this, x => x.Data.Arrival, x => x.Data.Departure);
        RuleFor(x => x.Data.Kind).IsInEnum().OverridePropertyName(nameof(StayBookingRequest.Kind));
        RuleFor(x => x.Data.Guarantee).IsInEnum().OverridePropertyName(nameof(StayBookingRequest.Guarantee));
        RuleFor(x => x.Data).Must(d => (d.GuestId is null) != (d.NewGuest is null)).WithMessage("Pick an existing guest or enter a new one.")
            .OverridePropertyName(nameof(StayBookingRequest.GuestId));
        RuleFor(x => x.Data.GuestId).MustAsync((id, ct) => db.Guests.AnyAsync(g => g.Id == id && g.IsActive, ct)).WithMessage("Guest not found.")
            .When(x => x.Data.GuestId is not null).OverridePropertyName(nameof(StayBookingRequest.GuestId));
        RuleFor(x => x.Data.NewGuest!.FirstName).NotEmpty().MaximumLength(100).When(x => x.Data.NewGuest is not null).OverridePropertyName("NewGuest.FirstName");
        RuleFor(x => x.Data.NewGuest!.LastName).NotEmpty().MaximumLength(100).When(x => x.Data.NewGuest is not null).OverridePropertyName("NewGuest.LastName");
        RuleFor(x => x.Data.RatePlanId).NotEmpty().When(x => x.Data.Kind != StayBookingKind.Complimentary).WithMessage("Pick a rate.")
            .OverridePropertyName(nameof(StayBookingRequest.RatePlanId));
        RuleFor(x => x.Data.SourceOfBusinessId).MustAsync((id, ct) => db.SourcesOfBusiness.AnyAsync(s => s.Id == id && s.IsActive, ct)).WithMessage("Source not found.")
            .When(x => x.Data.SourceOfBusinessId is not null).OverridePropertyName(nameof(StayBookingRequest.SourceOfBusinessId));
        RuleFor(x => x.Data.GroupName).NotEmpty().WithMessage("Name the group.").MaximumLength(128).When(x => x.Data.Kind == StayBookingKind.Group)
            .OverridePropertyName(nameof(StayBookingRequest.GroupName));
        RuleFor(x => x.Data.Notes).MaximumLength(R.Reservation.MaxRequestsLength).OverridePropertyName(nameof(StayBookingRequest.Notes));
        RuleFor(x => x.Data).CustomAsync(async (d, ctx, ct) =>
        {
            var types = d.Rooms.Select(r => r.RoomTypeId).Distinct().ToList();
            var active = await db.RoomTypes.Where(t => types.Contains(t.Id) && t.IsActive).Select(t => t.Id).ToListAsync(ct);
            var ids = d.Rooms.Where(r => r.RoomId is not null).Select(r => r.RoomId!.Value).ToList();
            var rooms = await db.Rooms.Where(r => ids.Contains(r.Id) && r.IsActive).ToDictionaryAsync(r => r.Id, r => r.RoomTypeId, ct);
            for (var i = 0; i < d.Rooms.Count; i++)
            {
                if (!active.Contains(d.Rooms[i].RoomTypeId)) ctx.AddFailure($"Rooms[{i}].RoomTypeId", "Room type not found or inactive.");
                if (d.Rooms[i].RoomId is { } room && (!rooms.TryGetValue(room, out var type) || type != d.Rooms[i].RoomTypeId))
                    ctx.AddFailure($"Rooms[{i}].RoomId", "That room is not of the chosen type.");
            }
        });
    }
}

internal sealed class CreateStayBookingCommandHandler(IPmsDbContext db, ICurrentUser user, IPermissionService permissions, ITransactionRunner tx, ISender sender,
    IConfirmationNumberGenerator numbers, IBusinessDateProvider businessDates, ReservationCreator creator, RoomAssigner assigner, IFolioLock locks)
    : IRequestHandler<CreateStayBookingCommand, StayBookingResponse>
{
    public async Task<StayBookingResponse> Handle(CreateStayBookingCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = user.RequireProperty();
        var group = d.Kind == StayBookingKind.Group;
        await RequireAsync(Permissions.Reservations.Groups, group, cancellationToken);
        await RequireAsync(Permissions.FrontDesk.RoomAssign, d.Rooms.Any(r => r.RoomId is not null), cancellationToken);
        await RequireAsync(Permissions.Rates.Override, d.Kind == StayBookingKind.Complimentary, cancellationToken);
        var typeIds = d.Rooms.Select(r => r.RoomTypeId).Distinct().ToList();
        var planId = d.Kind == StayBookingKind.Complimentary
            ? await db.RatePlans.Where(p => p.IsActive && p.RoomUse == RoomUse.Complimentary && typeIds.All(t => p.RoomTypes.Any(x => x.RoomTypeId == t)))
                  .OrderBy(p => p.SortOrder).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(cancellationToken)
              ?? throw new DomainException("No complimentary rate plan sells this room type. Add one under Rate plans (room use: Complimentary).",
                  StayViewErrorCodes.NoComplimentaryPlan)
            : d.RatePlanId!.Value;
        if (!await db.RatePlans.AnyAsync(p => p.Id == planId && p.IsActive && typeIds.All(t => p.RoomTypes.Any(x => x.RoomTypeId == t)), cancellationToken))
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(StayBookingRequest.RatePlanId), "This rate plan is not sold for this room type.")]);

        // Rooms per booking. Numbers are taken before the transaction: a failed booking leaves a gap, never a duplicate.
        var bookings = group ? d.Rooms.Select(r => new List<StayRoomRequest> { r }).ToList() : [d.Rooms];
        var references = new List<string>();
        foreach (var _ in bookings) references.Add(await numbers.NextAsync(propertyId, cancellationToken));

        return await tx.RunAsync(async ct =>
        {
            var guestId = d.GuestId ?? (await sender.Send(new SaveGuestCommand(null, new GuestRequest
            {
                FirstName = d.NewGuest!.FirstName.Trim(), LastName = d.NewGuest.LastName.Trim(), Email = d.NewGuest.Email,
                Phones = string.IsNullOrWhiteSpace(d.NewGuest.Phone) ? [] : [new PhoneDto(PhoneType.Mobile, d.NewGuest.Phone.Trim(), true)],
                NoContactDetails = string.IsNullOrWhiteSpace(d.NewGuest.Email) && string.IsNullOrWhiteSpace(d.NewGuest.Phone),
                NationalityCode = d.NewGuest.NationalityCode,
            }), ct)).Id;

            Guid? groupId = null;
            if (group)
            {
                var bd = await businessDates.GetBusinessDateAsync(propertyId, ct);
                var g = new R.Group(propertyId, $"G-{references[0]}", d.GroupName!, d.Arrival, d.Departure, bd < d.Arrival ? bd : d.Arrival, planId);
                g.SetDetails(guestId, null, d.SourceOfBusinessId, null, false, d.Notes);
                db.Groups.Add(g);
                await db.SaveChangesAsync(ct);
                groupId = g.Id;
            }

            // Every room is locked in one go, in id order, so two bookings that share rooms cannot deadlock.
            await locks.LockRoomsAsync(d.Rooms.Where(r => r.RoomId is not null).Select(r => r.RoomId!.Value), ct);
            var created = new List<CreateReservationResponse>();
            var warnings = new List<string>();
            var total = 0m;
            var currency = "";
            foreach (var (rooms, reference) in bookings.Zip(references))
            {
                var res = await creator.CreateAsync(propertyId, reference, new CreateReservationRequest
                {
                    BookerGuestId = guestId, Arrival = d.Arrival, Departure = d.Departure, GroupId = groupId, SourceOfBusinessId = d.SourceOfBusinessId,
                    Guarantee = d.Guarantee, SpecialRequests = d.Notes, Status = ReservationStatus.Confirmed,
                    Rooms = rooms.Select(r => new ReservationRoomRequest(null, r.RoomTypeId, planId, r.Adults, r.Children)).ToList(),
                }, ct);
                await db.SaveChangesAsync(ct);
                foreach (var (line, room) in res.ActiveRooms.OrderBy(l => l.LineNumber).Zip(rooms))
                    if (room.RoomId is { } roomId) warnings.AddRange((await assigner.AssignAsync(res, line, roomId, null, force: true, ct)).Warnings);
                await db.SaveChangesAsync(ct);
                total += res.Total.Amount;
                currency = res.CurrencyCode;
                created.Add(new CreateReservationResponse(res.Id, res.ConfirmationNumber, res.Status.Map<ReservationStatus>(), res.Total.Amount, res.CurrencyCode));
            }
            BookingService.CheckExpectedTotal(d.ExpectedTotal, new Money(total, currency));
            return new StayBookingResponse(groupId, guestId, created, total, currency, warnings);
        }, cancellationToken);
    }

    private async Task RequireAsync(string permission, bool when, CancellationToken ct)
    {
        if (when && !await permissions.HasPermissionAsync(permission, ct)) throw new ForbiddenAccessException(permission);
    }
}

// ---------- Services and payments ----------

public sealed record AddStayServiceCommand(Guid ReservationId, AddServiceRequest Data) : IRequest<PostingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioPost;
}

public sealed record AddStayPaymentCommand(Guid ReservationId, AddPaymentRequest Data) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.PaymentsPost;
}

/// <summary>Finds the right ledger for the stay, then sends the ordinary billing commands (which validate, lock, tax and record).</summary>
internal sealed class StayLedgerHandlers(IPmsDbContext db, ISender sender, FolioService folios) : IRequestHandler<AddStayServiceCommand, PostingResponse>, IRequestHandler<AddStayPaymentCommand, Unit>
{
    public async Task<PostingResponse> Handle(AddStayServiceCommand request, CancellationToken ct)
    {
        var d = request.Data;
        var lineId = d.LineId ?? await db.ReservationRooms.Where(l => l.ReservationId == request.ReservationId && !l.IsCancelled).OrderBy(l => l.LineNumber)
            .Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Reservation", request.ReservationId);
        await sender.Send(new OpenReservationFoliosCommand(request.ReservationId, lineId), ct);
        var folioId = await db.Folios.Where(f => f.ReservationId == request.ReservationId && f.ReservationRoomId == lineId).OrderBy(f => f.Number).Select(f => f.Id).FirstAsync(ct);
        return await sender.Send(new PostChargeCommand(folioId, new PostChargeRequest(d.TransactionCodeId, d.Quantity, d.UnitPrice, null, d.Description, null, null)), ct);
    }

    public async Task<Unit> Handle(AddStayPaymentCommand request, CancellationToken ct)
    {
        var d = request.Data;
        var status = await db.Reservations.Where(r => r.Id == request.ReservationId).Select(r => (R.ReservationStatus?)r.Status).SingleOrDefaultAsync(ct)
                     ?? throw new NotFoundException("Reservation", request.ReservationId);
        if (status is R.ReservationStatus.Tentative or R.ReservationStatus.OnHold or R.ReservationStatus.Confirmed)
        {
            await sender.Send(new TakeDepositCommand(request.ReservationId, new TakeDepositRequest(d.Method, d.Amount, d.Reference, d.CardToken)), ct);
            return Unit.Value;
        }
        var windows = await db.Folios.Where(f => f.ReservationId == request.ReservationId && f.Status == D.FolioStatus.Open).OrderBy(f => f.Number)
            .SelectMany(f => f.Windows.Where(w => w.Status == D.FolioStatus.Open).Select(w => new { FolioId = f.Id, w.Id, w.Number })).ToListAsync(ct);
        if (windows.Count == 0) throw new DomainException("This stay has no open folio to pay into.", BillingErrorCodes.WindowClosed);
        // The window that owes most; the first one when nothing is owed yet.
        var target = windows[0];
        var most = decimal.MinValue;
        foreach (var w in windows)
        {
            var balance = await folios.WindowBalanceAsync(w.Id, ct);
            if (balance > most) (target, most) = (w, balance);
        }
        await sender.Send(new PostPaymentCommand(target.FolioId, new PaymentRequest(d.Method, d.Amount, target.Number, d.Reference, d.CardToken)), ct);
        return Unit.Value;
    }
}
