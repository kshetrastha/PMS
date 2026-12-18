using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using D = Pms.Domain.Reservations;

namespace Pms.Application.Features.Reservations;

/// <summary>A batch of inventory changes for one property, as handed to the channel manager.</summary>
public sealed record ChannelInventoryUpdate(long Id, Guid PropertyId, Guid RoomTypeId, DateOnly From, DateOnly To, string Cause);

/// <summary>
/// Pushes availability changes to the channel manager. Phase 9 supplies the real adapter; until then a no-op implementation
/// accepts everything. The outbox job calls it with rows written in the same transaction as each inventory change.
/// </summary>
public interface IChannelInventoryPublisher
{
    Task PublishAsync(IReadOnlyList<ChannelInventoryUpdate> updates, CancellationToken cancellationToken);
}

/// <summary>
/// The periodic reservation jobs, one property at a time, run as the System actor with the property selected.
/// Each is idempotent: availability never waits for them (expired holds, passed cut-offs and released allocations stop counting
/// the moment their time passes). The jobs record the change, notify the waitlist and feed the channel outbox.
/// </summary>
public sealed class ReservationJobs(IPmsDbContext db, IDateTimeProvider clock, IBusinessDateProvider businessDates, WaitlistMatcher waitlist,
    IChannelInventoryPublisher publisher)
{
    public const int OutboxBatch = 200;

    /// <summary>Active holds past their expiry become Expired.</summary>
    public async Task<int> ExpireHoldsAsync(Guid propertyId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var holds = await db.InventoryHolds.Where(h => h.PropertyId == propertyId && h.Status == D.HoldStatus.Active && h.ExpiresAtUtc <= now).ToListAsync(ct);
        foreach (var h in holds.Where(h => h.Expire(now)))
            InventoryChanges.Record(db, propertyId, h.RoomTypeId, h.Arrival, h.Departure, "Hold expired", now);
        return await FinishAsync(propertyId, holds.Count, ct);
    }

    /// <summary>OnHold reservations past their option date are cancelled ("Option expired").</summary>
    public async Task<int> ExpireOptionsAsync(Guid propertyId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var due = await db.Reservations.Include(r => r.Rooms).Include(r => r.History)
            .Where(r => r.PropertyId == propertyId && r.Status == D.ReservationStatus.OnHold && r.OptionUntilUtc <= now).ToListAsync(ct);
        foreach (var r in due.Where(r => r.ExpireOption(now)))
            foreach (var t in r.ActiveRooms.Select(x => x.RoomTypeId).Distinct())
                InventoryChanges.Record(db, propertyId, t, r.Arrival, r.Departure, "Option expired", now);
        return await FinishAsync(propertyId, due.Count, ct);
    }

    /// <summary>Active groups whose cut-off date has passed are marked Released (their unpicked rooms already stopped counting).</summary>
    public async Task<int> ReleaseGroupsAtCutOffAsync(Guid propertyId, CancellationToken ct)
    {
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var now = clock.UtcNow;
        var groups = await db.Groups.Include(g => g.Blocks)
            .Where(g => g.PropertyId == propertyId && g.Status == D.GroupStatus.Active && g.CutOffDate < businessDate).ToListAsync(ct);
        foreach (var g in groups)
        {
            g.Release(now);
            foreach (var t in g.Blocks.Select(b => b.RoomTypeId).Distinct())
                InventoryChanges.Record(db, propertyId, t, g.Arrival, g.Departure, "Group cut-off release", now);
        }
        return await FinishAsync(propertyId, groups.Count, ct);
    }

    /// <summary>Hard allocations inside their release period are marked released (they already stopped setting rooms aside).</summary>
    public async Task<int> ReleaseAllocationsAsync(Guid propertyId, CancellationToken ct)
    {
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var now = clock.UtcNow;
        // A release period is at most 365 days, so only nights in the coming year can newly pass theirs.
        var horizon = businessDate.AddDays(366);
        var rows = await db.ChannelAllocations
            .Where(a => a.PropertyId == propertyId && a.Mode == D.AllocationMode.Hard && a.Rooms > 0 && a.ReleasedAtUtc == null
                        && a.Date >= businessDate && a.Date <= horizon)
            .ToListAsync(ct);
        var released = rows.Where(a => a.MarkReleased(businessDate, now)).ToList();
        foreach (var g in released.GroupBy(a => a.RoomTypeId))
            InventoryChanges.Record(db, propertyId, g.Key, g.Min(a => a.Date), g.Max(a => a.Date).AddDays(1), "Allocation released", now);
        return await FinishAsync(propertyId, released.Count, ct);
    }

    public Task<int> MatchWaitlistAsync(Guid propertyId, CancellationToken ct) => waitlist.MatchAsync(propertyId, ct);

    /// <summary>Hands unpublished outbox rows to the channel publisher, oldest first; failures are counted and retried next run.</summary>
    public async Task<int> PublishChannelOutboxAsync(Guid propertyId, CancellationToken ct)
    {
        var rows = await db.ChannelInventoryChanges.Where(c => c.PropertyId == propertyId && c.PublishedAtUtc == null)
            .OrderBy(c => c.Id).Take(OutboxBatch).ToListAsync(ct);
        if (rows.Count == 0) return 0;
        try
        {
            await publisher.PublishAsync(rows.Select(r => new ChannelInventoryUpdate(r.Id, r.PropertyId, r.RoomTypeId, r.From, r.To, r.Cause)).ToList(), ct);
            foreach (var r in rows) r.MarkPublished(clock.UtcNow);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            foreach (var r in rows) r.MarkFailed(ex.GetType().Name);
        }
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    private async Task<int> FinishAsync(Guid propertyId, int changed, CancellationToken ct)
    {
        if (changed == 0) return 0;
        await db.SaveChangesAsync(ct);
        await waitlist.MatchAsync(propertyId, ct);
        return changed;
    }
}
