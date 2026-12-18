using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Web.Navigation;

namespace Pms.Web.Models;

// One ViewModel per view. Never pass Pms.Contracts DTOs straight to a view; map them in the controller.
// DataAnnotations here are client-side hints only; the API's FluentValidation is authoritative.

public sealed class LoginViewModel
{
    [Required, Display(Name = "User name"), StringLength(64)]
    public string UserName { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), StringLength(128)]
    public string Password { get; set; } = string.Empty;

    public string? ReturnUrl { get; set; }
}

public sealed class ChangePasswordViewModel
{
    [Required, DataType(DataType.Password), Display(Name = "Current password")]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), Display(Name = "New password"), StringLength(128, MinimumLength = 12)]
    public string NewPassword { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), Display(Name = "Confirm new password"), Compare(nameof(NewPassword), ErrorMessage = "The passwords do not match.")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

public sealed record SidebarViewModel(IReadOnlyList<MenuItem> Items, string? CurrentArea, string? CurrentController, string? CurrentAction = null);

public sealed record TopBarViewModel(
    string DisplayName, Guid? SelectedPropertyId, string? SelectedPropertyName, DateOnly? BusinessDate,
    IReadOnlyList<SelectListItem> Properties);

public sealed record DashboardViewModel(
    string DisplayName, string? PropertyName, DateOnly? BusinessDate, string? TimeZoneId, string? CurrencyCode, IReadOnlyList<ShortcutGroup> Shortcuts);

public sealed record ShortcutGroup(string Title, IReadOnlyList<Pms.Web.Navigation.MenuItem> Items);


public sealed record ErrorViewModel(int StatusCode, string Title, string Message, string? CorrelationId);
