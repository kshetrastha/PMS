using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Housekeeping.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Housekeeping.Controllers;

// Housekeeping (doc 3(a)): room status board, task board, attendant view, inspections, maintenance and settings. Controllers call
// HousekeepingApiClient and map DTOs to view models; every rule (status codes, priorities, who may inspect) is the API's.

internal static class HkWeb
{
    public static async Task<HkRights> RightsAsync(WebSession s) => new(
        await s.HasPermissionAsync(Permissions.Housekeeping.Update), await s.HasPermissionAsync(Permissions.Housekeeping.Assign),
        await s.HasPermissionAsync(Permissions.Housekeeping.Inspect), await s.HasPermissionAsync(Permissions.Housekeeping.MaintenanceRead),
        await s.HasPermissionAsync(Permissions.Housekeeping.MaintenanceCreate), await s.HasPermissionAsync(Permissions.Housekeeping.MaintenanceManage),
        await s.HasPermissionAsync(Permissions.Housekeeping.RoomsOutOfOrder), await s.HasPermissionAsync(Permissions.Admin.PropertyManage),
        await s.HasPermissionAsync(Permissions.Housekeeping.Update));

    /// <summary>A business refusal (409/422) becomes a toast on the next page; anything else throws to the error handling.</summary>
    public static bool Refused<T>(this Controller c, ApiResult<T> r)
    {
        if (r.IsSuccess) return false;
        if ((int)r.StatusCode is 400 or 409 or 422)
        {
            c.Flash(r.Problem!.Message);
            return true;
        }
        _ = r.Value;
        return true;
    }

    public static async Task<IReadOnlyList<SelectListItem>> RoomOptionsAsync(HousekeepingApiClient api, Guid? selected, CancellationToken ct) =>
        (await api.RoomsAsync(new RoomBoardQuery(), ct)).Value.Rooms
        .OrderBy(r => r.Floor).ThenBy(r => r.RoomNumber.Length).ThenBy(r => r.RoomNumber, StringComparer.Ordinal)
        .Select(r => new SelectListItem($"{r.RoomNumber} · {r.RoomTypeCode} · {r.Code}", r.RoomId.ToString(), r.RoomId == selected)).ToList();
}

// ---------- Room status board ----------

[Area("Housekeeping")]
public sealed class HomeController(HousekeepingApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RoomBoardQuery q, CancellationToken ct)
    {
        var all = (await api.RoomsAsync(new RoomBoardQuery(), ct)).Value;
        var shown = HasFilter(q) ? (await api.RoomsAsync(q, ct)).Value : all;
        var model = BoardViewModel.From(shown with { Counts = all.Counts }, q, all.Rooms.Select(r => r.Floor).Distinct().Order().ToList(),
            await HkWeb.RightsAsync(session));
        return Request.IsAjax() ? PartialView("_Grid", model) : View(model);
    }

    private static bool HasFilter(RoomBoardQuery q) =>
        q.Floor is not null || q.RoomTypeId is not null || q.Occupancy is not null || q.Housekeeping is not null || q.Operational is not null || q.Flag is not null;

    /// <summary>Sets a room Clean, Dirty or Inspected by hand (recorded in its history).</summary>
    [HttpPost]
    public async Task<IActionResult> SetState(Guid roomId, HousekeepingState state, string? returnUrl, CancellationToken ct)
    {
        var r = await api.SetStateAsync(roomId, state, ct);
        if (!this.Refused(r)) this.Flash($"Room marked {HkFormat.Housekeeping(state).ToLowerInvariant()}.");
        if (Request.IsAjax()) return r.IsSuccess ? Ok() : StatusCode((int)r.StatusCode, r.Problem);
        return Url.IsLocalUrl(returnUrl) ? Redirect(returnUrl) : RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> History(Guid roomId, string room, CancellationToken ct)
    {
        var page = (await api.HistoryAsync(roomId, new ListQuery { Page = 1, PageSize = 50 }, ct)).Value;
        return PartialView("_History", new HistoryViewModel(room, page.Items.Select(e => new HistoryRowViewModel(e.Dimension,
            e.From is null ? e.To : $"{e.From} → {e.To}", e.Cause, e.User, HkFormat.Iso(e.AtUtc), HkFormat.Utc(e.AtUtc))).ToList(), page.TotalCount));
    }
}

// ---------- Task board ----------

[Area("Housekeeping")]
public sealed class TasksController(HousekeepingApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(DateOnly? date, CancellationToken ct)
    {
        var model = TaskBoardViewModel.From((await api.BoardAsync(date, ct)).Value, await HkWeb.RightsAsync(session));
        return Request.IsAjax() ? PartialView("_Board", model) : View(model);
    }

    [HttpPost]
    public async Task<IActionResult> Generate(CancellationToken ct)
    {
        var r = await api.GenerateAsync(ct);
        if (!this.Refused(r))
        {
            var g = r.Value;
            this.Flash(g.Created + g.Converted == 0 ? "Every room already has its tasks for today."
                : $"Created {g.Created} task(s){(g.Converted > 0 ? $", turned {g.Converted} stay-over(s) into departures" : "")}; {g.RoomsDirtied} stay-over room(s) set dirty.");
        }
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Drag and drop on the board (AJAX): the task's new attendant (empty = unassigned) and position.</summary>
    [HttpPost]
    public async Task<IActionResult> Assign(Guid taskId, Guid? attendantId, int sortOrder, CancellationToken ct)
    {
        var r = await api.AssignAsync(taskId, new AssignTaskRequest(attendantId, Math.Max(0, sortOrder)), ct);
        if (Request.IsAjax()) return r.IsSuccess ? Ok() : StatusCode((int)r.StatusCode, r.Problem);
        this.Refused(r);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Priority(Guid taskId, TaskPriority priority, CancellationToken ct)
    {
        if (!this.Refused(await api.PriorityAsync(taskId, priority, ct))) this.Flash($"Priority set to {priority}.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Cancel(Guid taskId, CancellationToken ct)
    {
        if (!this.Refused(await api.CancelTaskAsync(taskId, ct))) this.Flash("Task cancelled.");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct) => PartialView("_TaskForm", await FillAsync(new TaskFormViewModel(), ct));

    [HttpPost]
    public async Task<IActionResult> Create(TaskFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_TaskForm", await FillAsync(m, ct));
        var r = await api.CreateTaskAsync(m.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(r)) return this.InvalidModalForm("_TaskForm", await FillAsync(m, ct));
        return this.ModalSaved("Task created.");
    }

    private async Task<TaskFormViewModel> FillAsync(TaskFormViewModel m, CancellationToken ct)
    {
        m.Rooms = await HkWeb.RoomOptionsAsync(api, m.RoomId, ct);
        m.Attendants = (await api.AttendantsAsync(ct)).Value.Select(a => new SelectListItem(a.Name, a.UserId.ToString(), a.UserId == m.AttendantId)).ToList();
        return m;
    }
}

// ---------- Attendant view ----------

[Area("Housekeeping")]
public sealed class MyController(HousekeepingApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var tasks = (await api.MyTasksAsync(ct)).Value.Select(TaskCardViewModel.From).ToList();
        var model = new MyTasksViewModel(session.DisplayName, tasks, tasks.Count(t => t.Open), tasks.Where(t => t.Open).Sum(t => t.Minutes));
        return Request.IsAjax() ? PartialView("_Tasks", model) : View(model);
    }

    [HttpPost]
    public async Task<IActionResult> Start(Guid taskId, string? returnUrl, CancellationToken ct)
    {
        if (!this.Refused(await api.StartAsync(taskId, ct))) this.Flash("Started.");
        return Back(returnUrl);
    }

    [HttpPost]
    public async Task<IActionResult> Finish(Guid taskId, string? notes, string? returnUrl, CancellationToken ct)
    {
        var r = await api.FinishAsync(taskId, notes, ct);
        if (!this.Refused(r)) this.Flash($"Room {r.Value.RoomNumber} is clean.");
        return Back(returnUrl);
    }

    [HttpPost]
    public async Task<IActionResult> Dnd(Guid taskId, string? notes, string? returnUrl, CancellationToken ct)
    {
        if (!this.Refused(await api.DndAsync(taskId, notes, ct))) this.Flash("Marked do not disturb; try again later.");
        return Back(returnUrl);
    }

    [HttpPost]
    public async Task<IActionResult> Skip(Guid taskId, string? reason, string? returnUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason)) this.Flash("Give a reason to skip a task.");
        else if (!this.Refused(await api.SkipAsync(taskId, reason.Trim(), ct))) this.Flash("Task skipped.");
        return Back(returnUrl);
    }

    private IActionResult Back(string? returnUrl) => Url.IsLocalUrl(returnUrl) ? Redirect(returnUrl) : RedirectToAction(nameof(Index));
}

// ---------- Inspections ----------

[Area("Housekeeping")]
public sealed class InspectionsController(HousekeepingApiClient api) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var rows = (await api.InspectionsAsync(ct)).Value.Select(i => new InspectionRowViewModel(i.RoomId, i.RoomNumber, i.Floor, i.RoomTypeCode, i.TaskId,
            i.TaskType is { } t ? HkFormat.Type(t) : "Set clean by hand", i.CleanedBy, i.FinishedAtUtc is { } f ? HkFormat.Iso(f) : null, i.ArrivalToday,
            i.VipArrival, i.RoomCode, HkFormat.CodeClass(i.RoomCode))).ToList();
        var model = new InspectionQueueViewModel(rows);
        return Request.IsAjax() ? PartialView("_Queue", model) : View(model);
    }

    [HttpPost]
    public async Task<IActionResult> Pass(Guid roomId, Guid? taskId, string room, CancellationToken ct)
    {
        if (!this.Refused(await api.InspectAsync(new InspectRequest(roomId, taskId, true, null), ct))) this.Flash($"Room {room} passed inspection.");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public IActionResult Fail(Guid roomId, Guid? taskId, string room) =>
        PartialView("_FailForm", new FailInspectionViewModel { RoomId = roomId, TaskId = taskId, Room = room });

    [HttpPost]
    public async Task<IActionResult> Fail(FailInspectionViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_FailForm", m);
        var r = await api.InspectAsync(new InspectRequest(m.RoomId, m.TaskId, false, m.Notes.Trim()), ct);
        if (r.IsSuccess) return this.ModalSaved($"Room {m.Room} failed inspection: a reclean task was created.");
        if ((int)r.StatusCode is 409 or 422) { ModelState.AddModelError(string.Empty, r.Problem!.Message); return this.InvalidModalForm("_FailForm", m); }
        if (ModelState.TryAddFormErrors(r)) return this.InvalidModalForm("_FailForm", m);
        return this.ModalSaved("Saved.");
    }
}

// ---------- Maintenance ----------

[Area("Housekeeping")]
public sealed class MaintenanceController(HousekeepingApiClient api, WebSession session, TimeProvider time) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] MaintenanceListQuery q, CancellationToken ct)
    {
        if (q.Status is null && q.OpenOnly is null && !Request.Query.ContainsKey("openOnly")) q.OpenOnly = true;
        var page = (await api.TicketsAsync(q, ct)).Value;
        var list = new PagedViewModel<TicketRowViewModel>(new PagedResponse<TicketRowViewModel>(page.Items.Select(TicketRowViewModel.From).ToList(),
            page.TotalCount, page.Page, page.PageSize, page.TotalPages), q, new Dictionary<string, object?>
        {
            ["status"] = q.Status, ["openOnly"] = q.OpenOnly, ["priority"] = q.Priority, ["category"] = q.Category,
        });
        var model = new TicketListViewModel
        {
            List = list, Status = q.Status, OpenOnly = q.OpenOnly, Priority = q.Priority, Category = q.Category, Rights = await HkWeb.RightsAsync(session),
        };
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, CancellationToken ct)
    {
        var rights = await HkWeb.RightsAsync(session);
        var assignees = rights.MaintenanceManage
            ? (await api.AttendantsAsync(ct)).Value.Select(a => new SelectListItem(a.Name, a.UserId.ToString())).ToList()
            : [];
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        return View(TicketDetailViewModel.From((await api.TicketAsync(id, ct)).Value, rights, assignees, today));
    }

    [HttpGet]
    public async Task<IActionResult> Create(Guid? roomId, CancellationToken ct) =>
        PartialView("_TicketForm", await FillAsync(new TicketFormViewModel { RoomId = roomId }, ct));

    [HttpPost]
    public async Task<IActionResult> Create(TicketFormViewModel m, CancellationToken ct)
    {
        if (m.RoomId is null && string.IsNullOrWhiteSpace(m.Location)) ModelState.AddModelError(nameof(m.Location), "Choose a room or describe the area.");
        if (m.Block is not null && m.BlockedUntil is null) ModelState.AddModelError(nameof(m.BlockedUntil), "When is the room expected back?");
        if (!ModelState.IsValid) return this.InvalidModalForm("_TicketForm", await FillAsync(m, ct));
        var r = await api.CreateTicketAsync(m.ToRequest(), ct);
        if (!r.IsSuccess && (int)r.StatusCode is 409 or 422)
        {
            ModelState.AddModelError(string.Empty, r.Problem!.Message);
            return this.InvalidModalForm("_TicketForm", await FillAsync(m, ct));
        }
        if (ModelState.TryAddFormErrors(r)) return this.InvalidModalForm("_TicketForm", await FillAsync(m, ct));
        return this.ModalSaved($"Ticket {r.Value.Number} reported.");
    }

    private async Task<TicketFormViewModel> FillAsync(TicketFormViewModel m, CancellationToken ct)
    {
        m.Rooms = await HkWeb.RoomOptionsAsync(api, m.RoomId, ct);
        m.CanBlock = await session.HasPermissionAsync(Permissions.Housekeeping.RoomsOutOfOrder);
        return m;
    }

    [HttpPost]
    public async Task<IActionResult> Update(Guid id, MaintenanceCategory category, TaskPriority priority, string description, CancellationToken ct) =>
        Done(id, await api.UpdateTicketAsync(id, new UpdateMaintenanceRequest(category, priority, description ?? ""), ct), "Ticket updated.");

    [HttpPost]
    public async Task<IActionResult> Assign(Guid id, Guid? userId, string? name, CancellationToken ct) =>
        Done(id, await api.AssignTicketAsync(id, new AssignMaintenanceRequest(userId, userId is null && !string.IsNullOrWhiteSpace(name) ? name.Trim() : null), ct),
            "Assignment saved.");

    [HttpPost]
    public async Task<IActionResult> Status(Guid id, MaintenanceStatus status, string? note, CancellationToken ct) =>
        Done(id, await api.TicketStatusAsync(id, new MaintenanceStatusRequest(status, note), ct), $"Ticket {HkFormat.Status(status).ToLowerInvariant()}.");

    [HttpPost]
    public async Task<IActionResult> Resolve(Guid id, string? resolution, CancellationToken ct) =>
        Done(id, await api.ResolveAsync(id, resolution ?? "", ct), "Ticket resolved.");

    [HttpPost]
    public async Task<IActionResult> Close(Guid id, string? note, CancellationToken ct) =>
        Done(id, await api.CloseAsync(id, note, ct), "Ticket closed. A blocked room is back in service and dirty.");

    [HttpPost]
    public async Task<IActionResult> Cancel(Guid id, string? note, CancellationToken ct) =>
        Done(id, await api.CancelTicketAsync(id, note, ct), "Ticket cancelled.");

    [HttpPost]
    public async Task<IActionResult> Block(Guid id, RoomOperationalStatus status, DateOnly until, CancellationToken ct) =>
        Done(id, await api.BlockAsync(id, new BlockRoomRequest(status, until), ct), "Room blocked.");

    [HttpPost]
    public async Task<IActionResult> Unblock(Guid id, string? note, CancellationToken ct) =>
        Done(id, await api.UnblockAsync(id, note, ct), "Room back in service (dirty).");

    [HttpPost]
    [RequestSizeLimit(6 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 6 * 1024 * 1024)]
    public async Task<IActionResult> Photo(Guid id, IFormFile? photo, CancellationToken ct)
    {
        if (photo is null || photo.Length == 0)
        {
            this.Flash("Choose a photo to upload.");
            return RedirectToAction(nameof(Details), new { id });
        }
        await using var stream = photo.OpenReadStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return Done(id, await api.AddPhotoAsync(id, buffer.ToArray(), photo.FileName, photo.ContentType, ct), "Photo added.");
    }

    /// <summary>Streams a ticket photo from the API (the browser never calls the API itself).</summary>
    [HttpGet]
    public async Task<IActionResult> PhotoFile(Guid id, Guid photoId, CancellationToken ct)
    {
        var f = (await api.PhotoAsync(id, photoId, ct)).Value;
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(f.Content, f.ContentType);
    }

    private IActionResult Done<T>(Guid id, ApiResult<T> r, string message)
    {
        if (!this.Refused(r)) this.Flash(message);
        return RedirectToAction(nameof(Details), new { id });
    }
}

// ---------- Settings ----------

[Area("Housekeeping")]
public sealed class SettingsController(HousekeepingApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct) =>
        View(HkSettingsViewModel.From((await api.SettingsAsync(ct)).Value, await session.HasPermissionAsync(Permissions.Admin.PropertyManage)));

    [HttpPost]
    public async Task<IActionResult> Index(HkSettingsViewModel m, CancellationToken ct)
    {
        var current = (await api.SettingsAsync(ct)).Value;
        if (ModelState.IsValid)
        {
            var r = await api.UpdateSettingsAsync(m.ToRequest(), ct);
            if (!ModelState.TryAddFormErrors(r))
            {
                this.Flash("Housekeeping settings saved.");
                return RedirectToAction(nameof(Index));
            }
        }
        var back = HkSettingsViewModel.From(current, true);
        m.CheckInTime = back.CheckInTime;
        m.CheckOutTime = back.CheckOutTime;
        m.TimeZoneId = back.TimeZoneId;
        m.CanEdit = true;
        return View(m);
    }
}

// ---------- Room count (Phase 8, doc 6(j)) ----------

/// <summary>Housekeeping's physical count of occupied rooms; the API compares it with front-office occupancy (skips and sleeps).</summary>
[Area("Housekeeping")]
public sealed class RoomCountController(ReportingApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct) =>
        View(RoomCountViewModel.From((await api.RoomCountAsync(ct)).Value, await session.HasPermissionAsync(Permissions.Housekeeping.Update)));

    [HttpPost]
    public async Task<IActionResult> Index(RoomCountViewModel m, CancellationToken ct)
    {
        var lines = m.Rooms.Where(r => r.Observed is not null)
            .Select(r => new Pms.Contracts.Reporting.RoomCountLine(r.RoomId, r.Observed!.Value,
                r.Observed == Pms.Contracts.Reporting.ObservedOccupancy.Occupied ? r.Persons : null, string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim()))
            .ToList();
        if (lines.Count == 0)
        {
            this.Flash("Mark at least one room as vacant or occupied.");
            return RedirectToAction(nameof(Index));
        }
        var r = await api.SubmitRoomCountAsync(new Pms.Contracts.Reporting.RoomCountRequest(lines), ct);
        if (ModelState.TryAddFormErrors(r))
        {
            var sheet = (await api.RoomCountAsync(ct)).Value;
            m.BusinessDate = sheet.BusinessDate;
            m.CanSubmit = true;
            return View(m);
        }
        this.Flash($"Room count saved for {lines.Count} room(s).");
        return RedirectToAction(nameof(Index));
    }
}
