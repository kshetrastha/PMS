using System.ComponentModel.DataAnnotations;
using Pms.Contracts.Users;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Models;

public sealed record RolesIndexViewModel(PagedViewModel<RoleRowViewModel> List, bool? IsSystem);

public sealed record RoleRowViewModel(Guid Id, string Name, string Description, bool IsSystem, int PermissionCount, int UserCount)
{
    public static RoleRowViewModel From(RoleListItem r) => new(r.Id, r.Name, r.Description, r.IsSystem, r.PermissionCount, r.UserCount);
}

/// <summary>
/// The role editor (a full page: the permission list is too long for a modal). System roles render read only.
/// DataAnnotations are client-side hints; the API's FluentValidation is authoritative.
/// </summary>
public sealed class RoleFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    public bool IsSystem { get; set; }
    public int UserCount { get; set; }

    [Required, StringLength(64)]
    public string Name { get; set; } = string.Empty;

    [StringLength(256)]
    public string? Description { get; set; }

    public List<string> Permissions { get; set; } = [];

    /// <summary>The catalogue, grouped by module, with the boxes to tick (filled by the controller).</summary>
    public IReadOnlyList<PermissionGroupViewModel> Groups { get; set; } = [];

    public static RoleFormViewModel From(RoleDetail r) => new()
    {
        Id = r.Id, Version = r.Version, IsSystem = r.IsSystem, UserCount = r.UserCount,
        Name = r.Name, Description = r.Description, Permissions = r.Permissions.ToList(),
    };
}

public sealed record PermissionGroupViewModel(string Module, string Slug, IReadOnlyList<PermissionOptionViewModel> Items)
{
    public int Selected => Items.Count(i => i.Selected);
}

public sealed record PermissionOptionViewModel(string Name, string Description, bool Selected);

/// <summary>The permission matrix: every permission (rows, grouped by module) against every role (columns).</summary>
public sealed record PermissionsIndexViewModel(IReadOnlyList<PermissionMatrixRole> Roles, IReadOnlyList<PermissionMatrixGroupViewModel> Groups)
{
    public int PermissionCount => Groups.Sum(g => g.Rows.Count);
}

public sealed record PermissionMatrixGroupViewModel(string Module, string Slug, IReadOnlyList<PermissionMatrixRowViewModel> Rows);

public sealed record PermissionMatrixRowViewModel(string Name, string Description, IReadOnlySet<Guid> RoleIds);

public static class PermissionGrouping
{
    public static string Slug(string module) =>
        new string(module.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
}
