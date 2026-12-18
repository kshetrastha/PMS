using Pms.Domain.Common;

namespace Pms.Domain.Rooms;

/// <summary>
/// A sellable category of room (doc 7(a)(b), 8(a)). Capacity rules: base occupancy ≤ max occupancy ≤ max adults + max children,
/// and at least one adult. MinimumRate is the floor price below which no rate may sell this type
/// (ASSUMPTION: doc 7(b)(1) "Minimum Viable Product"); Phase 3 rate plans enforce it.
/// </summary>
public class RoomType : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private readonly List<RoomTypeAmenity> _amenities = [];

    private RoomType() { }

    public RoomType(Guid propertyId, string code, string name, RoomCapacity capacity, Money baseRate, Money minimumRate)
    {
        PropertyId = propertyId;
        SetIdentity(code, name);
        SetCapacity(capacity);
        SetRates(baseRate, minimumRate);
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string? Description { get; private set; }

    public int MaxAdults { get; private set; }
    public int MaxChildren { get; private set; }
    public int MaxOccupancy { get; private set; }
    public int BaseOccupancy { get; private set; }

    public Money BaseRate { get; private set; } = default!;
    /// <summary>Floor price (ASSUMPTION, see class summary).</summary>
    public Money MinimumRate { get; private set; } = default!;

    /// <summary>Free text, e.g. "1 King" or "2 Twin".</summary>
    public string? BedConfiguration { get; private set; }
    public decimal? SizeSqm { get; private set; }
    public int SortOrder { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public IReadOnlyCollection<RoomTypeAmenity> Amenities => _amenities;

    public RoomCapacity Capacity => new(MaxAdults, MaxChildren, MaxOccupancy, BaseOccupancy);

    public void SetIdentity(string code, string name)
    {
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
    }

    public void SetDetails(string? description, string? bedConfiguration, decimal? sizeSqm, int sortOrder)
    {
        if (sizeSqm is < 0) throw new DomainException("Size cannot be negative.");
        Description = Text.Clean(description);
        BedConfiguration = Text.Clean(bedConfiguration);
        SizeSqm = sizeSqm;
        SortOrder = sortOrder;
    }

    public void SetCapacity(RoomCapacity capacity)
    {
        capacity.Validate();
        (MaxAdults, MaxChildren, MaxOccupancy, BaseOccupancy) = capacity;
    }

    public void SetRates(Money baseRate, Money minimumRate)
    {
        if (baseRate.CurrencyCode != minimumRate.CurrencyCode)
            throw new DomainException("Base rate and minimum rate must be in the same currency.");
        if (PropertyCurrency is { } currency && baseRate.CurrencyCode != currency)
            throw new DomainException($"Rates must be in the property currency {currency}.");
        if (baseRate.Amount < 0 || minimumRate.Amount < 0) throw new DomainException("Rates cannot be negative.");
        if (minimumRate.Amount > baseRate.Amount) throw new DomainException("The minimum rate cannot be higher than the base rate.");
        BaseRate = baseRate;
        MinimumRate = minimumRate;
    }

    /// <summary>Set once the type has its rates; later rate changes must stay in this currency.</summary>
    private string? PropertyCurrency => BaseRate?.CurrencyCode;

    public void SetAmenities(IEnumerable<Guid> amenityIds)
    {
        var wanted = amenityIds.ToHashSet();
        _amenities.RemoveAll(a => !wanted.Contains(a.AmenityId));
        foreach (var id in wanted.Where(id => _amenities.All(a => a.AmenityId != id)))
            _amenities.Add(new RoomTypeAmenity(Id, id));
    }

    /// <summary>The caller checks that no active room still uses this type.</summary>
    public void Deactivate() => IsActive = false;
    public void Activate() => IsActive = true;
}

/// <summary>Occupancy limits of a room type (doc 7(a), 8(a)(1)).</summary>
public readonly record struct RoomCapacity(int MaxAdults, int MaxChildren, int MaxOccupancy, int BaseOccupancy)
{
    public const int Limit = 20;

    public void Validate()
    {
        if (MaxAdults < 1) throw new DomainException("A room type must allow at least one adult.");
        if (MaxChildren < 0) throw new DomainException("Max children cannot be negative.");
        if (MaxAdults > Limit || MaxChildren > Limit || MaxOccupancy > Limit)
            throw new DomainException($"Capacity values cannot exceed {Limit}.");
        if (MaxOccupancy < 1) throw new DomainException("Max occupancy must be at least 1.");
        if (MaxOccupancy > MaxAdults + MaxChildren)
            throw new DomainException("Max occupancy cannot exceed max adults plus max children.");
        if (BaseOccupancy < 1 || BaseOccupancy > MaxOccupancy)
            throw new DomainException("Base occupancy must be between 1 and max occupancy.");
    }
}

/// <summary>Link row: an amenity offered by a room type (doc 7(c)).</summary>
public class RoomTypeAmenity
{
    private RoomTypeAmenity() { }
    public RoomTypeAmenity(Guid roomTypeId, Guid amenityId)
    {
        RoomTypeId = roomTypeId;
        AmenityId = amenityId;
    }

    public Guid RoomTypeId { get; private set; }
    public Guid AmenityId { get; private set; }
}
