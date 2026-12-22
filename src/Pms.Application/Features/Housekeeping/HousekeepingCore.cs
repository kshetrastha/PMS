using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.FrontDesk;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Housekeeping;
using H = Pms.Domain.Housekeeping;
using R = Pms.Domain.Reservations;
using Room = Pms.Domain.Rooms.Room;
using DomainHk = Pms.Domain.Rooms.HousekeepingState;
using DomainOp = Pms.Domain.Rooms.RoomOperationalStatus;

namespace Pms.Application.Features.Housekeeping;

public static class HousekeepingErrorCodes
{
    public const string GuestInRoom = "guest_in_room";
    public const string SelfInspection = "self_inspection";
    public const string RoomInUse = "room_in_use";
    public const string NotYourTask = "not_your_task";
    public const string NoAvailability = "no_availability";
    public const string RoomTaken = "room_taken";
    public const string NightPosted = "night_posted";
}

/// <summary>Sends room status changes to open screens (Pms.Api's SignalR hub). Called only after the change is committed.</summary>
public interface IRealtimePublisher
{
    Task PublishAsync(Guid propertyId, IReadOnlyList<RoomStatusDto> rooms, bool tasksChanged, bool ticketsChanged, bool staysChanged, CancellationToken cancellationToken);
}

internal sealed class NoRealtimePublisher : IRealtimePublisher
{
    public Task PublishAsync(Guid propertyId, IReadOnlyList<RoomStatusDto> rooms, bool tasksChanged, bool ticketsChanged, bool staysChanged, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

/// <summary>Today's facts about the arrivals in a room: used for task priority and the board's Arriving flag.</summary>
public sealed record RoomArrival(Guid RoomId, Guid ReservationId, bool Vip, DateTime? EtaUtc, TimeOnly? Eta);

/// <summary>
/// The combined room status (approved plan, section 2): occupancy and operational status derived, housekeeping stored. One query for the board,
/// the realtime messages and the task screens.
/// </summary>
public sealed class RoomBoard(IPmsDbContext db, DeskRooms deskRooms, IBusinessDateProvider businessDates)
{
    public async Task<(DateOnly BusinessDate, bool InspectionRequired, List<RoomStatusDto> Rooms)> LoadAsync(Guid propertyId,
        IReadOnlyCollection<Guid>? roomIds, CancellationToken ct)
    {
        var bd = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, ct);
        var desk = await deskRooms.LoadAsync(bd, bd, ct, roomIds);
        var ids = desk.Select(d => d.Room.Id).ToList();

        var inHouse = await (from l in db.ReservationRooms
                             join res in db.Reservations on l.ReservationId equals res.Id
                             join g in db.Guests on res.BookerGuestId equals g.Id
                             where res.Status == R.ReservationStatus.CheckedIn && !l.IsCancelled && l.AssignedRoomId != null && ids.Contains(l.AssignedRoomId.Value)
                             select new { RoomId = l.AssignedRoomId!.Value, res.Departure, Guest = g.FirstName + " " + g.LastName }).ToListAsync(ct);
        var arrivals = (await ArrivalsAsync(db, property, bd, ids, ct)).Select(a => a.RoomId).ToHashSet();
        var dnd = (await db.HousekeepingTasks.Where(t => t.BusinessDate == bd && t.Status == H.HousekeepingTaskStatus.DoNotDisturb && ids.Contains(t.RoomId))
            .Select(t => t.RoomId).ToListAsync(ct)).ToHashSet();
        var tickets = (await db.MaintenanceTickets.Where(t => t.RoomId != null && ids.Contains(t.RoomId.Value) &&
                (t.Status == H.MaintenanceStatus.Open || t.Status == H.MaintenanceStatus.InProgress || t.Status == H.MaintenanceStatus.OnHold))
            .Select(t => t.RoomId!.Value).ToListAsync(ct)).ToHashSet();

        var rooms = desk.OrderBy(d => d.Room.Floor).ThenBy(d => d.Room.RoomNumber, Domain.FrontDesk.RoomNumberComparer.Instance).Select(d =>
        {
            var stay = inHouse.FirstOrDefault(s => s.RoomId == d.Room.Id);
            var occ = stay is null ? H.Occupancy.Vacant : H.Occupancy.Occupied;
            var op = d.OutOfOrder ? DomainOp.OutOfOrder : d.OutOfService ? DomainOp.OutOfService : DomainOp.InService;
            return new RoomStatusDto(d.Room.Id, d.Room.RoomNumber, d.Room.Floor, d.Room.RoomTypeId, d.TypeCode, occ.Map<Occupancy>(),
                d.Room.HousekeepingState.Map<Contracts.FrontDesk.HousekeepingState>(), op.Map<Contracts.Rooms.RoomOperationalStatus>(),
                H.RoomStatusCode.Of(occ, d.Room.HousekeepingState, op), H.RoomStatusCode.Underlying(occ, d.Room.HousekeepingState),
                H.RoomStatusCode.IsReady(occ, d.Room.HousekeepingState, op, property.InspectionRequired),
                stay is not null && stay.Departure <= bd, arrivals.Contains(d.Room.Id), dnd.Contains(d.Room.Id), tickets.Contains(d.Room.Id),
                stay?.Guest, d.StatusReason, d.Room.HousekeepingChangedAtUtc);
        }).ToList();
        return (bd, property.InspectionRequired, rooms);
    }

    /// <summary>Confirmed lines arriving on <paramref name="date"/> with a room assigned.</summary>
    public static async Task<List<RoomArrival>> ArrivalsAsync(IPmsDbContext db, Domain.Properties.Property property, DateOnly date,
        IReadOnlyCollection<Guid>? roomIds, CancellationToken ct)
    {
        var rows = await (from l in db.ReservationRooms
                          join res in db.Reservations on l.ReservationId equals res.Id
                          join g in db.Guests on res.BookerGuestId equals g.Id
                          where res.Status == R.ReservationStatus.Confirmed && res.Arrival == date && !l.IsCancelled && l.AssignedRoomId != null
                                && (roomIds == null || roomIds.Contains(l.AssignedRoomId.Value))
                          select new { RoomId = l.AssignedRoomId!.Value, res.Id, g.VipLevel, res.Eta }).ToListAsync(ct);
        var zone = PropertyClock.Zone(property);
        return rows.Select(r => new RoomArrival(r.RoomId, r.Id, r.VipLevel > 0,
            r.Eta is { } eta ? Pms.Domain.Common.LocalTime.ToUtc(date, eta, zone) : null,
            r.Eta)).ToList();
    }
}

/// <summary>
/// The one place that changes a room's housekeeping state: it writes the <c>room_status_events</c> history and keeps the room's open task in step
/// (approved plan, section 2 events table).
/// </summary>
public sealed class RoomStates(IPmsDbContext db, IDateTimeProvider clock, ICurrentUser user, IBusinessDateProvider businessDates)
{
    public async Task SetAsync(Room room, DomainHk state, string cause, Guid? referenceId, CancellationToken ct)
    {
        var from = room.HousekeepingState;
        room.SetHousekeepingState(state, clock.UtcNow, user.UserId);
        if (from == state) return;
        var bd = await businessDates.GetBusinessDateAsync(room.PropertyId, ct);
        db.RoomStatusEvents.Add(new H.RoomStatusEvent(room.PropertyId, room.Id, H.RoomStatusDimension.Housekeeping, from.ToString(), state.ToString(), cause,
            referenceId, user.UserId, clock.UtcNow, bd));
    }

    public void RecordOperational(Room room, string? from, string to, string cause, Guid? referenceId, DateOnly businessDate) =>
        db.RoomStatusEvents.Add(new H.RoomStatusEvent(room.PropertyId, room.Id, H.RoomStatusDimension.Operational, from, to, cause, referenceId, user.UserId,
            clock.UtcNow, businessDate));

    public void RecordOccupancy(Guid propertyId, Guid roomId, H.Occupancy from, H.Occupancy to, string cause, Guid? reservationId, DateOnly businessDate) =>
        db.RoomStatusEvents.Add(new H.RoomStatusEvent(propertyId, roomId, H.RoomStatusDimension.Occupancy, from.ToString(), to.ToString(), cause, reservationId,
            user.UserId, clock.UtcNow, businessDate));

    /// <summary>
    /// The room was vacated (check-out, move): it becomes Dirty and its task for the business date becomes a Departure clean. A stay-over task turns into
    /// a departure; a new task is created when there is none.
    /// </summary>
    public async Task VacatedAsync(Room room, Guid reservationId, string cause, CancellationToken ct)
    {
        await SetAsync(room, DomainHk.Dirty, cause, reservationId, ct);
        RecordOccupancy(room.PropertyId, room.Id, H.Occupancy.Occupied, H.Occupancy.Vacant, cause, reservationId,
            await businessDates.GetBusinessDateAsync(room.PropertyId, ct));
        await EnsureTaskAsync(room, H.HousekeepingTaskType.Departure, reservationId, ct);
    }

    public async Task OccupiedAsync(Room room, Guid reservationId, string cause, CancellationToken ct) =>
        RecordOccupancy(room.PropertyId, room.Id, H.Occupancy.Vacant, H.Occupancy.Occupied, cause, reservationId,
            await businessDates.GetBusinessDateAsync(room.PropertyId, ct));

    /// <summary>Makes sure the room has an open task of this type for the business date, converting an open stay-over into a departure.</summary>
    public async Task<H.HousekeepingTask> EnsureTaskAsync(Room room, H.HousekeepingTaskType type, Guid? reservationId, CancellationToken ct)
    {
        var bd = await businessDates.GetBusinessDateAsync(room.PropertyId, ct);
        var tasks = await db.HousekeepingTasks.Where(t => t.RoomId == room.Id && t.BusinessDate == bd).ToListAsync(ct);
        tasks.AddRange(db.HousekeepingTasks.Local.Where(t => t.RoomId == room.Id && t.BusinessDate == bd && !tasks.Contains(t)));
        var priority = await PriorityAsync(room, type, ct);
        var same = tasks.FirstOrDefault(t => t.Type == type);
        if (same is not null)
        {
            if (same.IsOpen) same.SetPriority(priority);
            return same;
        }
        if (type == H.HousekeepingTaskType.Departure && tasks.FirstOrDefault(t => t.Type == H.HousekeepingTaskType.StayOver && t.IsOpen) is { } stay)
        {
            stay.ChangeType(H.HousekeepingTaskType.Departure, priority);
            return stay;
        }
        var task = new H.HousekeepingTask(room.PropertyId, room.Id, bd, type, priority, reservationId);
        db.HousekeepingTasks.Add(task);
        return task;
    }

    public async Task<H.TaskPriority> PriorityAsync(Room room, H.HousekeepingTaskType type, CancellationToken ct)
    {
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == room.PropertyId, ct);
        var bd = await businessDates.GetBusinessDateAsync(room.PropertyId, ct);
        var arrival = (await RoomBoard.ArrivalsAsync(db, property, bd, [room.Id], ct)).FirstOrDefault();
        return H.HousekeepingRules.Priority(type, arrival is not null, arrival?.Vip == true, arrival?.EtaUtc, clock.UtcNow);
    }
}

/// <summary>Phase 6's check-in/out hook, now backed by the housekeeping rules: check-out leaves the room Vacant Dirty with a departure task.</summary>
internal sealed class HousekeepingRoomStatusHook(IPmsDbContext db, RoomStates states) : IRoomStatusHook
{
    public async Task OnCheckedInAsync(Guid roomId, CancellationToken cancellationToken)
    {
        var room = await db.Rooms.SingleAsync(r => r.Id == roomId, cancellationToken);
        var res = await db.ReservationRooms.Where(l => l.AssignedRoomId == roomId && !l.IsCancelled).Join(db.Reservations, l => l.ReservationId, r => r.Id,
            (l, r) => r).Where(r => r.Status == R.ReservationStatus.Confirmed || r.Status == R.ReservationStatus.CheckedIn).OrderByDescending(r => r.Arrival)
            .Select(r => r.Id).FirstOrDefaultAsync(cancellationToken);
        await states.OccupiedAsync(room, res, "Check-in", cancellationToken);
    }

    public async Task OnCheckedOutAsync(Guid roomId, CancellationToken cancellationToken)
    {
        var room = await db.Rooms.SingleAsync(r => r.Id == roomId, cancellationToken);
        var res = await db.ReservationRooms.Where(l => l.AssignedRoomId == roomId && !l.IsCancelled).Join(db.Reservations, l => l.ReservationId, r => r.Id,
            (l, r) => r).OrderByDescending(r => r.Departure).Select(r => r.Id).FirstOrDefaultAsync(cancellationToken);
        await states.VacatedAsync(room, res, "Check-out", cancellationToken);
    }
}
