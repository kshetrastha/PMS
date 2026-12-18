using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pms.Contracts.Auth;
using Pms.Web.ApiClients;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;
using Pms.Web.Models;

namespace Pms.Web.Controllers;

/// <summary>Sign-in, sign-out, property switch and password change. All credential checks happen in the API.</summary>
public sealed class AccountController(AuthApiClient auth, AccountApiClient account, WebSession session) : Controller
{
    [HttpGet, AllowAnonymous]
    public IActionResult Login(string? returnUrl = null)
    {
        if (session.IsAuthenticated) return LocalRedirect(SafeReturnUrl(returnUrl));
        return View(new LoginViewModel { ReturnUrl = returnUrl });
    }

    [HttpPost, AllowAnonymous]
    public async Task<IActionResult> Login(LoginViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(model);

        var result = await auth.LoginAsync(new LoginRequest(model.UserName, model.Password), ct);
        model.Password = string.Empty;
        if (!result.IsSuccess)
        {
            ModelState.AddModelError(string.Empty, (int)result.StatusCode switch
            {
                401 => result.Problem!.Message,
                429 => "Too many sign-in attempts from this device. Wait a minute and try again.",
                _ => "Sign-in is not available right now. Try again in a moment.",
            });
            return View(model);
        }

        // Default to the first accessible property (by name); the API validates it on every call.
        var properties = await auth.GetPropertiesAsync(result.Data!.AccessToken, ct);
        var first = properties.IsSuccess ? properties.Data!.FirstOrDefault()?.Id : null;
        await session.SignInAsync(result.Data, first);
        return LocalRedirect(SafeReturnUrl(model.ReturnUrl));
    }

    [HttpPost]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        if (await session.GetTokensAsync() is { } tokens)
            await auth.LogoutAsync(tokens.RefreshToken, ct); // revoke the refresh token in the API; ignore failures
        await session.SignOutAsync();
        return RedirectToAction(nameof(Login));
    }

    /// <summary>Change the selected property. The API checks access on every call (X-Property-Id).</summary>
    [HttpPost]
    public async Task<IActionResult> SwitchProperty(Guid propertyId, string? returnUrl)
    {
        if (!(await session.GetAllowedPropertyIdsAsync()).Contains(propertyId)) return Forbid();
        await session.SelectPropertyAsync(propertyId);
        return LocalRedirect(SafeReturnUrl(returnUrl));
    }

    [HttpGet]
    public IActionResult ChangePassword() => PartialView("_ChangePasswordForm", new ChangePasswordViewModel());

    [HttpPost]
    public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_ChangePasswordForm", model);

        var result = await account.ChangePasswordAsync(new ChangePasswordRequest(model.CurrentPassword, model.NewPassword), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ChangePasswordForm", new ChangePasswordViewModel());

        await session.UpdateTokensAsync(result.Data!); // the API ended all other sessions and issued a fresh pair
        return this.ModalSaved("Password changed. Other sessions have been signed out.");
    }

    [HttpGet, AllowAnonymous]
    public IActionResult AccessDenied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View("Error", new ErrorViewModel(403, "Access denied", "You do not have permission to view this page.", null));
    }

    private string SafeReturnUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action("Index", "Home", new { area = "" })!;
}
