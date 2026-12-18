using Pms.Domain.Common;

namespace Pms.Domain.Properties;

/// <summary>
/// A hotel. Defines the time zone, currency and daily cut-offs (doc 3(b)) that every other module uses:
/// local times are interpreted in <see cref="TimeZoneId"/>, and money is in <see cref="CurrencyCode"/>.
/// </summary>
public class Property : BaseEntity, ISoftDeletable
{
    public static readonly TimeOnly DefaultCheckInTime = new(15, 0);
    public static readonly TimeOnly DefaultCheckOutTime = new(12, 0);
    public static readonly TimeOnly DefaultNightAuditCutoffTime = new(3, 0);

    private Property() { }

    public Property(string code, string name, string timeZoneId, string currencyCode)
    {
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        TimeZoneId = timeZoneId;
        CurrencyCode = currencyCode.ToUpperInvariant();
    }

    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string? LegalName { get; private set; }

    public string? AddressLine1 { get; private set; }
    public string? AddressLine2 { get; private set; }
    public string? City { get; private set; }
    public string? State { get; private set; }
    public string? Postcode { get; private set; }
    /// <summary>ISO 3166-1 alpha-2.</summary>
    public string? CountryCode { get; private set; }

    public string? Phone { get; private set; }
    public string? Email { get; private set; }
    public string? Website { get; private set; }

    /// <summary>IANA time zone id, e.g. Asia/Kuala_Lumpur.</summary>
    public string TimeZoneId { get; private set; } = default!;
    /// <summary>ISO 4217. Every rate and posting of this property is in this currency.</summary>
    public string CurrencyCode { get; private set; } = default!;

    /// <summary>Standard check-in time, property-local.</summary>
    public TimeOnly CheckInTime { get; private set; } = DefaultCheckInTime;
    /// <summary>Standard check-out time, property-local.</summary>
    public TimeOnly CheckOutTime { get; private set; } = DefaultCheckOutTime;
    /// <summary>Property-local time after which the night audit may roll the business date (Phase 8).</summary>
    public TimeOnly NightAuditCutoffTime { get; private set; } = DefaultNightAuditCutoffTime;

    /// <summary>Malaysian Sales and Service Tax registration number.</summary>
    public string? SstRegistrationNo { get; private set; }
    /// <summary>Tourism Tax (TTx) registration number.</summary>
    public string? TourismTaxRegistrationNo { get; private set; }
    /// <summary>Company registration (e.g. SSM) number.</summary>
    public string? CompanyRegistrationNo { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Rename(string name) => Name = name.Trim();

    public void UpdateDetails(string name, string? legalName,
        string? addressLine1, string? addressLine2, string? city, string? state, string? postcode, string? countryCode,
        string? phone, string? email, string? website,
        string? sstRegistrationNo, string? tourismTaxRegistrationNo, string? companyRegistrationNo)
    {
        Name = name.Trim();
        LegalName = Text.Clean(legalName);
        AddressLine1 = Text.Clean(addressLine1);
        AddressLine2 = Text.Clean(addressLine2);
        City = Text.Clean(city);
        State = Text.Clean(state);
        Postcode = Text.Clean(postcode);
        CountryCode = Text.Clean(countryCode)?.ToUpperInvariant();
        Phone = Text.Clean(phone);
        Email = Text.Clean(email);
        Website = Text.Clean(website);
        SstRegistrationNo = Text.Clean(sstRegistrationNo);
        TourismTaxRegistrationNo = Text.Clean(tourismTaxRegistrationNo);
        CompanyRegistrationNo = Text.Clean(companyRegistrationNo);
    }

    public void SetTimes(TimeOnly checkIn, TimeOnly checkOut, TimeOnly nightAuditCutoff)
    {
        CheckInTime = checkIn;
        CheckOutTime = checkOut;
        NightAuditCutoffTime = nightAuditCutoff;
    }

    public void SetTimeZone(string timeZoneId) => TimeZoneId = timeZoneId.Trim();

    /// <summary>The caller must check that nothing priced in the old currency exists (room types, later postings).</summary>
    public void ChangeCurrency(string currencyCode) => CurrencyCode = currencyCode.Trim().ToUpperInvariant();

    public void Deactivate() => IsActive = false;
    public void Activate() => IsActive = true;

    // ---------- Front desk settings (Phase 6) ----------

    public static readonly TimeOnly DefaultNoShowCutoffTime = new(23, 0);
    public static readonly TimeOnly DefaultAutoAssignTime = new(20, 0);
    public const decimal DefaultIncidentalHoldPerNight = 50m;
    public const int MaxRegistrationTermsLength = 4000;

    /// <summary>Property-local time on the arrival date after which a Confirmed booking becomes a no-show. Before <see cref="CheckInTime"/> means the next morning.</summary>
    public TimeOnly NoShowCutoffTime { get; private set; } = DefaultNoShowCutoffTime;
    /// <summary>Property-local time from which tomorrow's arrivals are auto-assigned rooms.</summary>
    public TimeOnly AutoAssignTime { get; private set; } = DefaultAutoAssignTime;
    public IdRequirement IdRequirement { get; private set; } = IdRequirement.AllAdults;
    /// <summary>When on, a document only counts at check-in if it has a scan.</summary>
    public bool RequireIdScan { get; private set; }
    /// <summary>Check-in before <see cref="CheckInTime"/> on the arrival date is allowed.</summary>
    public bool AllowEarlyCheckIn { get; private set; } = true;
    /// <summary>Card pre-authorisation per night on top of the stay balance.</summary>
    public decimal IncidentalHoldPerNight { get; private set; } = DefaultIncidentalHoldPerNight;
    /// <summary>House terms printed on the registration card.</summary>
    public string? RegistrationTerms { get; private set; }
    /// <summary>In-house folios with a balance above this are flagged on the dashboard.</summary>
    public decimal BalanceAlertThreshold { get; private set; } = 1000m;

    public void SetFrontDeskSettings(TimeOnly noShowCutoff, TimeOnly autoAssign, IdRequirement idRequirement, bool requireIdScan, bool allowEarlyCheckIn,
        decimal incidentalHoldPerNight, string? registrationTerms, decimal balanceAlertThreshold)
    {
        if (incidentalHoldPerNight < 0m || balanceAlertThreshold < 0m) throw new DomainException("Amounts cannot be negative.");
        var terms = Text.Clean(registrationTerms);
        if (terms?.Length > MaxRegistrationTermsLength) throw new DomainException($"The house terms can be at most {MaxRegistrationTermsLength} characters.");
        NoShowCutoffTime = noShowCutoff;
        AutoAssignTime = autoAssign;
        IdRequirement = idRequirement;
        RequireIdScan = requireIdScan;
        AllowEarlyCheckIn = allowEarlyCheckIn;
        IncidentalHoldPerNight = Math.Round(incidentalHoldPerNight, 2, MidpointRounding.AwayFromZero);
        RegistrationTerms = terms;
        BalanceAlertThreshold = Math.Round(balanceAlertThreshold, 2, MidpointRounding.AwayFromZero);
    }

    // ---------- Housekeeping and stay fee settings (Phase 7) ----------

    public static readonly TimeOnly DefaultHousekeepingTaskTime = new(6, 0);
    public static readonly TimeOnly DefaultTurndownTime = new(18, 0);
    public static readonly TimeOnly DefaultLateCheckOutFullNightAfter = new(18, 0);
    public static readonly TimeOnly DefaultEarlyCheckInFullNightBefore = new(6, 0);

    /// <summary>Property-local time from which the day's cleaning tasks are generated.</summary>
    public TimeOnly HousekeepingTaskTime { get; private set; } = DefaultHousekeepingTaskTime;
    public bool TurndownEnabled { get; private set; }
    public TimeOnly TurndownTime { get; private set; } = DefaultTurndownTime;
    /// <summary>0 = no scheduled deep cleans.</summary>
    public int DeepCleanEveryDays { get; private set; }
    /// <summary>When on, only Inspected rooms are ready for arrivals.</summary>
    public bool InspectionRequired { get; private set; }
    public bool LateCheckOutFeeEnabled { get; private set; } = true;
    public int LateCheckOutGraceMinutes { get; private set; } = 30;
    public TimeOnly LateCheckOutFullNightAfter { get; private set; } = DefaultLateCheckOutFullNightAfter;
    public decimal LateCheckOutHalfPercent { get; private set; } = 50m;
    public bool EarlyCheckInFeeEnabled { get; private set; } = true;
    public int EarlyCheckInGraceMinutes { get; private set; } = 60;
    public TimeOnly EarlyCheckInFullNightBefore { get; private set; } = DefaultEarlyCheckInFullNightBefore;
    public decimal EarlyCheckInHalfPercent { get; private set; } = 50m;

    public void SetHousekeepingSettings(TimeOnly taskTime, bool turndownEnabled, TimeOnly turndownTime, int deepCleanEveryDays, bool inspectionRequired,
        int lateGraceMinutes, TimeOnly lateFullNightAfter, decimal lateHalfPercent, bool earlyFeeEnabled, int earlyGraceMinutes,
        TimeOnly earlyFullNightBefore, decimal earlyHalfPercent, bool lateFeeEnabled = true)
    {
        if (deepCleanEveryDays is < 0 or > 365) throw new DomainException("Deep clean days must be between 0 and 365.");
        if (lateGraceMinutes is < 0 or > 240 || earlyGraceMinutes is < 0 or > 240) throw new DomainException("Grace minutes must be between 0 and 240.");
        if (lateHalfPercent is < 0m or > 100m || earlyHalfPercent is < 0m or > 100m) throw new DomainException("Percentages must be between 0 and 100.");
        if (lateFullNightAfter <= CheckOutTime) throw new DomainException("The full-night time for late check-out must be after the check-out time.");
        if (earlyFullNightBefore >= CheckInTime) throw new DomainException("The full-night time for early check-in must be before the check-in time.");
        HousekeepingTaskTime = taskTime;
        TurndownEnabled = turndownEnabled;
        TurndownTime = turndownTime;
        DeepCleanEveryDays = deepCleanEveryDays;
        InspectionRequired = inspectionRequired;
        LateCheckOutFeeEnabled = lateFeeEnabled;
        LateCheckOutGraceMinutes = lateGraceMinutes;
        LateCheckOutFullNightAfter = lateFullNightAfter;
        LateCheckOutHalfPercent = lateHalfPercent;
        EarlyCheckInFeeEnabled = earlyFeeEnabled;
        EarlyCheckInGraceMinutes = earlyGraceMinutes;
        EarlyCheckInFullNightBefore = earlyFullNightBefore;
        EarlyCheckInHalfPercent = earlyHalfPercent;
    }

    // ---------- Night audit and reporting settings (Phase 8) ----------

    public static readonly TimeOnly DefaultEarliestManualAuditTime = new(18, 0);
    public const decimal DefaultShiftVarianceThreshold = 50m;

    /// <summary>Approved default 1: rooms available = physical rooms − out-of-order rooms.</summary>
    public bool OccupancyExcludesOutOfOrder { get; private set; } = true;
    /// <summary>Approved default 8: a manual audit for business date D may start from this local time on D.</summary>
    public TimeOnly EarliestManualAuditTime { get; private set; } = DefaultEarliestManualAuditTime;
    /// <summary>Approved default 6: a cash variance above this needs a supervisor's sign-off.</summary>
    public decimal ShiftVarianceThreshold { get; private set; } = DefaultShiftVarianceThreshold;

    public void SetAuditSettings(bool occupancyExcludesOutOfOrder, TimeOnly earliestManualAudit, decimal shiftVarianceThreshold)
    {
        if (shiftVarianceThreshold < 0m) throw new DomainException("The variance threshold cannot be negative.");
        if (earliestManualAudit < new TimeOnly(12, 0)) throw new DomainException("The earliest manual audit time must be 12:00 or later.");
        OccupancyExcludesOutOfOrder = occupancyExcludesOutOfOrder;
        EarliestManualAuditTime = earliestManualAudit;
        ShiftVarianceThreshold = Math.Round(shiftVarianceThreshold, 2, MidpointRounding.AwayFromZero);
    }
}

/// <summary>Which guests must show an identity document at check-in (doc 1(d)).</summary>
public enum IdRequirement
{
    None = 0,
    /// <summary>The primary guest of each room.</summary>
    PrimaryGuest = 1,
    /// <summary>Every adult on each room line (children never).</summary>
    AllAdults = 2,
}
