using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Reservations;
using Pms.Domain.Reporting;
using B = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Reporting;

public interface IReportingDemoSeeder
{
    /// <summary>Demo reporting data (approved default 15). Runs once: does nothing when the property already has an audit run.</summary>
    Task<int> SeedAsync(Guid propertyId, CancellationToken ct);
}

/// <summary>
/// Two closed demo days before the business date, so the dashboard and reports have figures; one cashier shift closed with a small
/// difference and handover notes; one housekeeping room count with a skip and a sleep. The demo days are recorded as completed manual audit
/// runs marked "Demo day" with room revenue on the room-charge code; they are illustrative and not backed by folio postings.
/// </summary>
internal sealed class ReportingDemoSeeder(IPmsDbContext db, IBusinessDateProvider businessDates, IDateTimeProvider clock, ITransactionRunner tx,
    Billing.TransactionCodeCatalog codes)
    : IReportingDemoSeeder
{
    public async Task<int> SeedAsync(Guid propertyId, CancellationToken ct)
    {
        if (await db.AuditRuns.AnyAsync(ct)) return 0;
        var property = await db.Properties.SingleAsync(p => p.Id == propertyId, ct);
        var today = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var now = clock.UtcNow;

        return await tx.RunAsync(async c =>
        {
            var n = 0;
            var rooms = await db.Rooms.Where(r => r.IsActive).Select(r => new { r.Id, r.RoomTypeId }).ToListAsync(c);
            var types = await db.RoomTypes.Select(t => new { t.Id, t.Code, t.Name }).ToListAsync(c);
            var roomCode = await codes.SystemAsync(B.SystemCodeKeys.RoomCharge, c);
            if (rooms.Count > 0)
            {
                // Two closed days: occupancy 62 % and 71 %, ADR around 215.
                foreach (var (day, share, adr) in new[] { (today.AddDays(-2), 0.62m, 212.50m), (today.AddDays(-1), 0.71m, 218.00m) })
                {
                    var run = new AuditRun(propertyId, day, AuditTrigger.Manual, null, null, now);
                    db.AuditRuns.Add(run);
                    run.Start();
                    foreach (var step in run.Steps)
                    {
                        step.Begin(now);
                        step.Complete(now, "Demo day.", "{}");
                    }
                    run.Complete(now);

                    var occupied = (int)Math.Round(rooms.Count * share, MidpointRounding.AwayFromZero);
                    var revenue = Math.Round(occupied * adr, 2, MidpointRounding.AwayFromZero);
                    var counts = new DayCounts(rooms.Count, 0, 0, occupied, 0, 0, revenue, Math.Round(revenue * 1.18m, 2, MidpointRounding.AwayFromZero),
                        Math.Max(1, occupied / 3), Math.Max(1, occupied / 4), 1, 0, 1, occupied * 2, occupied / 5, property.OccupancyExcludesOutOfOrder);
                    db.DailyStatistics.Add(new DailyStatistics(propertyId, day, run.Id, counts, property.CurrencyCode));
                    db.DailyRevenueSummaries.Add(new DailyRevenueSummary(propertyId, day, run.Id, roomCode.Id, roomCode.Code, roomCode.Name,
                        roomCode.Category.ToString(), null, null, null, revenue, 0m, occupied, property.CurrencyCode, now));
                    db.LedgerCloses.Add(new LedgerClose(propertyId, day, run.Id, revenue, 0m, 0m, 0m, revenue, revenue, 0m, 0m, property.CurrencyCode, now));

                    // Room-type split: rooms sold in proportion to each type's rooms.
                    var left = occupied;
                    var byType = rooms.GroupBy(r => r.RoomTypeId).OrderByDescending(g => g.Count()).ToList();
                    for (var i = 0; i < byType.Count; i++)
                    {
                        var sold = i == byType.Count - 1 ? left : Math.Min(left, (int)Math.Round(occupied * (decimal)byType[i].Count() / rooms.Count));
                        left -= sold;
                        var t = types.SingleOrDefault(x => x.Id == byType[i].Key);
                        db.DailySegmentStatistics.Add(new DailySegmentStatistics(propertyId, day, run.Id, StatisticsDimension.RoomType, byType[i].Key,
                            t is null ? "Unknown" : $"{t.Code} · {t.Name}", sold, Math.Round(sold * adr, 2, MidpointRounding.AwayFromZero), property.CurrencyCode));
                    }
                    n++;
                }

                var stored = await db.BusinessDays.SingleOrDefaultAsync(b => b.PropertyId == propertyId, c);
                if (stored is null) db.BusinessDays.Add(new BusinessDay(propertyId, today, now));
            }

            // A closed cashier shift with a small difference and handover notes.
            var cashier = await db.Users.Where(u => u.IsActive).OrderBy(u => u.PropertyAccess.Any(a => a.PropertyId == propertyId) ? 0 : 1).ThenBy(u => u.CreatedAtUtc)
                .Select(u => (Guid?)u.Id).FirstOrDefaultAsync(c);
            if (cashier is { } userId)
            {
                var shift = new CashierShift(propertyId, userId, ShiftKind.Cashier, today.AddDays(-1), 200m, property.CurrencyCode, now.AddHours(-10));
                shift.Close(195m, 200m, "Gave a guest change twice; noted with the duty manager.",
                    "Room 101 asked for a late check-out at 14:00. Two walk-in enquiries for the weekend.", null, property.ShiftVarianceThreshold, now.AddHours(-2));
                db.CashierShifts.Add(shift);
                n++;
            }

            // A room count with a skip (an in-house room seen vacant) and a sleep (a vacant room seen occupied).
            var inHouse = await (from l in db.ReservationRooms
                                 join r in db.Reservations on l.ReservationId equals r.Id
                                 where r.Status == R.ReservationStatus.CheckedIn && !l.IsCancelled && l.AssignedRoomId != null
                                 select l.AssignedRoomId!.Value).Distinct().ToListAsync(c);
            var skip = inHouse.FirstOrDefault();
            var sleep = rooms.Select(r => r.Id).FirstOrDefault(id => !inHouse.Contains(id));
            if (skip != Guid.Empty && sleep != Guid.Empty)
            {
                var count = new HousekeepingRoomCount(propertyId, today, null, now);
                count.Add(skip, ObservedOccupancy.Vacant, null, "Bed not slept in, no luggage.");
                count.Add(sleep, ObservedOccupancy.Occupied, 1, "Luggage in the room.");
                db.HousekeepingRoomCounts.Add(count);
                n++;
            }

            await db.SaveChangesAsync(c);
            return n;
        }, ct);
    }
}

