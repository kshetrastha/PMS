namespace Pms.Contracts.Common;

public static class PmsHeaders
{
    /// <summary>The property the caller is working in. Validated by the API against the caller's property access.</summary>
    public const string PropertyId = "X-Property-Id";
    public const string ApiKey = "X-Api-Key";
    public const string CorrelationId = "X-Correlation-Id";
}

/// <summary>Claim names inside PMS access tokens.</summary>
public static class PmsClaims
{
    public const string Subject = "sub";
    public const string Name = "name";
    public const string DisplayName = "display_name";
    public const string ActorType = "pms:actor";
    public const string SecurityStamp = "pms:stamp";
    public const string Permission = "perm";
    public const string Property = "prop";
}
