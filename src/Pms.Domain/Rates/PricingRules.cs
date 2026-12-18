using Pms.Domain.Common;

namespace Pms.Domain.Rates;

/// <summary>
/// A season (doc 8(c)(1)): named date ranges with a priority. Where seasons overlap, the highest priority wins;
/// two overlapping seasons with the same priority are rejected when saved.
/// </summary>
public class Season : BaseEntity, IPropertyScoped, ISoftDeletable
{
    public const int MaxRanges = 24;

    private readonly List<SeasonDateRange> _ranges = [];
    private readonly List<SeasonPrice> _prices = [];

    private Season() { }

    public Season(Guid propertyId, string name, int priority)
    {
        PropertyId = propertyId;
        Update(name, priority);
    }

    public Guid PropertyId { get; private set; }
    public string Name { get; private set; } = default!;
    /// <summary>Higher wins.</summary>
    public int Priority { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public IReadOnlyCollection<SeasonDateRange> Ranges => _ranges;
    public IReadOnlyCollection<SeasonPrice> Prices => _prices;

    public void Update(string name, int priority)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("A season needs a name.");
        Name = name.Trim();
        Priority = priority;
    }

    public void SetRanges(IEnumerable<(DateOnly From, DateOnly To)> ranges)
    {
        var list = ranges.OrderBy(r => r.From).ToList();
        if (list.Count == 0) throw new DomainException("A season needs at least one date range.");
        if (list.Count > MaxRanges) throw new DomainException($"A season can have at most {MaxRanges} date ranges.");
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].To < list[i].From) throw new DomainException("A date range ends before it starts.");
            if (i > 0 && list[i].From <= list[i - 1].To) throw new DomainException("The season's date ranges overlap.");
        }
        _ranges.Clear();
        _ranges.AddRange(list.Select(r => new SeasonDateRange(Id, r.From, r.To)));
    }

    public void SetPrices(IEnumerable<(Guid RatePlanId, Guid RoomTypeId, Money Price)> prices)
    {
        var list = prices.ToList();
        if (list.Select(p => (p.RatePlanId, p.RoomTypeId)).Distinct().Count() != list.Count) throw new DomainException("A price is listed twice.");
        if (list.Any(p => p.Price.Amount < 0)) throw new DomainException("Prices cannot be negative.");
        _prices.RemoveAll(e => list.All(p => p.RatePlanId != e.RatePlanId || p.RoomTypeId != e.RoomTypeId));
        foreach (var p in list)
        {
            var existing = _prices.FirstOrDefault(e => e.RatePlanId == p.RatePlanId && e.RoomTypeId == p.RoomTypeId);
            if (existing is null) _prices.Add(new SeasonPrice(Id, p.RatePlanId, p.RoomTypeId, p.Price));
            else existing.SetPrice(p.Price);
        }
    }

    public bool Covers(DateOnly date) => IsActive && _ranges.Any(r => r.From <= date && r.To >= date);

    public bool OverlapsWith(Season other) =>
        _ranges.Any(a => other._ranges.Any(b => a.From <= b.To && b.From <= a.To));

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>Owned row: one inclusive date range of a season.</summary>
public class SeasonDateRange
{
    private SeasonDateRange() { }

    internal SeasonDateRange(Guid seasonId, DateOnly from, DateOnly to)
    {
        Id = Guid.CreateVersion7();
        SeasonId = seasonId;
        From = from;
        To = to;
    }

    public Guid Id { get; private set; }
    public Guid SeasonId { get; private set; }
    public DateOnly From { get; private set; }
    public DateOnly To { get; private set; }
}

/// <summary>Link row with a value: the season price of a room type under a rate plan (replaces the plan's base price).</summary>
public class SeasonPrice
{
    private SeasonPrice() { }

    internal SeasonPrice(Guid seasonId, Guid ratePlanId, Guid roomTypeId, Money price)
    {
        SeasonId = seasonId;
        RatePlanId = ratePlanId;
        RoomTypeId = roomTypeId;
        Price = price;
    }

    public Guid SeasonId { get; private set; }
    public Guid RatePlanId { get; private set; }
    public Guid RoomTypeId { get; private set; }
    public Money Price { get; private set; } = default!;

    internal void SetPrice(Money price) => Price = price;
}

public enum DynamicRuleKind { Occupancy, DayOfWeek, LeadTime }

[Flags]
public enum DaysOfWeek
{
    None = 0,
    Sunday = 1, Monday = 2, Tuesday = 4, Wednesday = 8, Thursday = 16, Friday = 32, Saturday = 64,
    All = 127,
}

/// <summary>
/// A dynamic pricing rule (doc 2(e)(1), 8(c)(2)). Within each kind the highest-priority matching rule applies;
/// the kinds stack in the order occupancy, day of week, lead time. The result never goes below the room type's minimum rate.
/// </summary>
public class DynamicPricingRule : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private DynamicPricingRule() { }

    public DynamicPricingRule(Guid propertyId, string name, DynamicRuleKind kind)
    {
        PropertyId = propertyId;
        Name = name.Trim();
        Kind = kind;
    }

    public Guid PropertyId { get; private set; }
    public string Name { get; private set; } = default!;
    public DynamicRuleKind Kind { get; private set; }
    /// <summary>Null = every plan that uses dynamic pricing.</summary>
    public Guid? RatePlanId { get; private set; }
    /// <summary>Null = every room type.</summary>
    public Guid? RoomTypeId { get; private set; }
    public int Priority { get; private set; }
    public PriceAdjustmentType AdjustmentType { get; private set; }
    /// <summary>Percent (15 = +15%) or amount; negative lowers the price.</summary>
    public decimal AdjustmentValue { get; private set; }

    /// <summary>Occupancy band in percent, inclusive (e.g. 80.01–100).</summary>
    public decimal? OccupancyFrom { get; private set; }
    public decimal? OccupancyTo { get; private set; }
    public DaysOfWeek Days { get; private set; }
    /// <summary>Days between booking (business date) and arrival, inclusive band.</summary>
    public int? LeadDaysFrom { get; private set; }
    public int? LeadDaysTo { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Update(string name, DynamicRuleKind kind, Guid? ratePlanId, Guid? roomTypeId, int priority,
        PriceAdjustmentType adjustmentType, decimal adjustmentValue,
        decimal? occupancyFrom, decimal? occupancyTo, DaysOfWeek days, int? leadDaysFrom, int? leadDaysTo)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("A rule needs a name.");
        if (adjustmentType == PriceAdjustmentType.Percent && adjustmentValue <= -100) throw new DomainException("A reduction must be less than 100%.");
        switch (kind)
        {
            case DynamicRuleKind.Occupancy:
                if (occupancyFrom is not { } of || occupancyTo is not { } ot || of < 0 || ot > 100 || ot < of)
                    throw new DomainException("An occupancy rule needs a band between 0 and 100%.");
                days = DaysOfWeek.None; leadDaysFrom = leadDaysTo = null;
                break;
            case DynamicRuleKind.DayOfWeek:
                if (days == DaysOfWeek.None) throw new DomainException("Choose at least one day of the week.");
                occupancyFrom = occupancyTo = null; leadDaysFrom = leadDaysTo = null;
                break;
            case DynamicRuleKind.LeadTime:
                if (leadDaysFrom is not { } lf || lf < 0 || (leadDaysTo is { } lt && lt < lf))
                    throw new DomainException("A lead-time rule needs a band of days (from ≥ 0).");
                occupancyFrom = occupancyTo = null; days = DaysOfWeek.None;
                break;
        }

        Name = name.Trim();
        Kind = kind;
        RatePlanId = ratePlanId;
        RoomTypeId = roomTypeId;
        Priority = priority;
        AdjustmentType = adjustmentType;
        AdjustmentValue = adjustmentType == PriceAdjustmentType.Fixed ? Math.Round(adjustmentValue, 2, MidpointRounding.AwayFromZero) : adjustmentValue;
        OccupancyFrom = occupancyFrom;
        OccupancyTo = occupancyTo;
        Days = days;
        LeadDaysFrom = leadDaysFrom;
        LeadDaysTo = leadDaysTo;
    }

    public bool AppliesTo(Guid ratePlanId, Guid roomTypeId) =>
        IsActive && (RatePlanId is null || RatePlanId == ratePlanId) && (RoomTypeId is null || RoomTypeId == roomTypeId);

    public bool Matches(DateOnly date, decimal occupancyPercent, int leadDays) => Kind switch
    {
        DynamicRuleKind.Occupancy => occupancyPercent >= OccupancyFrom && occupancyPercent <= OccupancyTo,
        DynamicRuleKind.DayOfWeek => Days.HasFlag(ToFlag(date.DayOfWeek)),
        DynamicRuleKind.LeadTime => leadDays >= LeadDaysFrom && (LeadDaysTo is null || leadDays <= LeadDaysTo),
        _ => false,
    };

    public static DaysOfWeek ToFlag(DayOfWeek day) => (DaysOfWeek)(1 << (int)day);

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>A manual price for one date, rate plan and room type (doc 8(c)). Replaces base, season and dynamic prices. Audited.</summary>
public class RateOverride : BaseEntity, IPropertyScoped, ISoftDeletable
{
    public const int MaxReasonLength = 500;

    private RateOverride() { }

    public RateOverride(Guid propertyId, Guid ratePlanId, Guid roomTypeId, DateOnly date, Money price, string reason)
    {
        PropertyId = propertyId;
        RatePlanId = ratePlanId;
        RoomTypeId = roomTypeId;
        Date = date;
        Set(price, reason);
    }

    public Guid PropertyId { get; private set; }
    public Guid RatePlanId { get; private set; }
    public Guid RoomTypeId { get; private set; }
    public DateOnly Date { get; private set; }
    /// <summary>Price for the base occupancy; extra-person prices still apply.</summary>
    public Money Price { get; private set; } = default!;
    public string Reason { get; private set; } = default!;

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Set(Money price, string reason)
    {
        if (price.Amount < 0) throw new DomainException("An override cannot be negative.");
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("An override needs a reason.");
        Price = price;
        Reason = reason.Trim();
        IsActive = true;
    }

    /// <summary>Removes the override (soft): the row and its history stay.</summary>
    public void Clear(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("Removing an override needs a reason.");
        Reason = reason.Trim();
        IsActive = false;
    }
}

/// <summary>
/// Stay restrictions for one date (doc 8(c)(3)). RatePlanId and RoomTypeId may be null (= all). Where several rows match,
/// the strictest wins: highest min stay, lowest max stay, any closed flag.
/// </summary>
public class RateRestriction : BaseEntity, IPropertyScoped
{
    public const int MaxStayLimit = 365;

    private RateRestriction() { }

    public RateRestriction(Guid propertyId, Guid? ratePlanId, Guid? roomTypeId, DateOnly date)
    {
        PropertyId = propertyId;
        RatePlanId = ratePlanId;
        RoomTypeId = roomTypeId;
        Date = date;
    }

    public Guid PropertyId { get; private set; }
    public Guid? RatePlanId { get; private set; }
    public Guid? RoomTypeId { get; private set; }
    public DateOnly Date { get; private set; }
    public int? MinStay { get; private set; }
    public int? MaxStay { get; private set; }
    public bool ClosedToArrival { get; private set; }
    public bool ClosedToDeparture { get; private set; }
    public bool StopSell { get; private set; }

    public bool IsEmpty => MinStay is null && MaxStay is null && !ClosedToArrival && !ClosedToDeparture && !StopSell;

    public void Set(int? minStay, int? maxStay, bool closedToArrival, bool closedToDeparture, bool stopSell)
    {
        if (minStay is < 1 or > MaxStayLimit || maxStay is < 1 or > MaxStayLimit)
            throw new DomainException($"Stay limits must be between 1 and {MaxStayLimit} nights.");
        if (minStay is { } min && maxStay is { } max && max < min) throw new DomainException("Max stay cannot be less than min stay.");
        MinStay = minStay;
        MaxStay = maxStay;
        ClosedToArrival = closedToArrival;
        ClosedToDeparture = closedToDeparture;
        StopSell = stopSell;
    }

    public bool AppliesTo(Guid ratePlanId, Guid roomTypeId) =>
        (RatePlanId is null || RatePlanId == ratePlanId) && (RoomTypeId is null || RoomTypeId == roomTypeId);
}
