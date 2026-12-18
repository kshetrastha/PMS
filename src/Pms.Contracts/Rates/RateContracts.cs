using System.Text.Json.Serialization;
using Pms.Contracts.Common;

namespace Pms.Contracts.Rates;

// Wire copies of domain enums, serialised as strings. Flags are sent as lists.

[JsonConverter(typeof(JsonStringEnumConverter<ChargeCategory>))]
public enum ChargeCategory { Room = 1, FoodAndBeverage = 2, Minibar = 4, Other = 8 }

[JsonConverter(typeof(JsonStringEnumConverter<TaxType>))]
public enum TaxType { Percentage, FixedPerRoomPerNight, FixedPerStay }

[JsonConverter(typeof(JsonStringEnumConverter<TaxExemptionKind>))]
public enum TaxExemptionKind { None, NationalityIn, NationalityNotIn }

[JsonConverter(typeof(JsonStringEnumConverter<RatePlanType>))]
public enum RatePlanType { Bar, Standard, Dynamic, Package, Ota, Corporate, Group }

[JsonConverter(typeof(JsonStringEnumConverter<MealPlan>))]
public enum MealPlan { RoomOnly, Breakfast, HalfBoard, FullBoard, AllInclusive }

/// <summary>Revenue (default) sells rooms; Complimentary and HouseUse rooms are occupied but not rooms sold (Phase 8, approved default 2).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomUse>))]
public enum RoomUse { Revenue, Complimentary, HouseUse }

[JsonConverter(typeof(JsonStringEnumConverter<SalesChannel>))]
public enum SalesChannel { FrontDesk = 1, Website = 2, Ota = 4, Corporate = 8, Gds = 16 }

[JsonConverter(typeof(JsonStringEnumConverter<PriceAdjustmentType>))]
public enum PriceAdjustmentType { Percent, Fixed }

[JsonConverter(typeof(JsonStringEnumConverter<ComponentValueType>))]
public enum ComponentValueType { Amount, PercentOfPrice }

[JsonConverter(typeof(JsonStringEnumConverter<PostingFrequency>))]
public enum PostingFrequency { PerNight, PerStay, PerPersonPerNight }

[JsonConverter(typeof(JsonStringEnumConverter<DynamicRuleKind>))]
public enum DynamicRuleKind { Occupancy, DayOfWeek, LeadTime }

[JsonConverter(typeof(JsonStringEnumConverter<DepositType>))]
public enum DepositType { None, FixedAmount, PercentOfStay, FirstNights }

[JsonConverter(typeof(JsonStringEnumConverter<DepositDue>))]
public enum DepositDue { AtBooking, DaysBeforeArrival }

[JsonConverter(typeof(JsonStringEnumConverter<PenaltyType>))]
public enum PenaltyType { None, FirstNight, PercentOfStay, FixedAmount }

[JsonConverter(typeof(JsonStringEnumConverter<ChannelType>))]
public enum ChannelType { Ota, Gds, Direct, Wholesale }

/// <summary>GET list endpoints of the Rates module. sortBy depends on the endpoint. Filter: isActive.</summary>
public class RatesListQuery : ListQuery
{
    public bool? IsActive { get; set; }
}

// ---------- Taxes (doc 4(b)) ----------

/// <summary>GET /api/v1/taxes. sortBy: order (default) | code | effectiveFrom. Filters: isActive, onDate (in force on that date).</summary>
public sealed class TaxListQuery : RatesListQuery
{
    public DateOnly? OnDate { get; set; }
}

public sealed record TaxRequest
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public TaxType Type { get; init; }
    /// <summary>Percent for Percentage taxes (8 = 8%).</summary>
    public decimal? Rate { get; init; }
    /// <summary>Amount in the property currency for fixed taxes.</summary>
    public decimal? Amount { get; init; }
    public DateOnly EffectiveFrom { get; init; }
    public DateOnly? EffectiveTo { get; init; }
    public IReadOnlyList<ChargeCategory> AppliesTo { get; init; } = [];
    public int CalculationOrder { get; init; }
    public bool CompoundOnPriorTaxes { get; init; }
    /// <summary>True: inside the price on tax-inclusive plans. False: always added on top.</summary>
    public bool IsInclusive { get; init; } = true;
    public string? RevenueAccountCode { get; init; }
    public TaxExemptionKind ExemptionKind { get; init; }
    public IReadOnlyList<string> ExemptionCountries { get; init; } = [];
    public bool IsActive { get; init; } = true;
    public uint Version { get; init; }
}

public sealed record TaxItem(
    Guid Id, string Code, string Name, TaxType Type, decimal? Rate, decimal? Amount, string CurrencyCode,
    DateOnly EffectiveFrom, DateOnly? EffectiveTo, IReadOnlyList<ChargeCategory> AppliesTo, int CalculationOrder,
    bool CompoundOnPriorTaxes, bool IsInclusive, string? RevenueAccountCode,
    TaxExemptionKind ExemptionKind, IReadOnlyList<string> ExemptionCountries, bool IsActive, bool InForceToday, uint Version);

// ---------- Rate plans (doc 8(c)) ----------

/// <summary>GET /api/v1/rate-plans. sortBy: sortOrder (default) | code | name | type. Filters: isActive, type, roomTypeId.</summary>
public sealed class RatePlanListQuery : RatesListQuery
{
    public RatePlanType? Type { get; set; }
    public Guid? RoomTypeId { get; set; }
}

public sealed record RatePlanListItem(
    Guid Id, string Code, string Name, RatePlanType Type, MealPlan MealPlan, string CurrencyCode,
    DateOnly? ValidFrom, DateOnly? ValidTo, IReadOnlyList<SalesChannel> Channels, bool TaxInclusive, bool UseDynamicPricing,
    string? ParentCode, string? ChannelName, IReadOnlyList<string> RoomTypes, int SortOrder, bool IsActive);

public sealed record RatePlanRoomTypePriceDto(Guid RoomTypeId, decimal BasePrice, decimal ExtraAdultPrice, decimal ExtraChildPrice);

public sealed record PackageComponentDto(
    string Name, ChargeCategory Category, ComponentValueType ValueType, decimal Value, PostingFrequency Frequency, string? RevenueAccountCode);

public abstract record RatePlanFields
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public RatePlanType Type { get; init; }
    public MealPlan MealPlan { get; init; }
    public RoomUse RoomUse { get; init; }
    /// <summary>Phase 9: offered on the internet booking engine (public API).</summary>
    public bool SoldOnIbe { get; init; }
    public DateOnly? ValidFrom { get; init; }
    public DateOnly? ValidTo { get; init; }
    public IReadOnlyList<SalesChannel> Channels { get; init; } = [SalesChannel.FrontDesk, SalesChannel.Website];
    public bool TaxInclusive { get; init; }
    public bool UseDynamicPricing { get; init; }
    public Guid? CancellationPolicyId { get; init; }
    public Guid? DepositPolicyId { get; init; }
    public int SortOrder { get; init; }

    /// <summary>Own prices per room type. For derived (OTA) plans only RoomTypeId is used: prices come from the parent.</summary>
    public IReadOnlyList<RatePlanRoomTypePriceDto> RoomTypes { get; init; } = [];

    /// <summary>OTA / derived plan: parent (usually BAR), markup (+) or markdown (−), rate parity.</summary>
    public Guid? ParentRatePlanId { get; init; }
    public Guid? ChannelId { get; init; }
    public PriceAdjustmentType? ParentAdjustmentType { get; init; }
    public decimal? ParentAdjustmentValue { get; init; }
    public bool RateParity { get; init; }

    /// <summary>Package plans: components carved out of the nightly price. Taxes come from the tax configuration.</summary>
    public string? RoomRevenueAccountCode { get; init; }
    public IReadOnlyList<PackageComponentDto> Components { get; init; } = [];
}

public sealed record CreateRatePlanRequest : RatePlanFields;

public sealed record UpdateRatePlanRequest : RatePlanFields
{
    public bool IsActive { get; init; } = true;
    public uint Version { get; init; }
}

public sealed record RatePlanDetail : RatePlanFields
{
    public Guid Id { get; init; }
    public string CurrencyCode { get; init; } = string.Empty;
    public bool IsActive { get; init; }
    public uint Version { get; init; }
}

// ---------- Seasons (8(c)(1)) ----------

public sealed record DateRangeDto(DateOnly From, DateOnly To);
public sealed record SeasonPriceDto(Guid RatePlanId, Guid RoomTypeId, decimal Price);

public sealed record SeasonRequest
{
    public string Name { get; init; } = string.Empty;
    public int Priority { get; init; }
    public IReadOnlyList<DateRangeDto> Ranges { get; init; } = [];
    public bool IsActive { get; init; } = true;
    public uint Version { get; init; }
}

public sealed record SeasonPricesRequest(IReadOnlyList<SeasonPriceDto> Prices, uint Version);

public sealed record SeasonItem(Guid Id, string Name, int Priority, IReadOnlyList<DateRangeDto> Ranges, int PriceCount, bool IsActive, uint Version);

public sealed record SeasonDetail(Guid Id, string Name, int Priority, IReadOnlyList<DateRangeDto> Ranges, IReadOnlyList<SeasonPriceDto> Prices, bool IsActive, uint Version);

// ---------- Dynamic pricing rules (2(e)(1), 8(c)(2)) ----------

public sealed record DynamicRuleRequest
{
    public string Name { get; init; } = string.Empty;
    public DynamicRuleKind Kind { get; init; }
    public Guid? RatePlanId { get; init; }
    public Guid? RoomTypeId { get; init; }
    public int Priority { get; init; }
    public PriceAdjustmentType AdjustmentType { get; init; }
    public decimal AdjustmentValue { get; init; }
    public decimal? OccupancyFrom { get; init; }
    public decimal? OccupancyTo { get; init; }
    public IReadOnlyList<DayOfWeek> Days { get; init; } = [];
    public int? LeadDaysFrom { get; init; }
    public int? LeadDaysTo { get; init; }
    public bool IsActive { get; init; } = true;
    public uint Version { get; init; }
}

public sealed record DynamicRuleItem(
    Guid Id, string Name, DynamicRuleKind Kind, Guid? RatePlanId, string? RatePlanCode, Guid? RoomTypeId, string? RoomTypeCode, int Priority,
    PriceAdjustmentType AdjustmentType, decimal AdjustmentValue, decimal? OccupancyFrom, decimal? OccupancyTo,
    IReadOnlyList<DayOfWeek> Days, int? LeadDaysFrom, int? LeadDaysTo, string Condition, bool IsActive, uint Version);

// ---------- Policies and channels (2(f), 8(c)(5)) ----------

public sealed record DepositPolicyRequest
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public DepositType Type { get; init; }
    public decimal Value { get; init; }
    public int Nights { get; init; }
    public DepositDue Due { get; init; }
    public int DueDaysBeforeArrival { get; init; }
    public bool IsActive { get; init; } = true;
    public uint Version { get; init; }
}

public sealed record DepositPolicyItem(
    Guid Id, string Code, string Name, string? Description, DepositType Type, decimal Value, int Nights, DepositDue Due,
    int DueDaysBeforeArrival, string Summary, bool IsActive, uint Version);

public sealed record CancellationPolicyRequest
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public int FreeCancellationHours { get; init; }
    public PenaltyType PenaltyType { get; init; }
    public decimal PenaltyValue { get; init; }
    public PenaltyType NoShowPenaltyType { get; init; }
    public decimal NoShowPenaltyValue { get; init; }
    public bool IsActive { get; init; } = true;
    public uint Version { get; init; }
}

public sealed record CancellationPolicyItem(
    Guid Id, string Code, string Name, string? Description, int FreeCancellationHours, PenaltyType PenaltyType, decimal PenaltyValue,
    PenaltyType NoShowPenaltyType, decimal NoShowPenaltyValue, string Summary, bool IsActive, uint Version);

public sealed record ChannelRequest(string Code, string Name, ChannelType Type, bool IsActive = true, uint Version = 0, bool FreeSell = false);
public sealed record ChannelItem(Guid Id, string Code, string Name, ChannelType Type, int RatePlanCount, bool IsActive, uint Version, bool FreeSell = false);

// ---------- Calendar, overrides, restrictions (8(c), 8(c)(3)) ----------

/// <summary>GET /api/v1/rates/calendar?ratePlanId=&amp;from=&amp;days= (days 1–62).</summary>
public sealed record RateCalendarQuery(Guid RatePlanId, DateOnly From, int Days = 14);

public sealed record RateCalendarCell(
    DateOnly Date, decimal Price, bool IsOverride, string? OverrideReason, string? SeasonName, bool FloorApplied, bool HasDynamicAdjustment,
    int? MinStay, int? MaxStay, bool ClosedToArrival, bool ClosedToDeparture, bool StopSell);

public sealed record RateCalendarRow(Guid RoomTypeId, string RoomTypeCode, string RoomTypeName, decimal MinimumRate, IReadOnlyList<RateCalendarCell> Cells);

public sealed record RateCalendarResponse(
    Guid RatePlanId, string RatePlanCode, string CurrencyCode, bool IsDerived, DateOnly From, IReadOnlyList<DateOnly> Dates, IReadOnlyList<RateCalendarRow> Rows);

/// <summary>
/// POST /api/v1/rates/overrides: sets (Price) or removes (Price = null) the override for every date in the range,
/// for the listed room types, on the given days of the week (empty = all). A reason is required either way.
/// </summary>
public sealed record SetRateOverridesRequest
{
    public Guid RatePlanId { get; init; }
    public IReadOnlyList<Guid> RoomTypeIds { get; init; } = [];
    public DateOnly From { get; init; }
    public DateOnly To { get; init; }
    public IReadOnlyList<DayOfWeek> Days { get; init; } = [];
    public decimal? Price { get; init; }
    public string Reason { get; init; } = string.Empty;
}

/// <summary>
/// POST /api/v1/rates/restrictions: replaces the restrictions for every date in the range. RatePlanId/RoomTypeIds may be
/// null/empty to mean "all". All values empty/false clears them.
/// </summary>
public sealed record SetRestrictionsRequest
{
    public Guid? RatePlanId { get; init; }
    public IReadOnlyList<Guid> RoomTypeIds { get; init; } = [];
    public DateOnly From { get; init; }
    public DateOnly To { get; init; }
    public IReadOnlyList<DayOfWeek> Days { get; init; } = [];
    public int? MinStay { get; init; }
    public int? MaxStay { get; init; }
    public bool ClosedToArrival { get; init; }
    public bool ClosedToDeparture { get; init; }
    public bool StopSell { get; init; }
}

public sealed record BulkChangeResponse(int Changed);

public sealed record RateOverrideDto(Guid Id, Guid RoomTypeId, DateOnly Date, decimal Price, string Reason, bool IsActive);

// ---------- Quote (the single source of truth for prices) ----------

/// <summary>POST /api/v1/rates/quote.</summary>
public sealed record RateQuoteRequest
{
    public Guid RatePlanId { get; init; }
    public Guid RoomTypeId { get; init; }
    public DateOnly Arrival { get; init; }
    public DateOnly Departure { get; init; }
    public int Adults { get; init; } = 1;
    public int Children { get; init; }
    /// <summary>ISO 3166 two-letter code; drives tax exemptions (e.g. Tourism Tax). Unknown = taxes flagged conditional.</summary>
    public string? Nationality { get; init; }
}

public sealed record QuoteAdjustmentDto(string Rule, DynamicRuleKind Kind, decimal Amount);
public sealed record QuoteComponentDto(string Name, ChargeCategory Category, decimal Amount, string? RevenueAccountCode);
public sealed record QuoteTaxDto(string Code, string Name, decimal Amount, bool IncludedInPrice, bool Conditional, string? RevenueAccountCode);

public sealed record QuoteNightDto(
    DateOnly Date, decimal BasePrice, string? SeasonName, decimal? SeasonPrice, int ExtraAdults, int ExtraChildren, decimal ExtraPersonsAmount,
    IReadOnlyList<QuoteAdjustmentDto> Adjustments, decimal? ParentPrice, decimal? OverridePrice, string? OverrideReason, bool FloorApplied,
    decimal Price, IReadOnlyList<QuoteComponentDto> Components, IReadOnlyList<QuoteTaxDto> Taxes, decimal RoomRevenue, decimal Total);

public sealed record QuoteIssueDto(string Code, string Message, DateOnly? Date);
public sealed record QuoteDepositDto(decimal Amount, DateOnly DueDate, string PolicyName);
public sealed record QuoteCancellationDto(string PolicyName, DateTime FreeUntilLocal, DateTime FreeUntilUtc, decimal Penalty, decimal NoShowPenalty);

public sealed record RateQuoteResponse(
    Guid RatePlanId, string RatePlanCode, Guid RoomTypeId, string RoomTypeCode, DateOnly Arrival, DateOnly Departure, int Nights,
    int Adults, int Children, string CurrencyCode, IReadOnlyList<QuoteNightDto> NightlyBreakdown,
    decimal TotalPrice, decimal TotalTaxes, decimal TotalTaxesAddedOnTop, decimal Total, bool Sellable,
    IReadOnlyList<QuoteIssueDto> Violations, IReadOnlyList<QuoteIssueDto> Warnings,
    QuoteDepositDto? Deposit, QuoteCancellationDto? Cancellation);

/// <summary>POST /api/v1/rates/package-breakdown: live breakdown for the package builder (unsaved components).</summary>
public sealed record PackageBreakdownRequest
{
    public decimal Price { get; init; }
    public bool TaxInclusive { get; init; } = true;
    public DateOnly? Date { get; init; }
    public int Adults { get; init; } = 2;
    public int Children { get; init; }
    public string? Nationality { get; init; }
    public IReadOnlyList<PackageComponentDto> Components { get; init; } = [];
}

public sealed record PackageBreakdownResponse(
    string CurrencyCode, DateOnly Date, decimal Price, IReadOnlyList<QuoteComponentDto> Components, IReadOnlyList<QuoteTaxDto> Taxes,
    decimal RoomRevenue, decimal Total, IReadOnlyList<QuoteIssueDto> Warnings);
