using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.StayView;
using Pms.Contracts.Billing;
using Pms.Contracts.Security;
using Pms.Contracts.StayView;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

// Stay View: rooms down the side, dates across the top. Check-in, check-out, cancel, unassign, blocks and housekeeping states use the endpoints
// that already exist (front-desk, reservations, rooms).

[ApiController]
[Route("api/v1/stay-view")]
public sealed class StayViewController(ISender sender) : ControllerBase
{
    /// <summary>The grid for 7, 15 or 30 days. Users without reservations.read get no reference, source or balance.</summary>
    [HttpGet]
    [HasPermission(Permissions.StayView.Read)]
    public Task<StayViewResponse> Grid([FromQuery] StayViewQuery q, CancellationToken ct) => sender.Send(new GetStayViewQuery(q), ct);

    /// <summary>At most 20 bookings by guest name, phone (4 digits or more) or booking reference.</summary>
    [HttpGet("search")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<IReadOnlyList<StaySearchResult>> Search([FromQuery] string? term, CancellationToken ct) => sender.Send(new SearchStaysQuery(term), ct);

    /// <summary>Confirmed bookings without a room whose stay touches [from, to). At most 200 rows; totalCount has them all.</summary>
    [HttpGet("unassigned")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<UnassignedStaysResponse> Unassigned([FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        sender.Send(new GetUnassignedStaysQuery(from, to), ct);

    [HttpGet("bookings/{id:guid}")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<StayDetailResponse> Detail(Guid id, CancellationToken ct) => sender.Send(new GetStayDetailQuery(id), ct);

    [HttpPost("rates")]
    [HasPermission(Permissions.Reservations.Create)]
    public Task<IReadOnlyList<StayRateOption>> Rates([FromBody] StayRatesRequest r, CancellationToken ct) => sender.Send(new GetStayRatesQuery(r), ct);

    /// <summary>
    /// A reservation, a complimentary room (needs rates.override) or a group (needs reservations.groups), with its rooms assigned in the same
    /// transaction. 409 room_unavailable or no_availability when a room or its type is taken.
    /// </summary>
    [HttpPost("bookings")]
    [HasPermission(Permissions.Reservations.Create)]
    public async Task<ActionResult<StayBookingResponse>> Create([FromBody] StayBookingRequest r, CancellationToken ct)
    {
        var created = await sender.Send(new CreateStayBookingCommand(r), ct);
        return CreatedAtAction(nameof(Detail), new { id = created.Reservations[0].Id }, created);
    }

    /// <summary>What a change of dates or room would cost. Runs the change and rolls it back.</summary>
    [HttpPost("bookings/{id:guid}/change/preview")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<StayChangeResult> Preview(Guid id, [FromBody] StayChangeRequest r, CancellationToken ct) => sender.Send(new PreviewStayChangeQuery(id, r), ct);

    /// <summary>
    /// Changes dates (needs reservations.update) and/or the room (frontdesk.roomassign before arrival, frontdesk.roommove in house).
    /// 409 when the room is taken, the price is not the expected one, or someone else changed the booking.
    /// </summary>
    [HttpPost("bookings/{id:guid}/change")]
    [HasPermission(Permissions.Reservations.Read)]
    public Task<StayChangeResult> Change(Guid id, [FromBody] StayChangeRequest r, CancellationToken ct) => sender.Send(new ApplyStayChangeCommand(id, r), ct);

    [HttpPost("bookings/{id:guid}/services")]
    [HasPermission(Permissions.Billing.FolioPost)]
    public Task<PostingResponse> AddService(Guid id, [FromBody] AddServiceRequest r, CancellationToken ct) => sender.Send(new AddStayServiceCommand(id, r), ct);

    /// <summary>A deposit before check-in, a folio payment afterwards.</summary>
    [HttpPost("bookings/{id:guid}/payments")]
    [HasPermission(Permissions.Billing.PaymentsPost)]
    public async Task<IActionResult> AddPayment(Guid id, [FromBody] AddPaymentRequest r, CancellationToken ct)
    {
        await sender.Send(new AddStayPaymentCommand(id, r), ct);
        return NoContent();
    }
}
