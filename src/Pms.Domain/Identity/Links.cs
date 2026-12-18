namespace Pms.Domain.Identity;

/// <summary>Link rows. These are the only rows the application may hard-delete; every delete is audited.</summary>
public class RolePermission
{
    private RolePermission() { }
    public RolePermission(Guid roleId, string permissionName)
    {
        RoleId = roleId;
        PermissionName = permissionName;
    }

    public Guid RoleId { get; private set; }
    public string PermissionName { get; private set; } = default!;
}

public class UserRole
{
    private UserRole() { }
    public UserRole(Guid userId, Guid roleId)
    {
        UserId = userId;
        RoleId = roleId;
    }

    public Guid UserId { get; private set; }
    public Guid RoleId { get; private set; }
}

public class UserPropertyAccess
{
    private UserPropertyAccess() { }
    public UserPropertyAccess(Guid userId, Guid propertyId)
    {
        UserId = userId;
        PropertyId = propertyId;
    }

    public Guid UserId { get; private set; }
    public Guid PropertyId { get; private set; }
}
