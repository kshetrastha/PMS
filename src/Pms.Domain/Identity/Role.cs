using Pms.Domain.Common;

namespace Pms.Domain.Identity;

public class Role : BaseEntity
{
    private readonly List<RolePermission> _permissions = [];

    private Role() { }

    public Role(string name, string description, bool isSystem)
    {
        Name = name;
        Description = description;
        IsSystem = isSystem;
    }

    public string Name { get; private set; } = default!;
    public string Description { get; private set; } = default!;
    /// <summary>Seeded role; its name cannot change.</summary>
    public bool IsSystem { get; private set; }

    public IReadOnlyCollection<RolePermission> Permissions => _permissions;

    /// <summary>Renames a custom role. System roles keep the name the application gave them.</summary>
    public void UpdateDetails(string name, string description)
    {
        if (IsSystem && name != Name) throw new InvalidOperationException("A system role cannot be renamed.");
        Name = name;
        Description = description;
    }

    /// <summary>Replaces the role's permissions. Returns true when the set changed.</summary>
    public bool SetPermissions(IEnumerable<string> permissionNames)
    {
        var wanted = permissionNames.ToHashSet(StringComparer.Ordinal);
        var removed = _permissions.RemoveAll(p => !wanted.Contains(p.PermissionName));
        var added = wanted.Where(n => _permissions.All(p => p.PermissionName != n)).ToList();
        foreach (var name in added)
            _permissions.Add(new RolePermission(Id, name));
        return removed + added.Count > 0;
    }

    public void AddPermission(string permissionName)
    {
        if (_permissions.All(p => p.PermissionName != permissionName))
            _permissions.Add(new RolePermission(Id, permissionName));
    }
}
