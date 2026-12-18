using Pms.Domain.Common;

namespace Pms.Domain.Identity;

/// <summary>
/// Opaque refresh token, stored only as a SHA-256 hash. Single use: every refresh revokes it and issues a successor
/// in the same family. Presenting an already-rotated token revokes the whole family (theft detection).
/// The family shares one absolute expiry set at login.
/// </summary>
public class RefreshToken : BaseEntity
{
    private RefreshToken() { }

    public RefreshToken(Guid userId, string tokenHash, Guid familyId, DateTime expiresAtUtc, string? createdByIp)
    {
        UserId = userId;
        TokenHash = tokenHash;
        FamilyId = familyId;
        ExpiresAtUtc = expiresAtUtc;
        CreatedByIp = createdByIp;
    }

    public Guid UserId { get; private set; }
    [AuditIgnore] public string TokenHash { get; private set; } = default!;
    public Guid FamilyId { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public string? CreatedByIp { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public string? RevokedReason { get; private set; }
    public Guid? ReplacedByTokenId { get; private set; }

    public bool IsUsable(DateTime utcNow) => RevokedAtUtc is null && ExpiresAtUtc > utcNow;

    public void Revoke(DateTime utcNow, string reason, Guid? replacedBy = null)
    {
        if (RevokedAtUtc is not null) return;
        RevokedAtUtc = utcNow;
        RevokedReason = reason;
        ReplacedByTokenId = replacedBy;
    }
}
