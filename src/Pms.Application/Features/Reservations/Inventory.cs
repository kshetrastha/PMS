using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Rates;
using Pms.Domain.Reservations;
using Pms.Domain.Rooms;

namespace Pms.Application.Features.Reservations;

/// <summary>Runs work in one Read Committed transaction, retrying a deadlock or serialisation failure up to 3 times.</summary>
public interface ITransactionRunner
{
    /// <summary>
    /// <paramref name="work"/> must load everything it changes: on a retry the change tracker is cleared and it runs again.
    /// Nested calls join the outer transaction.
    /// </summary>
    Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}

/// <summary>Row locks on (room type, night). Call inside <see cref="ITransactionRunner.RunAsync{T}"/> before checking availability.</summary>
public interface IInventoryLock
{
    /// <summary>Locks the nights in a fixed order (room type, date) so two bookings can never deadlock each other.</summary>
    Task LockAsync(Guid propertyId, IEnumerable<(Guid RoomTypeId, DateOnly Date)> nights, CancellationToken cancellationToken);
}

/// <summary>Per-property confirmation numbers, <c>&lt;PROPERTYCODE&gt;-&lt;6 digits&gt;</c>.</summary>
public interface IConfirmationNumberGenerator
{
    /// <summary>Takes the next number atomically. Call before the booking transaction: a failed booking leaves a gap, never a duplicate.</summary>
    Task<string> NextAsync(Guid propertyId, CancellationToken cancellationToken);
}

/// <summary>Leave these out of the counts (the booking being modified, the hold being converted).</summary>
public sealed record AvailabilityExclusions(Guid? ReservationId = null, Guid? HoldId = null)
{
    public static readonly AvailabilityExclusions None = new();
}

/// <summary>The single availability engine (Phase 4 plan, section 2). Every booking, hold and screen asks it.</summary>
public interface IAvailabilityService
{
    /// <summary>Loads the facts for the nights <paramref name="from"/> … <paramref name="to"/> (inclusive) and returns the calculator.</summary>
    Task<AvailabilityCalculator> LoadAsync(Guid propertyId, DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? roomTypeIds,
        AvailabilityExclusions? exclude, CancellationToken cancellationToken);
}

internal sealed class AvailabilityService(IPmsDbContext db, IDateTimeProvider clock, IBusinessDateProvider businessDates) : IAvailabilityService
{
    public async Task<AvailabilityCalculator> LoadAsync(Guid propertyId, DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? roomTypeIds,
        AvailabilityExclusions? exclude, CancellationToken cancellationToken)
    {
        exclude ??= AvailabilityExclusions.None;
        var now = clock.UtcNow;
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);

        var types = roomTypeIds is { Count: > 0 }
            ? roomTypeIds.Distinct().ToList()
            : await db.RoomTypes.Where(t => t.PropertyId == propertyId && t.IsActive).Select(t => t.Id).ToListAsync(cancellationToken);

        // 1. Physical rooms per type.
        var physical = await db.Rooms
            .Where(r => r.PropertyId == propertyId && r.IsActive && types.Contains(r.RoomTypeId))
            .GroupBy(r => r.RoomTypeId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);

        // 2. Out of order (distinct rooms per night; out of service stays sellable).
        var ooo = await (
            from p in db.RoomStatusPeriods
            join r in db.Rooms on p.RoomId equals r.Id
            where p.PropertyId == propertyId && !p.IsCancelled && p.Status == RoomOperationalStatus.OutOfOrder
                  && p.StartDate <= to && p.EndDate >= @from && r.IsActive && types.Contains(r.RoomTypeId)
            select new { r.RoomTypeId, p.RoomId, p.StartDate, p.EndDate }).ToListAsync(cancellationToken);
        var outOfOrder = ooo
            .SelectMany(p => Nights(Max(p.StartDate, from), Min(p.EndDate, to)).Select(d => (p.RoomTypeId, Date: d, p.RoomId)))
            .Distinct()
            .GroupBy(x => (x.RoomTypeId, x.Date)).ToDictionary(g => g.Key, g => g.Count());

        // 3. Sold nights (with the group and channel that picked them up).
        var excludedReservation = exclude.ReservationId ?? Guid.Empty;
        var soldRows = await (
            from n in db.ReservationNights
            join rr in db.ReservationRooms on n.ReservationRoomId equals rr.Id
            join r in db.Reservations on rr.ReservationId equals r.Id
            where n.PropertyId == propertyId && n.Date >= @from && n.Date <= to && types.Contains(n.RoomTypeId)
                  && !rr.IsCancelled && r.Id != excludedReservation
                  && (r.Status == ReservationStatus.Tentative || r.Status == ReservationStatus.OnHold
                      || r.Status == ReservationStatus.Confirmed || r.Status == ReservationStatus.CheckedIn)
            group n by new { n.RoomTypeId, n.Date, r.GroupId, r.ChannelId } into g
            select new { g.Key.RoomTypeId, g.Key.Date, g.Key.GroupId, g.Key.ChannelId, Count = g.Count() }).ToListAsync(cancellationToken);
        var sold = soldRows.GroupBy(x => (x.RoomTypeId, x.Date)).ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
        var groupPicked = soldRows.Where(x => x.GroupId != null)
            .GroupBy(x => (x.GroupId!.Value, x.RoomTypeId, x.Date)).ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
        var channelPicked = soldRows.Where(x => x.ChannelId != null)
            .GroupBy(x => (x.ChannelId!.Value, x.RoomTypeId, x.Date)).ToDictionary(g => g.Key, g => g.Sum(x => x.Count));

        // 4. Live holds (expired holds stop counting at once, whether or not the job has run).
        var excludedHold = exclude.HoldId ?? Guid.Empty;
        var holds = await db.InventoryHolds
            .Where(h => h.PropertyId == propertyId && h.Status == HoldStatus.Active && h.ExpiresAtUtc > now && h.Id != excludedHold
                        && h.Arrival <= to && h.Departure > from && types.Contains(h.RoomTypeId))
            .Select(h => new { h.RoomTypeId, h.Arrival, h.Departure, h.Rooms }).ToListAsync(cancellationToken);
        var held = holds
            .SelectMany(h => Nights(Max(h.Arrival, from), Min(h.Departure.AddDays(-1), to)).Select(d => (h.RoomTypeId, Date: d, h.Rooms)))
            .GroupBy(x => (x.RoomTypeId, x.Date)).ToDictionary(g => g.Key, g => g.Sum(x => x.Rooms));

        // 5. Group blocks (only while the group is active and the business date is on or before its cut-off).
        var blocks = await (
            from b in db.GroupBlocks
            join g in db.Groups on b.GroupId equals g.Id
            where b.PropertyId == propertyId && b.Date >= @from && b.Date <= to && types.Contains(b.RoomTypeId) && g.Status == GroupStatus.Active
            select new { b.GroupId, b.RoomTypeId, b.Date, b.Rooms, g.CutOffDate }).ToListAsync(cancellationToken);
        var blockFacts = blocks.Select(b => new BlockFact(b.GroupId, b.RoomTypeId, b.Date, b.Rooms,
            groupPicked.GetValueOrDefault((b.GroupId, b.RoomTypeId, b.Date)), businessDate <= b.CutOffDate)).ToList();

        // 6. Channel allocations.
        var allocations = await db.ChannelAllocations
            .Where(a => a.PropertyId == propertyId && a.Date >= from && a.Date <= to && types.Contains(a.RoomTypeId) && a.Rooms > 0)
            .ToListAsync(cancellationToken);
        var allocationFacts = allocations.Select(a => new AllocationFact(a.ChannelId, a.RoomTypeId, a.Date, a.Rooms,
            channelPicked.GetValueOrDefault((a.ChannelId, a.RoomTypeId, a.Date)), a.Mode, a.SetsAside(businessDate))).ToList();

        return new AvailabilityCalculator(new AvailabilityFacts
        {
            RoomTypes = types, From = from, To = to,
            Physical = physical, OutOfOrder = outOfOrder, Sold = sold, Held = held,
            Blocks = blockFacts, Allocations = allocationFacts,
        });
    }

    private static IEnumerable<DateOnly> Nights(DateOnly first, DateOnly last)
    {
        for (var d = first; d <= last; d = d.AddDays(1)) yield return d;
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}

/// <summary>Occupancy for dynamic pricing (replaces the Phase 2 stub): (sold + unpicked blocks) ÷ (physical − out of order).</summary>
internal sealed class ReservationOccupancyProvider(IAvailabilityService availability) : IOccupancyProvider
{
    public async Task<IReadOnlyDictionary<DateOnly, decimal>> GetOccupancyAsync(Guid propertyId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        if (to < from) return new Dictionary<DateOnly, decimal>();
        var calc = await availability.LoadAsync(propertyId, from, to, null, null, cancellationToken);
        return calc.Occupancy();
    }
}

/// <summary>Writes the channel outbox row for an inventory change, in the caller's transaction.</summary>
internal static class InventoryChanges
{
    public static void Record(IPmsDbContext db, Guid propertyId, Guid roomTypeId, DateOnly arrival, DateOnly departure, string cause, DateTime nowUtc)
    {
        if (departure <= arrival) return;
        db.ChannelInventoryChanges.Add(new ChannelInventoryChange(propertyId, roomTypeId, arrival, departure.AddDays(-1), cause, nowUtc));
    }

    public static IEnumerable<(Guid RoomTypeId, DateOnly Date)> Nights(Guid roomTypeId, DateOnly arrival, DateOnly departure)
    {
        for (var d = arrival; d < departure; d = d.AddDays(1)) yield return (roomTypeId, d);
    }
}
