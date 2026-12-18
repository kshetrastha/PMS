using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Common;
using Pms.Contracts.Reporting;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Reports.Models;

// View models for the Reports area (Phase 8): dashboard, night audit wizard, reports centre and shifts. Figures arrive computed by the API;
// these only format them.

internal static class RptFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string Date(DateOnly d) => d.ToString("ddd d MMM yyyy", Inv);
    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", Inv);
    public static string Iso(DateTime d) => d.ToString("yyyy-MM-ddTHH:mm:ssZ", Inv);
    public static string Utc(DateTime d) => d.ToString("d MMM HH:mm 'UTC'", Inv);
    public static string Money(decimal v) => v.ToString("N2", Inv);
    public static string Percent(decimal v) => v.ToString("0.00", Inv) + " %";
    public static string Signed(decimal v) => (v > 0 ? "+" : "") + v.ToString("N2", Inv);
    public static string? SignedPercent(decimal? v) => v is null ? null : (v > 0 ? "+" : "") + v.Value.ToString("0.0", Inv) + " %";

    /// <summary>Report cells arrive as invariant strings (dates ISO, date-times property-local "yyyy-MM-ddTHH:mm"); this formats them for display.</summary>
    public static string Cell(string? value, ReportColumnKind kind)
    {
        if (string.IsNullOrEmpty(value)) return "";
        switch (kind)
        {
            case ReportColumnKind.Decimal when !value.Contains('.') && long.TryParse(value, NumberStyles.Integer, Inv, out var whole): return whole.ToString("N0", Inv);
            case ReportColumnKind.Money or ReportColumnKind.Decimal when decimal.TryParse(value, NumberStyles.Number, Inv, out var m): return m.ToString("N2", Inv);
            case ReportColumnKind.Percent when decimal.TryParse(value, NumberStyles.Number, Inv, out var p): return p.ToString("0.00", Inv) + " %";
            case ReportColumnKind.Integer when long.TryParse(value, NumberStyles.Integer, Inv, out var i): return i.ToString("N0", Inv);
            case ReportColumnKind.Date when DateOnly.TryParseExact(value, "yyyy-MM-dd", Inv, DateTimeStyles.None, out var d): return d.ToString("d MMM yyyy", Inv);
            case ReportColumnKind.DateTime when DateTime.TryParseExact(value, "yyyy-MM-ddTHH:mm", Inv, DateTimeStyles.None, out var t): return t.ToString("d MMM yyyy HH:mm", Inv);
            default: return value;
        }
    }

    public static bool IsNumber(ReportColumnKind kind) => kind is ReportColumnKind.Money or ReportColumnKind.Decimal or ReportColumnKind.Percent or ReportColumnKind.Integer;

    public static string StatusClass(AuditRunStatus s) => s switch
    {
        AuditRunStatus.Completed => "text-bg-success",
        AuditRunStatus.Failed => "text-bg-danger",
        AuditRunStatus.WaitingForOverride => "text-bg-warning",
        AuditRunStatus.Running => "text-bg-primary",
        _ => "text-bg-secondary",
    };

    public static string StepIcon(AuditStepStatus s) => s switch
    {
        AuditStepStatus.Completed => "bi-check-circle-fill text-success",
        AuditStepStatus.Failed => "bi-x-circle-fill text-danger",
        AuditStepStatus.Running => "bi-arrow-repeat text-primary",
        AuditStepStatus.Skipped => "bi-dash-circle text-body-secondary",
        _ => "bi-circle text-body-secondary",
    };

    public static string Status(AuditRunStatus s) => s == AuditRunStatus.WaitingForOverride ? "Waiting for override" : s.ToString();
    public static string Shift(ShiftStatus s) => s == ShiftStatus.SignedOff ? "Signed off" : s.ToString();
    public static string ShiftKindText(ShiftKind k) => k == ShiftKind.FrontDesk ? "Front desk" : "Cashier";
}

// ---------- Dashboard ----------

public sealed record KpiTileViewModel(string Label, string Value, string? Comparable, string? Variance, bool? Up);

public sealed record KpiPeriodViewModel(string Title, string Range, int ClosedDays, IReadOnlyList<KpiTileViewModel> Tiles)
{
    public static KpiPeriodViewModel From(string title, KpiPoint p)
    {
        var c = p.Comparable;
        var v = p.Variance;
        KpiTileViewModel Tile(string label, string value, string? ly, decimal? pct) =>
            new(label, value, ly is null ? null : $"LY {ly}", RptFormat.SignedPercent(pct), pct is null or 0 ? null : pct > 0);
        return new KpiPeriodViewModel(title, p.From == p.To ? RptFormat.Date(p.From) : $"{RptFormat.Date(p.From)} – {RptFormat.Date(p.To)}", p.ClosedDays,
        [
            Tile("Occupancy", RptFormat.Percent(p.Current.Occupancy), c is null ? null : RptFormat.Percent(c.Occupancy), v?.OccupancyPercent),
            Tile("ADR", RptFormat.Money(p.Current.Adr), c is null ? null : RptFormat.Money(c.Adr), v?.AdrPercent),
            Tile("RevPAR", RptFormat.Money(p.Current.RevPar), c is null ? null : RptFormat.Money(c.RevPar), v?.RevParPercent),
            Tile("Rooms sold", p.Current.RoomsSold.ToString("N0", CultureInfo.InvariantCulture), c?.RoomsSold.ToString("N0", CultureInfo.InvariantCulture), null),
            Tile("Room revenue", RptFormat.Money(p.Current.RoomRevenue), c is null ? null : RptFormat.Money(c.RoomRevenue), null),
        ]);
    }
}

public sealed class KpiDashboardViewModel
{
    public required DateOnly BusinessDate { get; init; }
    public required string CurrencyCode { get; init; }
    public required bool ExcludesOutOfOrder { get; init; }
    public KpiPeriodViewModel? LastDay { get; init; }
    public required KpiPeriodViewModel MonthToDate { get; init; }
    public required KpiPeriodViewModel YearToDate { get; init; }
    public required string OnTheBooksToday { get; init; }
    /// <summary>Chart data as JSON for dashboard.js (passed in a data-* attribute, no inline script).</summary>
    public required string TrendJson { get; init; }
    public required string ForecastJson { get; init; }
    public bool CanRunAudit { get; init; }

    public static KpiDashboardViewModel From(KpiDashboard d, bool canRunAudit) => new()
    {
        BusinessDate = d.BusinessDate,
        CurrencyCode = d.CurrencyCode,
        ExcludesOutOfOrder = d.OccupancyExcludesOutOfOrder,
        LastDay = d.LastClosedDay is null ? null : KpiPeriodViewModel.From("Last closed day", d.LastClosedDay),
        MonthToDate = KpiPeriodViewModel.From("Month to date", d.MonthToDate),
        YearToDate = KpiPeriodViewModel.From("Year to date", d.YearToDate),
        OnTheBooksToday = $"{d.OnTheBooksToday.RoomsSold} of {d.OnTheBooksToday.RoomsAvailable} rooms ({RptFormat.Percent(d.OnTheBooksToday.Occupancy)})",
        TrendJson = JsonSerializer.Serialize(new
        {
            labels = d.Last30Days.Select(p => p.From.ToString("d MMM", CultureInfo.InvariantCulture)),
            occupancy = d.Last30Days.Select(p => p.ClosedDays > 0 ? p.Current.Occupancy : (decimal?)null),
            occupancyLy = d.Last30Days.Select(p => p.Comparable?.Occupancy),
            adr = d.Last30Days.Select(p => p.ClosedDays > 0 ? p.Current.Adr : (decimal?)null),
            revpar = d.Last30Days.Select(p => p.ClosedDays > 0 ? p.Current.RevPar : (decimal?)null),
        }),
        ForecastJson = JsonSerializer.Serialize(new
        {
            labels = d.Next14Days.Select(p => p.Date.ToString("ddd d", CultureInfo.InvariantCulture)),
            occupancy = d.Next14Days.Select(p => p.Occupancy),
            rooms = d.Next14Days.Select(p => p.RoomsOnBooks),
        }),
        CanRunAudit = canRunAudit,
    };
}

// ---------- Night audit ----------

public sealed record AuditWarningViewModel(string Code, string Message, int Count, IReadOnlyList<string> Items);

public sealed record AuditStepViewModel(string Step, string Title, AuditStepStatus Status, int Attempts, string? Message, string? Duration)
{
    public string Icon => RptFormat.StepIcon(Status);

    public static AuditStepViewModel From(AuditStepDto s) => new(s.Step, s.Title, s.Status, s.Attempts, s.Message,
        s.StartedAtUtc is { } a && s.FinishedAtUtc is { } b ? $"{(b - a).TotalSeconds:0.0} s" : null);
}

public sealed record AuditRunViewModel(Guid Id, DateOnly BusinessDate, AuditTrigger Trigger, AuditRunStatus Status, string? StartedBy, DateTime StartedAtUtc,
    DateTime? FinishedAtUtc, string? OverrideReason, bool HasPack)
{
    public string StatusText => RptFormat.Status(Status);
    public string StatusClass => RptFormat.StatusClass(Status);
    public bool Active => Status is AuditRunStatus.Pending or AuditRunStatus.Running;

    public static AuditRunViewModel From(AuditRunSummary r) =>
        new(r.Id, r.BusinessDate, r.Trigger, r.Status, r.StartedBy, r.StartedAtUtc, r.FinishedAtUtc, r.OverrideReason, r.HasPack);
}

public sealed class NightAuditViewModel
{
    public required DateOnly BusinessDate { get; init; }
    public required string LocalNow { get; init; }
    public required string EarliestManualTime { get; init; }
    public required string CutoffTime { get; init; }
    public required bool ManualAllowed { get; init; }
    public required bool Due { get; init; }
    public required IReadOnlyList<AuditWarningViewModel> Warnings { get; init; }
    public AuditRunViewModel? ActiveRun { get; init; }
    public AuditRunViewModel? LastCompleted { get; init; }
    public bool CanManageSettings { get; init; }
    public bool CanReadFinancial { get; init; }

    [Display(Name = "Reason to continue despite the warnings")]
    [StringLength(500)]
    public string? OverrideReason { get; set; }

    public static NightAuditViewModel From(NightAuditStatus s, bool settings, bool financial) => new()
    {
        BusinessDate = s.BusinessDate,
        LocalNow = s.LocalNow.ToString("ddd d MMM HH:mm", CultureInfo.InvariantCulture),
        EarliestManualTime = s.EarliestManualTime.ToString("HH:mm", CultureInfo.InvariantCulture),
        CutoffTime = s.CutoffTime.ToString("HH:mm", CultureInfo.InvariantCulture),
        ManualAllowed = s.ManualAllowed,
        Due = s.Due,
        Warnings = s.Warnings.Select(w => new AuditWarningViewModel(w.Code, w.Message, w.Count, w.Items)).ToList(),
        ActiveRun = s.ActiveRun is null ? null : AuditRunViewModel.From(s.ActiveRun),
        LastCompleted = s.LastCompleted is null ? null : AuditRunViewModel.From(s.LastCompleted),
        CanManageSettings = settings,
        CanReadFinancial = financial,
    };
}

public sealed class AuditRunPageViewModel
{
    public required AuditRunViewModel Run { get; init; }
    public required IReadOnlyList<AuditWarningViewModel> Warnings { get; init; }
    public required IReadOnlyList<AuditStepViewModel> Steps { get; init; }
    public bool CanReadFinancial { get; init; }

    [Display(Name = "Reason to continue")]
    [StringLength(500)]
    public string? Reason { get; set; }

    public static AuditRunPageViewModel From(AuditRunDetails d, bool financial) => new()
    {
        Run = AuditRunViewModel.From(d.Run),
        Warnings = d.Warnings.Select(w => new AuditWarningViewModel(w.Code, w.Message, w.Count, w.Items)).ToList(),
        Steps = d.Steps.OrderBy(s => s.Sequence).Select(AuditStepViewModel.From).ToList(),
        CanReadFinancial = financial,
    };
}

public sealed class AuditSettingsViewModel
{
    [Display(Name = "Leave out-of-order rooms out of available rooms")]
    public bool OccupancyExcludesOutOfOrder { get; set; }

    [Required, Display(Name = "Earliest manual audit time")]
    public TimeOnly EarliestManualAuditTime { get; set; }

    [Required, Range(0, 1_000_000), Display(Name = "Shift variance needing a supervisor")]
    public decimal ShiftVarianceThreshold { get; set; }

    public static AuditSettingsViewModel From(AuditSettings s) => new()
    {
        OccupancyExcludesOutOfOrder = s.OccupancyExcludesOutOfOrder, EarliestManualAuditTime = s.EarliestManualAuditTime, ShiftVarianceThreshold = s.ShiftVarianceThreshold,
    };

    public AuditSettings ToRequest() => new(OccupancyExcludesOutOfOrder, EarliestManualAuditTime, ShiftVarianceThreshold);
}

// ---------- Reports centre ----------

public sealed record ReportLinkViewModel(string Name, string Title, string Description);

public sealed record ReportGroupViewModel(string Group, IReadOnlyList<ReportLinkViewModel> Reports);

public sealed record ReportCentreViewModel(IReadOnlyList<ReportGroupViewModel> Groups, bool CanExport);

public sealed record ReportColumnViewModel(string Key, string Header, ReportColumnKind Kind, bool Sortable)
{
    public bool Number => RptFormat.IsNumber(Kind);
}

public sealed record ReportRowViewModel(IReadOnlyList<string> Cells);

public sealed class ReportPageViewModel
{
    public required string Name { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string CurrencyCode { get; init; }
    public required ReportFilters Filters { get; init; }
    public required IReadOnlyList<string> Statuses { get; init; }
    public required IReadOnlyList<ReportColumnViewModel> Columns { get; init; }
    public required PagedViewModel<ReportRowViewModel> List { get; init; }
    public ReportRowViewModel? Totals { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }
    public required ReportQuery Query { get; init; }
    public DateOnly? DefaultFrom { get; init; }
    public DateOnly? DefaultTo { get; init; }
    public IReadOnlyList<SelectListItem> RoomTypes { get; init; } = [];
    public bool CanExport { get; init; }

    public bool Has(ReportFilters f) => (Filters & f) == f;

    /// <summary>Query-string values for the export links (the same filters and sort, no paging).</summary>
    public Dictionary<string, string> ExportRoute(ExportFormat format)
    {
        var d = new Dictionary<string, string> { ["name"] = Name, ["format"] = format.ToString() };
        void Add(string k, object? v) { if (v is not null && !(v is string s && s.Length == 0)) d[k] = Convert.ToString(v, CultureInfo.InvariantCulture)!; }
        Add("from", Query.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add("to", Query.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add("date", Query.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add("roomTypeId", Query.RoomTypeId);
        Add("status", Query.Status);
        Add("groupBy", Query.GroupBy);
        Add("search", Query.Search);
        Add("sortBy", Query.SortBy);
        Add("sortDir", Query.SortDir);
        return d;
    }

    public static ReportPageViewModel From(ReportResult r, ReportQuery q, IReadOnlyList<SelectListItem> roomTypes, bool canExport)
    {
        var columns = r.Columns.Select(c => new ReportColumnViewModel(c.Key, c.Header, c.Kind, c.Sortable)).ToList();
        ReportRowViewModel Map(ReportRow row) => new(columns.Select((c, i) => RptFormat.Cell(i < row.Cells.Count ? row.Cells[i] : null, c.Kind)).ToList());
        var rows = r.Rows;
        var list = new PagedViewModel<ReportRowViewModel>(new PagedResponse<ReportRowViewModel>(rows.Items.Select(Map).ToList(), rows.TotalCount, rows.Page,
            rows.PageSize, rows.TotalPages), q, new Dictionary<string, object?>
        {
            ["name"] = r.Report.Name,
            ["from"] = q.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["to"] = q.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["date"] = q.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["roomTypeId"] = q.RoomTypeId,
            ["status"] = q.Status,
            ["groupBy"] = q.GroupBy,
        });
        return new ReportPageViewModel
        {
            Name = r.Report.Name, Title = r.Report.Title, Description = r.Report.Description, CurrencyCode = r.CurrencyCode, Filters = r.Report.Filters,
            Statuses = r.Report.Statuses, Columns = columns, List = list, Totals = r.Totals is null ? null : Map(r.Totals), Notes = r.Notes, Query = q,
            DefaultFrom = r.From, DefaultTo = r.To, RoomTypes = roomTypes, CanExport = canExport,
        };
    }
}

// ---------- Shifts ----------

public sealed record ShiftViewModel(Guid Id, string UserName, string Kind, ShiftStatus Status, string StatusText, DateOnly BusinessDate, DateTime OpenedAtUtc,
    DateTime? ClosedAtUtc, string CurrencyCode, decimal OpeningFloat, decimal? CountedCash, decimal? ExpectedCash, decimal? Variance, string? VarianceReason,
    string? HandoverNotes, string? HandedTo, bool NeedsSignOff, string? SignedOffBy, string? AcknowledgedBy)
{
    public static ShiftViewModel From(ShiftDto s) => new(s.Id, s.UserName, RptFormat.ShiftKindText(s.Kind), s.Status, RptFormat.Shift(s.Status), s.BusinessDate,
        s.OpenedAtUtc, s.ClosedAtUtc, s.CurrencyCode, s.OpeningFloat, s.CountedCash, s.ExpectedCash, s.Variance, s.VarianceReason, s.HandoverNotes, s.HandedTo,
        s.NeedsSignOff, s.SignedOffBy, s.AcknowledgedBy);
}

public sealed record ShiftNoteViewModel(string Note, string? UserName, DateTime AtUtc);

public sealed class OpenShiftViewModel
{
    [Display(Name = "Shift")]
    public ShiftKind Kind { get; set; } = ShiftKind.Cashier;

    [Required, Range(0, 1_000_000), Display(Name = "Opening float")]
    public decimal OpeningFloat { get; set; }
}

public sealed class CloseShiftViewModel
{
    public Guid ShiftId { get; set; }

    [Required, Range(0, 10_000_000), Display(Name = "Cash counted")]
    public decimal CountedCash { get; set; }

    [StringLength(500), Display(Name = "Reason for any difference")]
    public string? VarianceReason { get; set; }

    [StringLength(2000), Display(Name = "Handover notes")]
    public string? HandoverNotes { get; set; }

    [Display(Name = "Hand over to")]
    public Guid? HandToUserId { get; set; }
}

public sealed class MyShiftViewModel
{
    public ShiftViewModel? Open { get; init; }
    public ShiftTotals? Totals { get; init; }
    public IReadOnlyList<ShiftNoteViewModel> Notes { get; init; } = [];
    public IReadOnlyList<ShiftViewModel> HandedToMe { get; init; } = [];
    public required decimal VarianceThreshold { get; init; }
    public IReadOnlyList<SelectListItem> Colleagues { get; init; } = [];
    public OpenShiftViewModel OpenForm { get; init; } = new();
    public CloseShiftViewModel CloseForm { get; init; } = new();
    public bool CanSupervise { get; init; }
}

public sealed class ShiftListViewModel
{
    public required PagedViewModel<ShiftViewModel> List { get; init; }
    public ShiftStatus? Status { get; init; }
}
