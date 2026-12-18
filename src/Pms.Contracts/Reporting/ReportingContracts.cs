using System.Text.Json.Serialization;
using Pms.Contracts.Common;

namespace Pms.Contracts.Reporting;

[JsonConverter(typeof(JsonStringEnumConverter<AuditTrigger>))]
public enum AuditTrigger { Scheduled, Manual }

[JsonConverter(typeof(JsonStringEnumConverter<AuditRunStatus>))]
public enum AuditRunStatus { Pending, Running, WaitingForOverride, Failed, Completed }

[JsonConverter(typeof(JsonStringEnumConverter<AuditStepStatus>))]
public enum AuditStepStatus { Pending, Running, Completed, Failed, Skipped }

[JsonConverter(typeof(JsonStringEnumConverter<ShiftKind>))]
public enum ShiftKind { Cashier, FrontDesk }

[JsonConverter(typeof(JsonStringEnumConverter<ShiftStatus>))]
public enum ShiftStatus { Open, Closed, SignedOff }

[JsonConverter(typeof(JsonStringEnumConverter<ObservedOccupancy>))]
public enum ObservedOccupancy { Vacant, Occupied }

[JsonConverter(typeof(JsonStringEnumConverter<ReportColumnKind>))]
public enum ReportColumnKind { Text, Integer, Decimal, Money, Percent, Date, DateTime }

[JsonConverter(typeof(JsonStringEnumConverter<ExportFormat>))]
public enum ExportFormat { Csv, Pdf }

/// <summary>Which filters a report takes (the reports centre shows only these).</summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<ReportFilters>))]
public enum ReportFilters
{
    None = 0,
    DateRange = 1,
    Date = 2,
    RoomType = 4,
    Search = 8,
    GroupBy = 16,
    Status = 32,
}

// ---------- Night audit ----------

public sealed record AuditWarning(string Code, string Message, int Count, IReadOnlyList<string> Items);

/// <summary>What the night audit screen needs before a run: the day to close, timing, and the pre-check warnings.</summary>
public sealed record NightAuditStatus(
    DateOnly BusinessDate,
    DateTime LocalNow,
    TimeOnly EarliestManualTime,
    TimeOnly CutoffTime,
    bool ManualAllowed,
    bool Due,
    IReadOnlyList<AuditWarning> Warnings,
    AuditRunSummary? ActiveRun,
    AuditRunSummary? LastCompleted);

public sealed record StartAuditRequest(string? OverrideReason);

public sealed record OverrideAuditRequest(string Reason);

public sealed record AuditRunSummary(
    Guid Id,
    DateOnly BusinessDate,
    AuditTrigger Trigger,
    AuditRunStatus Status,
    string? StartedBy,
    DateTime StartedAtUtc,
    DateTime? FinishedAtUtc,
    string? OverrideReason,
    bool HasPack);

public sealed record AuditStepDto(
    string Step,
    string Title,
    int Sequence,
    AuditStepStatus Status,
    int Attempts,
    DateTime? StartedAtUtc,
    DateTime? FinishedAtUtc,
    string? Message,
    string ResultJson);

public sealed record AuditRunDetails(AuditRunSummary Run, IReadOnlyList<AuditWarning> Warnings, IReadOnlyList<AuditStepDto> Steps);

public sealed class AuditRunListQuery : ListQuery
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public AuditRunStatus? Status { get; set; }
}

public sealed record AuditSettings(bool OccupancyExcludesOutOfOrder, TimeOnly EarliestManualAuditTime, decimal ShiftVarianceThreshold);

// ---------- KPIs (plan section 4) ----------

public sealed record KpiFigures(
    int RoomsAvailable,
    int RoomsSold,
    int OccupiedRooms,
    decimal RoomRevenue,
    decimal Occupancy,
    decimal OccupancyInclComp,
    decimal Adr,
    decimal RevPar);

public sealed record KpiVariance(decimal Occupancy, decimal Adr, decimal RevPar, decimal? OccupancyPercent, decimal? AdrPercent, decimal? RevParPercent);

public sealed record KpiPoint(DateOnly From, DateOnly To, string Label, int ClosedDays, KpiFigures Current, KpiFigures? Comparable, KpiVariance? Variance);

public sealed class KpiQuery
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    /// <summary>day, week or month.</summary>
    public string? GroupBy { get; set; }
    public bool Compare { get; set; } = true;
}

public sealed record KpiReport(
    DateOnly From,
    DateOnly To,
    string GroupBy,
    string CurrencyCode,
    bool OccupancyExcludesOutOfOrder,
    KpiPoint Total,
    IReadOnlyList<KpiPoint> Points);

public sealed record ForecastPoint(DateOnly Date, int RoomsAvailable, int RoomsOnBooks, decimal Occupancy, decimal Revenue);

public sealed record KpiDashboard(
    DateOnly BusinessDate,
    string CurrencyCode,
    bool OccupancyExcludesOutOfOrder,
    KpiPoint? LastClosedDay,
    KpiPoint MonthToDate,
    KpiPoint YearToDate,
    KpiFigures OnTheBooksToday,
    IReadOnlyList<KpiPoint> Last30Days,
    IReadOnlyList<ForecastPoint> Next14Days);

// ---------- Reports (plan section 5) ----------

public sealed record ReportInfo(string Name, string Title, string Group, string Description, string Permission, ReportFilters Filters,
    IReadOnlyList<string> Statuses);

public sealed record ReportColumn(string Key, string Header, ReportColumnKind Kind, bool Sortable);

/// <summary>Cells are invariant strings: numbers with '.', dates yyyy-MM-dd, date-times property-local yyyy-MM-ddTHH:mm. Null = empty.</summary>
public sealed record ReportRow(IReadOnlyList<string?> Cells);

public sealed class ReportQuery : ListQuery
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public DateOnly? Date { get; set; }
    public Guid? RoomTypeId { get; set; }
    public string? Status { get; set; }
    /// <summary>day, week or month (KPI and revenue reports).</summary>
    public string? GroupBy { get; set; }
}

public sealed record ReportResult(
    ReportInfo Report,
    IReadOnlyList<ReportColumn> Columns,
    PagedResponse<ReportRow> Rows,
    ReportRow? Totals,
    IReadOnlyList<string> Notes,
    string CurrencyCode,
    DateOnly? From,
    DateOnly? To);

public static class ReportNames
{
    public const string Arrivals = "arrivals";
    public const string Departures = "departures";
    public const string Extensions = "extensions";
    public const string InHouse = "in-house";
    public const string NoShows = "no-shows";
    public const string Cancellations = "cancellations";
    public const string GroupPickup = "group-pickup";
    public const string Waitlist = "waitlist";
    public const string LostDemand = "lost-demand";
    public const string RevenueBySource = "revenue-by-source";
    public const string RevenueBySegment = "revenue-by-segment";
    public const string RevenueByGeography = "revenue-by-geography";
    public const string RevenueByChannel = "revenue-by-channel";
    public const string RevenueByRoomType = "revenue-by-room-type";
    public const string RevenueSummary = "revenue-summary";
    public const string ManagerFlash = "manager-flash";
    public const string Kpis = "kpis";
    public const string RateDiscrepancies = "rate-discrepancies";
    public const string HousekeepingDiscrepancies = "housekeeping-discrepancies";
    public const string Shifts = "shifts";
    public const string AuditRuns = "audit-runs";
}

// ---------- Shift handovers (6g) ----------

public sealed record ShiftDto(
    Guid Id,
    Guid UserId,
    string UserName,
    ShiftKind Kind,
    ShiftStatus Status,
    DateOnly BusinessDate,
    DateTime OpenedAtUtc,
    DateTime? ClosedAtUtc,
    string CurrencyCode,
    decimal OpeningFloat,
    decimal? CountedCash,
    decimal? ExpectedCash,
    decimal? Variance,
    string? VarianceReason,
    string? HandoverNotes,
    Guid? HandedToUserId,
    string? HandedTo,
    bool NeedsSignOff,
    string? SignedOffBy,
    DateTime? SignedOffAtUtc,
    string? AcknowledgedBy,
    DateTime? AcknowledgedAtUtc);

public sealed record ShiftTotals(decimal CashIn, decimal CashOut, decimal Card, decimal BankTransfer, decimal CityLedger, decimal Other, int Payments,
    decimal ExpectedCash);

public sealed record ShiftNoteDto(Guid Id, string Note, string? UserName, DateTime AtUtc);

public sealed record ShiftDetails(ShiftDto Shift, ShiftTotals Totals, IReadOnlyList<ShiftNoteDto> Notes);

/// <summary>My open shift (if any) and the closed shifts handed to me that I have not acknowledged yet.</summary>
public sealed record CurrentShift(ShiftDetails? Open, IReadOnlyList<ShiftDto> HandedToMe, decimal VarianceThreshold);

public sealed record OpenShiftRequest(ShiftKind Kind, decimal OpeningFloat);

public sealed record CloseShiftRequest(decimal CountedCash, string? VarianceReason, string? HandoverNotes, Guid? HandToUserId);

public sealed record ShiftNoteRequest(string Note);

public sealed class ShiftListQuery : ListQuery
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public ShiftStatus? Status { get; set; }
}

// ---------- Housekeeping room count (6j) ----------

public sealed record RoomCountLine(Guid RoomId, ObservedOccupancy Observed, int? Persons, string? Note);

public sealed record RoomCountRequest(IReadOnlyList<RoomCountLine> Lines);

public sealed record RoomCountSheetRow(Guid RoomId, string RoomNumber, int Floor, string RoomType, ObservedOccupancy? Observed, int? Persons, string? Note);

public sealed record RoomCountSheet(DateOnly BusinessDate, IReadOnlyList<RoomCountSheetRow> Rooms, DateTime? LastSubmittedAtUtc, string? LastSubmittedBy);
