using Pms.Contracts.Common;

namespace Pms.Contracts.Users;

/// <summary>GET /api/v1/roles. sortBy: name (default) | type. Filter: isSystem.</summary>
public sealed class RoleListQuery : ListQuery
{
    public bool? IsSystem { get; set; }
}

public sealed record RoleListItem(Guid Id, string Name, string Description, bool IsSystem, int PermissionCount, int UserCount);

/// <summary>
/// One role and its permission names. System roles are defined by the application (re-applied on every start),
/// so they are read only: duplicate one to make a custom role.
/// </summary>
public sealed record RoleDetail(
    Guid Id, string Name, string Description, bool IsSystem, IReadOnlyList<string> Permissions, int UserCount, uint Version);

public sealed record CreateRoleRequest(string Name, string Description, IReadOnlyList<string> Permissions);

public sealed record UpdateRoleRequest(string Name, string Description, IReadOnlyList<string> Permissions, uint Version);

/// <summary>GET /api/v1/permissions: the permission catalogue and which roles hold each permission.</summary>
public sealed record PermissionMatrix(IReadOnlyList<PermissionMatrixRole> Roles, IReadOnlyList<PermissionMatrixRow> Permissions);

public sealed record PermissionMatrixRole(Guid Id, string Name, bool IsSystem);

public sealed record PermissionMatrixRow(string Name, string Module, string Description, IReadOnlyList<Guid> RoleIds);
