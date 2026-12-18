using Pms.Domain.Common;
using Pms.Domain.Integrations;

namespace Pms.Domain.Identity;

/// <summary>
/// An external system (POS, channel manager, IBE...) calling Pms.Api with an X-Api-Key header.
/// The key is shown once at creation; only a prefix (for lookup) and a SHA-256 hash are stored.
/// Permissions come from <see cref="RoleId"/>; property access from PropertyId (null = all properties).
/// Phase 9: an interface client has a <see cref="Kind"/>, is bound to one property and may have to sign every request with HMAC-SHA256
/// (<see cref="RequireSignature"/>). The signing secret is encrypted (the PMS needs it in clear to verify); after a rotation the previous
/// secret stays valid until <see cref="PreviousSecretValidUntilUtc"/>.
/// </summary>
public class ApiClient : BaseEntity, ISoftDeletable
{
    public static readonly TimeSpan SecretRotationOverlap = TimeSpan.FromHours(24);

    private ApiClient() { }

    public ApiClient(string name, string keyPrefix, string keyHash, Guid roleId, Guid? propertyId)
    {
        Name = name;
        KeyPrefix = keyPrefix;
        KeyHash = keyHash;
        RoleId = roleId;
        PropertyId = propertyId;
    }

    public string Name { get; private set; } = default!;
    public string KeyPrefix { get; private set; } = default!;
    [AuditIgnore] public string KeyHash { get; private set; } = default!;
    public Guid RoleId { get; private set; }
    public Guid? PropertyId { get; private set; }

    public IntegrationKind? Kind { get; private set; }
    public bool RequireSignature { get; private set; }
    [AuditIgnore] public string? EncryptedSigningSecret { get; private set; }
    [AuditIgnore] public string? PreviousEncryptedSigningSecret { get; private set; }
    public DateTime? PreviousSecretValidUntilUtc { get; private set; }
    public DateTime? SecretRotatedAtUtc { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Deactivate() => IsActive = false;

    public void MakeInterface(IntegrationKind kind, Guid propertyId, bool requireSignature)
    {
        Kind = kind;
        PropertyId = propertyId;
        RequireSignature = requireSignature;
    }

    public void SetRequireSignature(bool require)
    {
        if (require && EncryptedSigningSecret is null) throw new DomainException("Create a signing secret first.");
        RequireSignature = require;
    }

    /// <summary>Sets a new secret; the old one keeps working for <see cref="SecretRotationOverlap"/>.</summary>
    public void RotateSecret(string encryptedSecret, DateTime nowUtc)
    {
        if (EncryptedSigningSecret is not null)
        {
            PreviousEncryptedSigningSecret = EncryptedSigningSecret;
            PreviousSecretValidUntilUtc = nowUtc + SecretRotationOverlap;
        }
        EncryptedSigningSecret = encryptedSecret;
        SecretRotatedAtUtc = nowUtc;
    }
}
