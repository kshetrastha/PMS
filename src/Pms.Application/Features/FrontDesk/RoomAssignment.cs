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
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.FrontDesk;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.FrontDesk;

/// <summary>Room suggestions, assignment, upgrades and the auto-assign batch (doc 1(c)).</summary>
internal sealed class RoomAssigner(
    IPmsDbContext db, DeskRooms deskRooms, IBusinessDateProvider businessDates, IDateTimeProvider clock, IFolioLock locks,
    BookingService booking)
{
    public sealed record Suggestions(IReadOnlyList<RoomSuggestion> Ranked, IReadOnlyDictionary<Guid, DeskRoom> Rooms, bool ArrivalToday);

    public async Task<Suggestions> SuggestAsync(R.Reservation res, R.ReservationRoom line, bool includeUpgrades, CancellationToken ct,
        IReadOnlySet<Guid>? alsoTaken = null)
    {
        var businessDate = await businessDates.GetBusinessDateAsync(res.PropertyId, ct);
        var arrivalToday = res.Arrival <= businessDate;
        var desk = await deskRooms.LoadAsync(res.Arrival, res.Departure.AddDays(-1), ct);
        var taken = await deskRooms.TakenAsync(res.Arrival, res.Departure, line.Id, ct);
        var bookedRank = desk.FirstOrDefault(d => d.Room.RoomTypeId == line.RoomTypeId)?.TypeRank
                         ?? await RankAsync(line.RoomTypeId, ct);

        var guestId = line.Guests.FirstOrDefault(g => g.IsPrimary)?.GuestId ?? res.BookerGuestId;
        var prefs = await db.GuestPreferences.Where(p => p.GuestId == guestId && p.IsActive)
            .Select(p => new GuestPreferenceHint(p.Category, p.Value)).ToListAsync(ct);
        var attributeNames = await db.RoomAttributes.ToDictionaryAsync(a => a.Id, a => a.Name, ct);

        var candidates = desk.Where(d => !d.OutOfOrder && !taken.Contains(d.Room.Id) && alsoTaken?.Contains(d.Room.Id) != true
                                         && (includeUpgrades || d.Room.RoomTypeId == line.RoomTypeId)
                                         && !(arrivalToday && d.Occupied && d.OccupiedByReservationId != res.Id))
            .ToList();
        var maxFloor = desk.Count == 0 ? 0 : desk.Max(d => d.Room.Floor);
        var ranked = RoomSuggestionRules.Rank(candidates.Select(d => new RoomCandidate(d.Room.Id, d.Room.RoomNumber, d.Room.Floor, d.Room.RoomTypeId,
                d.TypeCode, d.TypeRank, d.Ready, d.OutOfService, d.StatusReason, d.Room.Attributes.Select(a => a.RoomAttributeId).ToList(),
                d.Room.Attributes.Select(a => attributeNames.GetValueOrDefault(a.RoomAttributeId, "")).Where(n => n.Length > 0).ToList())),
            line.RoomTypeId, bookedRank, arrivalToday, prefs, line.RequestedAttributeIds, maxFloor);
        return new Suggestions(ranked, desk.ToDictionary(d => d.Room.Id), arrivalToday);
    }

    private async Task<int> RankAsync(Guid roomTypeId, CancellationToken ct)
    {
        var ids = await db.RoomTypes.OrderBy(t => t.SortOrder).ThenBy(t => t.Code).Select(t => t.Id).ToListAsync(ct);
        return Math.Max(0, ids.IndexOf(roomTypeId));
    }

    /// <summary>Assigns a room to a line under a row lock on the room. Runs inside the caller's transaction; the caller saves.</summary>
    public async Task<AssignRoomResponse> AssignAsync(R.Reservation res, R.ReservationRoom line, Guid roomId, string? reason, bool force, CancellationToken ct)
    {
        if (res.Status == R.ReservationStatus.CheckedIn)
            throw new DomainException("The guest is in house: moving rooms comes with mid-stay changes.", "room_move_not_supported");
        if (res.Status != R.ReservationStatus.Confirmed) throw new R.InvalidStatusTransitionException(res.Status, R.ReservationStatus.CheckedIn);
        await locks.LockRoomsAsync([roomId], ct);
        var businessDate = await businessDates.GetBusinessDateAsync(res.PropertyId, ct);
        var arrivalToday = res.Arrival <= businessDate;
        var desk = (await deskRooms.LoadAsync(res.Arrival, res.Departure.AddDays(-1), ct, [roomId])).SingleOrDefault()
                   ?? throw new NotFoundException("Room", roomId);
        var number = desk.Room.RoomNumber;
        if (desk.OutOfOrder)
            throw new ConflictException($"Room {number} is out of order during this stay ({desk.StatusReason}).", FrontDeskErrorCodes.RoomUnavailable);
        if ((await deskRooms.TakenAsync(res.Arrival, res.Departure, line.Id, ct)).Contains(roomId))
            throw new ConflictException($"Room {number} is already assigned to another stay on these dates.", FrontDeskErrorCodes.RoomUnavailable);

        var warnings = new List<string>();
        // TakenAsync has ruled out overlapping nights, so whoever is in the room now leaves first (or is overdue). Check-in waits until it is vacant.
        if (arrivalToday && desk.Occupied && desk.OccupiedByReservationId != res.Id) warnings.Add($"Room {number} is still occupied by a departing guest.");
        if (desk.OutOfService) warnings.Add($"Room {number} is out of service: {desk.StatusReason}.");
        if (arrivalToday && !desk.Ready)
        {
            if (!force) throw new DomainException($"Room {number} is {desk.Room.HousekeepingState.ToString().ToLowerInvariant()}. Assign it anyway with force.",
                FrontDeskErrorCodes.RoomNotReady);
            warnings.Add($"Room {number} is not clean yet.");
        }

        var upgraded = desk.Room.RoomTypeId != line.RoomTypeId;
        if (upgraded)
        {
            if (string.IsNullOrWhiteSpace(reason))
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(AssignRoomRequest.Reason),
                    $"Room {number} is a {desk.TypeCode}: give the reason for the change of room type.")]);
            var oldType = line.RoomTypeId;
            var newType = desk.Room.RoomTypeId;
            var needed = new Dictionary<Guid, int> { [newType] = res.ActiveRooms.Count(r => r.RoomTypeId == newType || r.Id == line.Id) };
            var sell = await booking.SellContextAsync(res.GroupId, res.ChannelId, ct);
            await booking.LockAndCheckAsync(res.PropertyId, res.Arrival, res.Departure, needed, sell, new AvailabilityExclusions(ReservationId: res.Id), null, ct);
            res.ChangeLineRoomType(line.Id, newType, reason);
            foreach (var t in new[] { oldType, newType })
                InventoryChanges.Record(db, res.PropertyId, t, res.Arrival, res.Departure, "Room type changed at assignment", clock.UtcNow);
            warnings.Add($"Room type changed to {desk.TypeCode}; the booked prices are kept.");
        }
        res.AssignRoom(line.Id, roomId);
        return new AssignRoomResponse(roomId, number, upgraded, warnings);
    }

    /// <summary>Gives every unassigned Confirmed line arriving on <paramref name="date"/> its top same-type suggestion: VIPs first, then longest stays.</summary>
    public async Task<AutoAssignResponse> AutoAssignAsync(DateOnly date, CancellationToken ct)
    {
        var due = await db.Reservations.Include(r => r.Rooms).ThenInclude(l => l.Guests).Include(r => r.Rooms).ThenInclude(l => l.Nights)
            .Where(r => r.Status == R.ReservationStatus.Confirmed && r.Arrival == date && r.Rooms.Any(l => !l.IsCancelled && l.AssignedRoomId == null))
            .ToListAsync(ct);
        var guestIds = due.Select(r => r.BookerGuestId).Concat(due.SelectMany(r => r.Rooms.SelectMany(l => l.Guests.Select(g => g.GuestId)))).Distinct().ToList();
        var vip = await db.Guests.Where(g => guestIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.VipLevel, ct);
        int Vip(R.Reservation r) => r.Rooms.SelectMany(l => l.Guests).Select(g => vip.GetValueOrDefault(g.GuestId)).Append(vip.GetValueOrDefault(r.BookerGuestId)).Max();
        var codes = await db.RoomTypes.ToDictionaryAsync(t => t.Id, t => t.Code, ct);

        var lines = new List<AutoAssignLine>();
        var batch = new HashSet<Guid>();
        foreach (var res in due.OrderByDescending(Vip).ThenByDescending(r => r.Nights).ThenBy(r => r.BookedOn).ThenBy(r => r.ConfirmationNumber))
            foreach (var line in res.ActiveRooms.Where(l => l.AssignedRoomId is null).OrderBy(l => l.LineNumber))
            {
                var code = codes.GetValueOrDefault(line.RoomTypeId, "?");
                var s = await SuggestAsync(res, line, includeUpgrades: false, ct, batch);
                var pick = s.Ranked.FirstOrDefault(x => !x.IsUpgrade && !x.Room.OutOfService);
                if (pick is null)
                {
                    lines.Add(new AutoAssignLine(res.Id, res.ConfirmationNumber, line.LineNumber, code, null, $"No free {code} room without an upgrade."));
                    continue;
                }
                try
                {
                    await AssignAsync(res, line, pick.Room.RoomId, null, force: true, ct);
                    batch.Add(pick.Room.RoomId);
                    lines.Add(new AutoAssignLine(res.Id, res.ConfirmationNumber, line.LineNumber, code, pick.Room.RoomNumber, null));
                }
                catch (Exception ex) when (ex is DomainException or ConflictException)
                {
                    lines.Add(new AutoAssignLine(res.Id, res.ConfirmationNumber, line.LineNumber, code, null, ex.Message));
                }
            }
        await db.SaveChangesAsync(ct);
        return new AutoAssignResponse(date, lines.Count(l => l.RoomNumber is not null), lines.Count(l => l.RoomNumber is null), lines);
    }
}

// ---------- Queries and commands ----------

public sealed record GetRoomSuggestionsQuery(Guid ReservationId, Guid ReservationRoomId, bool IncludeUpgrades) : IRequest<RoomSuggestionsResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.RoomAssign;
}

internal sealed class GetRoomSuggestionsQueryHandler(IPmsDbContext db, RoomAssigner assigner) : IRequestHandler<GetRoomSuggestionsQuery, RoomSuggestionsResponse>
{
    public async Task<RoomSuggestionsResponse> Handle(GetRoomSuggestionsQuery request, CancellationToken cancellationToken)
    {
        var res = await ReservationLoader.LoadAsync(db, request.ReservationId, cancellationToken, tracking: false);
        var line = res.ActiveRooms.SingleOrDefault(l => l.Id == request.ReservationRoomId) ?? throw new NotFoundException("Reservation room", request.ReservationRoomId);
        var s = await assigner.SuggestAsync(res, line, request.IncludeUpgrades, cancellationToken);
        var typeCode = await db.RoomTypes.Where(t => t.Id == line.RoomTypeId).Select(t => t.Code).SingleAsync(cancellationToken);
        var assigned = line.AssignedRoomId is { } a ? await db.Rooms.Where(r => r.Id == a).Select(r => r.RoomNumber).SingleOrDefaultAsync(cancellationToken) : null;
        return new RoomSuggestionsResponse(res.Id, res.ConfirmationNumber, line.Id, line.LineNumber, line.RoomTypeId, typeCode, res.Arrival, res.Departure,
            line.AssignedRoomId, assigned, s.ArrivalToday,
            s.Ranked.Take(50).Select(x => new RoomSuggestionDto(x.Room.RoomId, x.Room.RoomNumber, x.Room.Floor, x.Room.RoomTypeId, x.Room.RoomTypeCode,
                x.Score, x.IsUpgrade, x.Room.Ready, x.Room.OutOfService, s.Rooms[x.Room.RoomId].Room.HousekeepingState.Map<HousekeepingState>(), x.Reasons)).ToList());
    }
}

public sealed record AssignRoomCommand(Guid ReservationId, Guid ReservationRoomId, AssignRoomRequest Data) : IRequest<AssignRoomResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.RoomAssign;
}

internal sealed class AssignRoomCommandValidator : AbstractValidator<AssignRoomCommand>
{
    public AssignRoomCommandValidator()
    {
        RuleFor(x => x.Data.RoomId).NotEmpty().OverridePropertyName(nameof(AssignRoomRequest.RoomId));
        RuleFor(x => x.Data.Reason).MaximumLength(500).OverridePropertyName(nameof(AssignRoomRequest.Reason));
    }
}

public sealed record UnassignRoomCommand(Guid ReservationId, Guid ReservationRoomId) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.RoomAssign;
}

public sealed record AutoAssignCommand(DateOnly? Date) : IRequest<AutoAssignResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.FrontDesk.RoomAssign;
}

internal sealed class RoomAssignmentHandlers(IPmsDbContext db, RoomAssigner assigner, ITransactionRunner tx, IBusinessDateProvider businessDates, ICurrentUser user)
    : IRequestHandler<AssignRoomCommand, AssignRoomResponse>, IRequestHandler<UnassignRoomCommand, Unit>, IRequestHandler<AutoAssignCommand, AutoAssignResponse>
{
    public Task<AssignRoomResponse> Handle(AssignRoomCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var res = await ReservationLoader.LoadAsync(db, request.ReservationId, ct);
            var line = res.ActiveRooms.SingleOrDefault(l => l.Id == request.ReservationRoomId) ?? throw new NotFoundException("Reservation room", request.ReservationRoomId);
            var result = await assigner.AssignAsync(res, line, request.Data.RoomId, request.Data.Reason?.Trim(), request.Data.Force, ct);
            await db.SaveChangesAsync(ct);
            return result;
        }, cancellationToken);

    public async Task<Unit> Handle(UnassignRoomCommand request, CancellationToken cancellationToken)
    {
        var res = await ReservationLoader.LoadAsync(db, request.ReservationId, cancellationToken);
        if (res.ActiveRooms.All(l => l.Id != request.ReservationRoomId)) throw new NotFoundException("Reservation room", request.ReservationRoomId);
        res.AssignRoom(request.ReservationRoomId, null);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }

    public async Task<AutoAssignResponse> Handle(AutoAssignCommand request, CancellationToken cancellationToken)
    {
        var date = request.Date ?? (await businessDates.GetBusinessDateAsync(user.RequireProperty(), cancellationToken)).AddDays(1);
        return await tx.RunAsync(ct => assigner.AutoAssignAsync(date, ct), cancellationToken);
    }
}
