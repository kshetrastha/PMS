using Pms.Domain.Common;

namespace Pms.Domain.Guests;

/// <summary>Shared shape of the per-property lookups: a code unique in the property, a name, a sort order, an active flag.</summary>
public abstract class GuestLookup : BaseEntity, IPropertyScoped, ISoftDeletable
{
    protected GuestLookup() { }

    protected GuestLookup(Guid propertyId, string code, string name, string? description, int sortOrder)
    {
        PropertyId = propertyId;
        Update(code, name, description, sortOrder);
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string? Description { get; private set; }
    public int SortOrder { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Update(string code, string name, string? description, int sortOrder)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name)) throw new DomainException("Enter a code and a name.");
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Description = Text.Clean(description);
        SortOrder = sortOrder;
    }

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>Where the business came from (doc 5(f)): IBE, OTA, Direct, Affiliates, Associations, and more.</summary>
public class SourceOfBusiness : GuestLookup
{
    private SourceOfBusiness() { }
    public SourceOfBusiness(Guid propertyId, string code, string name, string? description = null, int sortOrder = 0)
        : base(propertyId, code, name, description, sortOrder) { }
}

/// <summary>Market or business segment (doc 5(g)): Transient, Corporate, Group, Government, Leisure…</summary>
public class BusinessSegment : GuestLookup
{
    private BusinessSegment() { }
    public BusinessSegment(Guid propertyId, string code, string name, string? description = null, int sortOrder = 0)
        : base(propertyId, code, name, description, sortOrder) { }
}

/// <summary>A geographic segment (doc 5(h)): a named group of countries. A country belongs to at most one segment per property.</summary>
public class GeographicalSegment : GuestLookup
{
    private GeographicalSegment() { }
    public GeographicalSegment(Guid propertyId, string code, string name, string? description = null, int sortOrder = 0)
        : base(propertyId, code, name, description, sortOrder) { }
}

/// <summary>Link row: a country in a geographic segment. The key (property, country) makes a country unique per property.</summary>
public class GeographicalSegmentCountry : IPropertyScoped
{
    private GeographicalSegmentCountry() { }

    public GeographicalSegmentCountry(Guid propertyId, Guid segmentId, string countryCode)
    {
        PropertyId = propertyId;
        SegmentId = segmentId;
        CountryCode = countryCode.Trim().ToUpperInvariant();
    }

    public Guid PropertyId { get; private set; }
    public Guid SegmentId { get; private set; }
    public string CountryCode { get; private set; } = default!;
}

public enum CompanyType { Company, TravelAgent }

/// <summary>A company or travel-agent profile (corporate and affiliate bookings). Guests can be linked to one.</summary>
public class CompanyProfile : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private CompanyProfile() { }

    public CompanyProfile(Guid propertyId, string code, string name, CompanyType type)
    {
        PropertyId = propertyId;
        SetIdentity(code, name, type);
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public CompanyType Type { get; private set; }
    public string? RegistrationNo { get; private set; }
    public string? SstRegistrationNo { get; private set; }
    /// <summary>IATA number (travel agents).</summary>
    public string? IataNumber { get; private set; }

    public string? AddressLine1 { get; private set; }
    public string? AddressLine2 { get; private set; }
    public string? City { get; private set; }
    public string? State { get; private set; }
    public string? Postcode { get; private set; }
    public string? CountryCode { get; private set; }

    public string? ContactName { get; private set; }
    public string? ContactEmail { get; private set; }
    public string? ContactPhone { get; private set; }

    /// <summary>Travel-agent commission in percent.</summary>
    public decimal? CommissionPercent { get; private set; }
    public Guid? DefaultSourceOfBusinessId { get; private set; }
    public Guid? DefaultBusinessSegmentId { get; private set; }
    public string? Notes { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void SetIdentity(string code, string name, CompanyType type)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name)) throw new DomainException("Enter a code and a name.");
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Type = type;
    }

    public void SetRegistration(string? registrationNo, string? sstNo, string? iataNumber)
    {
        RegistrationNo = Text.Clean(registrationNo);
        SstRegistrationNo = Text.Clean(sstNo);
        IataNumber = Type == CompanyType.TravelAgent ? Text.Clean(iataNumber) : null;
    }

    public void SetAddress(string? line1, string? line2, string? city, string? state, string? postcode, string? countryCode)
    {
        AddressLine1 = Text.Clean(line1);
        AddressLine2 = Text.Clean(line2);
        City = Text.Clean(city);
        State = Text.Clean(state);
        Postcode = Text.Clean(postcode);
        CountryCode = Text.Clean(countryCode)?.ToUpperInvariant();
    }

    public void SetContact(string? name, string? email, string? phone)
    {
        ContactName = Text.Clean(name);
        ContactEmail = Text.Clean(email)?.ToLowerInvariant();
        ContactPhone = Text.Clean(phone);
    }

    public void SetCommercial(decimal? commissionPercent, Guid? sourceId, Guid? segmentId, string? notes)
    {
        if (commissionPercent is < 0 or > 100) throw new DomainException("Commission must be between 0 and 100%.");
        CommissionPercent = Type == CompanyType.TravelAgent ? commissionPercent : null;
        DefaultSourceOfBusinessId = sourceId;
        DefaultBusinessSegmentId = segmentId;
        Notes = Text.Clean(notes);
    }

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>The lookup rows every property starts with (approved default 2). Codes are stable; names can be edited.</summary>
public static class GuestLookupDefaults
{
    public static readonly IReadOnlyList<(string Code, string Name)> Sources =
    [
        ("IBE", "Internet booking engine"), ("OTA", "Online travel agent"), ("DIRECT", "Direct"),
        ("AFFILIATE", "Affiliates"), ("ASSOCIATION", "Associations"), ("WALKIN", "Walk-in"), ("PHONE", "Telephone"),
    ];

    public static readonly IReadOnlyList<(string Code, string Name)> Segments =
    [
        ("TRANSIENT", "Transient"), ("CORPORATE", "Corporate"), ("GROUP", "Group"), ("GOVERNMENT", "Government"), ("LEISURE", "Leisure"),
    ];

    public static readonly IReadOnlyList<(string Code, string Name, string[] Countries)> Regions =
    [
        ("DOMESTIC", "Domestic", ["MY"]),
        ("ASEAN", "ASEAN", ["BN", "KH", "ID", "LA", "MM", "PH", "SG", "TH", "VN", "TL"]),
        ("ASIA", "Rest of Asia", ["CN", "HK", "MO", "TW", "JP", "KR", "IN", "PK", "BD", "LK", "NP", "MV", "MN", "KZ", "UZ"]),
        ("EUROPE", "Europe", ["GB", "IE", "FR", "DE", "NL", "BE", "LU", "CH", "AT", "IT", "ES", "PT", "SE", "NO", "DK", "FI", "IS", "PL", "CZ", "HU", "GR", "RU", "UA", "TR"]),
        ("MIDEAST", "Middle East", ["AE", "SA", "QA", "KW", "BH", "OM", "JO", "LB", "IR", "IQ", "EG", "IL"]),
        ("AMERICAS", "Americas", ["US", "CA", "MX", "BR", "AR", "CL", "CO", "PE"]),
        ("OCEANIA", "Oceania", ["AU", "NZ", "FJ", "PG"]),
    ];
}
