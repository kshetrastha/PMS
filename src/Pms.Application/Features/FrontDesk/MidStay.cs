using FluentValidation;
using System.Text.Json;

using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Housekeeping;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.FrontDesk;
using ReservationErrorCodes = Pms.Contracts.Reservations.ReservationErrorCodes;
using B = Pms.Domain.Billing;
using H = Pms.Domain.Housekeeping;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.FrontDesk;

/// <summary>
/// Mid-stay changes (doc 3(c), approved defaults 11–14): room moves, extensions, split-rate nights and agreed late check-outs. Every change is
/// recorded as an insert-only <see cref="H.StayChange"/>. Posted nights are never repriced.
/// </summary>
internal sealed class MidStayService(
    IPmsDbContext db, ICurrentUser user, IDateTimeProvider clock, IBusinessDateProvider businessDates,
    DeskRooms deskRooms, AssignedRooms assignedRooms, BookingService booking, FolioService folios, RoomStates states, StayFees fees)
{
    private static readonly HashSet<string> ExtensionIgnored = ["CLOSED_TO_ARRIVAL", "MIN_STAY", "MAX_STAY", "ARRIVAL_IN_PAST"];

    private void Record(H.StayChange change) => db.StayChanges.Add(change);

    private H.StayChange Change(R.Reservation res, Guid? lineId, H.StayChangeKind kind, DateOnly bd, string reason) =>
        new(res.PropertyId, res.Id, lineId, kind, bd, reason, user.UserId, clock.UtcNow);

    private async Task<HashSet<DateOnly>> PostedNightsAsync(Guid lineId, CancellationToken ct)
    {
        var prefix = $"night:{lineId}:";
        var keys = await db.FolioEntries.Where(e => e.PostingKey != null && e.PostingKey.StartsWith(prefix)).Select(e => e.PostingKey!).ToListAsync(ct);
        return keys.Select(k => DateOnly.ParseExact(k[prefix.Length..], "yyyy-MM-dd")).ToHashSet();
    }

    private async Task<string?> NationalityAsync(R.Reservation res, CancellationToken ct) =>
        await db.Guests.Where(g => g.Id == res.BookerGuestId).Select(g => g.NationalityCode).SingleOrDefaultAsync(ct);

    // ---------- Room move ----------

    public async Task<MoveRoomResponse> MoveAsync(R.Reservation res, Guid lineId, MoveRoomRequest request, CancellationToken ct)
    {
        await folios.Locks.LockReservationAsync(res.Id, ct);
        if (res.Status != R.ReservationStatus.CheckedIn) throw new DomainException("Only an in-house stay can move rooms.", FrontDeskErrorCodes.InvalidStatus);
        var line = res.Line(lineId);
        if (line.AssignedRoomId is not { } fromRoomId) throw new DomainException("This room line has no room.", FrontDeskErrorCodes.RoomNotAssigned);
        await folios.Locks.LockRoomsAsync(new[] { fromRoomId, request.RoomId }.OrderBy(x => x).ToList(), ct);
        var bd = await businessDates.GetBusinessDateAsync(res.PropertyId, ct);
        var lastNight = res.Departure.AddDays(-1) < bd ? bd : res.Departure.AddDays(-1);
        var desk = (await deskRooms.LoadAsync(bd, lastNight, ct, [request.RoomId])).SingleOrDefault() ?? throw new NotFoundException("Room", request.RoomId);
        var number = desk.Room.RoomNumber;
        if (!desk.Room.IsActive) throw new ConflictException($"Room {number} is inactive.", FrontDeskErrorCodes.RoomUnavailable);
        if (desk.OutOfOrder) throw new ConflictException($"Room {number} is out of order ({desk.StatusReason}).", FrontDeskErrorCodes.RoomUnavailable);
        if (desk.Occupied && desk.OccupiedByReservationId != res.Id)
            throw new ConflictException($"Room {number} is occupied.", HousekeepingErrorCodes.RoomTaken);
        if ((await deskRooms.TakenAsync(bd, res.Departure > bd ? res.Departure : bd.AddDays(1), line.Id, ct)).Contains(request.RoomId))
            throw new ConflictException($"Room {number} is assigned to another stay on these dates.", HousekeepingErrorCodes.RoomTaken);
        if (!desk.Ready && !request.Force)
            throw new DomainException($"Room {number} is {desk.Room.HousekeepingState.ToString().ToLowerInvariant()}. Move anyway with force.",
                FrontDeskErrorCodes.RoomNotReady);

        var oldType = line.RoomTypeId;
        var newType = desk.Room.RoomTypeId;
        var typeChanged = oldType != newType;
        if (typeChanged && res.Departure > bd)
        {
            var needed = new Dictionary<Guid, int> { [newType] = res.ActiveRooms.Count(r => r.RoomTypeId == newType || r.Id == line.Id) };
            var sell = await booking.SellContextAsync(res.GroupId, res.ChannelId, ct);
            await booking.LockAndCheckAsync(res.PropertyId, bd, res.Departure, needed, sell, new AvailabilityExclusions(ReservationId: res.Id), null, ct);
        }

        var fromRoom = await db.Rooms.SingleAsync(r => r.Id == fromRoomId, ct);
        var oldTotal = res.Total.Amount;
        res.MoveRoom(line.Id, request.RoomId, newType, bd, request.Reason);
        if (typeChanged && res.Departure > bd)
            foreach (var t in new[] { oldType, newType })
                InventoryChanges.Record(db, res.PropertyId, t, bd, res.Departure, "Room move", clock.UtcNow);

        var repriced = 0;
        if (request.Rate == MoveRateOption.Reprice && res.Departure > bd)
            repriced = await RepriceAsync(res, line, bd, res.Departure, request.RatePlanId ?? line.RatePlanId, ct);

        await states.VacatedAsync(fromRoom, res.Id, $"Room move to {number}", ct);
        await states.OccupiedAsync(desk.Room, res.Id, $"Room move from {fromRoom.RoomNumber}", ct);
        var codes = await db.RoomTypes.Where(t => t.Id == oldType || t.Id == newType).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        Record(Change(res, line.Id, H.StayChangeKind.Move, bd, request.Reason).Rooms(fromRoomId, request.RoomId, oldType, newType)
            .Dates(bd, res.Departure).With(repriced > 0 ? res.Total.Amount - oldTotal : null,
                JsonSerializer.Serialize(new { from = fromRoom.RoomNumber, to = number, fromType = codes.GetValueOrDefault(oldType), toType = codes.GetValueOrDefault(newType),
                    rate = request.Rate.ToString(), repriced, forced = request.Force && !desk.Ready })));
        return new MoveRoomResponse(res.Id, fromRoomId, fromRoom.RoomNumber, request.RoomId, number, typeChanged, repriced, res.Total.Amount);
    }

    /// <summary>Re-quotes the line's unposted nights in [from, to) on <paramref name="ratePlanId"/> and stores the new prices. Returns the nights changed.</summary>
    private async Task<int> RepriceAsync(R.Reservation res, R.ReservationRoom line, DateOnly from, DateOnly to, Guid ratePlanId, CancellationToken ct)
    {
        var posted = await PostedNightsAsync(line.Id, ct);
        var dates = line.Nights.Where(n => n.Date >= from && n.Date < to && !posted.Contains(n.Date)).Select(n => n.Date).ToHashSet();
        if (dates.Count == 0) return 0;
        await booking.RequireComplimentaryAsync([ratePlanId], ct);
        var quote = await booking.QuoteAsync(res.PropertyId, new RoomPlan(line.Id, line.RoomTypeId, ratePlanId, line.Adults, line.Children, [],
            new Dictionary<DateOnly, decimal>()), dates.Min(), dates.Max().AddDays(1), await NationalityAsync(res, ct), res.BookedOn, ct);
        CheckPlan(quote);
        if (quote.CurrencyCode != res.CurrencyCode) throw new DomainException("The rate plan must be in the reservation's currency.");
        var nights = BookingService.NightsFrom(res.PropertyId, quote, null, new HashSet<DateOnly>()).Where(n => dates.Contains(n.Date))
            .Select(n => n.OnPlan(ratePlanId)).ToList();
        res.RepriceNights(line.Id, nights);
        return nights.Count;
    }

    /// <summary>A quote for nights inside a stay: arrival-day rules do not apply, but the plan must sell the room type on those dates.</summary>
    private static void CheckPlan(Domain.Rates.Pricing.RateQuote quote)
    {
        var blocking = quote.Violations.Where(v => v.Code is "RATE_PLAN_INACTIVE" or "ROOM_TYPE_INACTIVE" or "ROOM_TYPE_NOT_IN_PLAN" or "OUTSIDE_VALIDITY" or "OCCUPANCY")
            .Select(v => v.Message).Distinct().ToList();
        if (blocking.Count > 0) throw new DomainException(string.Join(" ", blocking), "rate_plan_not_sellable");
    }

    // ---------- Extension ----------

    public async Task<ExtensionQuote> QuoteExtensionAsync(R.Reservation res, DateOnly newDeparture, Guid? ratePlanId, CancellationToken ct)
    {
        if (res.Status != R.ReservationStatus.CheckedIn)
            throw new DomainException("Only an in-house stay can be extended here; use Modify before arrival.", FrontDeskErrorCodes.InvalidStatus);
        H.StayChangeRules.CheckExtension(res.Departure, newDeparture);
        var problems = new List<string>();
        var nights = new List<ExtensionNightDto>();
        var built = new List<(R.ReservationRoom Line, List<R.ReservationNight> Nights)>();
        decimal extraDeposit = 0m;
        var nationality = await NationalityAsync(res, ct);
        var types = await db.RoomTypes.ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        var sell = await booking.SellContextAsync(res.GroupId, res.ChannelId, ct);

        foreach (var line in res.ActiveRooms.OrderBy(l => l.LineNumber))
        {
            var planId = ratePlanId ?? line.Nights.OrderBy(n => n.Date).LastOrDefault()?.RatePlanId ?? line.RatePlanId;
            if (planId == Guid.Empty) planId = line.RatePlanId;
            var plan = new RoomPlan(line.Id, line.RoomTypeId, planId, line.Adults, line.Children, [], new Dictionary<DateOnly, decimal>());
            var quote = await booking.QuoteAsync(res.PropertyId, plan, res.Departure, newDeparture, nationality, res.BookedOn, ct);
            problems.AddRange(quote.Violations.Where(v => !ExtensionIgnored.Contains(v.Code)).Select(v => v.Message));
            // Length-of-stay rules count the whole stay (approved default 12).
            var whole = await booking.QuoteAsync(res.PropertyId, plan, res.Arrival, newDeparture, nationality, res.BookedOn, ct);
            problems.AddRange(whole.Violations.Where(v => v.Code is "MIN_STAY" or "MAX_STAY").Select(v => v.Message));
            if (quote.CurrencyCode != res.CurrencyCode) problems.Add("The rate plan is in another currency than the reservation.");
            var planCode = await db.RatePlans.Where(p => p.Id == planId).Select(p => p.Code).SingleOrDefaultAsync(ct) ?? "?";
            var list = BookingService.NightsFrom(res.PropertyId, quote, null, new HashSet<DateOnly>()).Select(n => n.OnPlan(planId)).ToList();
            built.Add((line, list));
            nights.AddRange(list.Select(n => new ExtensionNightDto(n.Date, line.LineNumber, types.GetValueOrDefault(line.RoomTypeId, "?"), planCode, n.Total.Amount)));
            extraDeposit += quote.Deposit?.Amount ?? 0m;
        }

        // Availability without locks (the command checks again under locks).
        foreach (var g in res.ActiveRooms.GroupBy(l => l.RoomTypeId))
        {
            var calc = await booking.LoadAvailabilityAsync(res.PropertyId, res.Departure, newDeparture.AddDays(-1), g.Key, ct);
            for (var d = res.Departure; d < newDeparture; d = d.AddDays(1))
            {
                var free = calc.Sellable(g.Key, d, sell);
                if (free < g.Count()) problems.Add($"{types.GetValueOrDefault(g.Key, "?")} on {d:yyyy-MM-dd}: {Math.Max(0, free)} left, {g.Count()} needed.");
            }
        }

        var extra = nights.Sum(n => n.Total);
        var topUp = Math.Max(0m, res.DepositDue.Amount.Amount + extraDeposit - await ReceivedAsync(res.Id, ct));
        _built = built;
        return new ExtensionQuote(res.Id, res.Departure, newDeparture, newDeparture.DayNumber - res.Departure.DayNumber, extra, res.Total.Amount + extra,
            B.FolioEntry.Round(topUp), res.CurrencyCode, problems.Count == 0, problems.Distinct().ToList(), nights);
    }

    private List<(R.ReservationRoom Line, List<R.ReservationNight> Nights)> _built = [];

    /// <summary>Deposits held or applied plus payments less refunds on the stay's folios.</summary>
    private async Task<decimal> ReceivedAsync(Guid reservationId, CancellationToken ct)
    {
        var deposits = await db.AdvanceDepositEntries.Where(e => e.ReservationId == reservationId && e.Kind != B.DepositEntryKind.AppliedToFolio)
            .SumAsync(e => (decimal?)e.Amount, ct) ?? 0m;
        var payments = await db.FolioEntries.Where(e => e.ReservationId == reservationId && (e.Kind == B.EntryKind.Payment || e.Kind == B.EntryKind.Refund))
            .SumAsync(e => (decimal?)(e.Credit - e.Debit), ct) ?? 0m;
        return deposits + payments;
    }

    public async Task<(ExtendStayResponse Response, Guid FirstFolioId)> ExtendAsync(R.Reservation res, ExtendStayRequest request, CancellationToken ct)
    {
        await folios.Locks.LockReservationAsync(res.Id, ct);
        var bd = await businessDates.GetBusinessDateAsync(res.PropertyId, ct);
        var quote = await QuoteExtensionAsync(res, request.NewDeparture, request.RatePlanId, ct);
        var pricing = quote.Problems.Where(p => !p.Contains(" left, ")).ToList();
        if (pricing.Count > 0)
            throw new DomainException("The extension breaks a rate rule: " + string.Join(" ", pricing), ReservationErrorCodes.RestrictionViolated);

        await booking.RequireComplimentaryAsync(quote.Nights.Count == 0 ? [] : _built.SelectMany(b => b.Nights).Select(n => n.RatePlanId), ct);
        await assignedRooms.EnsureFreeAsync(res, res.Departure, request.NewDeparture, ct);

        var needed = res.ActiveRooms.GroupBy(l => l.RoomTypeId).ToDictionary(g => g.Key, g => g.Count());
        var sell = await booking.SellContextAsync(res.GroupId, res.ChannelId, ct);
        try
        {
            await booking.LockAndCheckAsync(res.PropertyId, res.Departure, request.NewDeparture, needed, sell, new AvailabilityExclusions(ReservationId: res.Id),
                request.Overbook ? request.Reason : null, ct);
        }
        catch (ConflictException ex) when (ex.Code == ReservationErrorCodes.NoAvailability)
        {
            throw new ConflictException("The stay cannot be extended: " + ex.Message, HousekeepingErrorCodes.NoAvailability);
        }

        var oldDeparture = res.Departure;
        var oldTotal = res.Total.Amount;
        res.Extend(request.NewDeparture);
        foreach (var (line, nights) in _built) line.AppendNights(nights);
        foreach (var t in needed.Keys) InventoryChanges.Record(db, res.PropertyId, t, oldDeparture, request.NewDeparture, "Stay extended", clock.UtcNow);
        foreach (var line in res.ActiveRooms) line.SetLateCheckOut(null);
        Record(Change(res, null, H.StayChangeKind.Extend, bd, request.Reason).Dates(oldDeparture, request.NewDeparture)
            .With(res.Total.Amount - oldTotal, JsonSerializer.Serialize(new { nights = quote.ExtraNights, topUp = quote.DepositTopUp, overbook = request.Overbook })));

        var list = await folios.OpenReservationFoliosAsync(res, null, ct);
        var first = res.ActiveRooms.OrderBy(l => l.LineNumber).First(l => list.Any(f => f.ReservationRoomId == l.Id));
        return (new ExtendStayResponse(res.Id, request.NewDeparture, quote.ExtraNights, res.Total.Amount - oldTotal, res.Total.Amount, quote.DepositTopUp, 0m),
            list.Single(f => f.ReservationRoomId == first.Id).Id);
    }

    // ---------- Earlier departure (Stay View) ----------

    /// <summary>Moves an in-house departure earlier: nights that are not posted yet are dropped and their rooms go back on sale.</summary>
    public async Task<StayShortened> ShortenAsync(R.Reservation res, DateOnly newDeparture, string reason, CancellationToken ct)
    {
        await folios.Locks.LockReservationAsync(res.Id, ct);
        var bd = await businessDates.GetBusinessDateAsync(res.PropertyId, ct);
        foreach (var line in res.ActiveRooms)
            if ((await PostedNightsAsync(line.Id, ct)).Any(d => d >= newDeparture))
                throw new ConflictException("A night after the new departure is already posted to the folio.", HousekeepingErrorCodes.NightPosted);
        var oldDeparture = res.Departure;
        var oldTotal = res.Total.Amount;
        res.Shorten(newDeparture, bd);
        foreach (var t in res.ActiveRooms.Select(l => l.RoomTypeId).Distinct())
            InventoryChanges.Record(db, res.PropertyId, t, newDeparture, oldDeparture, "Stay shortened", clock.UtcNow);
        Record(Change(res, null, H.StayChangeKind.Shorten, bd, reason).Dates(newDeparture, oldDeparture)
            .With(res.Total.Amount - oldTotal, JsonSerializer.Serialize(new { nights = oldDeparture.DayNumber - newDeparture.DayNumber })));
        return new StayShortened(oldTotal, res.Total.Amount);
    }

    // ---------- Split rate ----------

    public async Task<ChangeNightRatesResponse> ChangeRatesAsync(R.Reservation res, Guid lineId, ChangeNightRatesRequest request, CancellationToken ct)
    {
        await folios.Locks.LockReservationAsync(res.Id, ct);
        var bd = await businessDates.GetBusinessDateAsync(res.PropertyId, ct);
        var inHouse = res.Status == R.ReservationStatus.CheckedIn;
        H.StayChangeRules.CheckRateRange(res.Arrival, res.Departure, request.From, request.To, inHouse, bd);
        var line = res.Line(lineId);
        var posted = await PostedNightsAsync(line.Id, ct);
        if (posted.Any(d => d >= request.From && d < request.To))
            throw new ConflictException("A night in this range is already posted to the folio and cannot be repriced.", HousekeepingErrorCodes.NightPosted);
        var oldTotal = res.Total.Amount;
        var count = await RepriceAsync(res, line, request.From, request.To, request.RatePlanId, ct);
        var code = await db.RatePlans.Where(p => p.Id == request.RatePlanId).Select(p => p.Code).SingleAsync(ct);
        Record(Change(res, line.Id, H.StayChangeKind.RateSplit, bd, request.Reason).Dates(request.From, request.To)
            .With(res.Total.Amount - oldTotal, JsonSerializer.Serialize(new { ratePlan = code, nights = count })));
        return new ChangeNightRatesResponse(res.Id, count, oldTotal, res.Total.Amount);
    }

    // ---------- Late check-out ----------

    public async Task<LateCheckOutResponse> LateCheckOutAsync(R.Reservation res, LateCheckOutRequest request, CancellationToken ct)
    {
        await folios.Locks.LockReservationAsync(res.Id, ct);
        if (res.Status != R.ReservationStatus.CheckedIn)
            throw new DomainException("A late check-out is agreed for an in-house stay.", FrontDeskErrorCodes.InvalidStatus);
        var bd = await businessDates.GetBusinessDateAsync(res.PropertyId, ct);
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == res.PropertyId, ct);
        foreach (var line in res.ActiveRooms) line.SetLateCheckOut(request.Until);
        if (request.Until is not { } until)
        {
            Record(Change(res, null, H.StayChangeKind.LateCheckOut, bd, "Late check-out removed"));
            return new LateCheckOutResponse(null, 0m, null);
        }
        if (until <= property.CheckOutTime)
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(LateCheckOutRequest.Until),
                $"Check-out time is {property.CheckOutTime:HH\\:mm}: a late check-out is later than that.")]);
        var suggestion = await fees.LateCheckOutAsync(property, res, res.Departure.ToDateTime(until), ct);
        var fee = suggestion is null && request.Fee is null ? 0m
            : await fees.DecideAsync(suggestion, request.Fee, request.WaiverReason, nameof(LateCheckOutRequest.Fee), nameof(LateCheckOutRequest.WaiverReason), ct);
        await fees.PostAsync(res, B.SystemCodeKeys.LateCheckOutFee, fee, $"Late check-out until {until:HH\\:mm}", ct);
        var reason = fee < (suggestion?.Amount ?? 0m) ? $"Late check-out until {until:HH\\:mm}; fee waived: {request.WaiverReason!.Trim()}" : $"Late check-out until {until:HH\\:mm}";
        Record(Change(res, null, H.StayChangeKind.LateCheckOut, bd, reason).With(fee, JsonSerializer.Serialize(new { until = until.ToString("HH:mm"),
            suggested = suggestion?.Amount })));
        return new LateCheckOutResponse(until, fee, StayFees.Dto(suggestion, res.CurrencyCode));
    }
}

internal sealed record StayShortened(decimal OldTotal, decimal NewTotal);

// ---------- Endpoints ----------

public sealed record MoveRoomCommand(Guid ReservationId, Guid LineId, MoveRoomRequest Data) : IRequest<MoveRoomResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.RoomMove;
}

internal sealed class MoveRoomCommandValidator : AbstractValidator<MoveRoomCommand>
{
    public MoveRoomCommandValidator()
    {
        RuleFor(x => x.Data.Reason).NotEmpty().MaximumLength(500).OverridePropertyName(nameof(MoveRoomRequest.Reason));
        RuleFor(x => x.Data.Rate).IsInEnum().OverridePropertyName(nameof(MoveRoomRequest.Rate));
    }
}

public sealed record GetExtensionQuoteQuery(Guid ReservationId, DateOnly NewDeparture, Guid? RatePlanId) : IRequest<ExtensionQuote>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Update;
}

public sealed record ExtendStayCommand(Guid ReservationId, ExtendStayRequest Data) : IRequest<ExtendStayResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Update;
}

internal sealed class ExtendStayCommandValidator : AbstractValidator<ExtendStayCommand>
{
    public ExtendStayCommandValidator()
    {
        RuleFor(x => x.Data.Reason).NotEmpty().MaximumLength(500).OverridePropertyName(nameof(ExtendStayRequest.Reason));
        RuleFor(x => x.Data.Payment!.Amount).GreaterThan(0m).When(x => x.Data.Payment is not null).OverridePropertyName("Payment.Amount");
    }
}

public sealed record ChangeNightRatesCommand(Guid ReservationId, Guid LineId, ChangeNightRatesRequest Data) : IRequest<ChangeNightRatesResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Update;
}

internal sealed class ChangeNightRatesCommandValidator : AbstractValidator<ChangeNightRatesCommand>
{
    public ChangeNightRatesCommandValidator() =>
        RuleFor(x => x.Data.Reason).NotEmpty().MaximumLength(500).OverridePropertyName(nameof(ChangeNightRatesRequest.Reason));
}

public sealed record SetLateCheckOutCommand(Guid ReservationId, LateCheckOutRequest Data) : IRequest<LateCheckOutResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.CheckOut;
}

internal sealed class SetLateCheckOutCommandValidator : AbstractValidator<SetLateCheckOutCommand>
{
    public SetLateCheckOutCommandValidator() =>
        RuleFor(x => x.Data.WaiverReason).MaximumLength(500).OverridePropertyName(nameof(LateCheckOutRequest.WaiverReason));
}

public sealed record GetStayChangesQuery(Guid ReservationId) : IRequest<IReadOnlyList<StayChangeDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

public sealed record GetNightRateSegmentsQuery(Guid ReservationId) : IRequest<IReadOnlyList<NightRateSegmentDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reservations.Read;
}

internal sealed class MidStayHandlers(IPmsDbContext db, MidStayService service, ITransactionRunner tx, ISender sender)
    : IRequestHandler<MoveRoomCommand, MoveRoomResponse>, IRequestHandler<GetExtensionQuoteQuery, ExtensionQuote>,
      IRequestHandler<ExtendStayCommand, ExtendStayResponse>, IRequestHandler<ChangeNightRatesCommand, ChangeNightRatesResponse>,
      IRequestHandler<SetLateCheckOutCommand, LateCheckOutResponse>, IRequestHandler<GetStayChangesQuery, IReadOnlyList<StayChangeDto>>,
      IRequestHandler<GetNightRateSegmentsQuery, IReadOnlyList<NightRateSegmentDto>>
{
    public Task<MoveRoomResponse> Handle(MoveRoomCommand request, CancellationToken cancellationToken) =>
        Run(request.ReservationId, (res, ct) => service.MoveAsync(res, request.LineId, request.Data, ct), cancellationToken);

    public async Task<ExtensionQuote> Handle(GetExtensionQuoteQuery request, CancellationToken cancellationToken) =>
        await service.QuoteExtensionAsync(await ReservationLoader.LoadAsync(db, request.ReservationId, cancellationToken, tracking: false),
            request.NewDeparture, request.RatePlanId, cancellationToken);

    public async Task<ExtendStayResponse> Handle(ExtendStayCommand request, CancellationToken cancellationToken)
    {
        var (response, folioId) = await tx.RunAsync(async ct =>
        {
            var r = await service.ExtendAsync(await ReservationLoader.LoadAsync(db, request.ReservationId, ct), request.Data, ct);
            await db.SaveChangesAsync(ct);
            return r;
        }, cancellationToken);
        // The deposit top-up is an ordinary folio payment (approved default 12), with its own permission check; the extension stands if it fails.
        if (request.Data.Payment is not { } p) return response;
        var paid = await sender.Send(new PostPaymentCommand(folioId, new Contracts.Billing.PaymentRequest(p.Method, p.Amount, 1, p.Reference, p.CardToken)),
            cancellationToken);
        _ = paid;
        return response with { Paid = p.Amount };
    }

    public Task<ChangeNightRatesResponse> Handle(ChangeNightRatesCommand request, CancellationToken cancellationToken) =>
        Run(request.ReservationId, (res, ct) => service.ChangeRatesAsync(res, request.LineId, request.Data, ct), cancellationToken);

    public Task<LateCheckOutResponse> Handle(SetLateCheckOutCommand request, CancellationToken cancellationToken) =>
        Run(request.ReservationId, (res, ct) => service.LateCheckOutAsync(res, request.Data, ct), cancellationToken);

    public async Task<IReadOnlyList<StayChangeDto>> Handle(GetStayChangesQuery request, CancellationToken cancellationToken)
    {
        var res = await ReservationLoader.LoadAsync(db, request.ReservationId, cancellationToken, tracking: false);
        var changes = await db.StayChanges.AsNoTracking().Where(c => c.ReservationId == res.Id).OrderBy(c => c.AtUtc).ToListAsync(cancellationToken);
        var roomIds = changes.SelectMany(c => new[] { c.FromRoomId, c.ToRoomId }).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var typeIds = changes.SelectMany(c => new[] { c.FromRoomTypeId, c.ToRoomTypeId }).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var userIds = changes.Where(c => c.UserId != null).Select(c => c.UserId!.Value).Distinct().ToList();
        var rooms = await db.Rooms.AsNoTracking().Where(r => roomIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.RoomNumber, cancellationToken);
        var types = await db.RoomTypes.AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Code, cancellationToken);
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        var lines = res.Rooms.ToDictionary(l => l.Id, l => l.LineNumber);
        static string? Of(Dictionary<Guid, string> map, Guid? id) => id is { } x ? map.GetValueOrDefault(x) : null;
        return changes.Select(c => new StayChangeDto(c.Id, c.Kind.Map<StayChangeKind>(), c.BusinessDate,
            c.LineId is { } l ? lines.GetValueOrDefault(l) : null, Of(rooms, c.FromRoomId), Of(rooms, c.ToRoomId), Of(types, c.FromRoomTypeId),
            Of(types, c.ToRoomTypeId), c.FromDate, c.ToDate, c.Amount, c.Reason, Of(users, c.UserId), c.AtUtc)).ToList();
    }

    /// <summary>Each line's nights grouped into runs on the same rate plan (split-rate stays).</summary>
    public async Task<IReadOnlyList<NightRateSegmentDto>> Handle(GetNightRateSegmentsQuery request, CancellationToken cancellationToken)
    {
        var res = await ReservationLoader.LoadAsync(db, request.ReservationId, cancellationToken, tracking: false);
        var planIds = res.ActiveRooms.SelectMany(l => l.Nights.Select(n => n.RatePlanId)).Distinct().ToList();
        var codes = await db.RatePlans.AsNoTracking().Where(p => planIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Code, cancellationToken);
        var list = new List<NightRateSegmentDto>();
        foreach (var line in res.ActiveRooms.OrderBy(l => l.LineNumber))
        {
            NightRateSegmentDto? cur = null;
            foreach (var n in line.Nights.OrderBy(n => n.Date))
            {
                if (cur is not null && cur.RatePlanId == n.RatePlanId && cur.To == n.Date)
                    cur = cur with { To = n.Date.AddDays(1), Total = cur.Total + n.Total.Amount };
                else
                {
                    if (cur is not null) list.Add(cur);
                    cur = new NightRateSegmentDto(line.LineNumber, n.Date, n.Date.AddDays(1), n.RatePlanId, codes.GetValueOrDefault(n.RatePlanId, "?"), n.Total.Amount);
                }
            }
            if (cur is not null) list.Add(cur);
        }
        return list;
    }

    private Task<T> Run<T>(Guid reservationId, Func<R.Reservation, CancellationToken, Task<T>> action, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var result = await action(await ReservationLoader.LoadAsync(db, reservationId, ct), ct);
            await db.SaveChangesAsync(ct);
            return result;
        }, cancellationToken);
}
