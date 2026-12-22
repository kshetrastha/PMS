using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pms.Application.Features.Housekeeping;
using Pms.Domain.Common;
using Pms.Domain.Housekeeping;
using Pms.Domain.Reservations;
using Pms.Domain.Rooms;
using Pms.Infrastructure.Persistence;
using Pms.Infrastructure.Web;

namespace Pms.Infrastructure.Realtime;

/// <summary>
/// What changed in this scope's DbContext that open screens should hear about (approved default 2). Filled while saving, sent after the commit:
/// a rollback, or a transaction disposed without commit, sends nothing.
/// </summary>
public sealed class RealtimeChanges(IServiceScopeFactory scopes, ILogger<RealtimeChanges> logger)
{
    private readonly Dictionary<Guid, Pending> _pending = [];

    private sealed class Pending
    {
        public HashSet<Guid> Rooms { get; } = [];
        public HashSet<Guid> Reservations { get; } = [];
        public bool Tasks { get; set; }
        public bool Tickets { get; set; }
        public bool Stays { get; set; }
    }

    public bool HasPending => _pending.Count > 0;

    /// <summary>
    /// True while SaveChanges runs. EF opens its own transaction for a SaveChanges outside one, after the changes were collected: that transaction
    /// must not clear them (its commit sends them).
    /// </summary>
    internal bool Saving { get; set; }

    internal void Collect(ChangeTracker tracker)
    {
        foreach (var e in tracker.Entries())
        {
            if (e.State is EntityState.Unchanged or EntityState.Detached || e.Entity is not IPropertyScoped scoped) continue;
            // Not StayChange or Guest alone: every change to a stay also touches one of these.
            if (e.Entity is Reservation or ReservationRoom or RoomStatusPeriod or Pms.Domain.Billing.FolioEntry or Pms.Domain.Billing.AdvanceDepositEntry
                or InventoryHold or GroupBlock or ChannelAllocation)
                For(scoped).Stays = true;
            switch (e.Entity)
            {
                case Room r:
                    For(scoped).Rooms.Add(r.Id);
                    break;
                case RoomStatusPeriod p:
                    For(scoped).Rooms.Add(p.RoomId);
                    break;
                case HousekeepingTask t:
                    var pt = For(scoped);
                    pt.Rooms.Add(t.RoomId);
                    pt.Tasks = true;
                    break;
                case HousekeepingInspection i:
                    var pi = For(scoped);
                    pi.Rooms.Add(i.RoomId);
                    pi.Tasks = true;
                    break;
                case MaintenanceTicket m:
                    var pm = For(scoped);
                    if (m.RoomId is { } room) pm.Rooms.Add(room);
                    pm.Tickets = true;
                    break;
                case ReservationRoom l when e.State != EntityState.Added && e.Property(nameof(ReservationRoom.AssignedRoomId)).IsModified:
                    var pl = For(scoped);
                    if (e.Property(nameof(ReservationRoom.AssignedRoomId)).OriginalValue is Guid before) pl.Rooms.Add(before);
                    if (l.AssignedRoomId is { } after) pl.Rooms.Add(after);
                    pl.Tasks = true;
                    break;
                case Reservation res when e.State == EntityState.Modified && e.Property(nameof(Reservation.Status)).IsModified:
                    var pr = For(scoped);
                    pr.Reservations.Add(res.Id);
                    pr.Tasks = true;
                    break;
            }
        }
    }

    private Pending For(IPropertyScoped scoped)
    {
        if (!_pending.TryGetValue(scoped.PropertyId, out var p)) _pending[scoped.PropertyId] = p = new Pending();
        return p;
    }

    internal void Clear() => _pending.Clear();

    /// <summary>Loads the current status of every affected room in a fresh scope and publishes it. Never throws.</summary>
    internal async Task FlushAsync(CancellationToken ct)
    {
        if (_pending.Count == 0) return;
        var batch = _pending.ToList();
        _pending.Clear();
        foreach (var (propertyId, p) in batch)
        {
            try
            {
                using var scope = scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<PropertyContext>().PropertyId = propertyId; // the board reads this property only
                var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
                if (p.Reservations.Count > 0)
                    p.Rooms.UnionWith(await db.ReservationRooms.Where(l => p.Reservations.Contains(l.ReservationId) && l.AssignedRoomId != null)
                        .Select(l => l.AssignedRoomId!.Value).ToListAsync(ct));
                var rooms = p.Rooms.Count == 0
                    ? []
                    : (await scope.ServiceProvider.GetRequiredService<RoomBoard>().LoadAsync(propertyId, p.Rooms.ToList(), ct)).Rooms;
                if (rooms.Count == 0 && !p.Tasks && !p.Tickets && !p.Stays) continue;
                await scope.ServiceProvider.GetRequiredService<IRealtimePublisher>().PublishAsync(propertyId, rooms, p.Tasks, p.Tickets, p.Stays, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Realtime update for property {PropertyId} was not sent", propertyId);
            }
        }
    }
}

internal sealed class RealtimeSaveInterceptor(RealtimeChanges changes) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } c) changes.Collect(c.ChangeTracker);
        changes.Saving = true;
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } c) changes.Collect(c.ChangeTracker);
        changes.Saving = true;
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        changes.Saving = false;
        if (eventData.Context?.Database.CurrentTransaction is null) changes.FlushAsync(CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        changes.Saving = false;
        if (eventData.Context?.Database.CurrentTransaction is null) await changes.FlushAsync(CancellationToken.None);
        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        changes.Saving = false;
        if (eventData.Context?.Database.CurrentTransaction is null) changes.Clear();
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        changes.Saving = false;
        if (eventData.Context?.Database.CurrentTransaction is null) changes.Clear();
        return Task.CompletedTask;
    }
}

internal sealed class RealtimeTransactionInterceptor(RealtimeChanges changes) : DbTransactionInterceptor
{
    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        if (!changes.Saving) changes.Clear();
        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        if (!changes.Saving) changes.Clear();
        return ValueTask.FromResult(result);
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        changes.FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
        changes.FlushAsync(CancellationToken.None);

    public override void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => changes.Clear();

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        changes.Clear();
        return Task.CompletedTask;
    }
}
