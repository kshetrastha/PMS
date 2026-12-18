using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Users;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Admin.Models;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Controllers;

/// <summary>
/// Reference implementation of a list page + modal forms over the API. No business logic here: call the API client,
/// map DTO => view model. Permission (users.manage) is enforced by the API; a 403 from it shows "access denied".
/// </summary>
[Area("Admin")]
public sealed class UsersController(UsersApiClient users, PropertiesApiClient properties) : Controller
{
    /// <summary>Full page, or just the _List partial for AJAX (pager, sort, filter). State lives in the query string.</summary>
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] UserListQuery query, CancellationToken ct)
    {
        var page = (await users.ListAsync(query, ct)).Value;
        var model = new UsersIndexViewModel(
            new PagedViewModel<UserRowViewModel>(
                new(page.Items.Select(UserRowViewModel.From).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages),
                query,
                new Dictionary<string, object?> { ["isActive"] = query.IsActive, ["roleId"] = query.RoleId }),
            query.IsActive,
            query.RoleId,
            Request.IsAjax() ? [] : (await users.GetRolesAsync(ct)).Value
                .Select(r => new SelectListItem(r.Name, r.Id.ToString(), r.Id == query.RoleId)).ToList());

        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    /// <summary>Select2 AJAX source backed by the paged API endpoint: ?term=&amp;page=.</summary>
    [HttpGet]
    public async Task<IActionResult> Lookup(string? term, int page = 1, CancellationToken ct = default)
    {
        var result = (await users.ListAsync(new UserListQuery { Search = term, Page = page, PageSize = 20, IsActive = true }, ct)).Value;
        return Json(new
        {
            results = result.Items.Select(u => new { id = u.Id, text = $"{u.DisplayName} ({u.UserName})" }),
            pagination = new { more = result.Page < result.TotalPages },
        });
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct) =>
        PartialView("_UserForm", await WithOptions(new UserFormViewModel(), ct));

    [HttpPost]
    public async Task<IActionResult> Create(UserFormViewModel model, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(model.Password)) ModelState.AddModelError(nameof(model.Password), "Password is required.");
        if (!ModelState.IsValid) return this.InvalidModalForm("_UserForm", await WithOptions(model, ct));

        var result = await users.CreateAsync(new CreateUserRequest(
            model.UserName, model.Email, model.DisplayName, model.Password!, model.RoleIds, model.PropertyIds, model.HasAllProperties), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_UserForm", await WithOptions(model.ClearSecrets(), ct));

        return this.ModalSaved($"User {model.UserName} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var user = (await users.GetAsync(id, ct)).Value;
        return PartialView("_UserForm", await WithOptions(UserFormViewModel.From(user), ct));
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, UserFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_UserForm", await WithOptions(model, ct));

        var result = await users.UpdateAsync(id, new UpdateUserRequest(
            model.Email, model.DisplayName, string.IsNullOrEmpty(model.Password) ? null : model.Password, model.IsActive,
            model.RoleIds, model.PropertyIds, model.HasAllProperties, model.Version), ct);
        if (!result.IsSuccess && result.Problem!.Errors is { } errors && errors.Remove("NewPassword", out var pw))
            errors["Password"] = pw; // the form field is "Password"
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_UserForm", await WithOptions(model.ClearSecrets(), ct));

        return this.ModalSaved($"User {model.UserName} saved.");
    }

    private async Task<UserFormViewModel> WithOptions(UserFormViewModel model, CancellationToken ct)
    {
        var roles = (await users.GetRolesAsync(ct)).Value;
        var props = (await properties.GetAllAsync(ct)).Value;
        model.RoleOptions = roles.Select(r => new SelectListItem(r.Name, r.Id.ToString(), model.RoleIds.Contains(r.Id))).ToList();
        model.PropertyOptions = props.Select(p => new SelectListItem(p.Name, p.Id.ToString(), model.PropertyIds.Contains(p.Id))).ToList();
        return model;
    }
}
