using Pms.Contracts.Common;

namespace Pms.Contracts.Users;

/// <summary>GET /api/v1/users. sortBy: userName | displayName | email | lastLoginAtUtc. Filters: isActive, roleId.</summary>
public sealed class UserListQuery : ListQuery
{
    public bool? IsActive { get; set; }
    public Guid? RoleId { get; set; }
}

public sealed record UserListItem(Guid Id, string UserName, string DisplayName, string Email, IReadOnlyList<string> Roles, bool IsActive, DateTime? LastLoginAtUtc);

public sealed record UserDetail(
    Guid Id, string UserName, string Email, string DisplayName, bool IsActive, bool HasAllProperties,
    IReadOnlyList<OptionDto> Roles, IReadOnlyList<OptionDto> Properties, uint Version);

public sealed record CreateUserRequest(
    string UserName, string Email, string DisplayName, string Password,
    IReadOnlyList<Guid> RoleIds, IReadOnlyList<Guid> PropertyIds, bool HasAllProperties);

public sealed record UpdateUserRequest(
    string Email, string DisplayName, string? NewPassword, bool IsActive,
    IReadOnlyList<Guid> RoleIds, IReadOnlyList<Guid> PropertyIds, bool HasAllProperties, uint Version);
