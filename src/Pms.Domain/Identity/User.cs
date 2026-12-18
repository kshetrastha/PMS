using Pms.Domain.Common;

namespace Pms.Domain.Identity;

public class User : BaseEntity, ISoftDeletable
{
    public const int MaxFailedAccessAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private readonly List<UserRole> _roles = [];
    private readonly List<UserPropertyAccess> _propertyAccess = [];

    private User() { }

    public User(string userName, string email, string displayName)
    {
        UserName = userName.Trim();
        NormalizedUserName = Normalize(userName);
        Email = email.Trim();
        DisplayName = displayName.Trim();
        RotateSecurityStamp();
    }

    public string UserName { get; private set; } = default!;
    public string NormalizedUserName { get; private set; } = default!;
    public string Email { get; private set; } = default!;
    public string DisplayName { get; private set; } = default!;

    [AuditIgnore] public string PasswordHash { get; private set; } = string.Empty;
    /// <summary>Changes whenever credentials or access change; cookies carrying an old stamp are rejected.</summary>
    [AuditIgnore] public string SecurityStamp { get; private set; } = default!;
    [AuditIgnore] public int AccessFailedCount { get; private set; }
    [AuditIgnore] public DateTime? LockoutEndUtc { get; private set; }
    [AuditIgnore] public DateTime? LastLoginAtUtc { get; private set; }

    /// <summary>Access to every property, current and future (Admin).</summary>
    public bool HasAllProperties { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public IReadOnlyCollection<UserRole> Roles => _roles;
    public IReadOnlyCollection<UserPropertyAccess> PropertyAccess => _propertyAccess;

    public static string Normalize(string userName) => userName.Trim().ToUpperInvariant();

    public void UpdateProfile(string email, string displayName)
    {
        Email = email.Trim();
        DisplayName = displayName.Trim();
    }

    public void SetPasswordHash(string hash)
    {
        PasswordHash = hash;
        RotateSecurityStamp();
    }

    public void SetAllPropertiesAccess(bool value)
    {
        if (HasAllProperties == value) return;
        HasAllProperties = value;
        RotateSecurityStamp();
    }

    public void SetRoles(IEnumerable<Guid> roleIds)
    {
        var wanted = roleIds.ToHashSet();
        var removed = _roles.RemoveAll(r => !wanted.Contains(r.RoleId));
        var added = wanted.Where(id => _roles.All(r => r.RoleId != id)).ToList();
        foreach (var id in added) _roles.Add(new UserRole(Id, id));
        if (removed + added.Count > 0) RotateSecurityStamp();
    }

    public void SetPropertyAccess(IEnumerable<Guid> propertyIds)
    {
        var wanted = propertyIds.ToHashSet();
        var removed = _propertyAccess.RemoveAll(p => !wanted.Contains(p.PropertyId));
        var added = wanted.Where(id => _propertyAccess.All(p => p.PropertyId != id)).ToList();
        foreach (var id in added) _propertyAccess.Add(new UserPropertyAccess(Id, id));
        if (removed + added.Count > 0) RotateSecurityStamp();
    }

    public bool IsLockedOut(DateTime utcNow) => LockoutEndUtc is { } end && end > utcNow;

    public void RecordFailedLogin(DateTime utcNow)
    {
        AccessFailedCount++;
        if (AccessFailedCount >= MaxFailedAccessAttempts)
        {
            LockoutEndUtc = utcNow.Add(LockoutDuration);
            AccessFailedCount = 0;
        }
    }

    public void RecordSuccessfulLogin(DateTime utcNow)
    {
        AccessFailedCount = 0;
        LockoutEndUtc = null;
        LastLoginAtUtc = utcNow;
    }

    public void Deactivate()
    {
        IsActive = false;
        RotateSecurityStamp();
    }

    public void Activate() => IsActive = true;

    public void RotateSecurityStamp() => SecurityStamp = Guid.NewGuid().ToString("N");
}
