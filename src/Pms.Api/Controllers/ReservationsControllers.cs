using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Common;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

// Reservations and inventory (doc 2(a)–(d), 2(g), 8(e), 8(f)). Every endpoint works on the property selected with X-Property-Id.
// Not enough rooms: 409 errorCode no_availability. A rate restriction: 422 restriction_violated. Price moved since the quote the
// caller confirmed (expectedTotal): 409 price_changed. A status change not allowed from the current status: 422 invalid_status_transition.

/// <summary>Multipart upload of a rooming list CSV.</summary>
public sealed class RoomingListForm
{
    /// <summary>UTF-8 CSV with a header row: FirstName, LastName, RoomType, and optional Email, Phone, Arrival, Departure, Adults, Children, Requests.</summary>
    public IFormFile? File { get; set; }

    public async Task<byte[]> ReadAsync(CancellationToken ct)
    {
        if (File is null || File.Length == 0) return [];
        await using var stream = File.OpenReadStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }
}

[ApiController]
[Route("api/v1/availability")]
public sealed class AvailabilityController(ISender sender) : ControllerBase
{
    /// <summary>Availability per room type and night (at most 62 nights), with every term of the formula. channelId/groupId fill "sellable".</summary>
    [HttpGet]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<AvailabilityResponse> Get([FromQuery] AvailabilityQuery q, CancellationToken ct) => sender.Send(new GetAvailabilityQuery(q), ct);

    /// <summary>Booking search: every room type with its availability for the stay and a quote for each rate plan that sells it.</summary>
    [HttpPost("search")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<AvailabilitySearchResponse> Search([FromBody] AvailabilitySearchRequest r, CancellationToken ct) => sender.Send(new SearchAvailabilityQuery(r), ct);
}

[ApiController]
[Route("api/v1/reservations")]
public sealed class ReservationsController(ISender sender) : ControllerBase
{
    /// <summary>Paged reservations. search: confirmation number, external reference or guest name. sortBy: arrival (default), departure, booked, confirmation, status.</summary>
    [HttpGet]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<PagedResponse<ReservationListItem>> List([FromQuery] ReservationListQuery q, CancellationToken ct) =>
        sender.Send(new GetReservationsQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Status = q.Status, ArrivalFrom = q.ArrivalFrom, ArrivalTo = q.ArrivalTo, DepartureFrom = q.DepartureFrom, DepartureTo = q.DepartureTo,
            BookedFrom = q.BookedFrom, BookedTo = q.BookedTo, SourceOfBusinessId = q.SourceOfBusinessId, BusinessSegmentId = q.BusinessSegmentId,
            ChannelId = q.ChannelId, GroupId = q.GroupId, GuestId = q.GuestId,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<ReservationResponse> Get(Guid id, CancellationToken ct) => sender.Send(new GetReservationQuery(id), ct);

    /// <summary>Books: quotes every room, checks restrictions, locks the nights and checks availability, then stores the prices.</summary>
    [HttpPost]
    [HasPermission(Permissions.Reservations.Create)]
    [ProducesResponseType<CreateReservationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateReservationRequest r, CancellationToken ct)
    {
        var result = await sender.Send(new CreateReservationCommand(r), ct);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    /// <summary>Modifies dates, rooms, occupancy, guests or details. Unchanged nights keep their stored price. Send the version you read.</summary>
    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Reservations.Update)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateReservationRequest r, CancellationToken ct)
    {
        await sender.Send(new UpdateReservationCommand(id, r), ct);
        return NoContent();
    }

    /// <summary>Tentative or OnHold → Confirmed.</summary>
    [HttpPost("{id:guid}/confirm")]
    [HasPermission(Permissions.Reservations.Update)]
    public async Task<IActionResult> Confirm(Guid id, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] ConfirmReservationRequest? r, CancellationToken ct)
    {
        await sender.Send(new ConfirmReservationCommand(id, r?.Reason), ct);
        return NoContent();
    }

    /// <summary>Cancels with a reason. Returns the penalty worked out from the stored terms (posted by billing in Phase 5).</summary>
    [HttpPost("{id:guid}/cancel")]
    [HasPermission(Permissions.Reservations.Cancel)]
    public Task<CancellationQuoteResponse> Cancel(Guid id, [FromBody] ReasonRequest r, CancellationToken ct) =>
        sender.Send(new CancelReservationCommand(id, r.Reason), ct);

    /// <summary>Confirmed → NoShow, on or after the arrival date.</summary>
    [HttpPost("{id:guid}/no-show")]
    [HasPermission(Permissions.FrontDesk.NoShow)]
    public async Task<IActionResult> NoShow(Guid id, [FromBody] ReasonRequest r, CancellationToken ct)
    {
        await sender.Send(new MarkNoShowCommand(id, r.Reason), ct);
        return NoContent();
    }

    /// <summary>Cancelled → Confirmed, up to the arrival date, if the rooms are still free. Stored prices are kept.</summary>
    [HttpPost("{id:guid}/reinstate")]
    [HasPermission(Permissions.Reservations.Update)]
    public async Task<IActionResult> Reinstate(Guid id, [FromBody] ReasonRequest r, CancellationToken ct)
    {
        await sender.Send(new ReinstateReservationCommand(id, r.Reason), ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/history")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<IReadOnlyList<ReservationHistoryItem>> History(Guid id, CancellationToken ct) => sender.Send(new GetReservationHistoryQuery(id), ct);

    /// <summary>What cancelling now would cost (nothing is changed).</summary>
    [HttpPost("{id:guid}/cancellation-quote")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<CancellationQuoteResponse> CancellationQuote(Guid id, CancellationToken ct) => sender.Send(new GetCancellationQuoteQuery(id), ct);

    // ---------- Split rates and stay changes (Phase 7) ----------

    /// <summary>
    /// Prices the nights [from, to) of a room line on another rate plan (split-rate stay); the night audit posts each night on its own plan.
    /// 409 night_posted when a night is already on the folio; in house, the range starts at the business date at the earliest.
    /// </summary>
    [HttpPut("{id:guid}/rooms/{lineId:guid}/rates")]
    [HasPermission(Permissions.Reservations.Update)]
    public Task<Pms.Contracts.Housekeeping.ChangeNightRatesResponse> ChangeRates(Guid id, Guid lineId,
        [FromBody] Pms.Contracts.Housekeeping.ChangeNightRatesRequest r, CancellationToken ct) =>
        sender.Send(new Pms.Application.Features.FrontDesk.ChangeNightRatesCommand(id, lineId, r), ct);

    /// <summary>Each room line's nights as runs on the same rate plan.</summary>
    [HttpGet("{id:guid}/rate-segments")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<IReadOnlyList<Pms.Contracts.Housekeeping.NightRateSegmentDto>> RateSegments(Guid id, CancellationToken ct) =>
        sender.Send(new Pms.Application.Features.FrontDesk.GetNightRateSegmentsQuery(id), ct);

    /// <summary>Room moves, extensions, split rates and late check-outs, oldest first.</summary>
    [HttpGet("{id:guid}/stay-changes")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<IReadOnlyList<Pms.Contracts.Housekeeping.StayChangeDto>> StayChanges(Guid id, CancellationToken ct) =>
        sender.Send(new Pms.Application.Features.FrontDesk.GetStayChangesQuery(id), ct);
}

[ApiController]
[Route("api/v1/groups")]
public sealed class GroupsController(ISender sender) : ControllerBase
{
    private const long CsvLimit = RoomingListParser.MaxBytes + 64 * 1024;

    /// <summary>Paged groups. search: code or name. sortBy: arrival (default), code, name, cutOff.</summary>
    [HttpGet]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<PagedResponse<GroupListItem>> List([FromQuery] GroupListQuery q, CancellationToken ct) =>
        sender.Send(new GetGroupsQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Status = q.Status, ArrivalFrom = q.ArrivalFrom, ArrivalTo = q.ArrivalTo,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<GroupResponse> Get(Guid id, CancellationToken ct) => sender.Send(new GetGroupQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Reservations.Groups)]
    [ProducesResponseType<GroupResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] GroupRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveGroupCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetGroupQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Reservations.Groups)]
    public async Task<IActionResult> Update(Guid id, [FromBody] GroupRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveGroupCommand(id, r), ct);
        return NoContent();
    }

    /// <summary>Sets block cells (rooms per type per night; 0 removes). Enlarging a block is checked against availability under locks.</summary>
    [HttpPut("{id:guid}/blocks")]
    [HasPermission(Permissions.Reservations.Groups)]
    public Task<GroupPickupResponse> SetBlocks(Guid id, [FromBody] GroupBlocksRequest r, CancellationToken ct) => sender.Send(new SetGroupBlocksCommand(id, r), ct);

    /// <summary>Blocked against picked up per room type and night.</summary>
    [HttpGet("{id:guid}/pickup")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<GroupPickupResponse> Pickup(Guid id, CancellationToken ct) => sender.Send(new GetGroupPickupQuery(id), ct);

    /// <summary>Checks a rooming list CSV row by row (nothing is saved).</summary>
    [HttpPost("{id:guid}/rooming-list/preview")]
    [HasPermission(Permissions.Reservations.Groups)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(CsvLimit)]
    public async Task<RoomingListPreviewResponse> PreviewRoomingList(Guid id, [FromForm] RoomingListForm form, CancellationToken ct) =>
        await sender.Send(new PreviewRoomingListCommand(id, await form.ReadAsync(ct)), ct);

    /// <summary>Imports a rooming list: all rows or none. Guests are matched by email or created; each row becomes a reservation in the group.</summary>
    [HttpPost("{id:guid}/rooming-list/commit")]
    [HasPermission(Permissions.Reservations.Groups)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(CsvLimit)]
    public async Task<RoomingListCommitResponse> CommitRoomingList(Guid id, [FromForm] RoomingListForm form, CancellationToken ct) =>
        await sender.Send(new CommitRoomingListCommand(id, await form.ReadAsync(ct)), ct);

    /// <summary>Releases the group's unpicked rooms now (the cut-off job does this automatically).</summary>
    [HttpPost("{id:guid}/release")]
    [HasPermission(Permissions.Reservations.Groups)]
    public async Task<IActionResult> Release(Guid id, CancellationToken ct)
    {
        await sender.Send(new ReleaseGroupCommand(id), ct);
        return NoContent();
    }

    /// <summary>Cancels a group with no live reservations.</summary>
    [HttpPost("{id:guid}/cancel")]
    [HasPermission(Permissions.Reservations.Groups)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        await sender.Send(new CancelGroupCommand(id), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/holds")]
public sealed class HoldsController(ISender sender) : ControllerBase
{
    /// <summary>Paged holds. search: reason. sortBy: expires (default), arrival, created.</summary>
    [HttpGet]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<PagedResponse<HoldListItem>> List([FromQuery] HoldListQuery q, CancellationToken ct) =>
        sender.Send(new GetHoldsQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Status = q.Status, RoomTypeId = q.RoomTypeId, From = q.From, To = q.To,
        }, ct);

    /// <summary>Holds rooms until the expiry (default 24 hours, at most 14 days). Checked against availability under locks.</summary>
    [HttpPost]
    [HasPermission(Permissions.Reservations.Holds)]
    public async Task<IActionResult> Create([FromBody] HoldRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new CreateHoldCommand(r), ct);
        return StatusCode(StatusCodes.Status201Created, new { id });
    }

    [HttpPost("{id:guid}/release")]
    [HasPermission(Permissions.Reservations.Holds)]
    public async Task<IActionResult> Release(Guid id, [FromBody] ReasonRequest r, CancellationToken ct)
    {
        await sender.Send(new ReleaseHoldCommand(id, r.Reason), ct);
        return NoContent();
    }

    /// <summary>Books the hold: a normal create in which the hold's rooms count as free; the hold becomes Converted.</summary>
    [HttpPost("{id:guid}/convert")]
    [HasPermission(Permissions.Reservations.Create)]
    [ProducesResponseType<CreateReservationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Convert(Guid id, [FromBody] CreateReservationRequest r, CancellationToken ct)
    {
        r.HoldId = id;
        var result = await sender.Send(new CreateReservationCommand(r), ct);
        return CreatedAtAction(nameof(ReservationsController.Get), "Reservations", new { id = result.Id }, result);
    }
}

[ApiController]
[Route("api/v1/waitlist")]
public sealed class WaitlistController(ISender sender) : ControllerBase
{
    /// <summary>Paged waitlist with rooms free now for each open entry. search: contact name or email. sortBy: arrival (default), requested, name.</summary>
    [HttpGet]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<PagedResponse<WaitlistItem>> List([FromQuery] WaitlistListQuery q, CancellationToken ct) =>
        sender.Send(new GetWaitlistQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Status = q.Status, RoomTypeId = q.RoomTypeId, From = q.From, To = q.To,
        }, ct);

    [HttpPost]
    [HasPermission(Permissions.Reservations.Holds)]
    public async Task<IActionResult> Create([FromBody] WaitlistRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new CreateWaitlistEntryCommand(r), ct);
        return StatusCode(StatusCodes.Status201Created, new { id });
    }

    /// <summary>Booked (optionally with the reservation) or Cancelled. Available and Expired are set by the matcher.</summary>
    [HttpPost("{id:guid}/status")]
    [HasPermission(Permissions.Reservations.Holds)]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] WaitlistStatusRequest r, CancellationToken ct)
    {
        await sender.Send(new SetWaitlistStatusCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/lost-demand")]
public sealed class LostDemandController(ISender sender) : ControllerBase
{
    /// <summary>Denials and regrets. sortBy: recorded (default), arrival.</summary>
    [HttpGet]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<PagedResponse<LostDemandItem>> List([FromQuery] LostDemandListQuery q, CancellationToken ct) =>
        sender.Send(new GetLostDemandQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Kind = q.Kind, Reason = q.Reason, From = q.From, To = q.To,
        }, ct);

    [HttpPost]
    [HasPermission(Permissions.Reservations.Create)]
    public async Task<IActionResult> Create([FromBody] LostDemandRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new RecordLostDemandCommand(r), ct);
        return StatusCode(StatusCodes.Status201Created, new { id });
    }
}

[ApiController]
[Route("api/v1/channel-allocations")]
public sealed class ChannelAllocationsController(ISender sender) : ControllerBase
{
    /// <summary>Allocations with pickup per channel, room type and night (at most 62 nights).</summary>
    [HttpGet]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<ChannelAllocationGridResponse> Get([FromQuery] ChannelAllocationQuery q, CancellationToken ct) => sender.Send(new GetChannelAllocationsQuery(q), ct);

    /// <summary>Sets one channel's allocation for a room type over a date range (optionally some weekdays). Raising a hard allocation is checked under locks.</summary>
    [HttpPut]
    [HasPermission(Permissions.Reservations.ChannelAllocate)]
    public Task<SetChannelAllocationsResponse> Set([FromBody] SetChannelAllocationsRequest r, CancellationToken ct) =>
        sender.Send(new SetChannelAllocationsCommand(r), ct);
}
