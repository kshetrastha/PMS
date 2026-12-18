using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.FrontDesk;
using Pms.Application.Features.Properties;
using Pms.Contracts.Common;
using Pms.Contracts.Reporting;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.Properties;
using D = Pms.Domain.Reporting;
using H = Pms.Domain.Housekeeping;
using K = Pms.Contracts.Reporting.ReportColumnKind;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Reporting;

// ---------- Framework ----------

/// <summary>The report filters as the Application sees them (paging and sort are validated by the report's <see cref="SortMap{T}"/>).</summary>
public sealed record RunReportQuery : PagedQuery
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public DateOnly? Date { get; init; }
    public Guid? RoomTypeId { get; init; }
    public string? Status { get; init; }
    public string? GroupBy { get; init; }

    public static RunReportQuery Of(ReportQuery q) => new()
    {
        Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
        From = q.From, To = q.To, Date = q.Date, RoomTypeId = q.RoomTypeId, Status = q.Status, GroupBy = q.GroupBy,
    };
}

public sealed record ReportContext(IPmsDbContext Db, Property Property, TimeZoneInfo Zone, DateOnly BusinessDate, RunReportQuery Query, DateOnly From,
    DateOnly To)
{
    /// <summary>The single date of a <see cref="ReportFilters.Date"/> report.</summary>
    public DateOnly Date => Query.Date ?? To;

    /// <summary>[From, To] as property-local days, in UTC, for timestamp columns.</summary>
    public (DateTime Start, DateTime End) UtcWindow =>
        (Pms.Domain.Common.LocalTime.StartOfDayUtc(From, Zone), Pms.Domain.Common.LocalTime.StartOfDayUtc(To.AddDays(1), Zone));

    public string? Status => string.IsNullOrWhiteSpace(Query.Status) ? null : Query.Status.Trim();
}

/// <summary>Screen: one page. Export: every row up to the format's limit (more = 422 <c>export_too_large</c>).</summary>
public sealed record ReportWindow(PagedQuery Paging, int? ExportLimit)
{
    public bool IsExport => ExportLimit is not null;
}

public sealed record ReportData(int TotalCount, IReadOnlyList<ReportRow> Rows, ReportRow? Totals = null, IReadOnlyList<string>? Notes = null);

public abstract class ReportDefinition
{
    public abstract ReportInfo Info { get; }
    public abstract IReadOnlyList<ReportColumn> Columns { get; }
    public virtual (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate, businessDate);
    public virtual int MaxDays => 366;
    public abstract Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow window, CancellationToken ct);

    protected static ReportInfo Info_(string name, string title, string group, string description, string permission, ReportFilters filters,
        params string[] statuses) => new(name, title, group, description, permission, filters, statuses);

    protected static ReportColumn C(string key, string header, K kind = K.Text, bool sortable = false) => new(key, header, kind, sortable);

    protected static ReportRow Row(params string?[] cells) => new(cells);

    public static DomainException TooLarge(int limit) =>
        new($"The export has more than {limit:N0} rows. Narrow the filters (for example a shorter date range).", "export_too_large");

    /// <summary>Filter → whitelisted sort → page (or the export limit), all inside the database.</summary>
    protected static async Task<ReportData> PageAsync<T>(IQueryable<T> query, SortMap<T> sort, ReportWindow w, Func<T, ReportRow> map,
        CancellationToken ct, ReportRow? totals = null, IReadOnlyList<string>? notes = null)
    {
        var ordered = sort.Apply(RecordProjection.Prepare(query), w.Paging);
        if (w.ExportLimit is { } limit)
        {
            var all = await ordered.Take(limit + 1).ToListAsync(ct);
            if (all.Count > limit) throw TooLarge(limit);
            return new ReportData(all.Count, all.Select(map).ToList(), totals, notes);
        }
        var page = await ordered.ToPagedResultAsync(w.Paging, ct);
        return new ReportData(page.TotalCount, page.Items.Select(map).ToList(), totals, notes);
    }

    /// <summary>For reports computed in memory over a bounded range (KPIs, discrepancies): the same whitelist sort, then paging.</summary>
    protected static ReportData PageInMemory<T>(IReadOnlyList<T> items, SortMap<T> sort, ReportWindow w, Func<T, ReportRow> map,
        ReportRow? totals = null, IReadOnlyList<string>? notes = null)
    {
        var ordered = sort.Apply(items.AsQueryable(), w.Paging).ToList();
        if (w.ExportLimit is { } limit)
        {
            if (ordered.Count > limit) throw TooLarge(limit);
            return new ReportData(ordered.Count, ordered.Select(map).ToList(), totals, notes);
        }
        var size = w.Paging.EffectivePageSize;
        var rows = ordered.Skip((w.Paging.EffectivePage - 1) * size).Take(size).Select(map).ToList();
        return new ReportData(ordered.Count, rows, totals, notes);
    }

    protected static string Guest(string? last, string? first) => string.IsNullOrEmpty(first) ? last ?? "" : $"{last}, {first}";
}

/// <summary>Every report, by name (plan section 5).</summary>
public static class ReportCatalog
{
    public static readonly IReadOnlyList<ReportDefinition> All =
    [
        new StayListReport(StayListReport.Mode.Arrivals),
        new StayListReport(StayListReport.Mode.Departures),
        new InHouseReport(),
        new ExtensionsReport(),
        new NoShowsReport(),
        new CancellationsReport(),
        new GroupPickupReport(),
        new WaitlistReport(),
        new LostDemandReport(),
        new SegmentRevenueReport(ReportNames.RevenueBySource, "Revenue by source of business", D.StatisticsDimension.SourceOfBusiness),
        new SegmentRevenueReport(ReportNames.RevenueBySegment, "Revenue by business segment", D.StatisticsDimension.BusinessSegment),
        new SegmentRevenueReport(ReportNames.RevenueByGeography, "Revenue by geographical segment", D.StatisticsDimension.GeographicalSegment),
        new SegmentRevenueReport(ReportNames.RevenueByChannel, "Revenue by channel", D.StatisticsDimension.Channel),
        new SegmentRevenueReport(ReportNames.RevenueByRoomType, "Revenue by room type", D.StatisticsDimension.RoomType),
        new RevenueSummaryReport(),
        new ManagerFlashReport(),
        new KpiTableReport(),
        new RateDiscrepancyReport(),
        new HousekeepingDiscrepancyReport(),
        new ShiftsReport(),
        new AuditRunsReport(),
    ];

    private static readonly Dictionary<string, ReportDefinition> ByName = All.ToDictionary(r => r.Info.Name, StringComparer.OrdinalIgnoreCase);

    public static ReportDefinition? Find(string name) => ByName.GetValueOrDefault(name);

    /// <summary>The report's own permission; an unknown name falls back to reports.read (the handler then answers 404).</summary>
    public static string PermissionFor(string name) => Find(name)?.Info.Permission ?? Permissions.Reports.Read;
}

/// <summary>Runs a report for the selected property: on screen, as a sheet for the audit pack, or as a CSV/PDF file.</summary>
public sealed class ReportRunner(IPmsDbContext db, ICurrentUser user, IBusinessDateProvider businessDates, IDateTimeProvider clock, IReportPdfRenderer pdf)
{
    public async Task<(ReportDefinition Definition, ReportContext Context)> PrepareAsync(string name, RunReportQuery q, CancellationToken ct)
    {
        var def = ReportCatalog.Find(name) ?? throw new NotFoundException("Report", name);
        var id = user.RequireProperty();
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == id, ct);
        var businessDate = await businessDates.GetBusinessDateAsync(id, ct);
        var (df, dt) = def.DefaultRange(businessDate);
        var from = q.From ?? (q.To is { } t0 && q.From is null ? t0.AddDays(df.DayNumber - dt.DayNumber) : df);
        var to = q.To ?? (q.From is not null ? from.AddDays(dt.DayNumber - df.DayNumber) : dt);
        if (def.Info.Filters.HasFlag(ReportFilters.Date) && q.Date is { } single) (from, to) = (single, single);

        var failures = new List<ValidationFailure>();
        if (to < from) failures.Add(new ValidationFailure(nameof(ReportQuery.To), "The end date cannot be before the start date."));
        else if (to.DayNumber - from.DayNumber + 1 > def.MaxDays)
            failures.Add(new ValidationFailure(nameof(ReportQuery.To), $"This report covers at most {def.MaxDays} days."));
        if (q.Status is { Length: > 0 } s && !def.Info.Statuses.Contains(s.Trim(), StringComparer.OrdinalIgnoreCase))
            failures.Add(new ValidationFailure(nameof(ReportQuery.Status),
                def.Info.Statuses.Count == 0 ? "This report has no status filter." : $"Status must be one of: {string.Join(", ", def.Info.Statuses)}."));
        if (q.GroupBy is { Length: > 0 } g && g is not ("day" or "week" or "month"))
            failures.Add(new ValidationFailure(nameof(ReportQuery.GroupBy), "groupBy must be day, week or month."));
        if (failures.Count > 0) throw new ValidationException(failures);

        return (def, new ReportContext(db, property, PropertyClock.Zone(property), businessDate, q, from, to));
    }

    public async Task<ReportResult> RunAsync(string name, RunReportQuery q, CancellationToken ct)
    {
        var (def, ctx) = await PrepareAsync(name, q, ct);
        var data = await def.BuildAsync(ctx, new ReportWindow(q, null), ct);
        var size = q.EffectivePageSize;
        return new ReportResult(def.Info, def.Columns,
            new PagedResponse<ReportRow>(data.Rows, data.TotalCount, q.EffectivePage, size, (int)Math.Ceiling(data.TotalCount / (double)size)),
            data.Totals, data.Notes ?? [], ctx.Property.CurrencyCode, ctx.From, ctx.To);
    }

    public async Task<ReportSheet> SheetAsync(string name, RunReportQuery q, CancellationToken ct)
    {
        var (def, ctx) = await PrepareAsync(name, q, ct);
        var data = await def.BuildAsync(ctx, new ReportWindow(q, ExportLimits.PdfRows), ct);
        return new ReportSheet(def.Info.Title, def.Columns, data.Rows, data.Totals, data.Notes ?? []);
    }

    public async Task<ReportFile> ExportAsync(string name, RunReportQuery q, ExportFormat format, CancellationToken ct)
    {
        var (def, ctx) = await PrepareAsync(name, q, ct);
        var data = await def.BuildAsync(ctx, new ReportWindow(q, ExportLimits.For(format)), ct);
        var stamp = $"{ctx.From:yyyyMMdd}" + (ctx.To != ctx.From ? $"-{ctx.To:yyyyMMdd}" : "");
        var file = $"{ctx.Property.Code.ToLowerInvariant()}-{def.Info.Name}-{stamp}";
        if (format == ExportFormat.Csv)
            return new ReportFile(file + ".csv", "text/csv; charset=utf-8", ReportCsv.Write(def.Columns, data.Rows, data.Totals));

        var doc = new ReportDocument(ctx.Property.Name, def.Info.Title, Header(def, ctx, q), ctx.Property.CurrencyCode,
            [new ReportSheet(def.Info.Title, def.Columns, data.Rows, data.Totals, data.Notes ?? [])]);
        return new ReportFile(file + ".pdf", "application/pdf", pdf.Render(doc));
    }

    public List<string> Header(ReportDefinition def, ReportContext ctx, RunReportQuery q)
    {
        var lines = new List<string>
        {
            def.Info.Filters.HasFlag(ReportFilters.Date) ? $"Date: {ctx.Date:yyyy-MM-dd}"
                : def.Info.Filters.HasFlag(ReportFilters.DateRange) ? $"Dates: {ctx.From:yyyy-MM-dd} to {ctx.To:yyyy-MM-dd}" : $"Business date: {ctx.BusinessDate:yyyy-MM-dd}",
        };
        if (q.Status is { Length: > 0 }) lines.Add($"Status: {q.Status}");
        if (q.GroupBy is { Length: > 0 }) lines.Add($"Grouped by: {q.GroupBy}");
        if (q.Term is { } t) lines.Add($"Search: {t}");
        lines.Add($"Generated by {user.UserName ?? "System"} at {Cell.Local(clock.UtcNow, ctx.Zone).Replace('T', ' ')} ({ctx.Property.TimeZoneId})");
        return lines;
    }
}

public sealed record GetReportCatalogQuery : IRequest<IReadOnlyList<ReportInfo>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Reports.Read;
}

internal sealed class GetReportCatalogQueryHandler(IPermissionService permissions) : IRequestHandler<GetReportCatalogQuery, IReadOnlyList<ReportInfo>>
{
    public async Task<IReadOnlyList<ReportInfo>> Handle(GetReportCatalogQuery request, CancellationToken cancellationToken)
    {
        var list = new List<ReportInfo>();
        foreach (var r in ReportCatalog.All)
            if (await permissions.HasPermissionAsync(r.Info.Permission, cancellationToken)) list.Add(r.Info);
        return list;
    }
}

public sealed record GetReportQuery(string Name, RunReportQuery Query) : IRequest<ReportResult>, IRequirePermission
{
    public string RequiredPermission => ReportCatalog.PermissionFor(Name);
}

/// <summary>The API endpoint also requires reports.export; this request carries the report's own permission.</summary>
public sealed record ExportReportQuery(string Name, RunReportQuery Query, ExportFormat Format) : IRequest<ReportFile>, IRequirePermission
{
    public string RequiredPermission => ReportCatalog.PermissionFor(Name);
}

internal sealed class ReportQueryHandlers(ReportRunner runner, IPermissionService permissions)
    : IRequestHandler<GetReportQuery, ReportResult>, IRequestHandler<ExportReportQuery, ReportFile>
{
    public Task<ReportResult> Handle(GetReportQuery request, CancellationToken cancellationToken) =>
        runner.RunAsync(request.Name, request.Query, cancellationToken);

    public async Task<ReportFile> Handle(ExportReportQuery request, CancellationToken cancellationToken)
    {
        if (!await permissions.HasPermissionAsync(Permissions.Reports.Export, cancellationToken))
            throw new ForbiddenAccessException(Permissions.Reports.Export);
        return await runner.ExportAsync(request.Name, request.Query, request.Format, cancellationToken);
    }
}

// ---------- Arrivals (6d) and departures (6e) ----------

internal sealed class StayListReport(StayListReport.Mode mode) : ReportDefinition
{
    public enum Mode { Arrivals, Departures }

    internal sealed record StayRow(string Confirmation, string? Last, string? First, DateOnly Arrival, DateOnly Departure, string RoomType, string? Room,
        string Plan, int Adults, int Children, R.ReservationStatus Status, R.GuaranteeType Guarantee, decimal Total, int Line);

    private static readonly SortMap<StayRow> Sort = new("date",
        SortMap<StayRow>.Key("date", r => r.Arrival).Then(r => r.Confirmation).Then(r => r.Line),
        SortMap<StayRow>.Key("confirmation", r => r.Confirmation),
        SortMap<StayRow>.Key("guest", r => r.Last).Then(r => r.First),
        SortMap<StayRow>.Key("room", r => r.Room),
        SortMap<StayRow>.Key("status", r => r.Status));


    public override ReportInfo Info => mode == Mode.Arrivals
        ? Info_(ReportNames.Arrivals, "Arrivals", "Front office", "Bookings arriving in the period (6d).", Permissions.Reports.Read,
            ReportFilters.DateRange | ReportFilters.RoomType | ReportFilters.Search | ReportFilters.Status, "Expected", "CheckedIn", "NoShow", "Cancelled", "All")
        : Info_(ReportNames.Departures, "Departures", "Front office", "Bookings departing in the period (6e).", Permissions.Reports.Read,
            ReportFilters.DateRange | ReportFilters.RoomType | ReportFilters.Search | ReportFilters.Status, "InHouse", "CheckedOut", "All");

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("confirmation", "Confirmation", K.Text, true), C("guest", "Guest", K.Text, true), C("date", mode == Mode.Arrivals ? "Arrival" : "Departure", K.Date, true), C("other", mode == Mode.Arrivals ? "Departure" : "Arrival", K.Date),
        C("nights", "Nights", K.Integer), C("roomType", "Type"), C("room", "Room", K.Text, true), C("plan", "Rate plan"), C("adults", "Adults", K.Integer),
        C("children", "Children", K.Integer), C("status", "Status", K.Text, true), C("guarantee", "Guarantee"), C("total", "Stay total", K.Money),
    ];

    public override Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var q = from l in db.ReservationRooms
                join r in db.Reservations on l.ReservationId equals r.Id
                join t in db.RoomTypes on l.RoomTypeId equals t.Id
                join p in db.RatePlans on l.RatePlanId equals p.Id
                join g in db.Guests on r.BookerGuestId equals g.Id
                join rm in db.Rooms on l.AssignedRoomId equals rm.Id into rmj
                from rm in rmj.DefaultIfEmpty()
                where !l.IsCancelled || r.Status == R.ReservationStatus.Cancelled
                select new { l, r, t, p, g, Room = rm == null ? null : rm.RoomNumber };
        q = mode == Mode.Arrivals
            ? q.Where(x => x.r.Arrival >= ctx.From && x.r.Arrival <= ctx.To)
            : q.Where(x => x.r.Departure >= ctx.From && x.r.Departure <= ctx.To);
        q = (mode, ctx.Status ?? (mode == Mode.Arrivals ? "Expected" : "All")) switch
        {
            (Mode.Arrivals, "Expected") => q.Where(x => x.r.Status == R.ReservationStatus.Confirmed || x.r.Status == R.ReservationStatus.CheckedIn
                                                         || x.r.Status == R.ReservationStatus.CheckedOut),
            (Mode.Arrivals, "CheckedIn") => q.Where(x => x.r.Status == R.ReservationStatus.CheckedIn || x.r.Status == R.ReservationStatus.CheckedOut),
            (Mode.Arrivals, "NoShow") => q.Where(x => x.r.Status == R.ReservationStatus.NoShow),
            (Mode.Arrivals, "Cancelled") => q.Where(x => x.r.Status == R.ReservationStatus.Cancelled),
            (Mode.Departures, "InHouse") => q.Where(x => x.r.Status == R.ReservationStatus.CheckedIn),
            (Mode.Departures, "CheckedOut") => q.Where(x => x.r.Status == R.ReservationStatus.CheckedOut),
            (Mode.Departures, _) => q.Where(x => x.r.Status == R.ReservationStatus.CheckedIn || x.r.Status == R.ReservationStatus.CheckedOut
                                                 || x.r.Status == R.ReservationStatus.Confirmed),
            _ => q,
        };
        if (ctx.Query.RoomTypeId is { } type) q = q.Where(x => x.l.RoomTypeId == type);
        if (ctx.Query.Term is { } term)
        {
            var lower = term.ToLower();
            q = q.Where(x => x.r.ConfirmationNumber.ToLower().Contains(lower) || x.g.LastName.ToLower().Contains(lower) || x.g.FirstName.ToLower().Contains(lower));
        }
        var rows = q.Select(x => new StayRow(x.r.ConfirmationNumber, x.g.LastName, x.g.FirstName, mode == Mode.Arrivals ? x.r.Arrival : x.r.Departure,
            mode == Mode.Arrivals ? x.r.Departure : x.r.Arrival, x.t.Code, x.Room, x.p.Code, x.l.Adults, x.l.Children, x.r.Status, x.r.Guarantee,
            x.l.Total.Amount, x.l.LineNumber));
        // StayRow.Arrival carries the list's own date (arrival or departure) so the "date" sort fits both lists.
        return PageAsync(rows, Sort, w, r =>
        {
            return Row(r.Confirmation, Guest(r.Last, r.First), Cell.Of(r.Arrival), Cell.Of(r.Departure), Cell.Of(Math.Abs(r.Departure.DayNumber - r.Arrival.DayNumber)),
                r.RoomType, r.Room, r.Plan, Cell.Of(r.Adults), Cell.Of(r.Children), r.Status.ToString(), r.Guarantee.ToString(), Cell.Of(r.Total));
        }, ct);
    }
}

// ---------- In house ----------

internal sealed class InHouseReport : ReportDefinition
{
    internal sealed record InHouseRow(string? Room, string Confirmation, string? Last, string? First, DateOnly Arrival, DateOnly Departure, int Adults,
        int Children, string Plan, decimal Rate);

    private static readonly SortMap<InHouseRow> Sort = new("room",
        SortMap<InHouseRow>.Key("room", r => r.Room).Then(r => r.Confirmation),
        SortMap<InHouseRow>.Key("guest", r => r.Last).Then(r => r.First),
        SortMap<InHouseRow>.Key("departure", r => r.Departure));

    public override ReportInfo Info => Info_(ReportNames.InHouse, "In-house guests", "Front office",
        "Rooms occupied on the night of the date (the business date by default).", Permissions.Reports.Read,
        ReportFilters.Date | ReportFilters.RoomType | ReportFilters.Search);

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("room", "Room", K.Text, true), C("confirmation", "Confirmation"), C("guest", "Guest", K.Text, true), C("arrival", "Arrival", K.Date),
        C("departure", "Departure", K.Date, true), C("adults", "Adults", K.Integer), C("children", "Children", K.Integer), C("plan", "Rate plan"),
        C("rate", "Night rate", K.Money),
    ];

    public override Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var day = ctx.Date;
        var current = day >= ctx.BusinessDate;
        var q = from n in db.ReservationNights
                join l in db.ReservationRooms on n.ReservationRoomId equals l.Id
                join r in db.Reservations on l.ReservationId equals r.Id
                join p in db.RatePlans on n.RatePlanId equals p.Id
                join g in db.Guests on r.BookerGuestId equals g.Id
                join rm in db.Rooms on l.AssignedRoomId equals rm.Id into rmj
                from rm in rmj.DefaultIfEmpty()
                where n.Date == day && !l.IsCancelled
                      && (r.Status == R.ReservationStatus.CheckedIn || (!current && r.Status == R.ReservationStatus.CheckedOut))
                select new { n, l, r, p, g, Room = rm == null ? null : rm.RoomNumber };
        if (ctx.Query.RoomTypeId is { } type) q = q.Where(x => x.n.RoomTypeId == type);
        if (ctx.Query.Term is { } term)
        {
            var lower = term.ToLower();
            q = q.Where(x => x.r.ConfirmationNumber.ToLower().Contains(lower) || x.g.LastName.ToLower().Contains(lower) || (x.Room != null && x.Room.Contains(lower)));
        }
        var rows = q.Select(x => new InHouseRow(x.Room, x.r.ConfirmationNumber, x.g.LastName, x.g.FirstName, x.r.Arrival, x.r.Departure, x.l.Adults,
            x.l.Children, x.p.Code, x.n.Price.Amount));
        var notes = current ? new List<string>() : ["A past date lists stays that were in house that night, including those checked out since."];
        return PageAsync(rows, Sort, w, r => Row(r.Room, r.Confirmation, Guest(r.Last, r.First), Cell.Of(r.Arrival), Cell.Of(r.Departure),
            Cell.Of(r.Adults), Cell.Of(r.Children), r.Plan, Cell.Of(r.Rate)), ct, notes: notes);
    }
}

// ---------- Extensions (6f) ----------

internal sealed class ExtensionsReport : ReportDefinition
{
    internal sealed record ExtensionRow(DateTime At, DateOnly BusinessDate, string Confirmation, string? Last, string? First, DateOnly? From, DateOnly? To,
        decimal? Amount, string? User, string Reason);

    private static readonly SortMap<ExtensionRow> Sort = new("at",
        SortMap<ExtensionRow>.Key("at", r => r.At),
        SortMap<ExtensionRow>.Key("confirmation", r => r.Confirmation),
        SortMap<ExtensionRow>.Key("amount", r => r.Amount));

    public override ReportInfo Info => Info_(ReportNames.Extensions, "Extensions", "Front office", "Stays extended in the period, with who and why (6f).",
        Permissions.Reports.Read, ReportFilters.DateRange | ReportFilters.Search);

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate.AddDays(-6), businessDate);

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("at", "When", K.DateTime, true), C("businessDate", "Business date", K.Date), C("confirmation", "Confirmation", K.Text, true), C("guest", "Guest"),
        C("from", "Old departure", K.Date), C("to", "New departure", K.Date), C("nights", "Extra nights", K.Integer), C("amount", "Amount", K.Money, true),
        C("user", "By"), C("reason", "Reason"),
    ];

    public override Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var q = from s in db.StayChanges
                join r in db.Reservations on s.ReservationId equals r.Id
                join g in db.Guests on r.BookerGuestId equals g.Id
                join u in db.Users on s.UserId equals (Guid?)u.Id into uj
                from u in uj.DefaultIfEmpty()
                where s.Kind == H.StayChangeKind.Extend && s.BusinessDate >= ctx.From && s.BusinessDate <= ctx.To
                select new { s, r, g, User = u == null ? null : u.UserName };
        if (ctx.Query.Term is { } term)
        {
            var lower = term.ToLower();
            q = q.Where(x => x.r.ConfirmationNumber.ToLower().Contains(lower) || x.g.LastName.ToLower().Contains(lower));
        }
        var rows = q.Select(x => new ExtensionRow(x.s.AtUtc, x.s.BusinessDate, x.r.ConfirmationNumber, x.g.LastName, x.g.FirstName, x.s.FromDate, x.s.ToDate,
            x.s.Amount, x.User, x.s.Reason));
        return PageAsync(rows, Sort, w, r => Row(Cell.Local(r.At, ctx.Zone), Cell.Of(r.BusinessDate), r.Confirmation, Guest(r.Last, r.First), Cell.Of(r.From),
            Cell.Of(r.To), r.From is { } f && r.To is { } t ? Cell.Of(t.DayNumber - f.DayNumber) : null, Cell.Of(r.Amount), r.User ?? "System", r.Reason), ct);
    }
}

// ---------- No-shows and cancellations ----------

internal sealed class NoShowsReport : ReportDefinition
{
    internal sealed record NoShowRow(DateOnly Arrival, string Confirmation, string? Last, string? First, int Nights, R.GuaranteeType Guarantee, decimal? Penalty,
        string? Reason);

    private static readonly SortMap<NoShowRow> Sort = new("arrival",
        SortMap<NoShowRow>.Key("arrival", r => r.Arrival).Then(r => r.Confirmation),
        SortMap<NoShowRow>.Key("confirmation", r => r.Confirmation),
        SortMap<NoShowRow>.Key("penalty", r => r.Penalty));

    public override ReportInfo Info => Info_(ReportNames.NoShows, "No-shows", "Front office", "Bookings marked as no-show, by arrival date.",
        Permissions.Reports.Read, ReportFilters.DateRange | ReportFilters.Search);

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate.AddDays(-6), businessDate);

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("arrival", "Arrival", K.Date, true), C("confirmation", "Confirmation", K.Text, true), C("guest", "Guest"), C("nights", "Nights", K.Integer),
        C("guarantee", "Guarantee"), C("penalty", "Penalty", K.Money, true), C("reason", "Reason"),
    ];

    public override Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var q = from r in db.Reservations
                join g in db.Guests on r.BookerGuestId equals g.Id
                where r.Status == R.ReservationStatus.NoShow && r.Arrival >= ctx.From && r.Arrival <= ctx.To
                select new { r, g };
        if (ctx.Query.Term is { } term)
        {
            var lower = term.ToLower();
            q = q.Where(x => x.r.ConfirmationNumber.ToLower().Contains(lower) || x.g.LastName.ToLower().Contains(lower));
        }
        var rows = q.Select(x => new NoShowRow(x.r.Arrival, x.r.ConfirmationNumber, x.g.LastName, x.g.FirstName, x.r.Departure.DayNumber - x.r.Arrival.DayNumber,
            x.r.Guarantee, x.r.PenaltyAmount, x.r.StatusReason));
        return PageAsync(rows, Sort, w, r => Row(Cell.Of(r.Arrival), r.Confirmation, Guest(r.Last, r.First), Cell.Of(r.Nights), r.Guarantee.ToString(),
            Cell.Of(r.Penalty), r.Reason), ct);
    }
}

internal sealed class CancellationsReport : ReportDefinition
{
    internal sealed record CancelRow(DateTime At, string Confirmation, string? Last, string? First, DateOnly Arrival, int Nights, decimal? Penalty, string Reason,
        string? User);

    private static readonly SortMap<CancelRow> Sort = new("at",
        SortMap<CancelRow>.Key("at", r => r.At),
        SortMap<CancelRow>.Key("arrival", r => r.Arrival),
        SortMap<CancelRow>.Key("confirmation", r => r.Confirmation));

    public override ReportInfo Info => Info_(ReportNames.Cancellations, "Cancellations", "Front office",
        "Bookings cancelled in the period (property-local dates), with penalty, reason and user.", Permissions.Reports.Read,
        ReportFilters.DateRange | ReportFilters.Search);

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate.AddDays(-6), businessDate);

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("at", "Cancelled", K.DateTime, true), C("confirmation", "Confirmation", K.Text, true), C("guest", "Guest"), C("arrival", "Arrival", K.Date, true),
        C("nights", "Nights", K.Integer), C("penalty", "Penalty", K.Money), C("reason", "Reason"), C("user", "By"),
    ];

    public override Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var (start, end) = ctx.UtcWindow;
        var q = from s in db.ReservationStatusChanges
                join r in db.Reservations on s.ReservationId equals r.Id
                join g in db.Guests on r.BookerGuestId equals g.Id
                join u in db.Users on s.CreatedBy equals (Guid?)u.Id into uj
                from u in uj.DefaultIfEmpty()
                where s.ToStatus == R.ReservationStatus.Cancelled && s.CreatedAtUtc >= start && s.CreatedAtUtc < end
                select new { s, r, g, User = u == null ? null : u.UserName };
        if (ctx.Query.Term is { } term)
        {
            var lower = term.ToLower();
            q = q.Where(x => x.r.ConfirmationNumber.ToLower().Contains(lower) || x.g.LastName.ToLower().Contains(lower));
        }
        var rows = q.Select(x => new CancelRow(x.s.CreatedAtUtc, x.r.ConfirmationNumber, x.g.LastName, x.g.FirstName, x.r.Arrival,
            x.r.Departure.DayNumber - x.r.Arrival.DayNumber, x.r.PenaltyAmount, x.s.Reason, x.User));
        return PageAsync(rows, Sort, w, r => Row(Cell.Local(r.At, ctx.Zone), r.Confirmation, Guest(r.Last, r.First), Cell.Of(r.Arrival), Cell.Of(r.Nights),
            Cell.Of(r.Penalty), r.Reason, r.User ?? "System"), ct);
    }
}

// ---------- Group pickup ----------

internal sealed class GroupPickupReport : ReportDefinition
{
    internal sealed record PickupRow(string Group, string GroupName, DateOnly Date, string RoomType, int Blocked, int PickedUp, DateOnly CutOff);

    private static readonly SortMap<PickupRow> Sort = new("group",
        SortMap<PickupRow>.Key("group", r => r.Group).Then(r => r.Date).Then(r => r.RoomType),
        SortMap<PickupRow>.Key("date", r => r.Date).Then(r => r.Group).Then(r => r.RoomType));

    public override ReportInfo Info => Info_(ReportNames.GroupPickup, "Group pickup", "Sales",
        "Rooms blocked and picked up per group, night and room type.", Permissions.Reports.Read, ReportFilters.DateRange | ReportFilters.Search);

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate, businessDate.AddDays(30));

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("group", "Group", K.Text, true), C("name", "Name"), C("date", "Night", K.Date, true), C("roomType", "Type"), C("blocked", "Blocked", K.Integer),
        C("pickedUp", "Picked up", K.Integer), C("available", "Still blocked", K.Integer), C("pickup", "Pickup", K.Percent), C("cutOff", "Cut-off", K.Date),
    ];

    public override Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var q = from b in db.GroupBlocks
                join g in db.Groups on b.GroupId equals g.Id
                join t in db.RoomTypes on b.RoomTypeId equals t.Id
                where b.Date >= ctx.From && b.Date <= ctx.To
                select new PickupRow(g.Code, g.Name, b.Date, t.Code, b.Rooms,
                    (from n in db.ReservationNights
                     join l in db.ReservationRooms on n.ReservationRoomId equals l.Id
                     join r in db.Reservations on l.ReservationId equals r.Id
                     where r.GroupId == g.Id && n.Date == b.Date && n.RoomTypeId == b.RoomTypeId && !l.IsCancelled
                           && r.Status != R.ReservationStatus.Cancelled && r.Status != R.ReservationStatus.NoShow
                     select n.ReservationRoomId).Count(),
                    g.CutOffDate);
        if (ctx.Query.Term is { } term)
        {
            var lower = term.ToLower();
            q = q.Where(x => x.Group.ToLower().Contains(lower) || x.GroupName.ToLower().Contains(lower));
        }
        return PageAsync(q, Sort, w, r => Row(r.Group, r.GroupName, Cell.Of(r.Date), r.RoomType, Cell.Of(r.Blocked), Cell.Of(r.PickedUp),
            Cell.Of(Math.Max(0, r.Blocked - r.PickedUp)), Cell.Of(D.Kpi.Percent(r.PickedUp, r.Blocked)), Cell.Of(r.CutOff)), ct);
    }
}

// ---------- Waitlist and lost demand ----------

internal sealed class WaitlistReport : ReportDefinition
{
    internal sealed record WaitRow(DateOnly RequestedOn, string Contact, DateOnly Arrival, DateOnly Departure, string RoomType, int Rooms, int Adults,
        R.WaitlistStatus Status);

    private static readonly SortMap<WaitRow> Sort = new("arrival",
        SortMap<WaitRow>.Key("arrival", r => r.Arrival).Then(r => r.RequestedOn),
        SortMap<WaitRow>.Key("requestedOn", r => r.RequestedOn),
        SortMap<WaitRow>.Key("status", r => r.Status));

    public override ReportInfo Info => Info_(ReportNames.Waitlist, "Waitlist", "Sales", "Waitlist requests arriving in the period.",
        Permissions.Reports.Read, ReportFilters.DateRange | ReportFilters.Status, "Waiting", "Available", "Booked", "Expired", "Cancelled");

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate, businessDate.AddDays(30));

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("requestedOn", "Requested", K.Date, true), C("contact", "Contact"), C("arrival", "Arrival", K.Date, true), C("departure", "Departure", K.Date),
        C("roomType", "Type"), C("rooms", "Rooms", K.Integer), C("adults", "Adults", K.Integer), C("status", "Status", K.Text, true),
    ];

    public override Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var q = from e in db.WaitlistEntries
                join t in db.RoomTypes on e.RoomTypeId equals t.Id
                where e.Arrival >= ctx.From && e.Arrival <= ctx.To
                select new { e, t.Code };
        if (ctx.Status is { } s && Enum.TryParse<R.WaitlistStatus>(s, true, out var st)) q = q.Where(x => x.e.Status == st);
        var rows = q.Select(x => new WaitRow(x.e.RequestedOn, x.e.ContactName, x.e.Arrival, x.e.Departure, x.Code, x.e.Rooms, x.e.Adults, x.e.Status));
        return PageAsync(rows, Sort, w, r => Row(Cell.Of(r.RequestedOn), r.Contact, Cell.Of(r.Arrival), Cell.Of(r.Departure), r.RoomType, Cell.Of(r.Rooms),
            Cell.Of(r.Adults), r.Status.ToString()), ct);
    }
}

internal sealed class LostDemandReport : ReportDefinition
{
    internal sealed record LostRow(DateOnly RecordedOn, R.LostDemandKind Kind, R.LostDemandReason Reason, DateOnly Arrival, DateOnly Departure, string? RoomType,
        int Rooms, decimal? Quoted, string? Contact);

    private static readonly SortMap<LostRow> Sort = new("recordedOn",
        SortMap<LostRow>.Key("recordedOn", r => r.RecordedOn).Then(r => r.Arrival),
        SortMap<LostRow>.Key("arrival", r => r.Arrival),
        SortMap<LostRow>.Key("reason", r => r.Reason));

    public override ReportInfo Info => Info_(ReportNames.LostDemand, "Lost business", "Sales", "Turnaways and denials recorded in the period, by reason.",
        Permissions.Reports.Read, ReportFilters.DateRange);

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate.AddDays(-29), businessDate);

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("recordedOn", "Recorded", K.Date, true), C("kind", "Kind"), C("reason", "Reason", K.Text, true), C("arrival", "Arrival", K.Date, true),
        C("departure", "Departure", K.Date), C("roomType", "Type"), C("rooms", "Rooms", K.Integer), C("quoted", "Quoted", K.Money), C("contact", "Contact"),
    ];

    public override Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var q = from e in db.LostDemand
                join t in db.RoomTypes on e.RoomTypeId equals t.Id into tj
                from t in tj.DefaultIfEmpty()
                where e.RecordedOn >= ctx.From && e.RecordedOn <= ctx.To
                select new LostRow(e.RecordedOn, e.Kind, e.Reason, e.Arrival, e.Departure, t == null ? null : t.Code, e.Rooms, e.QuotedTotal, e.ContactName);
        return PageAsync(q, Sort, w, r => Row(Cell.Of(r.RecordedOn), r.Kind.ToString(), r.Reason.ToString(), Cell.Of(r.Arrival), Cell.Of(r.Departure), r.RoomType,
            Cell.Of(r.Rooms), Cell.Of(r.Quoted), r.Contact), ct);
    }
}

// ---------- Revenue by segment (closed days) ----------

internal sealed class SegmentRevenueReport(string name, string title, D.StatisticsDimension dimension) : ReportDefinition
{
    internal sealed record SegmentRow(string Label, int RoomsSold, decimal Revenue);

    private static readonly SortMap<SegmentRow> Sort = new("revenue",
        SortMap<SegmentRow>.Key("revenue", r => -r.Revenue).Then(r => r.Label),
        SortMap<SegmentRow>.Key("label", r => r.Label),
        SortMap<SegmentRow>.Key("roomsSold", r => r.RoomsSold));

    public override ReportInfo Info => Info_(name, title, "Revenue",
        "Rooms sold and room revenue over closed business dates (from the night audit statistics).", Permissions.Reports.Financial, ReportFilters.DateRange);

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) =>
        (new DateOnly(businessDate.AddDays(-1).Year, businessDate.AddDays(-1).Month, 1), businessDate.AddDays(-1));

    public override int MaxDays => 732;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("label", "Name", K.Text, true), C("roomsSold", "Rooms sold", K.Integer, true), C("revenue", "Room revenue", K.Money, true), C("adr", "ADR", K.Money),
        C("share", "Revenue share", K.Percent),
    ];

    public override async Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var q = db.DailySegmentStatistics.Where(s => s.Dimension == dimension && s.BusinessDate >= ctx.From && s.BusinessDate <= ctx.To)
            .GroupBy(s => s.Label).Select(g => new SegmentRow(g.Key, g.Sum(x => x.RoomsSold), g.Sum(x => x.RoomRevenue)));
        var totalRevenue = await db.DailySegmentStatistics.Where(s => s.Dimension == dimension && s.BusinessDate >= ctx.From && s.BusinessDate <= ctx.To)
            .SumAsync(s => (decimal?)s.RoomRevenue, ct) ?? 0m;
        var totalSold = await db.DailySegmentStatistics.Where(s => s.Dimension == dimension && s.BusinessDate >= ctx.From && s.BusinessDate <= ctx.To)
            .SumAsync(s => (int?)s.RoomsSold, ct) ?? 0;
        var totals = Row("Total", Cell.Of(totalSold), Cell.Of(totalRevenue), Cell.Of(D.Kpi.Divide(totalRevenue, totalSold)), totalRevenue == 0m ? null : "100.00");
        return await PageAsync(q, Sort, w, r => Row(r.Label, Cell.Of(r.RoomsSold), Cell.Of(r.Revenue), Cell.Of(D.Kpi.Divide(r.Revenue, r.RoomsSold)),
            totalRevenue == 0m ? null : Cell.Of(D.Kpi.Percent(r.Revenue, totalRevenue))), ct, totals,
            ["Closed business dates only (approved default 12). Complimentary and house-use rooms are not counted as sold."]);
    }
}

// ---------- Revenue summary by transaction code (6h) ----------

internal sealed class RevenueSummaryReport : ReportDefinition
{
    internal sealed record CodeRow(string Code, string Description, string Category, decimal Debit, decimal Credit, decimal Net, int Entries);

    private static readonly SortMap<CodeRow> Sort = new("code",
        SortMap<CodeRow>.Key("code", r => r.Code),
        SortMap<CodeRow>.Key("category", r => r.Category).Then(r => r.Code),
        SortMap<CodeRow>.Key("net", r => r.Net));

    public override ReportInfo Info => Info_(ReportNames.RevenueSummary, "Revenue summary", "Revenue",
        "Closed days' postings by transaction code (the end-of-day revenue summary).", Permissions.Reports.Financial, ReportFilters.DateRange);

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate.AddDays(-1), businessDate.AddDays(-1));

    public override int MaxDays => 732;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("code", "Code", K.Text, true), C("description", "Description"), C("category", "Category", K.Text, true), C("debit", "Debit", K.Money),
        C("credit", "Credit", K.Money), C("net", "Net", K.Money, true), C("entries", "Entries", K.Integer),
    ];

    public override async Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var range = ctx.Db.DailyRevenueSummaries.Where(s => s.BusinessDate >= ctx.From && s.BusinessDate <= ctx.To);
        var q = range.GroupBy(s => new { s.Code, s.Description, s.Category })
            .Select(g => new CodeRow(g.Key.Code, g.Key.Description, g.Key.Category, g.Sum(x => x.Debit), g.Sum(x => x.Credit), g.Sum(x => x.Net), g.Sum(x => x.Entries)));
        var debit = await range.SumAsync(s => (decimal?)s.Debit, ct) ?? 0m;
        var credit = await range.SumAsync(s => (decimal?)s.Credit, ct) ?? 0m;
        var totals = Row("Total", null, null, Cell.Of(debit), Cell.Of(credit), Cell.Of(debit - credit), null);
        return await PageAsync(q, Sort, w, r => Row(r.Code, r.Description, r.Category, Cell.Of(r.Debit), Cell.Of(r.Credit), Cell.Of(r.Net), Cell.Of(r.Entries)),
            ct, totals);
    }
}

// ---------- Manager's flash and KPI table (plan section 4) ----------

internal sealed class ManagerFlashReport : ReportDefinition
{
    internal sealed record FlashRow(int Order, string Metric, K Kind, string? Day, string? DayLy, string? Mtd, string? MtdLy, string? Ytd, string? YtdLy);

    private static readonly SortMap<FlashRow> Sort = new("order", SortMap<FlashRow>.Key("order", r => r.Order));

    public override ReportInfo Info => Info_(ReportNames.ManagerFlash, "Manager's flash", "Revenue",
        "Statistics and KPIs for a closed day, month to date and year to date, against last year.", Permissions.Reports.Financial, ReportFilters.Date);

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate.AddDays(-1), businessDate.AddDays(-1));

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("metric", "Metric"), C("day", "Day", K.Decimal), C("dayLy", "Day last year", K.Decimal), C("mtd", "Month to date", K.Decimal),
        C("mtdLy", "MTD last year", K.Decimal), C("ytd", "Year to date", K.Decimal), C("ytdLy", "YTD last year", K.Decimal),
    ];

    public override async Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var day = ctx.Date;
        var yearStart = new DateOnly(day.Year, 1, 1);
        var monthStart = new DateOnly(day.Year, day.Month, 1);
        var stats = await ctx.Db.DailyStatistics.AsNoTracking()
            .Where(s => (s.BusinessDate >= yearStart && s.BusinessDate <= day) || (s.BusinessDate >= D.Kpi.Comparable(yearStart) && s.BusinessDate <= D.Kpi.Comparable(day)))
            .ToListAsync(ct);
        var byDate = stats.ToDictionary(s => s.BusinessDate);

        IEnumerable<D.DailyStatistics> In(DateOnly from, DateOnly to) => KpiCalculator.Range(from, to).Where(byDate.ContainsKey).Select(d => byDate[d]);
        var periods = new[]
        {
            In(day, day).ToList(), In(D.Kpi.Comparable(day), D.Kpi.Comparable(day)).ToList(),
            In(monthStart, day).ToList(), In(D.Kpi.Comparable(monthStart), D.Kpi.Comparable(day)).ToList(),
            In(yearStart, day).ToList(), In(D.Kpi.Comparable(yearStart), D.Kpi.Comparable(day)).ToList(),
        };
        var totals = periods.Select(p => D.Kpi.Sum(p.Select(KpiCalculator.Totals))).ToArray();

        var rows = new List<FlashRow>();
        void Add(string metric, K kind, Func<int, string?> value) =>
            rows.Add(new FlashRow(rows.Count, metric, kind, value(0), value(1), value(2), value(3), value(4), value(5)));
        string? Sum(int i, Func<D.DailyStatistics, int> f) => periods[i].Count == 0 ? null : Cell.Of(periods[i].Sum(f));
        string? SumM(int i, Func<D.DailyStatistics, decimal> f) => periods[i].Count == 0 ? null : Cell.Of(periods[i].Sum(f));
        string? Kpi(int i, Func<D.KpiTotals, decimal> f) => periods[i].Count == 0 ? null : Cell.Of(f(totals[i]));

        Add("Closed days", K.Integer, i => Cell.Of(periods[i].Count));
        Add("Rooms available", K.Integer, i => Sum(i, s => s.AvailableRooms));
        Add("Out of order", K.Integer, i => Sum(i, s => s.OutOfOrderRooms));
        Add("Rooms occupied", K.Integer, i => Sum(i, s => s.OccupiedRooms));
        Add("Complimentary", K.Integer, i => Sum(i, s => s.CompRooms));
        Add("House use", K.Integer, i => Sum(i, s => s.HouseUseRooms));
        Add("Rooms sold", K.Integer, i => Sum(i, s => s.RoomsSold));
        Add("Occupancy %", K.Percent, i => Kpi(i, t => t.Occupancy));
        Add("Occupancy incl. comp %", K.Percent, i => Kpi(i, t => t.OccupancyInclComp));
        Add("ADR", K.Money, i => Kpi(i, t => t.Adr));
        Add("RevPAR", K.Money, i => Kpi(i, t => t.RevPar));
        Add("Room revenue", K.Money, i => SumM(i, s => s.RoomRevenue));
        Add("Total revenue", K.Money, i => SumM(i, s => s.TotalRevenue));
        Add("Arrivals", K.Integer, i => Sum(i, s => s.Arrivals));
        Add("Walk-ins", K.Integer, i => Sum(i, s => s.WalkIns));
        Add("Departures", K.Integer, i => Sum(i, s => s.Departures));
        Add("No-shows", K.Integer, i => Sum(i, s => s.NoShows));
        Add("Cancellations", K.Integer, i => Sum(i, s => s.Cancellations));
        Add("Guests (adults + children)", K.Integer, i => Sum(i, s => s.Adults + s.Children));

        var notes = new List<string>
        {
            ctx.Property.OccupancyExcludesOutOfOrder ? "Rooms available exclude out-of-order rooms." : "Rooms available include out-of-order rooms.",
            "Last year = the same dates minus 364 days (same weekdays).",
        };
        if (periods[0].Count == 0) notes.Insert(0, $"{day:yyyy-MM-dd} has not been closed by the night audit yet.");
        return PageInMemory(rows, Sort, w, r => Row(r.Metric, r.Day, r.DayLy, r.Mtd, r.MtdLy, r.Ytd, r.YtdLy), notes: notes);
    }
}

internal sealed class KpiTableReport : ReportDefinition
{
    internal sealed record KpiRow(DateOnly From, KpiPoint Point);

    private static readonly SortMap<KpiRow> Sort = new("period", SortMap<KpiRow>.Key("period", r => r.From));

    public override ReportInfo Info => Info_(ReportNames.Kpis, "Occupancy, ADR and RevPAR", "Revenue",
        "KPIs over closed business dates by day, week or month, against the same dates last year (6a–6c).", Permissions.Reports.Financial,
        ReportFilters.DateRange | ReportFilters.GroupBy);

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate.AddDays(-30), businessDate.AddDays(-1));

    public override int MaxDays => KpiCalculator.MaxDays;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("period", "Period", K.Text, true), C("days", "Closed days", K.Integer), C("available", "Rooms available", K.Integer), C("sold", "Rooms sold", K.Integer),
        C("occupancy", "Occupancy", K.Percent), C("adr", "ADR", K.Money), C("revpar", "RevPAR", K.Money), C("revenue", "Room revenue", K.Money),
        C("occupancyLy", "Occupancy LY", K.Percent), C("adrLy", "ADR LY", K.Money), C("revparLy", "RevPAR LY", K.Money), C("revparVar", "RevPAR var. %", K.Percent),
    ];

    public override async Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var report = await new KpiCalculator(ctx.Db).ReportAsync(ctx.Property, ctx.From, ctx.To, ctx.Query.GroupBy ?? "day", true, ct);
        ReportRow Map(KpiPoint p) => Row(p.Label, Cell.Of(p.ClosedDays), Cell.Of(p.Current.RoomsAvailable), Cell.Of(p.Current.RoomsSold), Cell.Of(p.Current.Occupancy),
            Cell.Of(p.Current.Adr), Cell.Of(p.Current.RevPar), Cell.Of(p.Current.RoomRevenue), Cell.Of(p.Comparable?.Occupancy), Cell.Of(p.Comparable?.Adr),
            Cell.Of(p.Comparable?.RevPar), Cell.Of(p.Variance?.RevParPercent));
        var notes = new List<string>
        {
            "Occupancy = rooms sold ÷ rooms available; ADR = room revenue ÷ rooms sold; RevPAR = room revenue ÷ rooms available. Sums first, then divided.",
            report.OccupancyExcludesOutOfOrder ? "Rooms available exclude out-of-order rooms." : "Rooms available include out-of-order rooms.",
        };
        return PageInMemory(report.Points.Select(p => new KpiRow(p.From, p)).ToList(), Sort, w, r => Map(r.Point), Map(report.Total), notes);
    }
}

// ---------- Audit runs ----------

internal sealed class AuditRunsReport : ReportDefinition
{
    internal sealed record RunRow(DateOnly Date, D.AuditTrigger Trigger, D.AuditRunStatus Status, string? User, DateTime Started, DateTime? Finished, string? Reason);

    private static readonly SortMap<RunRow> Sort = new("date",
        SortMap<RunRow>.Key("date", r => r.Date).Then(r => r.Started),
        SortMap<RunRow>.Key("status", r => r.Status));

    public override ReportInfo Info => Info_(ReportNames.AuditRuns, "Night audit runs", "Audit", "Audit runs with their trigger, result and override reason.",
        Permissions.Reports.Financial, ReportFilters.DateRange);

    public override (DateOnly From, DateOnly To) DefaultRange(DateOnly businessDate) => (businessDate.AddDays(-30), businessDate);

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        C("date", "Business date", K.Date, true), C("trigger", "Trigger"), C("status", "Status", K.Text, true), C("user", "Started by"),
        C("started", "Started", K.DateTime), C("finished", "Finished", K.DateTime), C("reason", "Override reason"),
    ];

    public override Task<ReportData> BuildAsync(ReportContext ctx, ReportWindow w, CancellationToken ct)
    {
        var db = ctx.Db;
        var q = from r in db.AuditRuns
                join u in db.Users on r.StartedBy equals (Guid?)u.Id into uj
                from u in uj.DefaultIfEmpty()
                where r.BusinessDate >= ctx.From && r.BusinessDate <= ctx.To
                select new RunRow(r.BusinessDate, r.Trigger, r.Status, u == null ? null : u.UserName, r.StartedAtUtc, r.FinishedAtUtc, r.OverrideReason);
        return PageAsync(q, Sort, w, r => Row(Cell.Of(r.Date), r.Trigger.ToString(), r.Status.ToString(), r.User ?? "System (scheduled)",
            Cell.Local(r.Started, ctx.Zone), Cell.Local(r.Finished, ctx.Zone), r.Reason), ct);
    }
}
