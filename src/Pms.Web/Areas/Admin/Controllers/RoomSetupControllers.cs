using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Admin.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Controllers;

// Room types, amenities and room attributes. Same pattern as Users: list page + _List partial + modal forms over the API.
// The API enforces rooms.read / rooms.manage; CanManage only hides buttons.

[Area("Admin")]
public sealed class RoomTypesController(RoomTypesApiClient types, AmenitiesApiClient amenities, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RoomTypeListQuery query, CancellationToken ct)
    {
        var page = (await types.ListAsync(query, ct)).Value;
        var model = new RoomTypesIndexViewModel(
            new PagedViewModel<RoomTypeRowViewModel>(
                new(page.Items.Select(RoomTypeRowViewModel.From).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages),
                query, new Dictionary<string, object?> { ["isActive"] = query.IsActive }),
            query.IsActive, await session.HasPermissionAsync(Permissions.Rooms.Manage));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct) => PartialView("_RoomTypeForm", await WithOptions(new RoomTypeFormViewModel(), ct));

    [HttpPost]
    public async Task<IActionResult> Create(RoomTypeFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_RoomTypeForm", await WithOptions(model, ct));
        var result = await types.CreateAsync(model.Fill(new CreateRoomTypeRequest()), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_RoomTypeForm", await WithOptions(model, ct));
        return this.ModalSaved($"Room type {model.Code.ToUpperInvariant()} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) =>
        PartialView("_RoomTypeForm", await WithOptions(RoomTypeFormViewModel.From((await types.GetAsync(id, ct)).Value), ct));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, RoomTypeFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_RoomTypeForm", await WithOptions(model, ct));
        var result = await types.UpdateAsync(id, model.Fill(new UpdateRoomTypeRequest()) with { IsActive = model.IsActive, Version = model.Version }, ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_RoomTypeForm", await WithOptions(model, ct));
        return this.ModalSaved($"Room type {model.Code.ToUpperInvariant()} saved.");
    }

    private async Task<RoomTypeFormViewModel> WithOptions(RoomTypeFormViewModel model, CancellationToken ct)
    {
        var list = (await amenities.ListAsync(new MasterListQuery { PageSize = 100 }, ct)).Value;
        model.AmenityOptions = list.Items
            .Where(a => a.IsActive || model.AmenityIds.Contains(a.Id))
            .Select(a => new SelectListItem(a.IsActive ? a.Name : $"{a.Name} (inactive)", a.Id.ToString(), model.AmenityIds.Contains(a.Id)))
            .ToList();
        return model;
    }
}

[Area("Admin")]
public sealed class AmenitiesController(AmenitiesApiClient amenities, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] MasterListQuery query, CancellationToken ct)
    {
        var page = (await amenities.ListAsync(query, ct)).Value;
        var rows = page.Items.Select(a => new MasterRowViewModel(a.Id, a.Code, a.Name, a.Icon, a.SortOrder, a.IsActive, a.UsageCount)).ToList();
        var model = MasterViews.Index(MasterKind.Amenity, rows, page, query, await session.HasPermissionAsync(Permissions.Rooms.Manage));
        return Request.IsAjax() ? PartialView("_MasterList", model) : View("MasterIndex", model);
    }

    [HttpGet]
    public IActionResult Create() => PartialView("_MasterForm", new MasterFormViewModel { Kind = MasterKind.Amenity });

    [HttpPost]
    public async Task<IActionResult> Create(MasterFormViewModel model, CancellationToken ct)
    {
        model.Kind = MasterKind.Amenity;
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_MasterForm", model);
        var result = await amenities.CreateAsync(new AmenityRequest(model.Code, model.Name, model.Icon, model.SortOrder), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_MasterForm", model);
        return this.ModalSaved($"Amenity {model.Name} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var a = (await amenities.GetAsync(id, ct)).Value;
        return PartialView("_MasterForm", new MasterFormViewModel
        {
            Kind = MasterKind.Amenity, Id = a.Id, Version = a.Version, Code = a.Code, Name = a.Name, Icon = a.Icon, SortOrder = a.SortOrder, IsActive = a.IsActive,
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, MasterFormViewModel model, CancellationToken ct)
    {
        model.Kind = MasterKind.Amenity;
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_MasterForm", model);
        var result = await amenities.UpdateAsync(id, new AmenityRequest(model.Code, model.Name, model.Icon, model.SortOrder, model.IsActive, model.Version), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_MasterForm", model);
        return this.ModalSaved($"Amenity {model.Name} saved.");
    }
}

[Area("Admin")]
public sealed class RoomAttributesController(RoomAttributesApiClient attributes, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] MasterListQuery query, CancellationToken ct)
    {
        var page = (await attributes.ListAsync(query, ct)).Value;
        var rows = page.Items.Select(a => new MasterRowViewModel(a.Id, a.Code, a.Name, null, a.SortOrder, a.IsActive, a.UsageCount)).ToList();
        var model = MasterViews.Index(MasterKind.RoomAttribute, rows, page, query, await session.HasPermissionAsync(Permissions.Rooms.Manage));
        return Request.IsAjax() ? PartialView("_MasterList", model) : View("MasterIndex", model);
    }

    [HttpGet]
    public IActionResult Create() => PartialView("_MasterForm", new MasterFormViewModel { Kind = MasterKind.RoomAttribute });

    [HttpPost]
    public async Task<IActionResult> Create(MasterFormViewModel model, CancellationToken ct)
    {
        model.Kind = MasterKind.RoomAttribute;
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_MasterForm", model);
        var result = await attributes.CreateAsync(new RoomAttributeRequest(model.Code, model.Name, model.SortOrder), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_MasterForm", model);
        return this.ModalSaved($"Room attribute {model.Name} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var a = (await attributes.GetAsync(id, ct)).Value;
        return PartialView("_MasterForm", new MasterFormViewModel
        {
            Kind = MasterKind.RoomAttribute, Id = a.Id, Version = a.Version, Code = a.Code, Name = a.Name, SortOrder = a.SortOrder, IsActive = a.IsActive,
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, MasterFormViewModel model, CancellationToken ct)
    {
        model.Kind = MasterKind.RoomAttribute;
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_MasterForm", model);
        var result = await attributes.UpdateAsync(id, new RoomAttributeRequest(model.Code, model.Name, model.SortOrder, model.IsActive, model.Version), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_MasterForm", model);
        return this.ModalSaved($"Room attribute {model.Name} saved.");
    }
}

internal static class MasterViews
{
    public static MasterIndexViewModel Index<T>(MasterKind kind, List<MasterRowViewModel> rows, Pms.Contracts.Common.PagedResponse<T> page, MasterListQuery query, bool canManage) =>
        new(kind,
            new PagedViewModel<MasterRowViewModel>(new(rows, page.TotalCount, page.Page, page.PageSize, page.TotalPages), query,
                new Dictionary<string, object?> { ["isActive"] = query.IsActive }),
            query.IsActive, canManage);
}
