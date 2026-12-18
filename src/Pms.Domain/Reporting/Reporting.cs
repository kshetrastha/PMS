using Pms.Domain.Common;

namespace Pms.Domain.Reporting;

// ---------- Business date (Phase 8, plan section 2) ----------

/// <summary>The property's stored business (accounting) date. Only the night audit moves it, one day at a time (xmin guarded).</summary>
public class BusinessDay : BaseEntity, IPropertyScoped
{
    private BusinessDay() { }

    public BusinessDay(Guid propertyId, DateOnly date, DateTime nowUtc)
    {
        PropertyId = propertyId;
        Date = date;
        ChangedAtUtc = nowUtc;
    }

    public Guid PropertyId { get; private set; }
    public DateOnly Date { get; private set; }
    public Guid? LastAuditRunId { get; private set; }
    public DateTime ChangedAtUtc { get; private set; }

    /// <summary>Closes <paramref name="closing"/>: the date must still be it (two audits cannot both move it).</summary>
    public void Advance(DateOnly closing, Guid runId, DateTime nowUtc)
    {
        if (Date != closing) throw new DomainException($"The business date is {Date:yyyy-MM-dd}, not {closing:yyyy-MM-dd}.", "business_date_moved");
        Date = closing.AddDays(1);
        LastAuditRunId = runId;
        ChangedAtUtc = nowUtc;
    }
}

// ---------- Night audit runs (plan section 3) ----------

public enum AuditTrigger { Scheduled = 0, Manual = 1 }

public enum AuditRunStatus { Pending = 0, Running = 1, WaitingForOverride = 2, Failed = 3, Completed = 4 }

public enum AuditStepStatus { Pending = 0, Running = 1, Completed = 2, Failed = 3, Skipped = 4 }

public static class AuditSteps
{
    public const string PreChecks = "pre-checks";
    public const string NoShows = "no-shows";
    public const string RoomCharges = "room-charges";
    public const string Revenue = "revenue";
    public const string Statistics = "statistics";
    public const string Advance = "advance";
    public const string Pack = "pack";

    public static readonly IReadOnlyList<string> All = [PreChecks, NoShows, RoomCharges, Revenue, Statistics, Advance, Pack];

    public static string Title(string step) => step switch
    {
        PreChecks => "Pre-checks",
        NoShows => "No-shows",
        RoomCharges => "Room charges, taxes and packages",
        Revenue => "End-of-day revenue and ledger close",
        Statistics => "Daily statistics",
        Advance => "Advance the business date",
        Pack => "Audit report pack",
        _ => step,
    };
}

public class AuditRun : BaseEntity, IPropertyScoped
{
    private readonly List<AuditRunStep> _steps = [];

    private AuditRun() { }

    public AuditRun(Guid propertyId, DateOnly businessDate, AuditTrigger trigger, Guid? startedBy, string? overrideReason, DateTime nowUtc)
    {
        PropertyId = propertyId;
        BusinessDate = businessDate;
        Trigger = trigger;
        StartedBy = startedBy;
        OverrideReason = Clip(overrideReason);
        StartedAtUtc = nowUtc;
        var i = 0;
        foreach (var s in AuditSteps.All) _steps.Add(new AuditRunStep(Id, s, ++i));
    }

    public Guid PropertyId { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public AuditTrigger Trigger { get; private set; }
    public AuditRunStatus Status { get; private set; } = AuditRunStatus.Pending;
    public Guid? StartedBy { get; private set; }
    public DateTime StartedAtUtc { get; private set; }
    public DateTime? FinishedAtUtc { get; private set; }
    public string? OverrideReason { get; private set; }
    public Guid? OverriddenBy { get; private set; }
    public string WarningsJson { get; private set; } = "[]";
    public string? PackBlobName { get; private set; }
    public IReadOnlyList<AuditRunStep> Steps => _steps;

    public bool IsActive => Status is not AuditRunStatus.Completed;

    public void Start() => Status = AuditRunStatus.Running;

    public void SetWarnings(string json) => WarningsJson = json;

    public void WaitForOverride() => Status = AuditRunStatus.WaitingForOverride;

    public void Override(string reason, Guid? by)
    {
        if (Status != AuditRunStatus.WaitingForOverride) throw new DomainException("This run is not waiting for an override.", "audit_not_waiting");
        OverrideReason = Clip(reason) ?? throw new DomainException("A reason is required.");
        OverriddenBy = by;
        Status = AuditRunStatus.Pending;
    }

    public void Fail(DateTime nowUtc)
    {
        Status = AuditRunStatus.Failed;
        FinishedAtUtc = nowUtc;
    }

    public void Resume()
    {
        if (Status != AuditRunStatus.Failed) throw new DomainException("Only a failed run can be resumed.", "audit_not_failed");
        Status = AuditRunStatus.Pending;
        FinishedAtUtc = null;
    }

    public void SetPack(string blobName) => PackBlobName = blobName;

    public void Complete(DateTime nowUtc)
    {
        Status = AuditRunStatus.Completed;
        FinishedAtUtc = nowUtc;
    }

    private static string? Clip(string? s)
    {
        var c = Text.Clean(s);
        return c is null ? null : c.Length > 500 ? c[..500] : c;
    }
}

public class AuditRunStep : BaseEntity
{
    private AuditRunStep() { }

    internal AuditRunStep(Guid runId, string step, int sequence)
    {
        RunId = runId;
        Step = step;
        Sequence = sequence;
    }

    public Guid RunId { get; private set; }
    public string Step { get; private set; } = default!;
    public int Sequence { get; private set; }
    public AuditStepStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTime? StartedAtUtc { get; private set; }
    public DateTime? FinishedAtUtc { get; private set; }
    public string? Message { get; private set; }
    public string ResultJson { get; private set; } = "{}";

    public void Begin(DateTime nowUtc)
    {
        Status = AuditStepStatus.Running;
        Attempts++;
        StartedAtUtc = nowUtc;
        FinishedAtUtc = null;
        Message = null;
    }

    public void Complete(DateTime nowUtc, string? message, string resultJson)
    {
        Status = AuditStepStatus.Completed;
        FinishedAtUtc = nowUtc;
        Message = message;
        ResultJson = resultJson;
    }

    /// <summary>Back to Pending: the pre-checks wait for an override and run again after it.</summary>
    public void Reset()
    {
        Status = AuditStepStatus.Pending;
        StartedAtUtc = null;
        FinishedAtUtc = null;
    }

    public void Fail(DateTime nowUtc, string message)
    {
        Status = AuditStepStatus.Failed;
        FinishedAtUtc = nowUtc;
        Message = message.Length > 1000 ? message[..1000] : message;
    }
}

// ---------- End-of-day revenue and ledger close (6h). Insert-only ----------

/// <summary>One transaction code × segment × source × channel for a closed business date.</summary>
public class DailyRevenueSummary : BaseEntity, IPropertyScoped, IImmutableFinancialEntity
{
    private DailyRevenueSummary() { }

    public DailyRevenueSummary(Guid propertyId, DateOnly businessDate, Guid auditRunId, Guid transactionCodeId, string code, string description,
        string category, Guid? businessSegmentId, Guid? sourceOfBusinessId, Guid? channelId, decimal debit, decimal credit, int entries,
        string currencyCode, DateTime postedAtUtc)
    {
        PropertyId = propertyId;
        BusinessDate = businessDate;
        AuditRunId = auditRunId;
        TransactionCodeId = transactionCodeId;
        Code = code;
        Description = description;
        Category = category;
        BusinessSegmentId = businessSegmentId;
        SourceOfBusinessId = sourceOfBusinessId;
        ChannelId = channelId;
        Debit = debit;
        Credit = credit;
        Net = debit - credit;
        Entries = entries;
        CurrencyCode = currencyCode;
        PostedAtUtc = postedAtUtc;
    }

    public Guid PropertyId { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public Guid AuditRunId { get; private set; }
    public Guid TransactionCodeId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Description { get; private set; } = default!;
    public string Category { get; private set; } = default!;
    public Guid? BusinessSegmentId { get; private set; }
    public Guid? SourceOfBusinessId { get; private set; }
    public Guid? ChannelId { get; private set; }
    public decimal Debit { get; private set; }
    public decimal Credit { get; private set; }
    public decimal Net { get; private set; }
    public int Entries { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public DateTime PostedAtUtc { get; private set; }
}

public class LedgerClose : BaseEntity, IPropertyScoped, IImmutableFinancialEntity
{
    private LedgerClose() { }

    public LedgerClose(Guid propertyId, DateOnly businessDate, Guid auditRunId, decimal charges, decimal payments, decimal refunds,
        decimal adjustments, decimal netMovement, decimal guestLedger, decimal depositLedger, decimal cityLedgerMovement, string currencyCode,
        DateTime postedAtUtc)
    {
        PropertyId = propertyId;
        BusinessDate = businessDate;
        AuditRunId = auditRunId;
        Charges = charges;
        Payments = payments;
        Refunds = refunds;
        Adjustments = adjustments;
        NetMovement = netMovement;
        GuestLedger = guestLedger;
        DepositLedger = depositLedger;
        CityLedgerMovement = cityLedgerMovement;
        CurrencyCode = currencyCode;
        PostedAtUtc = postedAtUtc;
    }

    public Guid PropertyId { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public Guid AuditRunId { get; private set; }
    public decimal Charges { get; private set; }
    public decimal Payments { get; private set; }
    public decimal Refunds { get; private set; }
    public decimal Adjustments { get; private set; }
    public decimal NetMovement { get; private set; }
    public decimal GuestLedger { get; private set; }
    public decimal DepositLedger { get; private set; }
    public decimal CityLedgerMovement { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public DateTime PostedAtUtc { get; private set; }
}

// ---------- Daily statistics (plan section 4.1). Insert-only ----------

public class DailyStatistics : BaseEntity, IPropertyScoped
{
    private DailyStatistics() { }

    public DailyStatistics(Guid propertyId, DateOnly businessDate, Guid auditRunId, DayCounts c, string currencyCode)
    {
        PropertyId = propertyId;
        BusinessDate = businessDate;
        AuditRunId = auditRunId;
        PhysicalRooms = c.PhysicalRooms;
        OutOfOrderRooms = c.OutOfOrderRooms;
        OutOfServiceRooms = c.OutOfServiceRooms;
        AvailableRooms = c.AvailableRooms;
        OccupiedRooms = c.OccupiedRooms;
        CompRooms = c.CompRooms;
        HouseUseRooms = c.HouseUseRooms;
        RoomsSold = c.RoomsSold;
        RoomRevenue = c.RoomRevenue;
        TotalRevenue = c.TotalRevenue;
        Arrivals = c.Arrivals;
        Departures = c.Departures;
        WalkIns = c.WalkIns;
        NoShows = c.NoShows;
        Cancellations = c.Cancellations;
        Adults = c.Adults;
        Children = c.Children;
        OccupancyExcludesOutOfOrder = c.OccupancyExcludesOutOfOrder;
        CurrencyCode = currencyCode;
    }

    public Guid PropertyId { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public Guid AuditRunId { get; private set; }
    public int PhysicalRooms { get; private set; }
    public int OutOfOrderRooms { get; private set; }
    public int OutOfServiceRooms { get; private set; }
    public int AvailableRooms { get; private set; }
    public int OccupiedRooms { get; private set; }
    public int CompRooms { get; private set; }
    public int HouseUseRooms { get; private set; }
    public int RoomsSold { get; private set; }
    public decimal RoomRevenue { get; private set; }
    public decimal TotalRevenue { get; private set; }
    public int Arrivals { get; private set; }
    public int Departures { get; private set; }
    public int WalkIns { get; private set; }
    public int NoShows { get; private set; }
    public int Cancellations { get; private set; }
    public int Adults { get; private set; }
    public int Children { get; private set; }
    public bool OccupancyExcludesOutOfOrder { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
}

public sealed record DayCounts(int PhysicalRooms, int OutOfOrderRooms, int OutOfServiceRooms, int OccupiedRooms, int CompRooms, int HouseUseRooms,
    decimal RoomRevenue, decimal TotalRevenue, int Arrivals, int Departures, int WalkIns, int NoShows, int Cancellations, int Adults, int Children,
    bool OccupancyExcludesOutOfOrder)
{
    public int AvailableRooms => Kpi.Available(PhysicalRooms, OutOfOrderRooms, OccupancyExcludesOutOfOrder);
    public int RoomsSold => Math.Max(0, OccupiedRooms - CompRooms - HouseUseRooms);
}

public enum StatisticsDimension { RoomType = 0, BusinessSegment = 1, SourceOfBusiness = 2, GeographicalSegment = 3, Channel = 4, RatePlan = 5 }

public class DailySegmentStatistics : BaseEntity, IPropertyScoped
{
    private DailySegmentStatistics() { }

    public DailySegmentStatistics(Guid propertyId, DateOnly businessDate, Guid auditRunId, StatisticsDimension dimension, Guid? key, string label,
        int roomsSold, decimal roomRevenue, string currencyCode)
    {
        PropertyId = propertyId;
        BusinessDate = businessDate;
        AuditRunId = auditRunId;
        Dimension = dimension;
        Key = key;
        Label = label.Length > 200 ? label[..200] : label;
        RoomsSold = roomsSold;
        RoomRevenue = roomRevenue;
        CurrencyCode = currencyCode;
    }

    public Guid PropertyId { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public Guid AuditRunId { get; private set; }
    public StatisticsDimension Dimension { get; private set; }
    /// <summary>Null = none set (e.g. no segment).</summary>
    public Guid? Key { get; private set; }
    public string Label { get; private set; } = default!;
    public int RoomsSold { get; private set; }
    public decimal RoomRevenue { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
}

// ---------- KPI formulas (plan section 4.2) ----------

public sealed record KpiTotals(int RoomsAvailable, int RoomsSold, int OccupiedRooms, decimal RoomRevenue)
{
    public static readonly KpiTotals Zero = new(0, 0, 0, 0m);

    public decimal Occupancy => Kpi.Percent(RoomsSold, RoomsAvailable);
    public decimal OccupancyInclComp => Kpi.Percent(OccupiedRooms, RoomsAvailable);
    public decimal Adr => Kpi.Divide(RoomRevenue, RoomsSold);
    public decimal RevPar => Kpi.Divide(RoomRevenue, RoomsAvailable);

    public static KpiTotals operator +(KpiTotals a, KpiTotals b) =>
        new(a.RoomsAvailable + b.RoomsAvailable, a.RoomsSold + b.RoomsSold, a.OccupiedRooms + b.OccupiedRooms, a.RoomRevenue + b.RoomRevenue);
}

public static class Kpi
{
    /// <summary>The comparable date last year: 364 days back, so weekdays line up (approved default 4).</summary>
    public const int ComparableOffsetDays = 364;

    public static DateOnly Comparable(DateOnly d) => d.AddDays(-ComparableOffsetDays);

    public static int Available(int physical, int outOfOrder, bool excludeOutOfOrder) =>
        Math.Max(0, excludeOutOfOrder ? physical - outOfOrder : physical);

    /// <summary>Sums first, then divides: a period's KPIs are never an average of daily ratios.</summary>
    public static KpiTotals Sum(IEnumerable<KpiTotals> days) => days.Aggregate(KpiTotals.Zero, (a, b) => a + b);

    public static decimal Percent(decimal part, decimal whole) =>
        whole == 0m ? 0m : Math.Round(part / whole * 100m, 2, MidpointRounding.AwayFromZero);

    public static decimal Divide(decimal amount, decimal count) =>
        count == 0m ? 0m : Math.Round(amount / count, 2, MidpointRounding.AwayFromZero);

    /// <summary>Variance % against the comparable value; null when there is nothing to compare with.</summary>
    public static decimal? VariancePercent(decimal current, decimal comparable) =>
        comparable == 0m ? null : Math.Round((current - comparable) / comparable * 100m, 2, MidpointRounding.AwayFromZero);
}

// ---------- Shift handovers (6g, plan section 6) ----------

public enum ShiftKind { Cashier = 0, FrontDesk = 1 }

public enum ShiftStatus { Open = 0, Closed = 1, SignedOff = 2 }

public class CashierShift : BaseEntity, IPropertyScoped
{
    private CashierShift() { }

    public CashierShift(Guid propertyId, Guid userId, ShiftKind kind, DateOnly businessDate, decimal openingFloat, string currencyCode, DateTime nowUtc)
    {
        if (openingFloat < 0m) throw new DomainException("The opening float cannot be negative.");
        PropertyId = propertyId;
        UserId = userId;
        Kind = kind;
        BusinessDate = businessDate;
        OpeningFloat = Math.Round(openingFloat, 2, MidpointRounding.AwayFromZero);
        CurrencyCode = currencyCode;
        OpenedAtUtc = nowUtc;
    }

    public Guid PropertyId { get; private set; }
    public Guid UserId { get; private set; }
    public ShiftKind Kind { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public decimal OpeningFloat { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public DateTime OpenedAtUtc { get; private set; }
    public ShiftStatus Status { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public decimal? CountedCash { get; private set; }
    public decimal? ExpectedCash { get; private set; }
    public decimal? Variance { get; private set; }
    public string? VarianceReason { get; private set; }
    public string? HandoverNotes { get; private set; }
    public Guid? HandedToUserId { get; private set; }
    public bool NeedsSignOff { get; private set; }
    public Guid? SignedOffBy { get; private set; }
    public DateTime? SignedOffAtUtc { get; private set; }
    public Guid? AcknowledgedBy { get; private set; }
    public DateTime? AcknowledgedAtUtc { get; private set; }

    public void Close(decimal counted, decimal expected, string? varianceReason, string? notes, Guid? handedTo, decimal threshold, DateTime nowUtc)
    {
        if (Status != ShiftStatus.Open) throw new DomainException("This shift is already closed.", "shift_closed");
        if (counted < 0m) throw new DomainException("The counted cash cannot be negative.");
        CountedCash = Math.Round(counted, 2, MidpointRounding.AwayFromZero);
        ExpectedCash = Math.Round(expected, 2, MidpointRounding.AwayFromZero);
        Variance = ShiftRules.Variance(CountedCash.Value, ExpectedCash.Value);
        VarianceReason = Text.Clean(varianceReason);
        if (Variance != 0m && VarianceReason is null)
            throw new DomainException($"The count is {Variance:+0.00;-0.00} against the system: give the reason.", "variance_reason_required");
        HandoverNotes = Text.Clean(notes);
        if (HandoverNotes?.Length > 2000) throw new DomainException("Handover notes can be at most 2000 characters.");
        if (VarianceReason?.Length > 500) throw new DomainException("The reason can be at most 500 characters.");
        HandedToUserId = handedTo;
        NeedsSignOff = ShiftRules.NeedsSignOff(Variance.Value, threshold);
        Status = NeedsSignOff ? ShiftStatus.Closed : ShiftStatus.SignedOff;
        ClosedAtUtc = nowUtc;
    }

    public void SignOff(Guid by, DateTime nowUtc)
    {
        if (Status != ShiftStatus.Closed) throw new DomainException($"A {Status} shift cannot be signed off.", "shift_not_closed");
        if (by == UserId) throw new DomainException("Another user must sign off your shift.", "self_sign_off");
        Status = ShiftStatus.SignedOff;
        SignedOffBy = by;
        SignedOffAtUtc = nowUtc;
    }

    public void Acknowledge(Guid by, DateTime nowUtc)
    {
        if (Status == ShiftStatus.Open) throw new DomainException("The shift is still open.", "shift_open");
        if (HandedToUserId is { } to && to != by) throw new DomainException("These notes were handed to someone else.", "not_your_handover");
        AcknowledgedBy ??= by;
        AcknowledgedAtUtc ??= nowUtc;
    }
}

public class CashierShiftNote : BaseEntity, IPropertyScoped
{
    private CashierShiftNote() { }

    public CashierShiftNote(Guid propertyId, Guid shiftId, string text, Guid? userId, DateTime atUtc)
    {
        PropertyId = propertyId;
        ShiftId = shiftId;
        Note = Text.Clean(text) ?? throw new DomainException("A note is required.");
        if (Note.Length > 2000) throw new DomainException("A note can be at most 2000 characters.");
        UserId = userId;
        AtUtc = atUtc;
    }

    public Guid PropertyId { get; private set; }
    public Guid ShiftId { get; private set; }
    public string Note { get; private set; } = default!;
    public Guid? UserId { get; private set; }
    public DateTime AtUtc { get; private set; }
}

public static class ShiftRules
{
    public static decimal Expected(decimal openingFloat, decimal cashIn, decimal cashOut) =>
        Math.Round(openingFloat + cashIn - cashOut, 2, MidpointRounding.AwayFromZero);

    public static decimal Variance(decimal counted, decimal expected) => Math.Round(counted - expected, 2, MidpointRounding.AwayFromZero);

    /// <summary>Above the property's threshold (either way) a supervisor signs off (approved default 6).</summary>
    public static bool NeedsSignOff(decimal variance, decimal threshold) => Math.Abs(variance) > threshold;
}

// ---------- Housekeeping room count (6j, plan section 8) ----------

public enum ObservedOccupancy { Vacant = 0, Occupied = 1 }

public class HousekeepingRoomCount : BaseEntity, IPropertyScoped
{
    private readonly List<HousekeepingRoomCountLine> _lines = [];

    private HousekeepingRoomCount() { }

    public HousekeepingRoomCount(Guid propertyId, DateOnly businessDate, Guid? userId, DateTime atUtc)
    {
        PropertyId = propertyId;
        BusinessDate = businessDate;
        UserId = userId;
        AtUtc = atUtc;
    }

    public Guid PropertyId { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public Guid? UserId { get; private set; }
    public DateTime AtUtc { get; private set; }
    public IReadOnlyList<HousekeepingRoomCountLine> Lines => _lines;

    public void Add(Guid roomId, ObservedOccupancy observed, int? persons, string? note)
    {
        if (_lines.Any(l => l.RoomId == roomId)) throw new DomainException("A room can be counted once per submission.");
        if (persons is < 0 or > 20) throw new DomainException("Persons must be between 0 and 20.");
        if (observed == ObservedOccupancy.Vacant && persons is > 0) throw new DomainException("A vacant room has no persons.");
        _lines.Add(new HousekeepingRoomCountLine(PropertyId, Id, roomId, observed, persons, Text.Clean(note)));
    }
}

public class HousekeepingRoomCountLine : BaseEntity, IPropertyScoped
{
    private HousekeepingRoomCountLine() { }

    internal HousekeepingRoomCountLine(Guid propertyId, Guid countId, Guid roomId, ObservedOccupancy observed, int? persons, string? note)
    {
        PropertyId = propertyId;
        CountId = countId;
        RoomId = roomId;
        Observed = observed;
        Persons = persons;
        Note = note is { Length: > 200 } ? note[..200] : note;
    }

    public Guid PropertyId { get; private set; }
    public Guid CountId { get; private set; }
    public Guid RoomId { get; private set; }
    public ObservedOccupancy Observed { get; private set; }
    public int? Persons { get; private set; }
    public string? Note { get; private set; }
}

public enum HousekeepingDiscrepancyKind { Skip = 0, Sleep = 1, Persons = 2, NotCounted = 3 }

public static class DiscrepancyRules
{
    /// <summary>Skip: FO occupied, HK vacant. Sleep: FO vacant, HK occupied. Persons: both occupied, counted ≠ registered (plan section 8).</summary>
    public static HousekeepingDiscrepancyKind? Classify(bool frontOfficeOccupied, ObservedOccupancy? observed, int? countedPersons, int registeredPersons) =>
        observed switch
        {
            null => HousekeepingDiscrepancyKind.NotCounted,
            ObservedOccupancy.Vacant when frontOfficeOccupied => HousekeepingDiscrepancyKind.Skip,
            ObservedOccupancy.Occupied when !frontOfficeOccupied => HousekeepingDiscrepancyKind.Sleep,
            ObservedOccupancy.Occupied when countedPersons is { } n && n != registeredPersons => HousekeepingDiscrepancyKind.Persons,
            _ => null,
        };
}

// ---------- Audit timing (approved default 8) ----------

public static class AuditTiming
{
    /// <summary>A manual audit for business date D may start from the earliest manual time on D (property-local).</summary>
    public static bool ManualAllowed(DateOnly businessDate, TimeOnly earliest, DateTime localNow) =>
        localNow >= businessDate.ToDateTime(earliest);

    /// <summary>The scheduled audit for D is due once local time passes the cut-off on D + 1.</summary>
    public static bool ScheduledDue(DateOnly businessDate, TimeOnly cutoff, DateTime localNow) =>
        localNow >= businessDate.AddDays(1).ToDateTime(cutoff);
}
