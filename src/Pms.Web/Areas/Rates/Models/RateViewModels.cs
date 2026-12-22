using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Common;
using Pms.Contracts.Rates;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Rates.Models;

// View models for the Rates area. DataAnnotations here are client hints only; the API's FluentValidation is authoritative.

public static class RateFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string Money(decimal amount, string currency) => $"{currency} {amount.ToString("#,##0.00", Inv)}";
    public static string Amount(decimal amount) => amount.ToString("#,##0.00", Inv);
    public static string Number(decimal value) => value.ToString("0.####", Inv);
    public static string Date(DateOnly d) => d.ToString("d MMM yyyy", Inv);
    public static string Range(DateOnly? from, DateOnly? to) => (from, to) switch
    {
        (null, null) => "Always",
        ({ } f, null) => $"From {Date(f)}",
        (null, { } t) => $"Until {Date(t)}",
        ({ } f, { } t) => $"{Date(f)} – {Date(t)}",
    };
    public static string Adjustment(PriceAdjustmentType type, decimal value) =>
        type == PriceAdjustmentType.Percent ? $"{(value >= 0 ? "+" : "")}{Number(value)}%" : $"{(value >= 0 ? "+" : "")}{Amount(value)}";

    public static string Label(Enum value) => value switch
    {
        RatePlanType.Bar => "BAR",
        RatePlanType.Ota => "OTA",
        ChargeCategory.FoodAndBeverage => "F&B",
        SalesChannel.FrontDesk => "Front desk",
        SalesChannel.Gds => "GDS",
        TaxType.FixedPerRoomPerNight => "Fixed per room per night",
        TaxType.FixedPerStay => "Fixed per stay",
        TaxExemptionKind.NationalityIn => "Exempt for nationalities",
        TaxExemptionKind.NationalityNotIn => "Only for nationalities",
        MealPlan.RoomOnly => "Room only",
        MealPlan.HalfBoard => "Half board",
        MealPlan.FullBoard => "Full board",
        MealPlan.AllInclusive => "All inclusive",
        PostingFrequency.PerNight => "Per night",
        PostingFrequency.PerStay => "Per stay",
        PostingFrequency.PerPersonPerNight => "Per person per night",
        ComponentValueType.PercentOfPrice => "% of price",
        DepositType.FixedAmount => "Fixed amount",
        DepositType.PercentOfStay or PenaltyType.PercentOfStay => "% of stay",
        DepositType.FirstNights => "First nights",
        DepositDue.AtBooking => "At booking",
        DepositDue.DaysBeforeArrival => "Days before arrival",
        PenaltyType.FirstNight => "First night",
        PenaltyType.FixedAmount => "Fixed amount",
        DynamicRuleKind.DayOfWeek => "Day of week",
        DynamicRuleKind.LeadTime => "Lead time",
        _ => value.ToString(),
    };

    public static IReadOnlyList<SelectListItem> Options<T>(T selected) where T : struct, Enum => Options<T>((T?)selected);

    public static IReadOnlyList<SelectListItem> Options<T>(T? selected = null, params T[] only) where T : struct, Enum =>
        (only.Length > 0 ? only : Enum.GetValues<T>())
        .Select(v => new SelectListItem(Label(v), v.ToString(), selected is { } s && s.Equals(v))).ToList();

    public static readonly DayOfWeek[] Week =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];
}

/// <summary>Who may do what on a rates page (UI hints from the token's perm claims; the API enforces).</summary>
public sealed record RateRights(bool CanCreate, bool CanUpdate, bool CanDelete);

public sealed record LookupItem(Guid Id, string Code, string Name, bool IsActive);

// ---------- Rate plans ----------

public sealed record RatePlansIndexViewModel(PagedViewModel<RatePlanRowViewModel> List, bool? IsActive, RatePlanType? Type, RateRights Rights)
{
    public IReadOnlyList<SelectListItem> TypeOptions => RateFormat.Options(Type);
}

public sealed record RatePlanRowViewModel(
    Guid Id, string Code, string Name, string Type, string Meal, string Validity, string Channels, string? DerivedFrom,
    string RoomTypes, bool TaxInclusive, bool Dynamic, bool IsActive)
{
    public static RatePlanRowViewModel From(RatePlanListItem p) => new(
        p.Id, p.Code, p.Name, RateFormat.Label(p.Type), RateFormat.Label(p.MealPlan), RateFormat.Range(p.ValidFrom, p.ValidTo),
        string.Join(", ", p.Channels.Select(c => RateFormat.Label(c))),
        p.ParentCode is null ? null : $"{p.ParentCode}{(p.ChannelName is null ? "" : $" · {p.ChannelName}")}",
        string.Join(", ", p.RoomTypes), p.TaxInclusive, p.UseDynamicPricing, p.IsActive);
}

public sealed class PlanRoomTypeRow
{
    public Guid RoomTypeId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal MinimumRate { get; set; }
    public bool Selected { get; set; }
    [Range(0, 99_999_999.99)] public decimal BasePrice { get; set; }
    [Range(0, 99_999_999.99)] public decimal ExtraAdultPrice { get; set; }
    [Range(0, 99_999_999.99)] public decimal ExtraChildPrice { get; set; }
}

public sealed class ComponentRow
{
    [Required, StringLength(64)] public string Name { get; set; } = string.Empty;
    public ChargeCategory Category { get; set; } = ChargeCategory.FoodAndBeverage;
    public ComponentValueType ValueType { get; set; }
    [Range(0, 99_999_999.99)] public decimal Value { get; set; }
    public PostingFrequency Frequency { get; set; } = PostingFrequency.PerPersonPerNight;
    [StringLength(32)] public string? RevenueAccountCode { get; set; }

    public PackageComponentDto ToDto() => new(Name.Trim(), Category, ValueType, Value, Frequency, RevenueAccountCode);
    public static ComponentRow From(PackageComponentDto c) => new()
    {
        Name = c.Name, Category = c.Category, ValueType = c.ValueType, Value = c.Value, Frequency = c.Frequency, RevenueAccountCode = c.RevenueAccountCode,
    };

    public static IReadOnlyList<SelectListItem> Categories(ChargeCategory selected) =>
        RateFormat.Options<ChargeCategory>(selected, ChargeCategory.FoodAndBeverage, ChargeCategory.Minibar, ChargeCategory.Other);
}

public sealed class RatePlanFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    public string? CurrencyCode { get; set; } // display only; may be blank on a new plan, so it must not be implicitly required

    [Required, StringLength(32), RegularExpression("^[A-Za-z0-9_-]+$", ErrorMessage = "Letters, digits, _ or - only.")]
    public string Code { get; set; } = string.Empty;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    [StringLength(2000)] public string? Description { get; set; }
    public RatePlanType Type { get; set; } = RatePlanType.Standard;
    [Display(Name = "Meal plan")] public MealPlan MealPlan { get; set; }
    [Display(Name = "Room use")] public RoomUse RoomUse { get; set; }
    [Display(Name = "Valid from")] public DateOnly? ValidFrom { get; set; }
    [Display(Name = "Valid to")] public DateOnly? ValidTo { get; set; }
    [Display(Name = "Sold on")] public List<SalesChannel> Channels { get; set; } = [SalesChannel.FrontDesk, SalesChannel.Website];
    [Display(Name = "Prices include taxes")] public bool TaxInclusive { get; set; }
    [Display(Name = "Apply dynamic pricing rules")] public bool UseDynamicPricing { get; set; }
    [Display(Name = "Sell on the hotel website (booking engine)")] public bool SoldOnIbe { get; set; }
    [Display(Name = "Cancellation policy")] public Guid? CancellationPolicyId { get; set; }
    [Display(Name = "Deposit policy")] public Guid? DepositPolicyId { get; set; }
    [Range(0, 9999), Display(Name = "Sort order")] public int SortOrder { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;

    [Display(Name = "Derive prices from")] public Guid? ParentRatePlanId { get; set; }
    [Display(Name = "Channel")] public Guid? ChannelId { get; set; }
    [Display(Name = "Adjustment")] public PriceAdjustmentType ParentAdjustmentType { get; set; }
    [Range(-100, 99_999), Display(Name = "Markup (+) / markdown (−)")] public decimal? ParentAdjustmentValue { get; set; }
    [Display(Name = "Rate parity (never below the parent)")] public bool RateParity { get; set; }

    [StringLength(32), Display(Name = "Room revenue account")] public string? RoomRevenueAccountCode { get; set; }

    public List<PlanRoomTypeRow> RoomTypes { get; set; } = [];
    public List<ComponentRow> Components { get; set; } = [];

    public IReadOnlyList<SelectListItem> ParentOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> ChannelOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> DepositOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> CancellationOptions { get; set; } = [];

    public IReadOnlyList<SelectListItem> TypeOptions => RateFormat.Options(Type);
    public IReadOnlyList<SelectListItem> MealOptions => RateFormat.Options(MealPlan);
    public IReadOnlyList<SelectListItem> RoomUseOptions =>
    [
        new("Revenue (rooms sold)", nameof(RoomUse.Revenue), RoomUse == RoomUse.Revenue),
        new("Complimentary (not sold)", nameof(RoomUse.Complimentary), RoomUse == RoomUse.Complimentary),
        new("House use (not sold)", nameof(RoomUse.HouseUse), RoomUse == RoomUse.HouseUse),
    ];
    public IReadOnlyList<SelectListItem> AdjustmentOptions => RateFormat.Options(ParentAdjustmentType);

    public T Fill<T>(T r) where T : RatePlanFields
    {
        var derived = ParentRatePlanId is not null;
        return r with
        {
            Code = Code.Trim(), Name = Name.Trim(), Description = Description, Type = Type, MealPlan = MealPlan, RoomUse = RoomUse, ValidFrom = ValidFrom, ValidTo = ValidTo,
            Channels = Channels.Distinct().ToList(), TaxInclusive = TaxInclusive, UseDynamicPricing = UseDynamicPricing, SoldOnIbe = SoldOnIbe,
            CancellationPolicyId = CancellationPolicyId, DepositPolicyId = DepositPolicyId, SortOrder = SortOrder,
            RoomTypes = RoomTypes.Where(t => t.Selected)
                .Select(t => derived ? new RatePlanRoomTypePriceDto(t.RoomTypeId, 0, 0, 0) : new RatePlanRoomTypePriceDto(t.RoomTypeId, t.BasePrice, t.ExtraAdultPrice, t.ExtraChildPrice))
                .ToList(),
            ParentRatePlanId = ParentRatePlanId, ChannelId = derived ? ChannelId : null,
            ParentAdjustmentType = derived ? ParentAdjustmentType : null, ParentAdjustmentValue = derived ? ParentAdjustmentValue ?? 0 : null,
            RateParity = derived && RateParity,
            RoomRevenueAccountCode = Type == RatePlanType.Package ? RoomRevenueAccountCode : null,
            Components = Type == RatePlanType.Package ? Components.Where(c => !string.IsNullOrWhiteSpace(c.Name)).Select(c => c.ToDto()).ToList() : [],
        };
    }

    public static RatePlanFormViewModel From(RatePlanDetail d) => new()
    {
        Id = d.Id, Version = d.Version, CurrencyCode = d.CurrencyCode, Code = d.Code, Name = d.Name, Description = d.Description, Type = d.Type,
        MealPlan = d.MealPlan, RoomUse = d.RoomUse, ValidFrom = d.ValidFrom, ValidTo = d.ValidTo, Channels = d.Channels.ToList(), TaxInclusive = d.TaxInclusive,
        UseDynamicPricing = d.UseDynamicPricing, SoldOnIbe = d.SoldOnIbe, CancellationPolicyId = d.CancellationPolicyId, DepositPolicyId = d.DepositPolicyId, SortOrder = d.SortOrder,
        IsActive = d.IsActive, ParentRatePlanId = d.ParentRatePlanId, ChannelId = d.ChannelId,
        ParentAdjustmentType = d.ParentAdjustmentType ?? PriceAdjustmentType.Percent, ParentAdjustmentValue = d.ParentAdjustmentValue, RateParity = d.RateParity,
        RoomRevenueAccountCode = d.RoomRevenueAccountCode, Components = d.Components.Select(ComponentRow.From).ToList(),
        RoomTypes = d.RoomTypes.Select(t => new PlanRoomTypeRow
        {
            RoomTypeId = t.RoomTypeId, Selected = true, BasePrice = t.BasePrice, ExtraAdultPrice = t.ExtraAdultPrice, ExtraChildPrice = t.ExtraChildPrice,
        }).ToList(),
    };
}

public sealed record PackageBreakdownViewModel(
    string? RoomTypeCode, string Price, IReadOnlyList<(string Name, string Detail, string Amount)> Lines, string RoomRevenue, string Total,
    string? TaxesOnTop, IReadOnlyList<string> Warnings, string? Error);

// ---------- Calendar ----------

public sealed record RateCalendarViewModel(
    Guid? RatePlanId, DateOnly From, int Days, IReadOnlyList<SelectListItem> PlanOptions, string? PlanCode, string CurrencyCode, bool IsDerived,
    IReadOnlyList<DateOnly> Dates, IReadOnlyList<CalendarRowViewModel> Rows, bool CanUpdate)
{
    public DateOnly Previous => From.AddDays(-Days);
    public DateOnly Next => From.AddDays(Days);
}

public sealed record CalendarRowViewModel(Guid RoomTypeId, string Code, string Name, string MinimumRate, IReadOnlyList<CalendarCellViewModel> Cells);

public sealed record CalendarCellViewModel(
    DateOnly Date, string Price, bool IsOverride, string Title, bool FloorApplied, bool Dynamic, string? SeasonName, IReadOnlyList<string> Badges, bool StopSell);

public sealed class OverrideFormViewModel
{
    public Guid RatePlanId { get; set; }
    public string RatePlanCode { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    [Display(Name = "Room types")] public List<Guid> RoomTypeIds { get; set; } = [];
    [Required] public DateOnly From { get; set; }
    [Required] public DateOnly To { get; set; }
    [Display(Name = "Only on")] public List<DayOfWeek> Days { get; set; } = [];
    [Range(0, 99_999_999.99), Display(Name = "Price (base occupancy)")] public decimal? Price { get; set; }
    [Display(Name = "Remove the overrides instead")] public bool Remove { get; set; }
    [Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
    public string? CurrentPrice { get; set; }
    public string? CurrentReason { get; set; }
    public IReadOnlyList<SelectListItem> RoomTypeOptions { get; set; } = [];

    public SetRateOverridesRequest ToRequest() => new()
    {
        RatePlanId = RatePlanId, RoomTypeIds = RoomTypeIds, From = From, To = To, Days = Days, Price = Remove ? null : Price, Reason = Reason.Trim(),
    };
}

public sealed class RestrictionsFormViewModel
{
    public Guid? RatePlanId { get; set; }
    public string? RatePlanCode { get; set; }
    [Display(Name = "Apply to every rate plan")] public bool AllPlans { get; set; }
    [Display(Name = "Room types (none = all)")] public List<Guid> RoomTypeIds { get; set; } = [];
    [Required] public DateOnly From { get; set; }
    [Required] public DateOnly To { get; set; }
    [Display(Name = "Only on")] public List<DayOfWeek> Days { get; set; } = [];
    [Range(1, 365), Display(Name = "Min stay")] public int? MinStay { get; set; }
    [Range(1, 365), Display(Name = "Max stay")] public int? MaxStay { get; set; }
    [Display(Name = "Closed to arrival")] public bool ClosedToArrival { get; set; }
    [Display(Name = "Closed to departure")] public bool ClosedToDeparture { get; set; }
    [Display(Name = "Stop sell")] public bool StopSell { get; set; }
    public IReadOnlyList<SelectListItem> RoomTypeOptions { get; set; } = [];

    public SetRestrictionsRequest ToRequest() => new()
    {
        RatePlanId = AllPlans ? null : RatePlanId, RoomTypeIds = RoomTypeIds, From = From, To = To, Days = Days, MinStay = MinStay, MaxStay = MaxStay,
        ClosedToArrival = ClosedToArrival, ClosedToDeparture = ClosedToDeparture, StopSell = StopSell,
    };
}

// ---------- Seasons ----------

public sealed record SeasonsIndexViewModel(PagedViewModel<SeasonRowViewModel> List, bool? IsActive, RateRights Rights);

public sealed record SeasonRowViewModel(Guid Id, string Name, int Priority, IReadOnlyList<string> Ranges, int PriceCount, bool IsActive)
{
    public static SeasonRowViewModel From(SeasonItem s) =>
        new(s.Id, s.Name, s.Priority, s.Ranges.Select(r => RateFormat.Range(r.From, r.To)).ToList(), s.PriceCount, s.IsActive);
}

public sealed class DateRangeRow
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

public sealed class SeasonFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    [Range(0, 1000)] public int Priority { get; set; } = 10;
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public List<DateRangeRow> Ranges { get; set; } = [new()];

    public SeasonRequest ToRequest() => new()
    {
        Name = Name.Trim(), Priority = Priority, IsActive = IsActive, Version = Version,
        Ranges = Ranges.Where(r => r.From is not null || r.To is not null)
            .Select(r => new DateRangeDto(r.From ?? r.To!.Value, r.To ?? r.From!.Value)).ToList(),
    };
}

public sealed class SeasonPriceCell
{
    public Guid RatePlanId { get; set; }
    public Guid RoomTypeId { get; set; }
    public string PlanCode { get; set; } = string.Empty;
    public string RoomTypeCode { get; set; } = string.Empty;
    public string? BasePrice { get; set; }
    [Range(0, 99_999_999.99)] public decimal? Price { get; set; }
}

public sealed class SeasonPricesFormViewModel
{
    public Guid Id { get; set; }
    public uint Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = string.Empty;
    public List<SeasonPriceCell> Cells { get; set; } = [];
}

// ---------- Dynamic rules ----------

public sealed record DynamicRulesIndexViewModel(PagedViewModel<DynamicRuleRowViewModel> List, bool? IsActive, DynamicRuleKind? Kind, RateRights Rights)
{
    public IReadOnlyList<SelectListItem> KindOptions => RateFormat.Options(Kind);
}

public sealed record DynamicRuleRowViewModel(Guid Id, string Name, string Kind, string Scope, int Priority, string Adjustment, string Condition, bool IsActive)
{
    public static DynamicRuleRowViewModel From(DynamicRuleItem r) => new(
        r.Id, r.Name, RateFormat.Label(r.Kind), $"{r.RatePlanCode ?? "All plans"} · {r.RoomTypeCode ?? "all room types"}", r.Priority,
        RateFormat.Adjustment(r.AdjustmentType, r.AdjustmentValue), r.Condition, r.IsActive);
}

public sealed class DynamicRuleFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    public DynamicRuleKind Kind { get; set; }
    [Display(Name = "Rate plan")] public Guid? RatePlanId { get; set; }
    [Display(Name = "Room type")] public Guid? RoomTypeId { get; set; }
    [Range(0, 1000)] public int Priority { get; set; } = 10;
    [Display(Name = "Adjustment")] public PriceAdjustmentType AdjustmentType { get; set; }
    [Range(-100, 99_999), Display(Name = "Value (+ raises, − lowers)")] public decimal AdjustmentValue { get; set; }
    [Range(0, 100), Display(Name = "Occupancy from %")] public decimal? OccupancyFrom { get; set; }
    [Range(0, 100), Display(Name = "Occupancy to %")] public decimal? OccupancyTo { get; set; }
    public List<DayOfWeek> Days { get; set; } = [];
    [Range(0, 999), Display(Name = "Lead days from")] public int? LeadDaysFrom { get; set; }
    [Range(0, 999), Display(Name = "Lead days to")] public int? LeadDaysTo { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public IReadOnlyList<SelectListItem> PlanOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> RoomTypeOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> KindOptions => RateFormat.Options(Kind);
    public IReadOnlyList<SelectListItem> AdjustmentOptions => RateFormat.Options(AdjustmentType);

    public DynamicRuleRequest ToRequest() => new()
    {
        Name = Name.Trim(), Kind = Kind, RatePlanId = RatePlanId, RoomTypeId = RoomTypeId, Priority = Priority, AdjustmentType = AdjustmentType,
        AdjustmentValue = AdjustmentValue,
        OccupancyFrom = Kind == DynamicRuleKind.Occupancy ? OccupancyFrom : null, OccupancyTo = Kind == DynamicRuleKind.Occupancy ? OccupancyTo : null,
        Days = Kind == DynamicRuleKind.DayOfWeek ? Days : [],
        LeadDaysFrom = Kind == DynamicRuleKind.LeadTime ? LeadDaysFrom : null, LeadDaysTo = Kind == DynamicRuleKind.LeadTime ? LeadDaysTo : null,
        IsActive = IsActive, Version = Version,
    };

    public static DynamicRuleFormViewModel From(DynamicRuleItem r) => new()
    {
        Id = r.Id, Version = r.Version, Name = r.Name, Kind = r.Kind, RatePlanId = r.RatePlanId, RoomTypeId = r.RoomTypeId, Priority = r.Priority,
        AdjustmentType = r.AdjustmentType, AdjustmentValue = r.AdjustmentValue, OccupancyFrom = r.OccupancyFrom, OccupancyTo = r.OccupancyTo,
        Days = r.Days.ToList(), LeadDaysFrom = r.LeadDaysFrom, LeadDaysTo = r.LeadDaysTo, IsActive = r.IsActive,
    };
}

// ---------- Policies, channels, taxes: simple list + modal pages ----------

public sealed record SimpleIndexViewModel(string Title, string Icon, string ListId, string Controller, string NewLabel,
    PagedViewModel<SimpleRowViewModel> List, bool? IsActive, bool CanCreate, bool CanEdit, IReadOnlyList<string> Columns, string? Intro = null);

public sealed record SimpleRowViewModel(Guid Id, string Code, string Name, IReadOnlyList<string> Cells, bool IsActive);

public sealed class DepositPolicyFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    [Required, StringLength(32)] public string Code { get; set; } = string.Empty;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    [StringLength(1000)] public string? Description { get; set; }
    [Display(Name = "Deposit")] public DepositType Type { get; set; } = DepositType.FirstNights;
    [Range(0, 99_999_999.99), Display(Name = "Amount or %")] public decimal Value { get; set; }
    [Range(0, 365)] public int Nights { get; set; } = 1;
    [Display(Name = "Due")] public DepositDue Due { get; set; }
    [Range(0, 365), Display(Name = "Days before arrival")] public int DueDaysBeforeArrival { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public IReadOnlyList<SelectListItem> TypeOptions => RateFormat.Options(Type);
    public IReadOnlyList<SelectListItem> DueOptions => RateFormat.Options(Due);

    public DepositPolicyRequest ToRequest() => new()
    {
        Code = Code.Trim(), Name = Name.Trim(), Description = Description, Type = Type, Value = Value, Nights = Nights, Due = Due,
        DueDaysBeforeArrival = DueDaysBeforeArrival, IsActive = IsActive, Version = Version,
    };

    public static DepositPolicyFormViewModel From(DepositPolicyItem p) => new()
    {
        Id = p.Id, Version = p.Version, Code = p.Code, Name = p.Name, Description = p.Description, Type = p.Type, Value = p.Value, Nights = p.Nights,
        Due = p.Due, DueDaysBeforeArrival = p.DueDaysBeforeArrival, IsActive = p.IsActive,
    };
}

public sealed class CancellationPolicyFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    [Required, StringLength(32)] public string Code { get; set; } = string.Empty;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    [StringLength(1000)] public string? Description { get; set; }
    [Range(0, 8760), Display(Name = "Free cancellation until (hours before arrival)")] public int FreeCancellationHours { get; set; } = 24;
    [Display(Name = "Late cancellation penalty")] public PenaltyType PenaltyType { get; set; } = PenaltyType.FirstNight;
    [Range(0, 99_999_999.99), Display(Name = "Amount or %")] public decimal PenaltyValue { get; set; }
    [Display(Name = "No-show penalty")] public PenaltyType NoShowPenaltyType { get; set; } = PenaltyType.FirstNight;
    [Range(0, 99_999_999.99), Display(Name = "Amount or %")] public decimal NoShowPenaltyValue { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public IReadOnlyList<SelectListItem> PenaltyOptions => RateFormat.Options(PenaltyType);
    public IReadOnlyList<SelectListItem> NoShowOptions => RateFormat.Options(NoShowPenaltyType);

    public CancellationPolicyRequest ToRequest() => new()
    {
        Code = Code.Trim(), Name = Name.Trim(), Description = Description, FreeCancellationHours = FreeCancellationHours, PenaltyType = PenaltyType,
        PenaltyValue = PenaltyValue, NoShowPenaltyType = NoShowPenaltyType, NoShowPenaltyValue = NoShowPenaltyValue, IsActive = IsActive, Version = Version,
    };

    public static CancellationPolicyFormViewModel From(CancellationPolicyItem p) => new()
    {
        Id = p.Id, Version = p.Version, Code = p.Code, Name = p.Name, Description = p.Description, FreeCancellationHours = p.FreeCancellationHours,
        PenaltyType = p.PenaltyType, PenaltyValue = p.PenaltyValue, NoShowPenaltyType = p.NoShowPenaltyType, NoShowPenaltyValue = p.NoShowPenaltyValue,
        IsActive = p.IsActive,
    };
}

public sealed class ChannelFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    [Required, StringLength(32)] public string Code { get; set; } = string.Empty;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    public ChannelType Type { get; set; }
    /// <summary>Soft allocations do not cap this channel (doc 2(g)).</summary>
    [Display(Name = "Free sell (soft allocations do not cap this channel)")] public bool FreeSell { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public IReadOnlyList<SelectListItem> TypeOptions => RateFormat.Options(Type);
}

public sealed class TaxFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    public string? CurrencyCode { get; set; } // display only; blank on a new tax, so it must not be implicitly required
    [Required, StringLength(32)] public string Code { get; set; } = string.Empty;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    public TaxType Type { get; set; }
    [Range(0, 100), Display(Name = "Rate %")] public decimal? Rate { get; set; }
    [Range(0, 99_999_999.99)] public decimal? Amount { get; set; }
    [Required, Display(Name = "Effective from")] public DateOnly EffectiveFrom { get; set; }
    [Display(Name = "Effective to")] public DateOnly? EffectiveTo { get; set; }
    [Display(Name = "Applies to")] public List<ChargeCategory> AppliesTo { get; set; } = [ChargeCategory.Room];
    [Range(0, 1000), Display(Name = "Calculation order")] public int CalculationOrder { get; set; } = 10;
    [Display(Name = "Also taxes the taxes calculated before it (compound)")] public bool CompoundOnPriorTaxes { get; set; }
    [Display(Name = "Included in tax-inclusive prices")] public bool IsInclusive { get; set; } = true;
    [StringLength(32), Display(Name = "Revenue account")] public string? RevenueAccountCode { get; set; }
    [Display(Name = "Exemption")] public TaxExemptionKind ExemptionKind { get; set; }
    [StringLength(200), Display(Name = "Countries (ISO codes, comma separated)")] public string? ExemptionCountries { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public IReadOnlyList<SelectListItem> TypeOptions => RateFormat.Options(Type);
    public IReadOnlyList<SelectListItem> ExemptionOptions => RateFormat.Options(ExemptionKind);
    public IReadOnlyList<SelectListItem> CategoryOptions => Enum.GetValues<ChargeCategory>()
        .Select(c => new SelectListItem(RateFormat.Label(c), c.ToString(), AppliesTo.Contains(c))).ToList();

    public TaxRequest ToRequest() => new()
    {
        Code = Code.Trim(), Name = Name.Trim(), Type = Type, Rate = Type == TaxType.Percentage ? Rate : null, Amount = Type == TaxType.Percentage ? null : Amount,
        EffectiveFrom = EffectiveFrom, EffectiveTo = EffectiveTo, AppliesTo = AppliesTo.Distinct().ToList(), CalculationOrder = CalculationOrder,
        CompoundOnPriorTaxes = CompoundOnPriorTaxes, IsInclusive = IsInclusive, RevenueAccountCode = RevenueAccountCode, ExemptionKind = ExemptionKind,
        ExemptionCountries = (ExemptionCountries ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(c => c.ToUpperInvariant()).ToList(),
        IsActive = IsActive, Version = Version,
    };

    public static TaxFormViewModel From(TaxItem t) => new()
    {
        Id = t.Id, Version = t.Version, CurrencyCode = t.CurrencyCode, Code = t.Code, Name = t.Name, Type = t.Type, Rate = t.Rate, Amount = t.Amount,
        EffectiveFrom = t.EffectiveFrom, EffectiveTo = t.EffectiveTo, AppliesTo = t.AppliesTo.ToList(), CalculationOrder = t.CalculationOrder,
        CompoundOnPriorTaxes = t.CompoundOnPriorTaxes, IsInclusive = t.IsInclusive, RevenueAccountCode = t.RevenueAccountCode,
        ExemptionKind = t.ExemptionKind, ExemptionCountries = string.Join(", ", t.ExemptionCountries), IsActive = t.IsActive,
    };
}

// ---------- Quote tester ----------

public sealed class QuoteFormViewModel
{
    [Display(Name = "Rate plan")] public Guid? RatePlanId { get; set; }
    [Display(Name = "Room type")] public Guid? RoomTypeId { get; set; }
    public DateOnly? Arrival { get; set; }
    public DateOnly? Departure { get; set; }
    [Range(1, 20)] public int Adults { get; set; } = 2;
    [Range(0, 20)] public int Children { get; set; }
    [StringLength(2), Display(Name = "Nationality (ISO)")] public string? Nationality { get; set; }
}

public sealed record QuotePageViewModel(QuoteFormViewModel Form, IReadOnlyList<SelectListItem> PlanOptions, IReadOnlyList<SelectListItem> RoomTypeOptions,
    QuoteResultViewModel? Result, IReadOnlyList<string> Errors);

public sealed record QuoteNightViewModel(string Date, string Base, string? Season, string? Extras, IReadOnlyList<string> Adjustments, string? Parent,
    string? Override, bool Floor, string Price, IReadOnlyList<string> Components, IReadOnlyList<string> Taxes, string RoomRevenue, string Total);

public sealed record QuoteResultViewModel(string Title, bool Sellable, IReadOnlyList<QuoteNightViewModel> Nights, string TotalPrice, string TotalTaxes,
    string TaxesOnTop, string Total, IReadOnlyList<string> Violations, IReadOnlyList<string> Warnings, string? Deposit, string? Cancellation)
{
    public static QuoteResultViewModel From(RateQuoteResponse q)
    {
        string M(decimal v) => RateFormat.Money(v, q.CurrencyCode);
        string Tax(QuoteTaxDto t) => $"{t.Name} {RateFormat.Amount(t.Amount)}{(t.IncludedInPrice ? " (incl.)" : "")}{(t.Conditional ? " (if not exempt)" : "")}";
        return new(
            $"{q.RatePlanCode} · {q.RoomTypeCode} · {RateFormat.Date(q.Arrival)} – {RateFormat.Date(q.Departure)} · {q.Nights} night(s) · {q.Adults}A {q.Children}C",
            q.Sellable,
            q.NightlyBreakdown.Select(n => new QuoteNightViewModel(
                n.Date.ToString("ddd d MMM", CultureInfo.InvariantCulture), RateFormat.Amount(n.BasePrice),
                n.SeasonName is null ? null : $"{n.SeasonName}: {RateFormat.Amount(n.SeasonPrice ?? 0)}",
                n.ExtraPersonsAmount == 0 ? null : $"+{RateFormat.Amount(n.ExtraPersonsAmount)} ({n.ExtraAdults}A {n.ExtraChildren}C extra)",
                n.Adjustments.Select(a => $"{a.Rule} {(a.Amount >= 0 ? "+" : "")}{RateFormat.Amount(a.Amount)}").ToList(),
                n.ParentPrice is null ? null : $"Parent {RateFormat.Amount(n.ParentPrice.Value)}",
                n.OverridePrice is null ? null : $"Override {RateFormat.Amount(n.OverridePrice.Value)} — {n.OverrideReason}",
                n.FloorApplied, RateFormat.Amount(n.Price),
                n.Components.Select(c => $"{c.Name} {RateFormat.Amount(c.Amount)}").ToList(), n.Taxes.Select(Tax).ToList(),
                RateFormat.Amount(n.RoomRevenue), RateFormat.Amount(n.Total))).ToList(),
            M(q.TotalPrice), M(q.TotalTaxes), M(q.TotalTaxesAddedOnTop), M(q.Total),
            q.Violations.Select(v => v.Message).ToList(), q.Warnings.Select(v => v.Message).ToList(),
            q.Deposit is { } d ? $"{M(d.Amount)} due {RateFormat.Date(d.DueDate)} ({d.PolicyName})" : null,
            q.Cancellation is { } c
                ? $"{c.PolicyName}: free until {c.FreeUntilLocal.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture)} (property time); then {M(c.Penalty)}; no-show {M(c.NoShowPenalty)}"
                : null);
    }
}

internal static class Paged
{
    public static PagedViewModel<TRow> Of<TItem, TRow>(PagedResponse<TItem> page, Func<TItem, TRow> map, ListQuery query, IDictionary<string, object?> filters) =>
        new(new PagedResponse<TRow>(page.Items.Select(map).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages), query, filters);
}
