using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Housekeeping;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Reservations;
using Pms.Domain.Rooms;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Rooms;

/// <summary>
/// Out-of-order and out-of-service periods (Phase 1 status periods), shared by the room screen and maintenance tickets (Phase 7). Out of order is
/// refused while a guest is in the room or a booking is assigned to it for those dates; it changes sellable inventory, so the channels are told.
/// </summary>
public sealed class RoomBlocks(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDates, IDateTimeProvider clock, RoomStates states,
    Billing.IFolioLock locks)
{
    /// <summary>Call it inside a transaction: the room row is locked, so a block cannot slip past an assignment made at the same moment.</summary>
    public async Task<RoomStatusPeriod> BlockAsync(Guid roomId, RoomOperationalStatus status, DateOnly start, DateOnly end, string reason, CancellationToken ct)
    {
        await locks.LockRoomsAsync([roomId], ct);
        var propertyId = currentUser.RequireProperty();
        var today = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var room = await db.Rooms.SingleOrDefaultAsync(r => r.Id == roomId, ct) ?? throw new NotFoundException("Room", roomId);
        if (!room.IsActive) throw PropertyRules.Invalid(string.Empty, $"Room {room.RoomNumber} is inactive.");
        if (start < today) throw PropertyRules.Invalid("StartDate", $"The start date cannot be before the business date ({today:yyyy-MM-dd}).");
        if (end < start) throw PropertyRules.Invalid("EndDate", "The end date cannot be before the start date.");

        var clash = await db.RoomStatusPeriods.Where(p => p.RoomId == roomId && !p.IsCancelled && p.StartDate <= end && p.EndDate >= start)
            .Select(p => new { p.StartDate, p.EndDate }).FirstOrDefaultAsync(ct);
        if (clash is not null)
            throw PropertyRules.Invalid("StartDate", $"Overlaps an existing period ({clash.StartDate:yyyy-MM-dd} – {clash.EndDate:yyyy-MM-dd}). Release or adjust it first.");

        if (status == RoomOperationalStatus.OutOfOrder)
        {
            // Nights [start, end] against stays [arrival, departure).
            var inUse = await (from l in db.ReservationRooms
                               join res in db.Reservations on l.ReservationId equals res.Id
                               where l.AssignedRoomId == roomId && !l.IsCancelled
                                     && (res.Status == R.ReservationStatus.CheckedIn || res.Status == R.ReservationStatus.Confirmed)
                                     && (l.AssignedRoomFrom ?? res.Arrival) <= end && res.Departure > start
                               select new { res.ConfirmationNumber, res.Status }).ToListAsync(ct);
            if (inUse.Count > 0)
                throw new ConflictException($"Room {room.RoomNumber} is in use on those dates ({string.Join(", ", inUse.Select(x =>
                    $"{x.ConfirmationNumber}{(x.Status == R.ReservationStatus.CheckedIn ? " in house" : "")}"))}). Move or unassign the guests first.",
                    HousekeepingErrorCodes.RoomInUse);
            InventoryChanges.Record(db, propertyId, room.RoomTypeId, start, end.AddDays(1), "Room out of order", clock.UtcNow);
        }

        var period = new RoomStatusPeriod(propertyId, roomId, status, start, end, reason, today);
        db.RoomStatusPeriods.Add(period);
        if (start == today) states.RecordOperational(room, RoomOperationalStatus.InService.ToString(), status.ToString(), reason, period.Id, today);
        return period;
    }

    /// <summary>Ends a period: from the business date the room is back in service (Phase 1 release rules).</summary>
    public async Task ReleaseAsync(RoomStatusPeriod period, string? note, CancellationToken ct)
    {
        var today = await businessDates.GetBusinessDateAsync(period.PropertyId, ct);
        if (period.IsOver(today)) throw new ConflictException("This period has already ended.");
        var activeToday = period.Covers(today);
        var oldEnd = period.EndDate;
        var room = await db.Rooms.SingleAsync(r => r.Id == period.RoomId, ct);
        period.Release(today, clock.UtcNow, currentUser.UserId, note);
        if (period.Status == RoomOperationalStatus.OutOfOrder)
            InventoryChanges.Record(db, period.PropertyId, room.RoomTypeId, today > period.StartDate ? today : period.StartDate, oldEnd.AddDays(1),
                "Room back in service", clock.UtcNow);
        if (activeToday) states.RecordOperational(room, period.Status.ToString(), RoomOperationalStatus.InService.ToString(), note ?? "Released", period.Id, today);
    }

    /// <summary>Lengthens or shortens a period that has not ended (a maintenance ticket's expected back date).</summary>
    public async Task ChangeEndAsync(RoomStatusPeriod period, DateOnly end, CancellationToken ct)
    {
        await locks.LockRoomsAsync([period.RoomId], ct);
        var today = await businessDates.GetBusinessDateAsync(period.PropertyId, ct);
        if (period.IsOver(today)) throw new ConflictException("This period has already ended.");
        if (end < period.StartDate || end < today) throw PropertyRules.Invalid("Until", "The date cannot be before the start or the business date.");
        var clash = await db.RoomStatusPeriods.AnyAsync(p => p.RoomId == period.RoomId && p.Id != period.Id && !p.IsCancelled && p.StartDate <= end
                                                             && p.EndDate >= period.StartDate, ct);
        if (clash) throw PropertyRules.Invalid("Until", "Another period overlaps those dates.");
        var room = await db.Rooms.SingleAsync(r => r.Id == period.RoomId, ct);
        if (period.Status == RoomOperationalStatus.OutOfOrder && end > period.EndDate)
        {
            var extraFrom = period.EndDate.AddDays(1);
            var inUse = await (from l in db.ReservationRooms
                               join res in db.Reservations on l.ReservationId equals res.Id
                               where l.AssignedRoomId == period.RoomId && !l.IsCancelled
                                     && (res.Status == R.ReservationStatus.CheckedIn || res.Status == R.ReservationStatus.Confirmed)
                                     && (l.AssignedRoomFrom ?? res.Arrival) <= end && res.Departure > extraFrom
                               select res.ConfirmationNumber).ToListAsync(ct);
            if (inUse.Count > 0)
                throw new ConflictException($"Room {room.RoomNumber} is booked on those dates ({string.Join(", ", inUse)}).", HousekeepingErrorCodes.RoomInUse);
        }
        var (a, b) = end > period.EndDate ? (period.EndDate.AddDays(1), end.AddDays(1)) : (end.AddDays(1), period.EndDate.AddDays(1));
        if (period.Status == RoomOperationalStatus.OutOfOrder) InventoryChanges.Record(db, period.PropertyId, room.RoomTypeId, a, b, "Out of order changed", clock.UtcNow);
        period.ChangeEnd(end);
    }
}
