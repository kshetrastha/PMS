using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Contracts.Auth;
using Pms.Domain.Identity;

namespace Pms.Application.Features.Auth;

public sealed record AccessTokenSubject(
    Guid UserId, string UserName, string DisplayName, string SecurityStamp,
    IReadOnlyCollection<string> Permissions, IReadOnlyCollection<Guid> PropertyIds);

public sealed record AccessToken(string Token, DateTime ExpiresAtUtc);

/// <summary>Creates signed access tokens. Implemented by the API host (it owns the signing key).</summary>
public interface IAccessTokenFactory
{
    AccessToken Create(AccessTokenSubject subject);
}

public sealed class AuthTokenSettings
{
    /// <summary>Absolute lifetime of a refresh-token family (one sign-in). Rotation never extends it.</summary>
    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromHours(12);
}

public sealed record AuthResult(bool Succeeded, TokenResponse? Tokens, string? Error)
{
    public static AuthResult Fail(string error) => new(false, null, error);
    public static AuthResult Ok(TokenResponse tokens) => new(true, tokens, null);
}

/// <summary>Builds an access token from the user's current roles/properties and stores a new refresh token.</summary>
internal sealed class TokenIssuer(IPmsDbContext db, IAccessTokenFactory factory, IDateTimeProvider clock, ICurrentUser currentUser)
{
    public async Task<(TokenResponse Response, RefreshToken Stored)> IssueAsync(User user, Guid familyId, DateTime familyExpiresUtc, CancellationToken ct)
    {
        var permissions = await (from ur in db.UserRoles
                                 where ur.UserId == user.Id
                                 join rp in db.RolePermissions on ur.RoleId equals rp.RoleId
                                 select rp.PermissionName).Distinct().ToListAsync(ct);

        var properties = db.Properties.Where(p => p.IsActive);
        if (!user.HasAllProperties)
            properties = properties.Where(p => db.UserPropertyAccess.Any(a => a.UserId == user.Id && a.PropertyId == p.Id));
        var propertyIds = await properties.Select(p => p.Id).ToListAsync(ct);

        var access = factory.Create(new AccessTokenSubject(user.Id, user.UserName, user.DisplayName, user.SecurityStamp, permissions, propertyIds));

        var plain = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var stored = new RefreshToken(user.Id, Hash(plain), familyId, familyExpiresUtc, currentUser.IpAddress);
        db.RefreshTokens.Add(stored);

        return (new TokenResponse(access.Token, access.ExpiresAtUtc, plain, familyExpiresUtc), stored);
    }

    public async Task RevokeFamilyAsync(Guid familyId, string reason, CancellationToken ct)
    {
        var now = clock.UtcNow;
        foreach (var t in await db.RefreshTokens.Where(t => t.FamilyId == familyId && t.RevokedAtUtc == null).ToListAsync(ct))
            t.Revoke(now, reason);
    }

    public async Task RevokeAllForUserAsync(Guid userId, string reason, CancellationToken ct)
    {
        var now = clock.UtcNow;
        foreach (var t in await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAtUtc == null).ToListAsync(ct))
            t.Revoke(now, reason);
    }

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
