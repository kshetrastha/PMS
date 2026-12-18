namespace Pms.Contracts.Auth;

public sealed record LoginRequest(string UserName, string Password);

public sealed record RefreshRequest(string RefreshToken);

public sealed record LogoutRequest(string RefreshToken);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>
/// Access token: short-lived JWT carrying permissions ("perm") and allowed properties ("prop").
/// Refresh token: opaque, single use (rotated on every refresh), revocable; stored hashed by the API.
/// </summary>
public sealed record TokenResponse(
    string AccessToken, DateTime AccessTokenExpiresAtUtc,
    string RefreshToken, DateTime RefreshTokenExpiresAtUtc,
    string TokenType = "Bearer");

public sealed record MeResponse(
    Guid Id, string ActorType, string? UserName, string? DisplayName,
    IReadOnlyList<string> Permissions, IReadOnlyList<Common.OptionDto> Properties);
