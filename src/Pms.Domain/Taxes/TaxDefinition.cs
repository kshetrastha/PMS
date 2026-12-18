using Pms.Domain.Common;

namespace Pms.Domain.Taxes;

/// <summary>What a charge is for. A tax applies to a set of categories; package components carry one.</summary>
[Flags]
public enum ChargeCategory
{
    None = 0,
    Room = 1,
    FoodAndBeverage = 2,
    Minibar = 4,
    Other = 8,
}

public enum TaxType
{
    /// <summary>Rate % of the taxable base (the categories it applies to, plus earlier taxes when compounding).</summary>
    Percentage,
    /// <summary>Fixed amount per room per night (e.g. Malaysian Tourism Tax).</summary>
    FixedPerRoomPerNight,
    /// <summary>Fixed amount once per stay, charged on the first night.</summary>
    FixedPerStay,
}

/// <summary>Rule-driven exemption: who does not pay this tax.</summary>
public enum TaxExemptionKind
{
    None,
    /// <summary>Guests whose nationality is in the list are exempt (e.g. Tourism Tax: MY).</summary>
    NationalityIn,
    /// <summary>Guests whose nationality is NOT in the list are exempt.</summary>
    NationalityNotIn,
}

/// <summary>
/// A tax or charge (SST, Tourism Tax, service charge...) for one property, valid for a date range (doc 4(b)).
/// Rates are never hard-coded: a rate change is a new row with a later EffectiveFrom; each night uses the row in force on that night.
/// </summary>
public class TaxDefinition : BaseEntity, IPropertyScoped, ISoftDeletable
{
    public const int MaxCountries = 50;

    private TaxDefinition() { }

    public TaxDefinition(Guid propertyId, string code, string name, TaxType type, decimal? rate, Money? amount,
        DateOnly effectiveFrom, DateOnly? effectiveTo, ChargeCategory appliesTo, int calculationOrder)
    {
        PropertyId = propertyId;
        Update(code, name, type, rate, amount, effectiveFrom, effectiveTo, appliesTo, calculationOrder, false, true, null);
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public TaxType Type { get; private set; }
    /// <summary>Percentage (e.g. 8 = 8%) for <see cref="TaxType.Percentage"/>.</summary>
    public decimal? Rate { get; private set; }
    /// <summary>Fixed amount for the fixed types (stored as two nullable columns).</summary>
    public Money? Amount => AmountValue is { } v && AmountCurrency is { } c ? new Money(v, c) : null;
    public decimal? AmountValue { get; private set; }
    public string? AmountCurrency { get; private set; }
    public DateOnly EffectiveFrom { get; private set; }
    /// <summary>Inclusive; null = open-ended.</summary>
    public DateOnly? EffectiveTo { get; private set; }
    public ChargeCategory AppliesTo { get; private set; }
    /// <summary>Lower runs first.</summary>
    public int CalculationOrder { get; private set; }
    /// <summary>When true, the taxable base also includes the taxes calculated before this one (e.g. SST on the service charge).</summary>
    public bool CompoundOnPriorTaxes { get; private set; }
    /// <summary>
    /// True: on a tax-inclusive rate plan this tax is inside the price and is backed out of it.
    /// False: always added on top, even on tax-inclusive plans (e.g. Tourism Tax collected separately).
    /// </summary>
    public bool IsInclusive { get; private set; } = true;
    public string? RevenueAccountCode { get; private set; }

    public TaxExemptionKind ExemptionKind { get; private set; }
    /// <summary>ISO 3166-1 alpha-2 codes used by the exemption rule.</summary>
    public List<string> ExemptionCountries { get; private set; } = [];

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Update(string code, string name, TaxType type, decimal? rate, Money? amount, DateOnly effectiveFrom, DateOnly? effectiveTo,
        ChargeCategory appliesTo, int calculationOrder, bool compoundOnPriorTaxes, bool isInclusive, string? revenueAccountCode)
    {
        if (type == TaxType.Percentage)
        {
            if (rate is not { } r || r < 0 || r > 100) throw new DomainException("A percentage tax needs a rate between 0 and 100.");
            amount = null;
        }
        else
        {
            if (amount is null || amount.Amount < 0) throw new DomainException("A fixed tax needs a non-negative amount.");
            rate = null;
        }
        if (effectiveTo is { } to && to < effectiveFrom) throw new DomainException("The end date cannot be before the start date.");
        if (appliesTo == ChargeCategory.None) throw new DomainException("Choose at least one charge category.");

        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Type = type;
        Rate = rate;
        AmountValue = amount?.Amount;
        AmountCurrency = amount?.CurrencyCode;
        EffectiveFrom = effectiveFrom;
        EffectiveTo = effectiveTo;
        AppliesTo = appliesTo;
        CalculationOrder = calculationOrder;
        CompoundOnPriorTaxes = compoundOnPriorTaxes;
        IsInclusive = isInclusive;
        RevenueAccountCode = Text.Clean(revenueAccountCode);
    }

    public void SetExemption(TaxExemptionKind kind, IEnumerable<string> countries)
    {
        var list = countries.Select(c => c.Trim().ToUpperInvariant()).Where(c => c.Length > 0).Distinct().ToList();
        if (list.Any(c => c.Length != 2 || !c.All(char.IsAsciiLetter))) throw new DomainException("Countries must be ISO 3166 two-letter codes.");
        if (list.Count > MaxCountries) throw new DomainException($"At most {MaxCountries} countries.");
        if (kind != TaxExemptionKind.None && list.Count == 0) throw new DomainException("An exemption rule needs at least one country.");
        ExemptionKind = kind;
        ExemptionCountries = kind == TaxExemptionKind.None ? [] : list;
    }

    public bool IsEffectiveOn(DateOnly date) => IsActive && EffectiveFrom <= date && (EffectiveTo is null || EffectiveTo >= date);

    public bool Overlaps(DateOnly from, DateOnly? to) =>
        EffectiveFrom <= (to ?? DateOnly.MaxValue) && (EffectiveTo ?? DateOnly.MaxValue) >= from;

    public void SetActive(bool active) => IsActive = active;
}
