using Pms.Domain.Common;

namespace Pms.Domain.Rooms;

/// <summary>Property master list of amenities offered by room types (doc 7(c)), e.g. Wi-Fi, minibar, bathtub.</summary>
public class Amenity : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private Amenity() { }

    public Amenity(Guid propertyId, string code, string name, string? icon = null, int sortOrder = 0)
    {
        PropertyId = propertyId;
        Update(code, name, icon, sortOrder);
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    /// <summary>Bootstrap Icons name without the "bi-" prefix, e.g. "wifi".</summary>
    public string? Icon { get; private set; }
    public int SortOrder { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Update(string code, string name, string? icon, int sortOrder)
    {
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Icon = Text.Clean(icon)?.ToLowerInvariant();
        SortOrder = sortOrder;
    }

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>Property master list of physical room attributes (doc 7(d)), e.g. sea view, smoking, accessible, connecting.</summary>
public class RoomAttribute : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private RoomAttribute() { }

    public RoomAttribute(Guid propertyId, string code, string name, int sortOrder = 0)
    {
        PropertyId = propertyId;
        Update(code, name, sortOrder);
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public int SortOrder { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Update(string code, string name, int sortOrder)
    {
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        SortOrder = sortOrder;
    }

    public void SetActive(bool active) => IsActive = active;
}
