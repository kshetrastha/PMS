using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Users;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Models;

public sealed record UsersIndexViewModel(PagedViewModel<UserRowViewModel> List, bool? IsActive, Guid? RoleId = null, IReadOnlyList<SelectListItem>? RoleOptions = null);

public sealed record UserRowViewModel(Guid Id, string UserName, string DisplayName, string Email, string Roles, bool IsActive, DateTime? LastLoginAtUtc)
{
    public static UserRowViewModel From(UserListItem u) =>
        new(u.Id, u.UserName, u.DisplayName, u.Email, string.Join(", ", u.Roles), u.IsActive, u.LastLoginAtUtc);
}

/// <summary>Create/edit form. DataAnnotations are client-side hints only; the API's FluentValidation is authoritative.</summary>
public sealed class UserFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;

    [Required, StringLength(64), Display(Name = "User name")]
    [RegularExpression("^[A-Za-z0-9._@-]+$", ErrorMessage = "Letters, digits and . _ @ - only.")]
    public string UserName { get; set; } = string.Empty;

    [Required, EmailAddress, StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(128), Display(Name = "Display name")]
    public string DisplayName { get; set; } = string.Empty;

    [DataType(DataType.Password), StringLength(128, MinimumLength = 12)]
    [Display(Name = "Password")]
    public string? Password { get; set; }

    [Display(Name = "Active")]
    public bool IsActive { get; set; } = true;

    [Display(Name = "Access to all properties")]
    public bool HasAllProperties { get; set; }

    [Display(Name = "Roles")]
    public List<Guid> RoleIds { get; set; } = [];

    [Display(Name = "Properties")]
    public List<Guid> PropertyIds { get; set; } = [];

    public IReadOnlyList<SelectListItem> RoleOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> PropertyOptions { get; set; } = [];

    public static UserFormViewModel From(UserDetail u) => new()
    {
        Id = u.Id, Version = u.Version, UserName = u.UserName, Email = u.Email, DisplayName = u.DisplayName,
        IsActive = u.IsActive, HasAllProperties = u.HasAllProperties,
        RoleIds = u.Roles.Select(r => r.Id).ToList(), PropertyIds = u.Properties.Select(p => p.Id).ToList(),
    };

    /// <summary>Never echo a typed password back into the re-rendered form.</summary>
    public UserFormViewModel ClearSecrets() { Password = null; return this; }
}
