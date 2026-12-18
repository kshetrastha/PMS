using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using Pms.Application.Common.Exceptions;
using Pms.Application.Features.Reservations;
using Pms.Infrastructure.Persistence;

namespace Pms.Infrastructure.Reservations;

/// <summary>One Read Committed transaction per booking operation; deadlocks and serialisation failures are retried (3 attempts).</summary>
internal sealed class TransactionRunner(PmsDbContext db) : ITransactionRunner
{
    public const int MaxAttempts = 3;

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null) return await work(cancellationToken);

        for (var attempt = 1; ; attempt++)
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            try
            {
                var result = await work(cancellationToken);
                await tx.CommitAsync(cancellationToken);
                return result;
            }
            catch (Exception ex) when (attempt < MaxAttempts && IsTransient(ex))
            {
                await tx.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
            }
            catch
            {
                db.ChangeTracker.Clear();
                throw;
            }
        }
    }

    internal static bool IsTransient(Exception ex) =>
        (ex as PostgresException ?? ex.InnerException as PostgresException) is { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure };
}

/// <summary>
/// Row locks on inventory_days (Phase 4 plan, section 3): make sure the (property, room type, night) rows exist, then lock them
/// with SELECT … FOR UPDATE in (room type, date) order. Locks are held until the transaction ends.
/// </summary>
internal sealed class InventoryLock(PmsDbContext db) : IInventoryLock
{
    private const string Sql = """
        INSERT INTO inventory_days (property_id, room_type_id, date)
        SELECT @property, t, d FROM unnest(@types, @dates) AS x(t, d)
        ON CONFLICT DO NOTHING;
        SELECT 1 FROM inventory_days i
        JOIN unnest(@types, @dates) AS x(t, d) ON i.room_type_id = x.t AND i.date = x.d
        WHERE i.property_id = @property
        ORDER BY i.room_type_id, i.date
        FOR UPDATE OF i;
        """;

    public async Task LockAsync(Guid propertyId, IEnumerable<(Guid RoomTypeId, DateOnly Date)> nights, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Inventory locks need a transaction: run the work through ITransactionRunner.");
        var keys = nights.Distinct().OrderBy(n => n.RoomTypeId).ThenBy(n => n.Date).ToList();
        if (keys.Count == 0) return;

        await db.Database.ExecuteSqlRawAsync(Sql, [
            new NpgsqlParameter("property", NpgsqlDbType.Uuid) { Value = propertyId },
            new NpgsqlParameter("types", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = keys.Select(k => k.RoomTypeId).ToArray() },
            new NpgsqlParameter("dates", NpgsqlDbType.Array | NpgsqlDbType.Date) { Value = keys.Select(k => k.Date).ToArray() },
        ], cancellationToken);
    }
}

/// <summary>
/// Confirmation numbers from a per-property counter row, incremented in one statement. Called outside the booking transaction
/// so the counter row is never locked for the length of a booking.
/// </summary>
internal sealed class ConfirmationNumberGenerator(PmsDbContext db) : IConfirmationNumberGenerator
{
    public const int FirstNumber = 100001;

    public async Task<string> NextAsync(Guid propertyId, CancellationToken cancellationToken)
    {
        var code = await db.Properties.Where(p => p.Id == propertyId).Select(p => p.Code).SingleOrDefaultAsync(cancellationToken)
                   ?? throw new NotFoundException("Property", propertyId);
        var number = await db.Database.SqlQueryRaw<int>(
                """
                INSERT INTO confirmation_counters (property_id, last_number) VALUES (@property, @first)
                ON CONFLICT (property_id) DO UPDATE SET last_number = confirmation_counters.last_number + 1
                RETURNING last_number AS "Value"
                """,
                new NpgsqlParameter("property", NpgsqlDbType.Uuid) { Value = propertyId },
                new NpgsqlParameter("first", NpgsqlDbType.Integer) { Value = FirstNumber })
            .AsAsyncEnumerable().FirstAsync(cancellationToken);
        return $"{code}-{number:000000}";
    }
}
