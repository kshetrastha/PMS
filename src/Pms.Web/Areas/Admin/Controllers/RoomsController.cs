using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Admin.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Controllers;

/// <summary>
/// Rooms grid (grouped by floor, with status chips), room create/edit, bulk create with preview, and the
/// out-of-order / out-of-service dialog. All rules live in the API; this controller maps DTOs to view models.
/// </summary>
[Area("Admin")]
public sealed class RoomsController(RoomsApiClient rooms, RoomTypesApiClient types, RoomAttributesApiClient attributes, WebSession session) : Controller
{
    private const int GridPageSize = 100;

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RoomListQuery query, CancellationToken ct)
    {
        if (query.PageSize == RoomListQuery.DefaultPageSize && !Request.Query.ContainsKey("pageSize")) query.PageSize = GridPageSize;
        var page = (await rooms.ListAsync(query, ct)).Value;
        var filters = new Dictionary<string, object?>
        {
            ["floor"] = query.Floor, ["roomTypeId"] = query.RoomTypeId, ["status"] = query.Status,
            ["attributeId"] = query.AttributeId, ["isActive"] = query.IsActive,
        };
        var model = new RoomsIndexViewModel(
            new PagedViewModel<RoomChipViewModel>(
                new(page.Items.Select(RoomChipViewModel.From).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages), query, filters),
            new RoomsFilterViewModel(query.Floor, query.RoomTypeId, query.Status, query.AttributeId, query.IsActive),
            Request.IsAjax() ? [] : await TypeOptions(null, includeInactive: true, ct),
            Request.IsAjax() ? [] : await AttributeOptions([], ct),
            await session.HasPermissionAsync(Permissions.Rooms.Manage),
            await session.HasPermissionAsync(Permissions.Housekeeping.RoomsOutOfOrder));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    // ---------- Create / edit ----------

    [HttpGet]
    public async Task<IActionResult> Create(int? floor, CancellationToken ct) =>
        PartialView("_RoomForm", await WithOptions(new RoomFormViewModel { Floor = floor ?? 1 }, ct));

    [HttpPost]
    public async Task<IActionResult> Create(RoomFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_RoomForm", await WithOptions(model, ct));
        var result = await rooms.CreateAsync(model.Fill(new CreateRoomRequest()), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_RoomForm", await WithOptions(model, ct));
        return this.ModalSaved($"Room {model.RoomNumber.ToUpperInvariant()} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) =>
        PartialView("_RoomForm", await WithOptions(RoomFormViewModel.From((await rooms.GetAsync(id, ct)).Value), ct));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, RoomFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_RoomForm", await WithOptions(model, ct));
        var result = await rooms.UpdateAsync(id, model.Fill(new UpdateRoomRequest()) with { IsActive = model.IsActive, Version = model.Version }, ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_RoomForm", await WithOptions(model, ct));
        return this.ModalSaved($"Room {model.RoomNumber.ToUpperInvariant()} saved.");
    }

    // ---------- Bulk create: first submit previews (dry run), second creates ----------

    [HttpGet]
    public async Task<IActionResult> Bulk(CancellationToken ct) => PartialView("_BulkForm", await WithOptions(new BulkRoomsFormViewModel(), ct));

    [HttpPost]
    public async Task<IActionResult> Bulk(BulkRoomsFormViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_BulkForm", await WithOptions(Unconfirmed(model), ct));

        if (!model.Confirm)
        {
            var preview = await rooms.BulkCreateAsync(model.ToRequest(dryRun: true), ct);
            if (ModelState.TryAddFormErrors(preview)) return this.InvalidModalForm("_BulkForm", await WithOptions(model, ct));
            model.Preview = preview.Data!.Rooms;
            model.Confirm = model.ConflictCount == 0;
            ModelState.Clear(); // show the posted values plus the preview, not stale ModelState entries
            return this.InvalidModalForm("_BulkForm", await WithOptions(model, ct)); // 422 = re-render the modal
        }

        var result = await rooms.BulkCreateAsync(model.ToRequest(dryRun: false), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_BulkForm", await WithOptions(Unconfirmed(model), ct));
        return this.ModalSaved($"{result.Data!.CreatedCount} rooms created.");
    }

    private static BulkRoomsFormViewModel Unconfirmed(BulkRoomsFormViewModel model)
    {
        model.Confirm = false;
        return model;
    }

    // ---------- Out of order / out of service ----------

    [HttpGet]
    public async Task<IActionResult> Status(Guid id, CancellationToken ct) =>
        PartialView("_StatusForm", await StatusModel(id, null, ct));

    [HttpPost]
    public async Task<IActionResult> Status(Guid id, RoomStatusFormViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_StatusForm", await StatusModel(id, model, ct));
        var result = await rooms.SetStatusAsync(id, new SetRoomStatusRequest(model.Status, model.StartDate, model.EndDate, model.Reason ?? string.Empty), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_StatusForm", await StatusModel(id, model, ct));
        return this.ModalSaved($"Room {model.RoomNumber} set to {RoomStatusDisplay.Label(model.Status).ToLowerInvariant()}.");
    }

    [HttpGet]
    public async Task<IActionResult> Release(Guid id, Guid periodId, CancellationToken ct)
    {
        var room = (await rooms.GetAsync(id, ct)).Value;
        var period = (await rooms.GetStatusPeriodsAsync(id, ct)).Value.FirstOrDefault(p => p.Id == periodId);
        if (period is null) return NotFound();
        return PartialView("_ReleaseForm", new ReleaseStatusFormViewModel
        {
            RoomId = id, PeriodId = periodId, RoomNumber = room.RoomNumber,
            Summary = $"{RoomStatusDisplay.Label(period.Status)} {period.StartDate:d MMM yyyy} – {period.EndDate:d MMM yyyy}: {period.Reason}",
        });
    }

    [HttpPost]
    public async Task<IActionResult> Release(Guid id, Guid periodId, ReleaseStatusFormViewModel model, CancellationToken ct)
    {
        model.RoomId = id;
        model.PeriodId = periodId;
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReleaseForm", model);
        var result = await rooms.ReleaseStatusAsync(id, periodId, model.Note, ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReleaseForm", model);
        return this.ModalSaved($"Room {model.RoomNumber} is back in service.");
    }

    private async Task<RoomStatusFormViewModel> StatusModel(Guid id, RoomStatusFormViewModel? posted, CancellationToken ct)
    {
        var room = (await rooms.GetAsync(id, ct)).Value;
        var history = (await rooms.GetStatusPeriodsAsync(id, ct)).Value;
        var model = posted ?? new RoomStatusFormViewModel { StartDate = room.BusinessDate, EndDate = room.BusinessDate };
        model.RoomId = id;
        model.RoomNumber = room.RoomNumber;
        model.CurrentStatus = room.Status;
        model.BusinessDate = room.BusinessDate;
        model.History = history;
        model.CanSetStatus = room.IsActive && await session.HasPermissionAsync(Permissions.Housekeeping.RoomsOutOfOrder);
        return model;
    }

    // ---------- Options ----------

    private async Task<RoomFormViewModel> WithOptions(RoomFormViewModel model, CancellationToken ct)
    {
        model.RoomTypeOptions = await TypeOptions(model.RoomTypeId, includeInactive: false, ct);
        model.AttributeOptions = await AttributeOptions(model.AttributeIds, ct);
        return model;
    }

    private async Task<BulkRoomsFormViewModel> WithOptions(BulkRoomsFormViewModel model, CancellationToken ct)
    {
        model.RoomTypeOptions = await TypeOptions(model.RoomTypeId, includeInactive: false, ct);
        model.AttributeOptions = await AttributeOptions(model.AttributeIds, ct);
        return model;
    }

    private async Task<IReadOnlyList<SelectListItem>> TypeOptions(Guid? selected, bool includeInactive, CancellationToken ct)
    {
        var list = (await types.ListAsync(new RoomTypeListQuery { PageSize = 100 }, ct)).Value;
        return list.Items
            .Where(t => t.IsActive || includeInactive || t.Id == selected)
            .Select(t => new SelectListItem($"{t.Code} – {t.Name}{(t.IsActive ? "" : " (inactive)")}", t.Id.ToString(), t.Id == selected))
            .ToList();
    }

    private async Task<IReadOnlyList<SelectListItem>> AttributeOptions(IReadOnlyCollection<Guid> selected, CancellationToken ct)
    {
        var list = (await attributes.ListAsync(new MasterListQuery { PageSize = 100 }, ct)).Value;
        return list.Items
            .Where(a => a.IsActive || selected.Contains(a.Id))
            .Select(a => new SelectListItem(a.Name, a.Id.ToString(), selected.Contains(a.Id)))
            .ToList();
    }
}
