using System.Globalization;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Contracts.Reporting;
using Pms.Contracts.Security;
using Pms.Domain.Properties;
using D = Pms.Domain.Reporting;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Reporting;

/// <summary>KPIs from the closed days' statistics (plan section 4.2): sums first, then the formulas in <see cref="D.Kpi"/>.</summary>
public sealed class KpiCalculator(IPmsDbContext db)
{
    public const int MaxDays = 732;

    public static KpiFigures Figures(D.KpiTotals t) =>
        new(t.RoomsAvailable, t.RoomsSold, t.OccupiedRooms, t.RoomRevenue, t.Occupancy, t.OccupancyInclComp, t.Adr, t.RevPar);

    public static D.KpiTotals Totals(D.DailyStatistics s) => new(s.AvailableRooms, s.RoomsSold, s.OccupiedRooms, s.RoomRevenue);

    public async Task<Dictionary<DateOnly, D.KpiTotals>> DaysAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
        await db.DailyStatistics.AsNoTracking().Where(s => s.BusinessDate >= from && s.BusinessDate <= to)
            .ToDictionaryAsync(s => s.BusinessDate, Totals, ct);

    /// <summary>One period with its comparable period (each date − 364 days) when <paramref name="comparable"/> holds those days.</summary>
    public static KpiPoint Point(DateOnly from, DateOnly to, string label, IReadOnlyDictionary<DateOnly, D.KpiTotals> days,
        IReadOnlyDictionary<DateOnly, D.KpiTotals>? comparable)
    {
        var current = Range(from, to).Where(days.ContainsKey).Select(d => days[d]).ToList();
        var cur = D.Kpi.Sum(current);
        if (comparable is null) return new KpiPoint(from, to, label, current.Count, Figures(cur), null, null);
        var prev = D.Kpi.Sum(Range(from, to).Select(D.Kpi.Comparable).Where(comparable.ContainsKey).Select(d => comparable[d]));
        var variance = new KpiVariance(cur.Occupancy - prev.Occupancy, cur.Adr - prev.Adr, cur.RevPar - prev.RevPar,
            D.Kpi.VariancePercent(cur.Occupancy, prev.Occupancy), D.Kpi.VariancePercent(cur.Adr, prev.Adr), D.Kpi.VariancePercent(cur.RevPar, prev.RevPar));
        return new KpiPoint(from, to, label, current.Count, Figures(cur), Figures(prev), variance);
    }

    public static IEnumerable<DateOnly> Range(DateOnly from, DateOnly to)
    {
        for (var d = from; d <= to; d = d.AddDays(1)) yield return d;
    }

    /// <summary>Splits [from, to] into day, ISO week (Monday start) or calendar month buckets.</summary>
    public static IEnumerable<(DateOnly From, DateOnly To, string Label)> Buckets(DateOnly from, DateOnly to, string groupBy)
    {
        var d = from;
        while (d <= to)
        {
            DateOnly end;
            string label;
            switch (groupBy)
            {
                case "week":
                    end = d.AddDays((7 - ((int)d.DayOfWeek + 6) % 7) - 1);
                    label = $"{ISOWeek.GetYear(d.ToDateTime(TimeOnly.MinValue))}-W{ISOWeek.GetWeekOfYear(d.ToDateTime(TimeOnly.MinValue)):00}";
                    break;
                case "month":
                    end = new DateOnly(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));
                    label = d.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                    break;
                default:
                    end = d;
                    label = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    break;
            }
            if (end > to) end = to;
            yield return (d, end, label);
            d = end.AddDays(1);
        }
    }

    public async Task<KpiReport> ReportAsync(Property property, DateOnly from, DateOnly to, string groupBy, bool compare, CancellationToken ct)
    {
        var days = await DaysAsync(from, to, ct);
        var prev = compare ? await DaysAsync(D.Kpi.Comparable(from), D.Kpi.Comparable(to), ct) : null;
        var points = Buckets(from, to, groupBy).Select(b => Point(b.From, b.To, b.Label, days, prev)).ToList();
        return new KpiReport(from, to, groupBy, property.CurrencyCode, property.OccupancyExcludesOutOfOrder, Point(from, to, "Total", days, prev), points);
    }

    /// <summary>
    /// "On the books" for an open date (approved default 12): reservation nights of in-house and confirmed bookings, revenue from the night
    /// prices (not posted). Same formulas as the closed days.
    /// </summary>
    public async Task<Dictionary<DateOnly, ForecastPoint>> OnTheBooksAsync(Property property, DateOnly first, DateOnly last, CancellationToken ct)
    {
        var physical = await db.Rooms.CountAsync(r => r.IsActive, ct);
        var ooo = await (from p in db.RoomStatusPeriods
                         join r in db.Rooms on p.RoomId equals r.Id
                         where r.IsActive && !p.IsCancelled && p.Status == Domain.Rooms.RoomOperationalStatus.OutOfOrder && p.StartDate <= last && p.EndDate >= first
                         select new { p.RoomId, p.StartDate, p.EndDate }).ToListAsync(ct);
        var nights = await (from n in db.ReservationNights
                            join l in db.ReservationRooms on n.ReservationRoomId equals l.Id
                            join r in db.Reservations on l.ReservationId equals r.Id
                            join p in db.RatePlans on n.RatePlanId equals p.Id
                            where n.Date >= first && n.Date <= last && !l.IsCancelled
                                  && (r.Status == R.ReservationStatus.CheckedIn || r.Status == R.ReservationStatus.Confirmed)
                            select new { n.Date, l.Id, p.RoomUse, Revenue = n.RoomRevenue.Amount }).ToListAsync(ct);
        var result = new Dictionary<DateOnly, ForecastPoint>();
        foreach (var d in Range(first, last))
        {
            var outOfOrder = ooo.Where(o => o.StartDate <= d && o.EndDate >= d).Select(o => o.RoomId).Distinct().Count();
            var available = D.Kpi.Available(physical, outOfOrder, property.OccupancyExcludesOutOfOrder);
            var sold = nights.Where(n => n.Date == d && n.RoomUse == Domain.Rates.RoomUse.Revenue).ToList();
            result[d] = new ForecastPoint(d, available, sold.Count, D.Kpi.Percent(sold.Count, available), sold.Sum(n => n.Revenue));
        }
        return result;
    }

    public async Task<KpiDashboard> DashboardAsync(Property property, DateOnly businessDate, CancellationToken ct)
    {
        var lastClosed = businessDate.AddDays(-1);
        var yearStart = new DateOnly(lastClosed.Year, 1, 1);
        var monthStart = new DateOnly(lastClosed.Year, lastClosed.Month, 1);
        var from = new[] { yearStart, lastClosed.AddDays(-29) }.Min();
        var days = await DaysAsync(from, lastClosed, ct);
        var prev = await DaysAsync(D.Kpi.Comparable(from), D.Kpi.Comparable(lastClosed), ct);
        var books = await OnTheBooksAsync(property, businessDate, businessDate.AddDays(13), ct);
        var today = books[businessDate];
        var last30 = Range(lastClosed.AddDays(-29), lastClosed).Select(d => Point(d, d, d.ToString("MM-dd", CultureInfo.InvariantCulture), days, prev)).ToList();
        return new KpiDashboard(businessDate, property.CurrencyCode, property.OccupancyExcludesOutOfOrder,
            days.ContainsKey(lastClosed) ? Point(lastClosed, lastClosed, "Last closed day", days, prev) : null,
            Point(monthStart, lastClosed, "Month to date", days, prev), Point(yearStart, lastClosed, "Year to date", days, prev),
            new KpiFigures(today.RoomsAvailable, today.RoomsOnBooks, today.RoomsOnBooks, today.Revenue, today.Occupancy, today.Occupancy,
                D.Kpi.Divide(today.Revenue, today.RoomsOnBooks), D.Kpi.Divide(today.Revenue, today.RoomsAvailable)),
            last30, books.Values.OrderBy(b => b.Date).ToList());
    }
}

public sealed record GetKpiReportQuery(KpiQuery Data) : IRequest<KpiReport>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.Financial;
}

internal sealed class GetKpiReportQueryValidator : AbstractValidator<GetKpiReportQuery>
{
    public GetKpiReportQueryValidator()
    {
        RuleFor(x => x.Data.GroupBy).Must(g => g is null or "day" or "week" or "month").WithMessage("groupBy must be day, week or month.")
            .OverridePropertyName(nameof(KpiQuery.GroupBy));
        RuleFor(x => x.Data).Must(d => d.From is null || d.To is null || (d.From <= d.To && d.To.Value.DayNumber - d.From.Value.DayNumber < KpiCalculator.MaxDays))
            .WithMessage($"The range must run forwards and cover at most {KpiCalculator.MaxDays} days.").OverridePropertyName(nameof(KpiQuery.To));
    }
}

internal sealed class KpiHandlers(IPmsDbContext db, ICurrentUser user, IBusinessDateProvider businessDates, KpiCalculator kpis)
    : IRequestHandler<GetKpiReportQuery, KpiReport>, IRequestHandler<GetKpiDashboardQuery, KpiDashboard>
{
    public async Task<KpiReport> Handle(GetKpiReportQuery request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == id, cancellationToken);
        var lastClosed = (await businessDates.GetBusinessDateAsync(id, cancellationToken)).AddDays(-1);
        var to = request.Data.To ?? lastClosed;
        var from = request.Data.From ?? to.AddDays(-29);
        return await kpis.ReportAsync(property, from, to, request.Data.GroupBy ?? "day", request.Data.Compare, cancellationToken);
    }

    public async Task<KpiDashboard> Handle(GetKpiDashboardQuery request, CancellationToken cancellationToken)
    {
        var id = user.RequireProperty();
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == id, cancellationToken);
        return await kpis.DashboardAsync(property, await businessDates.GetBusinessDateAsync(id, cancellationToken), cancellationToken);
    }
}

public sealed record GetKpiDashboardQuery : IRequest<KpiDashboard>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.Financial;
}
