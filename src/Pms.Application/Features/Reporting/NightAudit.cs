using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Billing;
using Pms.Application.Features.FrontDesk;
using Pms.Application.Features.Guests;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Application.Features.Properties;
using Pms.Contracts.Common;
using Pms.Contracts.Reporting;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.Properties;
using B = Pms.Domain.Billing;
using D = Pms.Domain.Reporting;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Reporting;

/// <summary>Hands a run to the API's background worker (Infrastructure), which executes it under the property's audit lock.</summary>
public interface INightAuditQueue
{
    void Enqueue(Guid propertyId, Guid runId);
}

/// <summary>Called inside a step's transaction just before it commits. A no-op in production; tests use it to make a step fail.</summary>
public interface IAuditStepHook
{
    Task BeforeCommitAsync(string step, CancellationToken cancellationToken);
}

internal sealed class NoAuditStepHook : IAuditStepHook
{
    public Task BeforeCommitAsync(string step, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal static class AuditJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static IReadOnlyList<AuditWarning> Warnings(string json) =>
        JsonSerializer.Deserialize<List<AuditWarning>>(json, Options) ?? [];
}

// ---------- Pre-checks (step a) ----------

public sealed class AuditPreChecks(IPmsDbContext db)
{
    private const int MaxItems = 20;

    /// <summary>Warnings for closing <paramref name="day"/>. None of them blocks the audit; a person overrides them with a reason.</summary>
    public async Task<List<AuditWarning>> RunAsync(DateOnly day, CancellationToken ct)
    {
        var warnings = new List<AuditWarning>();

        var arrivals = await db.Reservations.AsNoTracking().Where(r => r.Status == R.ReservationStatus.Confirmed && r.Arrival <= day)
            .OrderBy(r => r.ConfirmationNumber).Select(r => r.ConfirmationNumber).ToListAsync(ct);
        if (arrivals.Count > 0)
            warnings.Add(new AuditWarning("arrivals_pending", $"{arrivals.Count} arrival(s) not checked in. The audit marks them as no-shows (with any guarantee penalty).",
                arrivals.Count, arrivals.Take(MaxItems).ToList()));

        var departures = await db.Reservations.AsNoTracking().Where(r => r.Status == R.ReservationStatus.CheckedIn && r.Departure <= day)
            .OrderBy(r => r.ConfirmationNumber).Select(r => r.ConfirmationNumber).ToListAsync(ct);
        if (departures.Count > 0)
            warnings.Add(new AuditWarning("departures_pending", $"{departures.Count} departure(s) not checked out. They stay in house as overstays; no room charge is posted for them.",
                departures.Count, departures.Take(MaxItems).ToList()));

        var shifts = await (from s in db.CashierShifts
                            join u in db.Users on s.UserId equals u.Id
                            where s.Status == D.ShiftStatus.Open
                            orderby s.OpenedAtUtc
                            select u.UserName).ToListAsync(ct);
        if (shifts.Count > 0)
            warnings.Add(new AuditWarning("open_shifts", $"{shifts.Count} cashier shift(s) still open.", shifts.Count, shifts.Take(MaxItems).ToList()));

        var balances = await (from e in db.FolioEntries
                              join f in db.Folios on e.FolioId equals f.Id
                              join r in db.Reservations on f.ReservationId equals r.Id
                              where r.Status == R.ReservationStatus.CheckedOut
                              group e by r.ConfirmationNumber into g
                              select new { Confirmation = g.Key, Balance = g.Sum(x => x.Debit - x.Credit) })
            .Where(x => x.Balance != 0m).OrderBy(x => x.Confirmation).ToListAsync(ct);
        if (balances.Count > 0)
            warnings.Add(new AuditWarning("checked_out_balance", $"{balances.Count} checked-out reservation(s) with a folio balance.",
                balances.Count, balances.Take(MaxItems).Select(b => $"{b.Confirmation}: {b.Balance:0.00}").ToList()));

        return warnings;
    }
}

// ---------- Statistics (step e, plan section 4.1) ----------

public sealed record SegmentFigure(D.StatisticsDimension Dimension, Guid? Key, string Label, int RoomsSold, decimal RoomRevenue);

public sealed class AuditStatistics(IPmsDbContext db)
{
    /// <summary>Entry kinds that move money rather than revenue.</summary>
    private static readonly B.EntryKind[] MoneyKinds = [B.EntryKind.Payment, B.EntryKind.Refund, B.EntryKind.DepositApplied, B.EntryKind.Transfer];

    private static readonly B.TransactionCategory[] NonRevenue = [B.TransactionCategory.Deposit, B.TransactionCategory.Payment, B.TransactionCategory.Refund];

    public static IQueryable<B.FolioEntry> RevenueEntries(IPmsDbContext db, DateOnly day) =>
        db.FolioEntries.Where(e => e.BusinessDate == day && !MoneyKinds.Contains(e.Kind) && !NonRevenue.Contains(e.Category));

    /// <summary>Penalties for rooms nobody occupied: total revenue, but not the room revenue behind ADR and RevPAR.</summary>
    private static readonly string[] PenaltyKeys = [B.SystemCodeKeys.NoShowPenalty, B.SystemCodeKeys.CancellationPenalty];

    public static IQueryable<B.FolioEntry> RoomRevenueEntries(IPmsDbContext db, DateOnly day) =>
        RevenueEntries(db, day).Where(e => e.Category == B.TransactionCategory.Room
            && !db.TransactionCodes.Any(c => c.Id == e.TransactionCodeId && c.SystemKey != null && PenaltyKeys.Contains(c.SystemKey)));

    /// <summary>Occupied room-nights on <paramref name="day"/>: nights of reservations in house at audit time (the same rule as the room charges).</summary>
    private IQueryable<OccupiedNight> Occupied(DateOnly day) =>
        from n in db.ReservationNights
        join l in db.ReservationRooms on n.ReservationRoomId equals l.Id
        join r in db.Reservations on l.ReservationId equals r.Id
        join p in db.RatePlans on n.RatePlanId equals p.Id
        where n.Date == day && !l.IsCancelled && r.Status == R.ReservationStatus.CheckedIn
        select new OccupiedNight(l.Id, l.AssignedRoomId, r.Id, n.RoomTypeId, n.RatePlanId, p.RoomUse, l.Adults, l.Children, r.BusinessSegmentId,
            r.SourceOfBusinessId, r.GeographicalSegmentId, r.ChannelId);

    private sealed record OccupiedNight(Guid LineId, Guid? RoomId, Guid ReservationId, Guid RoomTypeId, Guid RatePlanId, Domain.Rates.RoomUse Use,
        int Adults, int Children, Guid? Segment, Guid? Source, Guid? Geo, Guid? Channel);

    public async Task<(D.DayCounts Counts, List<SegmentFigure> Segments)> ComputeAsync(Property property, DateOnly day, DateTime windowStartUtc,
        DateTime windowEndUtc, CancellationToken ct)
    {
        var physical = await db.Rooms.CountAsync(r => r.IsActive, ct);
        var periods = await (from p in db.RoomStatusPeriods
                             join r in db.Rooms on p.RoomId equals r.Id
                             where r.IsActive && !p.IsCancelled && p.StartDate <= day && p.EndDate >= day
                             select new { p.RoomId, p.Status }).ToListAsync(ct);
        var ooo = periods.Where(p => p.Status == Domain.Rooms.RoomOperationalStatus.OutOfOrder).Select(p => p.RoomId).Distinct().Count();
        var oos = periods.Where(p => p.Status == Domain.Rooms.RoomOperationalStatus.OutOfService).Select(p => p.RoomId).Distinct().Count();

        var nights = await Occupied(day).ToListAsync(ct);
        // One line is one room; two lines sharing a room (should not happen) count once.
        var byRoom = nights.GroupBy(n => n.RoomId ?? n.LineId).Select(g => g.First()).ToList();
        var comp = byRoom.Count(n => n.Use == Domain.Rates.RoomUse.Complimentary);
        var house = byRoom.Count(n => n.Use == Domain.Rates.RoomUse.HouseUse);

        var roomRevenue = await RoomRevenueEntries(db, day).SumAsync(e => (decimal?)(e.Debit - e.Credit), ct) ?? 0m;
        var totalRevenue = await RevenueEntries(db, day).SumAsync(e => (decimal?)(e.Debit - e.Credit), ct) ?? 0m;

        var arrivals = await db.Reservations.CountAsync(r => r.Arrival == day &&
            (r.Status == R.ReservationStatus.CheckedIn || r.Status == R.ReservationStatus.CheckedOut), ct);
        var walkIns = await (from c in db.CheckInRecords
                             join r in db.Reservations on c.ReservationId equals r.Id
                             where c.WalkIn && r.Arrival == day
                             select c.Id).CountAsync(ct);
        var departures = await db.CheckOutRecords.CountAsync(c => c.CheckedOutAtUtc > windowStartUtc && c.CheckedOutAtUtc <= windowEndUtc, ct);
        var noShows = await db.Reservations.CountAsync(r => r.Status == R.ReservationStatus.NoShow && r.Arrival == day, ct);
        var cancellations = await db.ReservationStatusChanges.CountAsync(s => s.ToStatus == R.ReservationStatus.Cancelled
            && s.CreatedAtUtc > windowStartUtc && s.CreatedAtUtc <= windowEndUtc, ct);

        var counts = new D.DayCounts(physical, ooo, oos, byRoom.Count, comp, house, roomRevenue, totalRevenue, arrivals, departures, walkIns, noShows,
            cancellations, byRoom.Sum(n => n.Adults), byRoom.Sum(n => n.Children), property.OccupancyExcludesOutOfOrder);

        return (counts, await SegmentsAsync(day, byRoom, ct));
    }

    private async Task<List<SegmentFigure>> SegmentsAsync(DateOnly day, List<OccupiedNight> occupied, CancellationToken ct)
    {
        var sold = occupied.Where(n => n.Use == Domain.Rates.RoomUse.Revenue).ToList();
        // Room revenue of the day per reservation and line; the line's night on the service date gives its room type and plan.
        var revenue = await (from e in RoomRevenueEntries(db, day)
                             join r in db.Reservations on e.ReservationId equals r.Id into rj
                             from r in rj.DefaultIfEmpty()
                             join l in db.ReservationRooms on e.ReservationRoomId equals l.Id into lj
                             from l in lj.DefaultIfEmpty()
                             join n in db.ReservationNights on new { Line = (Guid?)e.ReservationRoomId, Date = e.ServiceDate }
                                 equals new { Line = (Guid?)n.ReservationRoomId, n.Date } into nj
                             from n in nj.DefaultIfEmpty()
                             select new
                             {
                                 Amount = e.Debit - e.Credit,
                                 Segment = r == null ? null : r.BusinessSegmentId,
                                 Source = r == null ? null : r.SourceOfBusinessId,
                                 Geo = r == null ? null : r.GeographicalSegmentId,
                                 Channel = r == null ? null : r.ChannelId,
                                 RoomType = n != null ? (Guid?)n.RoomTypeId : l != null ? l.RoomTypeId : null,
                                 Plan = n != null ? (Guid?)n.RatePlanId : l != null ? l.RatePlanId : null,
                             }).ToListAsync(ct);

        var names = await LabelsAsync(ct);
        var result = new List<SegmentFigure>();
        void Add(D.StatisticsDimension dim, Func<OccupiedNight, Guid?> nightKey, IEnumerable<(Guid? Key, decimal Amount)> money)
        {
            var rooms = sold.GroupBy(nightKey).ToDictionary(g => g.Key ?? Guid.Empty, g => g.Count());
            var amounts = money.GroupBy(m => m.Key).ToDictionary(g => g.Key ?? Guid.Empty, g => g.Sum(x => x.Amount));
            foreach (var key in rooms.Keys.Union(amounts.Keys))
            {
                Guid? k = key == Guid.Empty ? null : key;
                result.Add(new SegmentFigure(dim, k, k is { } id ? names.GetValueOrDefault((dim, id), "(removed)") : "(none)",
                    rooms.GetValueOrDefault(key), amounts.GetValueOrDefault(key)));
            }
        }
        Add(D.StatisticsDimension.RoomType, n => n.RoomTypeId, revenue.Select(r => (r.RoomType, r.Amount)));
        Add(D.StatisticsDimension.RatePlan, n => n.RatePlanId, revenue.Select(r => (r.Plan, r.Amount)));
        Add(D.StatisticsDimension.BusinessSegment, n => n.Segment, revenue.Select(r => (r.Segment, r.Amount)));
        Add(D.StatisticsDimension.SourceOfBusiness, n => n.Source, revenue.Select(r => (r.Source, r.Amount)));
        Add(D.StatisticsDimension.GeographicalSegment, n => n.Geo, revenue.Select(r => (r.Geo, r.Amount)));
        Add(D.StatisticsDimension.Channel, n => n.Channel, revenue.Select(r => (r.Channel, r.Amount)));
        return result;
    }

    private async Task<Dictionary<(D.StatisticsDimension, Guid), string>> LabelsAsync(CancellationToken ct)
    {
        var d = new Dictionary<(D.StatisticsDimension, Guid), string>();
        foreach (var x in await db.RoomTypes.Select(x => new { x.Id, x.Code, x.Name }).ToListAsync(ct))
            d[(D.StatisticsDimension.RoomType, x.Id)] = $"{x.Code} {x.Name}";
        foreach (var x in await db.RatePlans.Select(x => new { x.Id, x.Code, x.Name }).ToListAsync(ct))
            d[(D.StatisticsDimension.RatePlan, x.Id)] = $"{x.Code} {x.Name}";
        foreach (var x in await db.BusinessSegments.Select(x => new { x.Id, x.Name }).ToListAsync(ct))
            d[(D.StatisticsDimension.BusinessSegment, x.Id)] = x.Name;
        foreach (var x in await db.SourcesOfBusiness.Select(x => new { x.Id, x.Name }).ToListAsync(ct))
            d[(D.StatisticsDimension.SourceOfBusiness, x.Id)] = x.Name;
        foreach (var x in await db.GeographicalSegments.Select(x => new { x.Id, x.Name }).ToListAsync(ct))
            d[(D.StatisticsDimension.GeographicalSegment, x.Id)] = x.Name;
        foreach (var x in await db.Channels.Select(x => new { x.Id, x.Name }).ToListAsync(ct))
            d[(D.StatisticsDimension.Channel, x.Id)] = x.Name;
        return d;
    }
}

// ---------- The engine (plan section 3) ----------

public sealed record StepOutcome(string? Message, object Result, bool Wait = false, bool Committed = false);

/// <summary>
/// Runs one audit run from its first unfinished step. Each step's work and its Completed mark commit together (steps d, e and f in one
/// transaction; b and c are idempotent per booking or night, with the mark after). A failed step rolls back and leaves the run Failed;
/// resuming starts again at that step, and completed steps never run again.
/// </summary>
public sealed class NightAuditEngine(
    IPmsDbContext db, IDateTimeProvider clock, ITransactionRunner tx, IBusinessDateProvider businessDates, AuditPreChecks preChecks,
    AuditStatistics statistics, FrontDeskJobs frontDesk, IRoomChargePoster roomCharges, AuditPackBuilder pack, IDocumentBlobStore blobs,
    IAuditStepHook hook, ILogger<NightAuditEngine> logger)
{
    private DbContext Context => (DbContext)db;

    /// <summary>Executes a Pending or Running run. Returns false when there was nothing to do.</summary>
    public async Task<bool> ExecuteAsync(Guid runId, CancellationToken ct)
    {
        var run = await LoadAsync(runId, ct);
        if (run.Status is not (D.AuditRunStatus.Pending or D.AuditRunStatus.Running)) return false;
        run.Start();
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Night audit {RunId} for {Date} started", runId, run.BusinessDate);

        foreach (var name in D.AuditSteps.All)
        {
            run = await LoadAsync(runId, ct);
            var step = run.Steps.Single(s => s.Step == name);
            if (step.Status == D.AuditStepStatus.Completed) continue;
            step.Begin(clock.UtcNow);
            await db.SaveChangesAsync(ct);
            try
            {
                var outcome = await RunStepAsync(run, name, ct);
                if (outcome.Wait)
                {
                    run = await LoadAsync(runId, ct);
                    run.Steps.Single(s => s.Step == name).Reset();
                    run.WaitForOverride();
                    await db.SaveChangesAsync(ct);
                    logger.LogInformation("Night audit {RunId} waits for an override", runId);
                    return true;
                }
                if (!outcome.Committed)
                {
                    run = await LoadAsync(runId, ct);
                    run.Steps.Single(s => s.Step == name).Complete(clock.UtcNow, outcome.Message, AuditJson.Write(outcome.Result));
                    await db.SaveChangesAsync(ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Night audit {RunId} failed at step {Step}", runId, name);
                Context.ChangeTracker.Clear();
                run = await LoadAsync(runId, CancellationToken.None);
                run.Steps.Single(s => s.Step == name).Fail(clock.UtcNow, Describe(ex));
                run.Fail(clock.UtcNow);
                await db.SaveChangesAsync(CancellationToken.None);
                return true;
            }
        }

        run = await LoadAsync(runId, ct);
        run.Complete(clock.UtcNow);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Night audit {RunId} for {Date} completed", runId, run.BusinessDate);
        return true;
    }

    private static string Describe(Exception ex) => ex switch
    {
        DomainException or ConflictException or NotFoundException => ex.Message,
        DbUpdateConcurrencyException => "Someone else changed the same data at the same time. Resume to try again.",
        _ => "The step failed unexpectedly; the error was logged. Resume to try again.",
    };

    private async Task<D.AuditRun> LoadAsync(Guid id, CancellationToken ct)
    {
        Context.ChangeTracker.Clear();
        return await db.AuditRuns.Include(r => r.Steps).SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Audit run", id);
    }

    private Task<StepOutcome> RunStepAsync(D.AuditRun run, string step, CancellationToken ct) => step switch
    {
        D.AuditSteps.PreChecks => PreChecksAsync(run, ct),
        D.AuditSteps.NoShows => NoShowsAsync(run, ct),
        D.AuditSteps.RoomCharges => RoomChargesAsync(run, ct),
        D.AuditSteps.Revenue => InStepTransaction(run.Id, step, ct, inner => RevenueAsync(run, inner)),
        D.AuditSteps.Statistics => InStepTransaction(run.Id, step, ct, inner => StatisticsAsync(run, inner)),
        D.AuditSteps.Advance => InStepTransaction(run.Id, step, ct, inner => AdvanceAsync(run, inner)),
        D.AuditSteps.Pack => PackAsync(run, ct),
        _ => throw new InvalidOperationException($"Unknown audit step '{step}'."),
    };

    /// <summary>The step's rows and its Completed mark in one transaction: either both commit or neither.</summary>
    private async Task<StepOutcome> InStepTransaction(Guid runId, string step, CancellationToken ct, Func<CancellationToken, Task<StepOutcome>> work) =>
        await tx.RunAsync(async inner =>
        {
            Context.ChangeTracker.Clear();
            var outcome = await work(inner);
            var run = await db.AuditRuns.Include(r => r.Steps).SingleAsync(r => r.Id == runId, inner);
            run.Steps.Single(s => s.Step == step).Complete(clock.UtcNow, outcome.Message, AuditJson.Write(outcome.Result));
            await hook.BeforeCommitAsync(step, inner);
            await db.SaveChangesAsync(inner);
            return outcome with { Committed = true };
        }, ct);

    private async Task<DateOnly> StoredDateAsync(Guid propertyId, CancellationToken ct)
    {
        businessDates.Invalidate(propertyId);
        return await businessDates.GetBusinessDateAsync(propertyId, ct);
    }

    private async Task<StepOutcome> PreChecksAsync(D.AuditRun run, CancellationToken ct)
    {
        var current = await StoredDateAsync(run.PropertyId, ct);
        if (current != run.BusinessDate)
            throw new DomainException($"The business date is {current:yyyy-MM-dd}, but this run closes {run.BusinessDate:yyyy-MM-dd}.", "business_date_moved");
        var warnings = await preChecks.RunAsync(run.BusinessDate, ct);
        var tracked = await db.AuditRuns.SingleAsync(r => r.Id == run.Id, ct);
        tracked.SetWarnings(AuditJson.Write(warnings));
        await db.SaveChangesAsync(ct);
        if (warnings.Count > 0 && tracked.OverrideReason is null) return new StepOutcome(null, new { warnings = warnings.Count }, Wait: true);
        var message = warnings.Count == 0 ? "No warnings." : $"{warnings.Count} warning(s) overridden: {tracked.OverrideReason}";
        return new StepOutcome(message, new { warnings = warnings.Count });
    }

    private async Task<StepOutcome> NoShowsAsync(D.AuditRun run, CancellationToken ct)
    {
        var marked = await frontDesk.MarkNoShowsForAuditAsync(run.PropertyId, run.BusinessDate, ct);
        var left = await db.Reservations.CountAsync(r => r.Status == R.ReservationStatus.Confirmed && r.Arrival <= run.BusinessDate, ct);
        var message = left == 0 ? $"{marked} booking(s) marked as no-show." : $"{marked} booking(s) marked as no-show; {left} could not be (see the reservations).";
        return new StepOutcome(message, new { marked, left });
    }

    private async Task<StepOutcome> RoomChargesAsync(D.AuditRun run, CancellationToken ct)
    {
        var result = await roomCharges.PostRoomChargesAsync(run.PropertyId, run.BusinessDate, ct);
        var failed = result.Lines.Where(l => !l.Posted && l.Note != "Already posted").ToList();
        var message = $"{result.Posted} night(s) posted, {result.Skipped - failed.Count} already posted.";
        if (failed.Count > 0) message += $" {failed.Count} not posted: " + string.Join("; ", failed.Take(5).Select(f => $"{f.ConfirmationNumber} {f.Note}"));
        return new StepOutcome(message, new { posted = result.Posted, alreadyPosted = result.Skipped - failed.Count, failed = failed.Count,
            amount = result.Lines.Where(l => l.Posted).Sum(l => l.Amount) });
    }

    private async Task<StepOutcome> RevenueAsync(D.AuditRun run, CancellationToken ct)
    {
        var day = run.BusinessDate;
        if (await db.LedgerCloses.AnyAsync(l => l.BusinessDate == day, ct)) return new StepOutcome("Already closed.", new { });
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == run.PropertyId, ct);
        var now = clock.UtcNow;

        var groups = await (from e in db.FolioEntries
                            where e.BusinessDate == day
                            join r in db.Reservations on e.ReservationId equals r.Id into rj
                            from r in rj.DefaultIfEmpty()
                            group e by new
                            {
                                e.TransactionCodeId,
                                Segment = r == null ? null : r.BusinessSegmentId,
                                Source = r == null ? null : r.SourceOfBusinessId,
                                Channel = r == null ? null : r.ChannelId,
                            } into g
                            select new { g.Key, Debit = g.Sum(x => x.Debit), Credit = g.Sum(x => x.Credit), Count = g.Count() }).ToListAsync(ct);
        var codeIds = groups.Select(g => g.Key.TransactionCodeId).Distinct().ToList();
        var codes = await db.TransactionCodes.AsNoTracking().Where(c => codeIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, ct);
        foreach (var g in groups)
        {
            var code = codes[g.Key.TransactionCodeId];
            db.DailyRevenueSummaries.Add(new D.DailyRevenueSummary(run.PropertyId, day, run.Id, code.Id, code.Code, code.Name, code.Category.ToString(),
                g.Key.Segment, g.Key.Source, g.Key.Channel, g.Debit, g.Credit, g.Count, property.CurrencyCode, now));
        }

        var dayEntries = db.FolioEntries.Where(e => e.BusinessDate == day);
        var charges = await AuditStatistics.RevenueEntries(db, day).SumAsync(e => (decimal?)(e.Debit - e.Credit), ct) ?? 0m;
        var payments = await dayEntries.Where(e => e.Kind == B.EntryKind.Payment).SumAsync(e => (decimal?)(e.Credit - e.Debit), ct) ?? 0m;
        var refunds = await dayEntries.Where(e => e.Kind == B.EntryKind.Refund).SumAsync(e => (decimal?)(e.Debit - e.Credit), ct) ?? 0m;
        var adjustments = await dayEntries.Where(e => e.Kind == B.EntryKind.Void || e.Kind == B.EntryKind.Adjustment || e.Kind == B.EntryKind.Allowance)
            .SumAsync(e => (decimal?)(e.Debit - e.Credit), ct) ?? 0m;
        var net = await dayEntries.SumAsync(e => (decimal?)(e.Debit - e.Credit), ct) ?? 0m;
        var guestLedger = await db.FolioEntries.Where(e => e.BusinessDate <= day).SumAsync(e => (decimal?)(e.Debit - e.Credit), ct) ?? 0m;
        var depositLedger = await db.AdvanceDepositEntries.Where(e => e.BusinessDate <= day).SumAsync(e => (decimal?)e.Amount, ct) ?? 0m;
        var cityLedger = await dayEntries.Where(e => e.Kind == B.EntryKind.Payment && e.PaymentMethod == B.PaymentMethod.CityLedger)
            .SumAsync(e => (decimal?)(e.Credit - e.Debit), ct) ?? 0m;
        db.LedgerCloses.Add(new D.LedgerClose(run.PropertyId, day, run.Id, charges, payments, refunds, adjustments, net, guestLedger, depositLedger,
            cityLedger, property.CurrencyCode, now));

        return new StepOutcome($"{groups.Count} revenue line(s); charges {charges:0.00}, payments {payments:0.00}.",
            new { lines = groups.Count, charges, payments, refunds, adjustments, net, guestLedger, depositLedger, cityLedger });
    }

    private async Task<StepOutcome> StatisticsAsync(D.AuditRun run, CancellationToken ct)
    {
        var day = run.BusinessDate;
        if (await db.DailyStatistics.AnyAsync(s => s.BusinessDate == day, ct)) return new StepOutcome("Already recorded.", new { });
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == run.PropertyId, ct);
        var stored = await db.BusinessDays.AsNoTracking().SingleOrDefaultAsync(b => b.PropertyId == run.PropertyId, ct);
        var zone = PropertyClock.Zone(property);
        var windowStart = stored?.LastAuditRunId is not null
            ? stored.ChangedAtUtc
            : Pms.Domain.Common.LocalTime.StartOfDayUtc(day, zone);
        var (counts, segments) = await statistics.ComputeAsync(property, day, windowStart, clock.UtcNow, ct);
        db.DailyStatistics.Add(new D.DailyStatistics(run.PropertyId, day, run.Id, counts, property.CurrencyCode));
        foreach (var s in segments)
            db.DailySegmentStatistics.Add(new D.DailySegmentStatistics(run.PropertyId, day, run.Id, s.Dimension, s.Key, s.Label, s.RoomsSold, s.RoomRevenue,
                property.CurrencyCode));
        var totals = new D.KpiTotals(counts.AvailableRooms, counts.RoomsSold, counts.OccupiedRooms, counts.RoomRevenue);
        return new StepOutcome($"Occupancy {totals.Occupancy:0.00}%, ADR {totals.Adr:0.00}, RevPAR {totals.RevPar:0.00}.",
            new { counts.AvailableRooms, counts.RoomsSold, counts.OccupiedRooms, counts.RoomRevenue, totals.Occupancy, totals.Adr, totals.RevPar });
    }

    private async Task<StepOutcome> AdvanceAsync(D.AuditRun run, CancellationToken ct)
    {
        var row = await db.BusinessDays.SingleOrDefaultAsync(b => b.PropertyId == run.PropertyId, ct);
        if (row is null)
        {
            row = new D.BusinessDay(run.PropertyId, run.BusinessDate, clock.UtcNow);
            db.BusinessDays.Add(row);
        }
        else if (row.Date == run.BusinessDate.AddDays(1) && row.LastAuditRunId == run.Id)
        {
            return new StepOutcome($"Already advanced to {row.Date:yyyy-MM-dd}.", new { date = row.Date });
        }
        row.Advance(run.BusinessDate, run.Id, clock.UtcNow);
        businessDates.Invalidate(run.PropertyId);
        return new StepOutcome($"Business date is now {row.Date:yyyy-MM-dd}.", new { date = row.Date });
    }

    private async Task<StepOutcome> PackAsync(D.AuditRun run, CancellationToken ct)
    {
        var bytes = await pack.BuildAsync(run.Id, ct);
        var name = Guid.NewGuid().ToString("N");
        await blobs.SaveAsync(name, bytes, ct);
        var tracked = await db.AuditRuns.SingleAsync(r => r.Id == run.Id, ct);
        tracked.SetPack(name);
        await db.SaveChangesAsync(ct);
        return new StepOutcome($"Audit pack stored ({bytes.Length / 1024 + 1} KB).", new { bytes = bytes.Length });
    }
}

// ---------- Scheduled run (approved defaults 3 and 8) ----------

public sealed class NightAuditJobs(IPmsDbContext db, IDateTimeProvider clock, IBusinessDateProvider businessDates, NightAuditEngine engine)
{
    /// <summary>
    /// Run by the job runner for one property under the audit lock: executes a Pending run (e.g. after an override), or starts the
    /// scheduled run for the business date once local time passes the cut-off on the next day. One day per call (catch-up).
    /// A run that waits for an override or failed waits for a person.
    /// </summary>
    public async Task<int> RunScheduledAsync(Guid propertyId, CancellationToken ct)
    {
        var active = await db.AuditRuns.AsNoTracking().Where(r => r.Status != D.AuditRunStatus.Completed)
            .Select(r => new { r.Id, r.Status }).SingleOrDefaultAsync(ct);
        if (active is not null)
            return active.Status == D.AuditRunStatus.Pending && await engine.ExecuteAsync(active.Id, ct) ? 1 : 0;

        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, ct);
        var day = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var local = TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, PropertyClock.Zone(property));
        if (!D.AuditTiming.ScheduledDue(day, property.NightAuditCutoffTime, local)) return 0;
        if (await db.AuditRuns.AnyAsync(r => r.BusinessDate == day && r.Status == D.AuditRunStatus.Completed, ct)) return 0;

        var run = new D.AuditRun(propertyId, day, D.AuditTrigger.Scheduled, null, null, clock.UtcNow);
        db.AuditRuns.Add(run);
        await db.SaveChangesAsync(ct);
        await engine.ExecuteAsync(run.Id, ct);
        return 1;
    }
}

// ---------- Mapping ----------

internal static class AuditMapping
{
    public static async Task<Dictionary<Guid, string>> UserNamesAsync(IPmsDbContext db, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i != null).Select(i => i!.Value).Distinct().ToList();
        return list.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UserName, ct);
    }

    public static AuditRunSummary Summary(D.AuditRun r, IReadOnlyDictionary<Guid, string> users) =>
        new(r.Id, r.BusinessDate, r.Trigger.Map<AuditTrigger>(), r.Status.Map<AuditRunStatus>(),
            r.StartedBy is { } u ? users.GetValueOrDefault(u, "?") : "System (scheduled)", r.StartedAtUtc, r.FinishedAtUtc, r.OverrideReason,
            r.PackBlobName is not null);

    public static AuditRunDetails Details(D.AuditRun r, IReadOnlyDictionary<Guid, string> users) =>
        new(Summary(r, users), AuditJson.Warnings(r.WarningsJson),
            r.Steps.OrderBy(s => s.Sequence).Select(s => new AuditStepDto(s.Step, D.AuditSteps.Title(s.Step), s.Sequence, s.Status.Map<AuditStepStatus>(),
                s.Attempts, s.StartedAtUtc, s.FinishedAtUtc, s.Message, s.ResultJson)).ToList());
}

public static class NightAuditErrorCodes
{
    public const string TooEarly = "audit_too_early";
    public const string AlreadyClosed = "audit_day_closed";
    public const string Active = "audit_active";
}

// ---------- Status ----------

public sealed record GetNightAuditStatusQuery : IRequest<NightAuditStatus>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.NightAuditRun;
}

internal sealed class GetNightAuditStatusQueryHandler(IPmsDbContext db, ICurrentUser user, IBusinessDateProvider businessDates, IDateTimeProvider clock,
    AuditPreChecks preChecks) : IRequestHandler<GetNightAuditStatusQuery, NightAuditStatus>
{
    public async Task<NightAuditStatus> Handle(GetNightAuditStatusQuery request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, cancellationToken);
        var day = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        var local = TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, PropertyClock.Zone(property));
        var runs = await db.AuditRuns.AsNoTracking()
            .Where(r => r.Status != D.AuditRunStatus.Completed || r.Id == db.AuditRuns.Where(c => c.Status == D.AuditRunStatus.Completed)
                .OrderByDescending(c => c.BusinessDate).Select(c => c.Id).FirstOrDefault())
            .ToListAsync(cancellationToken);
        var users = await AuditMapping.UserNamesAsync(db, runs.Select(r => r.StartedBy), cancellationToken);
        var active = runs.FirstOrDefault(r => r.Status != D.AuditRunStatus.Completed);
        var last = runs.FirstOrDefault(r => r.Status == D.AuditRunStatus.Completed);
        return new NightAuditStatus(day, local, property.EarliestManualAuditTime, property.NightAuditCutoffTime,
            D.AuditTiming.ManualAllowed(day, property.EarliestManualAuditTime, local), D.AuditTiming.ScheduledDue(day, property.NightAuditCutoffTime, local),
            await preChecks.RunAsync(day, cancellationToken),
            active is null ? null : AuditMapping.Summary(active, users), last is null ? null : AuditMapping.Summary(last, users));
    }
}

// ---------- Start / resume / override ----------

public sealed record StartNightAuditCommand(StartAuditRequest Data) : IRequest<AuditRunSummary>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.NightAuditRun;
}

internal sealed class StartNightAuditCommandValidator : AbstractValidator<StartNightAuditCommand>
{
    public StartNightAuditCommandValidator() =>
        RuleFor(x => x.Data.OverrideReason).MaximumLength(500).OverridePropertyName(nameof(StartAuditRequest.OverrideReason));
}

internal sealed class StartNightAuditCommandHandler(IPmsDbContext db, ICurrentUser user, IBusinessDateProvider businessDates, IDateTimeProvider clock,
    AuditPreChecks preChecks, INightAuditQueue queue) : IRequestHandler<StartNightAuditCommand, AuditRunSummary>
{
    public async Task<AuditRunSummary> Handle(StartNightAuditCommand request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId, cancellationToken);
        var day = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        var local = TimeZoneInfo.ConvertTimeFromUtc(clock.UtcNow, PropertyClock.Zone(property));
        if (!D.AuditTiming.ManualAllowed(day, property.EarliestManualAuditTime, local))
            throw new DomainException($"The audit for {day:yyyy-MM-dd} can start from {property.EarliestManualAuditTime:HH\\:mm} that day (property time).",
                NightAuditErrorCodes.TooEarly);
        if (await db.AuditRuns.AnyAsync(r => r.BusinessDate == day && r.Status == D.AuditRunStatus.Completed, cancellationToken))
            throw new ConflictException($"{day:yyyy-MM-dd} is already closed.", NightAuditErrorCodes.AlreadyClosed);
        if (await db.AuditRuns.AnyAsync(r => r.Status != D.AuditRunStatus.Completed, cancellationToken))
            throw new ConflictException("Another audit run is not finished yet. Resume or override it instead.", NightAuditErrorCodes.Active);

        var reason = string.IsNullOrWhiteSpace(request.Data.OverrideReason) ? null : request.Data.OverrideReason.Trim();
        var warnings = await preChecks.RunAsync(day, cancellationToken);
        if (warnings.Count > 0 && reason is null)
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(StartAuditRequest.OverrideReason),
                $"The pre-checks found {warnings.Count} warning(s): give the reason to continue anyway.")]);

        var run = new D.AuditRun(propertyId, day, D.AuditTrigger.Manual, user.UserId, warnings.Count > 0 ? reason : null, clock.UtcNow);
        db.AuditRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("23505") == true)
        {
            throw new ConflictException("Another audit run started at the same time.", NightAuditErrorCodes.Active);
        }
        queue.Enqueue(propertyId, run.Id);
        var users = await AuditMapping.UserNamesAsync(db, [run.StartedBy], cancellationToken);
        return AuditMapping.Summary(run, users);
    }
}

public sealed record ResumeNightAuditCommand(Guid RunId) : IRequest<AuditRunSummary>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.NightAuditRun;
}

public sealed record OverrideNightAuditCommand(Guid RunId, OverrideAuditRequest Data) : IRequest<AuditRunSummary>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.NightAuditRun;
}

internal sealed class OverrideNightAuditCommandValidator : AbstractValidator<OverrideNightAuditCommand>
{
    public OverrideNightAuditCommandValidator() =>
        RuleFor(x => x.Data.Reason).NotEmpty().MaximumLength(500).OverridePropertyName(nameof(OverrideAuditRequest.Reason));
}

internal sealed class AuditRunCommandHandlers(IPmsDbContext db, ICurrentUser user, INightAuditQueue queue)
    : IRequestHandler<ResumeNightAuditCommand, AuditRunSummary>, IRequestHandler<OverrideNightAuditCommand, AuditRunSummary>
{
    public Task<AuditRunSummary> Handle(ResumeNightAuditCommand request, CancellationToken cancellationToken) =>
        ChangeAsync(request.RunId, r => r.Resume(), cancellationToken);

    public Task<AuditRunSummary> Handle(OverrideNightAuditCommand request, CancellationToken cancellationToken) =>
        ChangeAsync(request.RunId, r => r.Override(request.Data.Reason, user.UserId), cancellationToken);

    private async Task<AuditRunSummary> ChangeAsync(Guid id, Action<D.AuditRun> change, CancellationToken ct)
    {
        var propertyId = user.RequireProperty();
        var run = await db.AuditRuns.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Audit run", id);
        change(run);
        await db.SaveChangesAsync(ct);
        queue.Enqueue(propertyId, run.Id);
        var users = await AuditMapping.UserNamesAsync(db, [run.StartedBy], ct);
        return AuditMapping.Summary(run, users);
    }
}

// ---------- Runs ----------

public sealed record GetAuditRunQuery(Guid RunId) : IRequest<AuditRunDetails>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.NightAuditRun;
}

internal sealed class GetAuditRunQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetAuditRunQuery, AuditRunDetails>
{
    public async Task<AuditRunDetails> Handle(GetAuditRunQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var run = await db.AuditRuns.AsNoTracking().Include(r => r.Steps).SingleOrDefaultAsync(r => r.Id == request.RunId, cancellationToken)
                  ?? throw new NotFoundException("Audit run", request.RunId);
        return AuditMapping.Details(run, await AuditMapping.UserNamesAsync(db, [run.StartedBy], cancellationToken));
    }
}

public sealed record GetAuditRunsQuery : PagedQuery, IRequest<PagedResponse<AuditRunSummary>>, IRequirePermission
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public AuditRunStatus? Status { get; init; }
    public string RequiredPermission => Permissions.Reports.Financial;

    internal static readonly SortMap<D.AuditRun> Sort = new("businessDate",
        SortMap<D.AuditRun>.Key("businessDate", r => r.BusinessDate).Then(r => r.StartedAtUtc),
        SortMap<D.AuditRun>.Key("startedAt", r => r.StartedAtUtc),
        SortMap<D.AuditRun>.Key("status", r => r.Status));
}

internal sealed class GetAuditRunsQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetAuditRunsQuery, PagedResponse<AuditRunSummary>>
{
    public async Task<PagedResponse<AuditRunSummary>> Handle(GetAuditRunsQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var q = db.AuditRuns.AsNoTracking();
        if (request.From is { } f) q = q.Where(r => r.BusinessDate >= f);
        if (request.To is { } t) q = q.Where(r => r.BusinessDate <= t);
        if (request.Status is { } s) { var st = s.Map<D.AuditRunStatus>(); q = q.Where(r => r.Status == st); }
        var page = await GetAuditRunsQuery.Sort.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        var users = await AuditMapping.UserNamesAsync(db, page.Items.Select(r => r.StartedBy), cancellationToken);
        return page.Map(r => AuditMapping.Summary(r, users));
    }
}

public sealed record GetAuditPackQuery(Guid RunId) : IRequest<ReportFile>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.Financial;
}

internal sealed class GetAuditPackQueryHandler(IPmsDbContext db, ICurrentUser user, IDocumentBlobStore blobs) : IRequestHandler<GetAuditPackQuery, ReportFile>
{
    public async Task<ReportFile> Handle(GetAuditPackQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var run = await db.AuditRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == request.RunId, cancellationToken)
                  ?? throw new NotFoundException("Audit run", request.RunId);
        if (run.PackBlobName is null) throw new NotFoundException("Audit pack", request.RunId);
        var bytes = await blobs.ReadAsync(run.PackBlobName, cancellationToken) ?? throw new NotFoundException("Audit pack", request.RunId);
        return new ReportFile($"audit-pack-{run.BusinessDate:yyyy-MM-dd}.pdf", "application/pdf", bytes);
    }
}

// ---------- Settings ----------

public sealed record GetAuditSettingsQuery : IRequest<AuditSettings>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.NightAuditRun;
}

public sealed record UpdateAuditSettingsCommand(AuditSettings Data) : IRequest<AuditSettings>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.PropertyManage;
}

internal sealed class UpdateAuditSettingsCommandValidator : AbstractValidator<UpdateAuditSettingsCommand>
{
    public UpdateAuditSettingsCommandValidator()
    {
        RuleFor(x => x.Data.ShiftVarianceThreshold).InclusiveBetween(0m, 100_000m).OverridePropertyName(nameof(AuditSettings.ShiftVarianceThreshold));
        RuleFor(x => x.Data.EarliestManualAuditTime).GreaterThanOrEqualTo(new TimeOnly(12, 0))
            .WithMessage("The earliest manual audit time must be 12:00 or later.").OverridePropertyName(nameof(AuditSettings.EarliestManualAuditTime));
    }
}

internal sealed class AuditSettingsHandlers(IPmsDbContext db, ICurrentUser user)
    : IRequestHandler<GetAuditSettingsQuery, AuditSettings>, IRequestHandler<UpdateAuditSettingsCommand, AuditSettings>
{
    public async Task<AuditSettings> Handle(GetAuditSettingsQuery request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        var p = await db.Properties.AsNoTracking().SingleAsync(x => x.Id == id, cancellationToken);
        return new AuditSettings(p.OccupancyExcludesOutOfOrder, p.EarliestManualAuditTime, p.ShiftVarianceThreshold);
    }

    public async Task<AuditSettings> Handle(UpdateAuditSettingsCommand request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        var p = await db.Properties.SingleAsync(x => x.Id == id, cancellationToken);
        p.SetAuditSettings(request.Data.OccupancyExcludesOutOfOrder, request.Data.EarliestManualAuditTime, request.Data.ShiftVarianceThreshold);
        await db.SaveChangesAsync(cancellationToken);
        return new AuditSettings(p.OccupancyExcludesOutOfOrder, p.EarliestManualAuditTime, p.ShiftVarianceThreshold);
    }
}
