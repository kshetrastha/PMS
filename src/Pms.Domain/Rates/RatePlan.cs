using Pms.Domain.Common;
using Pms.Domain.Taxes;

namespace Pms.Domain.Rates;

public enum RatePlanType { Bar, Standard, Dynamic, Package, Ota, Corporate, Group }

public enum RoomUse { Revenue = 0, Complimentary = 1, HouseUse = 2 }

public enum MealPlan { RoomOnly, Breakfast, HalfBoard, FullBoard, AllInclusive }

/// <summary>Where a rate plan may be sold (doc 8(c)).</summary>
[Flags]
public enum SalesChannels
{
    None = 0,
    FrontDesk = 1,
    Website = 2,
    Ota = 4,
    Corporate = 8,
    Gds = 16,
}

/// <summary>How a derived (OTA) plan differs from its parent BAR plan.</summary>
public enum PriceAdjustmentType { Percent, Fixed }

/// <summary>
/// A rate plan (doc 8(c)). It either has its own prices per room type, or (OTA) derives them from a parent plan with a markup.
/// Packages also carry components that are carved out of the package price.
/// </summary>
public class RatePlan : BaseEntity, IPropertyScoped, ISoftDeletable
{
    public const int MaxComponents = 20;

    private readonly List<RatePlanRoomType> _roomTypes = [];
    private readonly List<PackageComponent> _components = [];

    private RatePlan() { }

    public RatePlan(Guid propertyId, string code, string name, RatePlanType type, string currencyCode)
    {
        PropertyId = propertyId;
        CurrencyCode = currencyCode.ToUpperInvariant();
        SetIdentity(code, name, null, type);
        ChannelVisibility = SalesChannels.FrontDesk | SalesChannels.Website;
        UseDynamicPricing = type == RatePlanType.Dynamic;
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string? Description { get; private set; }
    public RatePlanType Type { get; private set; }
    /// <summary>Always the property currency (no FX in this phase).</summary>
    public string CurrencyCode { get; private set; } = default!;
    public MealPlan MealPlan { get; private set; }
    public DateOnly? ValidFrom { get; private set; }
    public DateOnly? ValidTo { get; private set; }
    public SalesChannels ChannelVisibility { get; private set; }
    /// <summary>Prices include the taxes flagged inclusive (they are backed out); others are added on top.</summary>
    public bool TaxInclusive { get; private set; }
    /// <summary>Apply the property's dynamic pricing rules to this plan.</summary>
    public bool UseDynamicPricing { get; private set; }
    public Guid? CancellationPolicyId { get; private set; }
    public Guid? DepositPolicyId { get; private set; }
    public int SortOrder { get; private set; }

    // OTA / derived plans (doc 2(e)(3))
    public Guid? ParentRatePlanId { get; private set; }
    public Guid? ChannelId { get; private set; }
    public PriceAdjustmentType? ParentAdjustmentType { get; private set; }
    /// <summary>Percent (15 = +15%) or amount; negative = markdown.</summary>
    public decimal? ParentAdjustmentValue { get; private set; }
    /// <summary>Never sell below the parent (BAR) price.</summary>
    public bool RateParity { get; private set; }

    // Packages (doc 2(e)(2))
    public string? RoomRevenueAccountCode { get; private set; }

    /// <summary>Phase 8: complimentary and house-use rooms are left out of rooms sold (approved default 2).</summary>
    public RoomUse RoomUse { get; private set; } = RoomUse.Revenue;

    public void SetRoomUse(RoomUse use) => RoomUse = use;
    /// <summary>Phase 9: offered by the internet booking engine (public API).</summary>
    public bool SoldOnIbe { get; private set; }
    public void SetSoldOnIbe(bool sold) => SoldOnIbe = sold;

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public IReadOnlyCollection<RatePlanRoomType> RoomTypes => _roomTypes;
    public IReadOnlyCollection<PackageComponent> Components => _components;

    public bool IsDerived => ParentRatePlanId is not null;

    public void SetIdentity(string code, string name, string? description, RatePlanType type)
    {
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Description = Text.Clean(description);
        Type = type;
    }

    public void SetTerms(MealPlan mealPlan, DateOnly? validFrom, DateOnly? validTo, SalesChannels channels, bool taxInclusive, bool useDynamicPricing,
        Guid? cancellationPolicyId, Guid? depositPolicyId, int sortOrder)
    {
        if (validFrom is { } f && validTo is { } t && t < f) throw new DomainException("The end date cannot be before the start date.");
        MealPlan = mealPlan;
        ValidFrom = validFrom;
        ValidTo = validTo;
        ChannelVisibility = channels;
        TaxInclusive = taxInclusive;
        UseDynamicPricing = useDynamicPricing;
        CancellationPolicyId = cancellationPolicyId;
        DepositPolicyId = depositPolicyId;
        SortOrder = sortOrder;
    }

    public void SetDerivation(Guid? parentRatePlanId, Guid? channelId, PriceAdjustmentType? adjustmentType, decimal? adjustmentValue, bool rateParity)
    {
        if (parentRatePlanId == Id) throw new DomainException("A rate plan cannot derive from itself.");
        if (parentRatePlanId is null)
        {
            ParentRatePlanId = null;
            ParentAdjustmentType = null;
            ParentAdjustmentValue = null;
            RateParity = false;
        }
        else
        {
            ParentRatePlanId = parentRatePlanId;
            ParentAdjustmentType = adjustmentType ?? PriceAdjustmentType.Percent;
            ParentAdjustmentValue = adjustmentValue ?? 0m;
            if (ParentAdjustmentType == PriceAdjustmentType.Percent && ParentAdjustmentValue <= -100m)
                throw new DomainException("A markdown must be less than 100%.");
            RateParity = rateParity;
        }
        ChannelId = channelId;
    }

    public void SetPrices(IEnumerable<(Guid RoomTypeId, Money BasePrice, Money ExtraAdult, Money ExtraChild)> prices)
    {
        var list = prices.ToList();
        if (list.Select(p => p.RoomTypeId).Distinct().Count() != list.Count) throw new DomainException("A room type is listed twice.");
        foreach (var p in list)
        {
            foreach (var m in new[] { p.BasePrice, p.ExtraAdult, p.ExtraChild })
            {
                if (m.CurrencyCode != CurrencyCode) throw new DomainException($"Prices must be in {CurrencyCode}.");
                if (m.Amount < 0) throw new DomainException("Prices cannot be negative.");
            }
        }

        _roomTypes.RemoveAll(r => list.All(p => p.RoomTypeId != r.RoomTypeId));
        foreach (var p in list)
        {
            var existing = _roomTypes.FirstOrDefault(r => r.RoomTypeId == p.RoomTypeId);
            if (existing is null) _roomTypes.Add(new RatePlanRoomType(Id, p.RoomTypeId, p.BasePrice, p.ExtraAdult, p.ExtraChild));
            else existing.SetPrices(p.BasePrice, p.ExtraAdult, p.ExtraChild);
        }
    }

    /// <summary>Linked room types only (derived plans take prices from the parent).</summary>
    public void LinkRoomTypes(IEnumerable<Guid> roomTypeIds)
    {
        var zero = Money.Zero(CurrencyCode);
        SetPrices(roomTypeIds.Distinct().Select(id => (id, _roomTypes.FirstOrDefault(r => r.RoomTypeId == id)?.BasePrice ?? zero,
            _roomTypes.FirstOrDefault(r => r.RoomTypeId == id)?.ExtraAdultPrice ?? zero,
            _roomTypes.FirstOrDefault(r => r.RoomTypeId == id)?.ExtraChildPrice ?? zero)));
    }

    public void SetPackage(string? roomRevenueAccountCode, IEnumerable<PackageComponentSpec> components)
    {
        var list = components.ToList();
        if (list.Count > MaxComponents) throw new DomainException($"A package can have at most {MaxComponents} components.");
        RoomRevenueAccountCode = Text.Clean(roomRevenueAccountCode);
        _components.Clear();
        var order = 0;
        foreach (var c in list) _components.Add(new PackageComponent(Id, c, CurrencyCode, order++));
    }

    public bool IsValidOn(DateOnly date) => (ValidFrom is null || ValidFrom <= date) && (ValidTo is null || ValidTo >= date);

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>Link row with values: a room type sold under a rate plan, its base price and extra-person prices (doc 8(c)).</summary>
public class RatePlanRoomType
{
    private RatePlanRoomType() { }

    internal RatePlanRoomType(Guid ratePlanId, Guid roomTypeId, Money basePrice, Money extraAdult, Money extraChild)
    {
        RatePlanId = ratePlanId;
        RoomTypeId = roomTypeId;
        SetPrices(basePrice, extraAdult, extraChild);
    }

    public Guid RatePlanId { get; private set; }
    public Guid RoomTypeId { get; private set; }
    /// <summary>Price for the room type's base occupancy.</summary>
    public Money BasePrice { get; private set; } = default!;
    public Money ExtraAdultPrice { get; private set; } = default!;
    public Money ExtraChildPrice { get; private set; } = default!;

    internal void SetPrices(Money basePrice, Money extraAdult, Money extraChild)
    {
        BasePrice = basePrice;
        ExtraAdultPrice = extraAdult;
        ExtraChildPrice = extraChild;
    }
}

public enum ComponentValueType { Amount, PercentOfPrice }

public enum PostingFrequency { PerNight, PerStay, PerPersonPerNight }

public sealed record PackageComponentSpec(string Name, ChargeCategory Category, ComponentValueType ValueType, decimal Value,
    PostingFrequency Frequency, string? RevenueAccountCode);

/// <summary>
/// One inclusion of a package (doc 2(e)(2)): F&amp;B, minibar or other, as an amount or a % of the package price.
/// Taxes are not components: they come from the tax configuration. Owned by the plan and replaced as a set.
/// </summary>
public class PackageComponent
{
    private PackageComponent() { }

    internal PackageComponent(Guid ratePlanId, PackageComponentSpec spec, string currencyCode, int sortOrder)
    {
        if (string.IsNullOrWhiteSpace(spec.Name)) throw new DomainException("A component needs a name.");
        if (spec.Category is ChargeCategory.None or ChargeCategory.Room || !Enum.IsDefined(spec.Category))
            throw new DomainException("A component is food and beverage, minibar or other.");
        if (spec.Value < 0) throw new DomainException("Component values cannot be negative.");
        if (spec.ValueType == ComponentValueType.PercentOfPrice && spec.Value > 100) throw new DomainException("A percentage cannot exceed 100.");
        Id = Guid.CreateVersion7();
        RatePlanId = ratePlanId;
        Name = spec.Name.Trim();
        Category = spec.Category;
        ValueType = spec.ValueType;
        Value = spec.ValueType == ComponentValueType.Amount ? Math.Round(spec.Value, 2, MidpointRounding.AwayFromZero) : spec.Value;
        Frequency = spec.Frequency;
        RevenueAccountCode = Text.Clean(spec.RevenueAccountCode);
        CurrencyCode = currencyCode;
        SortOrder = sortOrder;
    }

    public Guid Id { get; private set; }
    public Guid RatePlanId { get; private set; }
    public string Name { get; private set; } = default!;
    public ChargeCategory Category { get; private set; }
    public ComponentValueType ValueType { get; private set; }
    /// <summary>Amount in the plan currency, or a percentage of the nightly package price.</summary>
    public decimal Value { get; private set; }
    public PostingFrequency Frequency { get; private set; }
    public string? RevenueAccountCode { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public int SortOrder { get; private set; }

    public PackageComponentSpec ToSpec() => new(Name, Category, ValueType, Value, Frequency, RevenueAccountCode);
}
