using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Guests;
using Pms.Application.Features.Housekeeping;
using Pms.Contracts.Common;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

// Rooms status and housekeeping (doc 3(a), 8(h)) for the property selected with X-Property-Id. Changes are pushed to the SignalR hub
// /hubs/rooms (group per property) after they commit: roomStatus with the changed rooms, tasksChanged and ticketsChanged.

[ApiController]
[Route("api/v1/housekeeping")]
public sealed class HousekeepingController(ISender sender) : ControllerBase
{
    private const long PhotoUploadLimit = 6 * 1024 * 1024;

    // ---------- Room status ----------

    /// <summary>
    /// Every room with its three status dimensions: occupancy (derived from in-house stays), housekeeping (stored) and operational (from status
    /// periods), its code (VC, VD, VI, OC, OD, OOO, OOS) and today's flags. Counts per code cover all rooms; filters narrow the list.
    /// </summary>
    [HttpGet("rooms")]
    [HasPermission(Permissions.Housekeeping.Read)]
    public Task<RoomBoardResponse> Rooms([FromQuery] RoomBoardQuery q, CancellationToken ct) => sender.Send(new GetRoomBoardQuery(q), ct);

    /// <summary>A room's status history (newest first): every housekeeping, occupancy and operational change with its cause.</summary>
    [HttpGet("rooms/{roomId:guid}/history")]
    [HasPermission(Permissions.Housekeeping.Read)]
    public Task<PagedResponse<RoomStatusEventDto>> History(Guid roomId, [FromQuery] ListQuery q, CancellationToken ct) =>
        sender.Send(new GetRoomStatusHistoryQuery(roomId) { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search }, ct);

    // ---------- Tasks ----------

    /// <summary>The day's tasks in columns: Unassigned, then one per attendant, each in working order with open counts and minutes.</summary>
    [HttpGet("board")]
    [HasPermission(Permissions.Housekeeping.Read)]
    public Task<TaskBoardResponse> Board([FromQuery] DateOnly? date, CancellationToken ct) => sender.Send(new GetTaskBoardQuery(date), ct);

    /// <summary>Paged tasks. sortBy: priority (default), room, status, type, attendant.</summary>
    [HttpGet("tasks")]
    [HasPermission(Permissions.Housekeeping.Read)]
    public Task<PagedResponse<HousekeepingTaskDto>> Tasks([FromQuery] TaskListQuery q, CancellationToken ct) =>
        sender.Send(new GetTasksQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Date = q.Date, AttendantId = q.AttendantId, Unassigned = q.Unassigned, Status = q.Status, Type = q.Type,
        }, ct);

    /// <summary>The signed-in attendant's tasks for the business date (the mobile view).</summary>
    [HttpGet("my-tasks")]
    [HasPermission(Permissions.Housekeeping.Update)]
    public Task<IReadOnlyList<HousekeepingTaskDto>> MyTasks(CancellationToken ct) => sender.Send(new GetMyTasksQuery(), ct);

    /// <summary>Creates the business date's missing tasks now (the job also does it at the property's task time). Idempotent.</summary>
    [HttpPost("tasks/generate")]
    [HasPermission(Permissions.Housekeeping.Assign)]
    public Task<GenerateTasksResponse> Generate(CancellationToken ct) => sender.Send(new GenerateTasksCommand(), ct);

    /// <summary>A task by hand (one per room, type and day: 409 task_exists). Departure, deep clean and reclean set the room Dirty.</summary>
    [HttpPost("tasks")]
    [HasPermission(Permissions.Housekeeping.Assign)]
    public async Task<IActionResult> CreateTask([FromBody] CreateTaskRequest r, CancellationToken ct) =>
        StatusCode(StatusCodes.Status201Created, new { id = await sender.Send(new CreateTaskCommand(r), ct) });

    /// <summary>Assigns (or unassigns) a task and places it in the attendant's order; the board's drag and drop.</summary>
    [HttpPut("tasks/{taskId:guid}/assign")]
    [HasPermission(Permissions.Housekeeping.Assign)]
    public async Task<IActionResult> Assign(Guid taskId, [FromBody] AssignTaskRequest r, CancellationToken ct)
    {
        await sender.Send(new AssignTaskCommand(taskId, r), ct);
        return NoContent();
    }

    [HttpPut("tasks/{taskId:guid}/priority")]
    [HasPermission(Permissions.Housekeeping.Assign)]
    public async Task<IActionResult> Priority(Guid taskId, [FromBody] SetTaskPriorityRequest r, CancellationToken ct)
    {
        await sender.Send(new SetTaskPriorityCommand(taskId, r.Priority), ct);
        return NoContent();
    }

    [HttpPost("tasks/{taskId:guid}/cancel")]
    [HasPermission(Permissions.Housekeeping.Assign)]
    public async Task<IActionResult> Cancel(Guid taskId, CancellationToken ct)
    {
        await sender.Send(new CancelTaskCommand(taskId), ct);
        return NoContent();
    }

    /// <summary>Starts a task (own or unassigned; others need housekeeping.assign). 409 guest_in_room for a departure clean before check-out.</summary>
    [HttpPost("tasks/{taskId:guid}/start")]
    [HasPermission(Permissions.Housekeeping.Update)]
    public Task<HousekeepingTaskDto> Start(Guid taskId, CancellationToken ct) => sender.Send(new TaskActionCommand(taskId, TaskAction.Start, null), ct);

    /// <summary>Finishes a task: the room becomes Clean (inspection pending when the property requires it).</summary>
    [HttpPost("tasks/{taskId:guid}/finish")]
    [HasPermission(Permissions.Housekeeping.Update)]
    public Task<HousekeepingTaskDto> Finish(Guid taskId, [FromBody] TaskNoteRequest? r, CancellationToken ct) =>
        sender.Send(new TaskActionCommand(taskId, TaskAction.Finish, r?.Notes), ct);

    [HttpPost("tasks/{taskId:guid}/dnd")]
    [HasPermission(Permissions.Housekeeping.Update)]
    public Task<HousekeepingTaskDto> DoNotDisturb(Guid taskId, [FromBody] TaskNoteRequest? r, CancellationToken ct) =>
        sender.Send(new TaskActionCommand(taskId, TaskAction.DoNotDisturb, r?.Notes), ct);

    [HttpPost("tasks/{taskId:guid}/skip")]
    [HasPermission(Permissions.Housekeeping.Update)]
    public Task<HousekeepingTaskDto> Skip(Guid taskId, [FromBody] TaskReasonRequest r, CancellationToken ct) =>
        sender.Send(new TaskActionCommand(taskId, TaskAction.Skip, r.Reason), ct);

    [HttpGet("attendants")]
    [HasPermission(Permissions.Housekeeping.Assign)]
    public Task<IReadOnlyList<AttendantDto>> Attendants(CancellationToken ct) => sender.Send(new GetAttendantsQuery(), ct);

    // ---------- Inspections ----------

    /// <summary>Clean rooms waiting for a supervisor: VIP and today's arrivals first.</summary>
    [HttpGet("inspections")]
    [HasPermission(Permissions.Housekeeping.Inspect)]
    public Task<IReadOnlyList<InspectionQueueItem>> Inspections(CancellationToken ct) => sender.Send(new GetInspectionQueueQuery(), ct);

    /// <summary>
    /// Pass: the room becomes Inspected. Fail (notes required): Dirty again and a high-priority reclean task for the same attendant.
    /// 409 self_inspection when the inspector cleaned the room.
    /// </summary>
    [HttpPost("inspections")]
    [HasPermission(Permissions.Housekeeping.Inspect)]
    public Task<InspectResponse> Inspect([FromBody] InspectRequest r, CancellationToken ct) => sender.Send(new InspectRoomCommand(r), ct);

    // ---------- Maintenance ----------

    /// <summary>Paged tickets. sortBy: reported (default, newest first), number, priority, status, room.</summary>
    [HttpGet("maintenance")]
    [HasPermission(Permissions.Housekeeping.MaintenanceRead)]
    public Task<PagedResponse<MaintenanceTicketRow>> Tickets([FromQuery] MaintenanceListQuery q, CancellationToken ct) =>
        sender.Send(new GetMaintenanceTicketsQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Status = q.Status, OpenOnly = q.OpenOnly, Priority = q.Priority, Category = q.Category, RoomId = q.RoomId, AssignedToUserId = q.AssignedToUserId,
        }, ct);

    [HttpGet("maintenance/{id:guid}")]
    [HasPermission(Permissions.Housekeeping.MaintenanceRead)]
    public Task<MaintenanceTicketDetail> Ticket(Guid id, CancellationToken ct) => sender.Send(new GetMaintenanceTicketQuery(id), ct);

    /// <summary>
    /// Reports a problem in a room or an area. With block (OutOfOrder or OutOfService, needs rooms.outoforder) the room is taken out of
    /// service from today until blockedUntil; out of order also leaves availability. 409 room_in_use when the room is occupied or assigned.
    /// </summary>
    [HttpPost("maintenance")]
    [HasPermission(Permissions.Housekeeping.MaintenanceCreate)]
    [ProducesResponseType<MaintenanceCreatedResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateTicket([FromBody] CreateMaintenanceRequest r, CancellationToken ct)
    {
        var created = await sender.Send(new CreateMaintenanceTicketCommand(r), ct);
        return CreatedAtAction(nameof(Ticket), new { id = created.Id }, created);
    }

    [HttpPut("maintenance/{id:guid}")]
    [HasPermission(Permissions.Housekeeping.MaintenanceManage)]
    public Task<IActionResult> UpdateTicket(Guid id, [FromBody] UpdateMaintenanceRequest r, CancellationToken ct) =>
        Change(new ChangeMaintenanceTicketCommand(id, MaintenanceAction.Update) { Update = r }, ct);

    [HttpPut("maintenance/{id:guid}/assign")]
    [HasPermission(Permissions.Housekeeping.MaintenanceManage)]
    public Task<IActionResult> AssignTicket(Guid id, [FromBody] AssignMaintenanceRequest r, CancellationToken ct) =>
        Change(new ChangeMaintenanceTicketCommand(id, MaintenanceAction.Assign) { Assign = r }, ct);

    /// <summary>InProgress or OnHold (and back to InProgress from Resolved).</summary>
    [HttpPut("maintenance/{id:guid}/status")]
    [HasPermission(Permissions.Housekeeping.MaintenanceManage)]
    public Task<IActionResult> TicketStatus(Guid id, [FromBody] MaintenanceStatusRequest r, CancellationToken ct) =>
        Change(new ChangeMaintenanceTicketCommand(id, MaintenanceAction.Status) { Status = r }, ct);

    [HttpPost("maintenance/{id:guid}/resolve")]
    [HasPermission(Permissions.Housekeeping.MaintenanceManage)]
    public Task<IActionResult> Resolve(Guid id, [FromBody] ResolveMaintenanceRequest r, CancellationToken ct) =>
        Change(new ChangeMaintenanceTicketCommand(id, MaintenanceAction.Resolve) { Resolve = r }, ct);

    /// <summary>Closes a resolved ticket. Its block ends today and the room returns to service as Dirty.</summary>
    [HttpPost("maintenance/{id:guid}/close")]
    [HasPermission(Permissions.Housekeeping.MaintenanceManage)]
    public Task<IActionResult> Close(Guid id, [FromBody] TaskNoteRequest? r, CancellationToken ct) =>
        Change(new ChangeMaintenanceTicketCommand(id, MaintenanceAction.Close) { Note = r?.Notes }, ct);

    [HttpPost("maintenance/{id:guid}/cancel")]
    [HasPermission(Permissions.Housekeeping.MaintenanceManage)]
    public Task<IActionResult> CancelTicket(Guid id, [FromBody] TaskNoteRequest? r, CancellationToken ct) =>
        Change(new ChangeMaintenanceTicketCommand(id, MaintenanceAction.Cancel) { Note = r?.Notes }, ct);

    /// <summary>Takes the ticket's room out of order or service until a date, or moves the expected back date of an existing block.</summary>
    [HttpPost("maintenance/{id:guid}/block")]
    [HasPermission(Permissions.Housekeeping.MaintenanceManage)]
    public Task<IActionResult> Block(Guid id, [FromBody] BlockRoomRequest r, CancellationToken ct) =>
        Change(new ChangeMaintenanceTicketCommand(id, MaintenanceAction.Block) { Block = r }, ct);

    [HttpPost("maintenance/{id:guid}/unblock")]
    [HasPermission(Permissions.Housekeeping.MaintenanceManage)]
    public Task<IActionResult> Unblock(Guid id, [FromBody] TaskNoteRequest? r, CancellationToken ct) =>
        Change(new ChangeMaintenanceTicketCommand(id, MaintenanceAction.Unblock) { Note = r?.Notes }, ct);

    /// <summary>Adds a photo (JPEG, PNG or WebP, at most 5 MB, 6 per ticket). Checked by content.</summary>
    [HttpPost("maintenance/{id:guid}/photos")]
    [HasPermission(Permissions.Housekeeping.MaintenanceCreate)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(PhotoUploadLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = PhotoUploadLimit)]
    public async Task<IActionResult> AddPhoto(Guid id, IFormFile photo, CancellationToken ct)
    {
        await using var stream = photo.OpenReadStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        var photoId = await sender.Send(new AddMaintenancePhotoCommand(id, new UploadedFile(buffer.ToArray()), photo.FileName), ct);
        return StatusCode(StatusCodes.Status201Created, new { id = photoId });
    }

    [HttpGet("maintenance/{id:guid}/photos/{photoId:guid}")]
    [HasPermission(Permissions.Housekeeping.MaintenanceRead)]
    public async Task<IActionResult> Photo(Guid id, Guid photoId, CancellationToken ct)
    {
        var p = await sender.Send(new GetMaintenancePhotoQuery(id, photoId), ct);
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(p.Content, p.ContentType);
    }

    // ---------- Settings ----------

    [HttpGet("settings")]
    [HasPermission(Permissions.Housekeeping.Read)]
    public Task<HousekeepingSettings> Settings(CancellationToken ct) => sender.Send(new GetHousekeepingSettingsQuery(), ct);

    [HttpPut("settings")]
    [HasPermission(Permissions.Admin.PropertyManage)]
    public Task<HousekeepingSettings> UpdateSettings([FromBody] UpdateHousekeepingSettingsRequest r, CancellationToken ct) =>
        sender.Send(new UpdateHousekeepingSettingsCommand(r), ct);

    private async Task<IActionResult> Change(ChangeMaintenanceTicketCommand command, CancellationToken ct)
    {
        await sender.Send(command, ct);
        return NoContent();
    }
}
