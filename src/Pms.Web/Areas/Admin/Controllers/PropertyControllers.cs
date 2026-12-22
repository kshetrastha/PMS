using Microsoft.AspNetCore.Mvc;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Admin.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Controllers;

/// <summary>Settings of the selected property: a full-page form (post/redirect/get). The API enforces property.manage.</summary>
[Area("Admin")]
public sealed class PropertySettingsController(PropertiesApiClient properties, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if (session.SelectedPropertyId is not { } id) return RedirectToAction("Index", "Properties");
        var model = PropertyFormViewModel.From((await properties.GetAsync(id, ct)).Value);
        return View(await WithOptionsAsync(model, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Index(PropertyFormViewModel model, CancellationToken ct)
    {
        if (session.SelectedPropertyId is not { } id) return RedirectToAction("Index", "Properties");
        model.Id = id;
        if (!ModelState.IsValid) return View(await WithOptionsAsync(model, ct));

        var result = await properties.UpdateAsync(id, model.ToUpdate(), ct);
        if (ModelState.TryAddFormErrors(result)) return View(await WithOptionsAsync(model, ct));

        this.Flash("Property settings saved.");
        return RedirectToAction(nameof(Index));
    }

    private async Task<PropertyFormViewModel> WithOptionsAsync(PropertyFormViewModel model, CancellationToken ct) =>
        model.WithOptions((await properties.GetTimeZonesAsync(ct)).Value, (await properties.GetCountriesAsync(ct)).Value);
}

/// <summary>Properties the user can work in, and creating a new one (API: property.manage + access to all properties).</summary>
[Area("Admin")]
public sealed class PropertiesController(
    PropertiesApiClient properties, WebSession session, AuthApiClient auth, TokenRefreshCoordinator refresher) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var list = (await properties.GetAccessibleAsync(ct)).Value;
        return View(new PropertiesIndexViewModel(list.Select(p => new PropertyRowViewModel(p.Id, p.Code, p.Name)).ToList(), session.SelectedPropertyId));
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct) =>
        PartialView("_PropertyForm", await WithOptionsAsync(new PropertyFormViewModel { Code = string.Empty, CountryCode = "MY" }, ct));

    [HttpPost]
    public async Task<IActionResult> Create(PropertyFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (string.IsNullOrWhiteSpace(model.Code)) ModelState.AddModelError(nameof(model.Code), "Code is required.");
        if (!ModelState.IsValid) return this.InvalidModalForm("_PropertyForm", await WithOptionsAsync(model, ct));

        var result = await properties.CreateAsync(model.ToCreate(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_PropertyForm", await WithOptionsAsync(model, ct));

        // The access token lists the properties the user may select; refresh it so the new one is included at once.
        if (await session.GetTokensAsync() is { } tokens
            && await refresher.RefreshAsync(tokens.RefreshToken, c => auth.RefreshAsync(tokens.RefreshToken, c), ct) is { } fresh)
            await session.UpdateTokensAsync(fresh);

        return this.ModalSaved($"Property {result.Data!.Name} created. Switch to it to add room types and rooms.");
    }

    private async Task<PropertyFormViewModel> WithOptionsAsync(PropertyFormViewModel model, CancellationToken ct) =>
        model.WithOptions((await properties.GetTimeZonesAsync(ct)).Value, (await properties.GetCountriesAsync(ct)).Value);
}
