using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Rooms;
using Pms.Contracts.Common;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

// Property module (doc 7, 8(a)(b)). Every endpoint works on the property selected with X-Property-Id.

[ApiController]
[Route("api/v1/room-types")]
public sealed class RoomTypesController(ISender sender) : ControllerBase
{
    /// <summary>Paged room types. sortBy: sortOrder (default), code, name, baseRate. Filters: search, isActive.</summary>
    [HttpGet]
    [HasPermission(Permissions.Rooms.Read)]
    [ProducesResponseType<PagedResponse<RoomTypeListItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<PagedResponse<RoomTypeListItem>> List([FromQuery] RoomTypeListQuery q, CancellationToken ct) =>
        sender.Send(new GetRoomTypesQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Rooms.Read)]
    [ProducesResponseType<RoomTypeDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<RoomTypeDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetRoomTypeQuery(id), ct);

    /// <summary>Create a room type. Rates are in the property currency; minimumRate ≤ baseRate.</summary>
    [HttpPost]
    [HasPermission(Permissions.Rooms.Manage)]
    [ProducesResponseType<RoomTypeDetail>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateRoomTypeRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new CreateRoomTypeCommand(r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetRoomTypeQuery(id), ct));
    }

    /// <summary>Update a room type. Deactivating one that still has active rooms returns 409.</summary>
    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Rooms.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateRoomTypeRequest r, CancellationToken ct)
    {
        await sender.Send(new UpdateRoomTypeCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/amenities")]
public sealed class AmenitiesController(ISender sender) : ControllerBase
{
    /// <summary>Paged amenities. sortBy: sortOrder (default), code, name. Filters: search, isActive.</summary>
    [HttpGet]
    [HasPermission(Permissions.Rooms.Read)]
    public Task<PagedResponse<AmenityItem>> List([FromQuery] MasterListQuery q, CancellationToken ct) =>
        sender.Send(new GetAmenitiesQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Rooms.Read)]
    public Task<AmenityItem> Get(Guid id, CancellationToken ct) => sender.Send(new GetAmenityQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Rooms.Manage)]
    [ProducesResponseType<AmenityItem>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] AmenityRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveAmenityCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetAmenityQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Rooms.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid id, [FromBody] AmenityRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveAmenityCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/room-attributes")]
public sealed class RoomAttributesController(ISender sender) : ControllerBase
{
    /// <summary>Paged room attributes. sortBy: sortOrder (default), code, name. Filters: search, isActive.</summary>
    [HttpGet]
    [HasPermission(Permissions.Rooms.Read)]
    public Task<PagedResponse<RoomAttributeItem>> List([FromQuery] MasterListQuery q, CancellationToken ct) =>
        sender.Send(new GetRoomAttributesQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Rooms.Read)]
    public Task<RoomAttributeItem> Get(Guid id, CancellationToken ct) => sender.Send(new GetRoomAttributeQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Rooms.Manage)]
    [ProducesResponseType<RoomAttributeItem>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] RoomAttributeRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveRoomAttributeCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetRoomAttributeQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Rooms.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid id, [FromBody] RoomAttributeRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveRoomAttributeCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/rooms")]
public sealed class RoomsController(ISender sender) : ControllerBase
{
    /// <summary>Sets a room clean, dirty or inspected (the Housekeeping phase builds on this).</summary>
    [HttpPost("{id:guid}/housekeeping-state")]
    [HasPermission(Permissions.Housekeeping.Update)]
    public async Task<IActionResult> SetHousekeepingState(Guid id, [FromBody] Pms.Contracts.FrontDesk.SetHousekeepingStateRequest r, CancellationToken ct)
    {
        await sender.Send(new Pms.Application.Features.FrontDesk.SetHousekeepingStateCommand(id, r.State), ct);
        return NoContent();
    }

    /// <summary>
    /// Paged rooms with today's operational status. sortBy: floor (default: floor then number), roomNumber, roomType.
    /// Filters: search (room number), floor, roomTypeId, status (InService | OutOfOrder | OutOfService), attributeId, isActive.
    /// </summary>
    [HttpGet]
    [HasPermission(Permissions.Rooms.Read)]
    [ProducesResponseType<PagedResponse<RoomListItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<PagedResponse<RoomListItem>> List([FromQuery] RoomListQuery q, CancellationToken ct) =>
        sender.Send(new GetRoomsQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Floor = q.Floor, RoomTypeId = q.RoomTypeId, Status = q.Status, AttributeId = q.AttributeId, IsActive = q.IsActive,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Rooms.Read)]
    [ProducesResponseType<RoomDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<RoomDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetRoomQuery(id), ct);

    /// <summary>Create a room. The room number is unique within the property.</summary>
    [HttpPost]
    [HasPermission(Permissions.Rooms.Manage)]
    [ProducesResponseType<RoomDetail>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateRoomRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new CreateRoomCommand(r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetRoomQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Rooms.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateRoomRequest r, CancellationToken ct)
    {
        await sender.Send(new UpdateRoomCommand(id, r), ct);
        return NoContent();
    }

    /// <summary>
    /// Create many rooms at once, e.g. floors 1–5 × numbers 1–20 with pattern "{floor}{nn}". Set dryRun to preview.
    /// All or nothing: 409 if any number already exists. At most 500 rooms.
    /// </summary>
    [HttpPost("bulk")]
    [HasPermission(Permissions.Rooms.Manage)]
    [ProducesResponseType<BulkCreateRoomsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<BulkCreateRoomsResponse> Bulk([FromBody] BulkCreateRoomsRequest r, CancellationToken ct) =>
        sender.Send(new BulkCreateRoomsCommand(r), ct);

    /// <summary>Out-of-order / out-of-service history of a room, newest first.</summary>
    [HttpGet("{id:guid}/status-periods")]
    [HasPermission(Permissions.Rooms.Read)]
    public Task<IReadOnlyList<RoomStatusPeriodDto>> StatusPeriods(Guid id, CancellationToken ct) =>
        sender.Send(new GetRoomStatusPeriodsQuery(id), ct);

    /// <summary>Put a room out of order or out of service for an inclusive range of business dates. A reason is required; audited.</summary>
    [HttpPost("{id:guid}/status-periods")]
    [HasPermission(Permissions.Housekeeping.RoomsOutOfOrder)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] SetRoomStatusRequest r, CancellationToken ct)
    {
        var periodId = await sender.Send(new SetRoomStatusCommand(id, r), ct);
        return Created($"api/v1/rooms/{id}/status-periods/{periodId}", new { id = periodId });
    }

    /// <summary>Return the room to service from today's business date (shortens or cancels the period). Audited.</summary>
    [HttpPost("{id:guid}/status-periods/{periodId:guid}/release")]
    [HasPermission(Permissions.Housekeeping.RoomsOutOfOrder)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Release(Guid id, Guid periodId, [FromBody] ReleaseRoomStatusRequest? r, CancellationToken ct)
    {
        await sender.Send(new ReleaseRoomStatusCommand(id, periodId, r?.Note), ct);
        return NoContent();
    }
}
