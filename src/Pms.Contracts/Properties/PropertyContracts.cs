namespace Pms.Contracts.Properties;

public sealed record PropertySummary(Guid Id, string Code, string Name);

/// <summary>The property named by X-Property-Id, with its current business date.</summary>
public sealed record CurrentPropertyResponse(Guid Id, string Code, string Name, string TimeZoneId, string CurrencyCode, DateOnly BusinessDate);

/// <summary>
/// Editable property settings (doc 3(b), 7). Times are property-local (HH:mm) in <see cref="TimeZoneId"/> (IANA).
/// </summary>
public abstract record PropertySettings
{
    public string Name { get; init; } = string.Empty;
    public string? LegalName { get; init; }

    public string? AddressLine1 { get; init; }
    public string? AddressLine2 { get; init; }
    public string? City { get; init; }
    public string? State { get; init; }
    public string? Postcode { get; init; }
    /// <summary>ISO 3166-1 alpha-2, e.g. MY.</summary>
    public string? CountryCode { get; init; }

    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? Website { get; init; }

    /// <summary>IANA time zone id, e.g. Asia/Kuala_Lumpur.</summary>
    public string TimeZoneId { get; init; } = string.Empty;
    /// <summary>ISO 4217, e.g. MYR. Locked once room types exist.</summary>
    public string CurrencyCode { get; init; } = string.Empty;

    public TimeOnly CheckInTime { get; init; }
    public TimeOnly CheckOutTime { get; init; }
    public TimeOnly NightAuditCutoffTime { get; init; }

    public string? SstRegistrationNo { get; init; }
    public string? TourismTaxRegistrationNo { get; init; }
    public string? CompanyRegistrationNo { get; init; }
}

public sealed record PropertyDetail : PropertySettings
{
    public Guid Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public bool IsActive { get; init; }
    /// <summary>True when room types exist, so the currency can no longer change.</summary>
    public bool CurrencyLocked { get; init; }
    public uint Version { get; init; }
}

/// <summary>PUT /api/v1/properties/{id}. Version is the optimistic-concurrency token from GET.</summary>
public sealed record UpdatePropertyRequest : PropertySettings
{
    public uint Version { get; init; }
}

/// <summary>POST /api/v1/properties. Code is permanent.</summary>
public sealed record CreatePropertyRequest : PropertySettings
{
    public string Code { get; init; } = string.Empty;
}

/// <summary>An IANA time zone a property may use, with a label such as "(UTC+08:00) Asia/Kuala_Lumpur".</summary>
public sealed record TimeZoneOption(string Id, string Label);

/// <summary>A country a property may be in: ISO 3166-1 alpha-2 code and English name.</summary>
public sealed record CountryOption(string Code, string Name);
