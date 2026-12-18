namespace Pms.Api.Auth;

public sealed class JwtOptions
{
    public const string Section = "Jwt";

    public string Issuer { get; set; } = "pms";
    public string Audience { get; set; } = "pms-api";
    /// <summary>HMAC-SHA256 key, at least 32 bytes. Supply via user-secrets / environment, never appsettings.json.</summary>
    public string SigningKey { get; set; } = string.Empty;
    /// <summary>Access-token lifetime. Short on purpose; clients use the refresh token.</summary>
    public double AccessTokenMinutes { get; set; } = 15;
    /// <summary>Allowed clock difference when validating lifetimes.</summary>
    public int ClockSkewSeconds { get; set; } = 30;
    /// <summary>Absolute lifetime of a sign-in (refresh-token family). Rotation never extends it.</summary>
    public int RefreshTokenHours { get; set; } = 12;
}
