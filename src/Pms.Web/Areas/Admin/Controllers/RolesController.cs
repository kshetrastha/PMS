using Microsoft.AspNetCore.Mvc;
using Pms.Contracts.Users;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Admin.Models;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Controllers;

/// <summary>
/// Roles (list + full-page editor) over /api/v1/roles. roles.manage is enforced by the API; system roles are read only there,
/// so the editor shows them read only with a "Duplicate" action. No business logic here.
/// </summary>
[Area("Admin")]
public sealed class RolesController(RolesApiClient roles) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RoleListQuery query, CancellationToken ct)
    {
        var page = (await roles.ListAsync(query, ct)).Value;
        var model = new RolesIndexViewModel(
            new PagedViewModel<RoleRowViewModel>(
                new(page.Items.Select(RoleRowViewModel.From).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages),
                query,
                new Dictionary<string, object?> { ["isSystem"] = query.IsSystem }),
            query.IsSystem);

        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    /// <summary>A new custom role, optionally starting from a copy of another role's permissions (?copyFrom=).</summary>
    [HttpGet]
    public async Task<IActionResult> Create(Guid? copyFrom, CancellationToken ct)
    {
        var model = new RoleFormViewModel();
        if (copyFrom is { } id)
        {
            var source = (await roles.GetAsync(id, ct)).Value;
            model.Name = $"{source.Name} (copy)";
            model.Description = source.Description;
            model.Permissions = source.Permissions.ToList();
        }
        return View("Edit", WithCatalogue(model));
    }

    [HttpPost]
    public async Task<IActionResult> Create(RoleFormViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View("Edit", WithCatalogue(model));

        var result = await roles.CreateAsync(new CreateRoleRequest(model.Name, model.Description ?? "", model.Permissions), ct);
        if (AddErrors(result)) return View("Edit", WithCatalogue(model));

        this.Flash($"Role {model.Name} created.");
        return RedirectToAction(nameof(Edit), new { id = result.Value.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) =>
        View(WithCatalogue(RoleFormViewModel.From((await roles.GetAsync(id, ct)).Value)));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, RoleFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return View(WithCatalogue(model));

        var result = await roles.UpdateAsync(id, new UpdateRoleRequest(model.Name, model.Description ?? "", model.Permissions, model.Version), ct);
        if (AddErrors(result)) return View(WithCatalogue(model));

        this.Flash($"Role {model.Name} saved. Its users get the new permissions on their next request.");
        return RedirectToAction(nameof(Edit), new { id });
    }

    /// <summary>API errors into ModelState; "Permissions[3]" style keys collapse onto the permission list.</summary>
    private bool AddErrors<T>(ApiResult<T> result)
    {
        if (!result.IsSuccess && result.Problem!.Errors is { } errors)
        {
            foreach (var key in errors.Keys.Where(k => k.StartsWith("Permissions[", StringComparison.Ordinal)).ToList())
            {
                errors.Remove(key, out var messages);
                errors["Permissions"] = [.. errors.GetValueOrDefault("Permissions") ?? [], .. messages!];
            }
        }
        return ModelState.TryAddFormErrors(result);
    }

    private static RoleFormViewModel WithCatalogue(RoleFormViewModel model)
    {
        var selected = model.Permissions.ToHashSet(StringComparer.Ordinal);
        model.Groups = Pms.Contracts.Security.Permissions.All
            .GroupBy(p => p.Module)
            .Select(g => new PermissionGroupViewModel(g.Key, PermissionGrouping.Slug(g.Key),
                g.Select(p => new PermissionOptionViewModel(p.Name, p.Description, selected.Contains(p.Name))).ToList()))
            .ToList();
        return model;
    }
}

/// <summary>The permission matrix (read only): which roles hold each permission.</summary>
[Area("Admin")]
public sealed class PermissionsController(RolesApiClient roles) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var matrix = (await roles.MatrixAsync(ct)).Value;
        var groups = matrix.Permissions
            .GroupBy(p => p.Module)
            .Select(g => new PermissionMatrixGroupViewModel(g.Key, PermissionGrouping.Slug(g.Key),
                g.Select(p => new PermissionMatrixRowViewModel(p.Name, p.Description, p.RoleIds.ToHashSet())).ToList()))
            .ToList();
        return View(new PermissionsIndexViewModel(matrix.Roles, groups));
    }
}
