using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.FrontDesk;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reservations; // ReasonRequest
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

// Front desk (doc 1(a)–(f)): room assignment, check-in, check-out, walk-ins and no-shows, for the property selected with X-Property-Id.
// Failed pre-checks return every failure in `errors` keyed by its code (room_not_assigned, room_not_ready, id_required, guarantee_required,
// not_arrival_date, too_early), with the first one as errorCode: 409 for room_unavailable and balance_due, 422 otherwise.

[ApiController]
[Route("api/v1/front-desk")]
public sealed class FrontDeskController(ISender sender) : ControllerBase
{
    /// <summary>Counts and short lists for the business date.</summary>
    [HttpGet("dashboard")]
    [HasPermission(Permissions.FrontDesk.Read)]
    public Task<FrontDeskDashboard> Dashboard(CancellationToken ct) => sender.Send(new GetFrontDeskDashboardQuery(), ct);

    /// <summary>
    /// Arrivals, in-house, departures or no-shows (kind) for a date (default the business date). sortBy: arrival (default), departure, guest,
    /// number, vip, eta, balance. No-shows: pending=true for bookings still Confirmed, false for those marked and still undoable.
    /// </summary>
    [HttpGet("lists")]
    [HasPermission(Permissions.FrontDesk.Read)]
    public Task<PagedResponse<FrontDeskRow>> List([FromQuery] FrontDeskListQuery q, CancellationToken ct) =>
        sender.Send(new GetFrontDeskListQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Kind = q.Kind, Date = q.Date, Unassigned = q.Unassigned, Vip = q.Vip, GroupId = q.GroupId, Pending = q.Pending,
        }, ct);

    // ---------- Settings ----------

    [HttpGet("settings")]
    [HasPermission(Permissions.FrontDesk.Read)]
    public Task<FrontDeskSettings> Settings(CancellationToken ct) => sender.Send(new GetFrontDeskSettingsQuery(), ct);

    [HttpPut("settings")]
    [HasPermission(Permissions.Admin.PropertyManage)]
    public Task<FrontDeskSettings> UpdateSettings([FromBody] UpdateFrontDeskSettingsRequest r, CancellationToken ct) =>
        sender.Send(new UpdateFrontDeskSettingsCommand(r), ct);

    // ---------- Room assignment ----------

    /// <summary>Ranked rooms for one room line: same type first; upgrades with includeUpgrades. Ready, preferences and requested attributes score higher.</summary>
    [HttpGet("reservations/{id:guid}/rooms/{lineId:guid}/suggestions")]
    [HasPermission(Permissions.FrontDesk.RoomAssign)]
    public Task<RoomSuggestionsResponse> Suggestions(Guid id, Guid lineId, [FromQuery] bool includeUpgrades, CancellationToken ct) =>
        sender.Send(new GetRoomSuggestionsQuery(id, lineId, includeUpgrades), ct);

    /// <summary>
    /// Assigns a room. 409 room_unavailable when it is taken for overlapping nights, occupied or out of order; 422 room_not_ready for a dirty
    /// room on the arrival date unless force. A room of another type needs a reason and changes the line's type (prices stay).
    /// </summary>
    [HttpPost("reservations/{id:guid}/rooms/{lineId:guid}/assign")]
    [HasPermission(Permissions.FrontDesk.RoomAssign)]
    public Task<AssignRoomResponse> Assign(Guid id, Guid lineId, [FromBody] AssignRoomRequest r, CancellationToken ct) =>
        sender.Send(new AssignRoomCommand(id, lineId, r), ct);

    [HttpPost("reservations/{id:guid}/rooms/{lineId:guid}/unassign")]
    [HasPermission(Permissions.FrontDesk.RoomAssign)]
    public async Task<IActionResult> Unassign(Guid id, Guid lineId, CancellationToken ct)
    {
        await sender.Send(new UnassignRoomCommand(id, lineId), ct);
        return NoContent();
    }

    /// <summary>Assigns the top same-type room to every unassigned arrival of the date (default: tomorrow). Never upgrades; reports what it could not do.</summary>
    [HttpPost("auto-assign")]
    [HasPermission(Permissions.FrontDesk.RoomAssign)]
    public Task<AutoAssignResponse> AutoAssign([FromBody] AutoAssignRequest? r, CancellationToken ct) =>
        sender.Send(new AutoAssignCommand(r?.Date), ct);

    // ---------- Check-in ----------

    /// <summary>The pre-checks as they stand, with the guests' documents and the suggested pre-authorisation.</summary>
    [HttpGet("reservations/{id:guid}/check-in")]
    [HasPermission(Permissions.FrontDesk.Read)]
    public Task<CheckInReport> CheckInReport(Guid id, CancellationToken ct) => sender.Send(new GetCheckInReportQuery(id), ct);

    /// <summary>Checks in: opens the folios, applies held deposits, places the pre-authorisation.</summary>
    [HttpPost("reservations/{id:guid}/check-in")]
    [HasPermission(Permissions.FrontDesk.CheckIn)]
    public Task<CheckInResponse> CheckIn(Guid id, [FromBody] CheckInRequest r, CancellationToken ct) => sender.Send(new CheckInCommand(id, r), ct);

    [HttpGet("reservations/{id:guid}/registration-card")]
    [HasPermission(Permissions.FrontDesk.Read)]
    public async Task<IActionResult> RegistrationCard(Guid id, CancellationToken ct) =>
        File(await sender.Send(new GetRegistrationCardQuery(id), ct), "application/pdf", "registration-card.pdf");

    // ---------- Check-out ----------

    [HttpGet("reservations/{id:guid}/check-out")]
    [HasPermission(Permissions.FrontDesk.CheckOut)]
    public Task<CheckOutSummary> CheckOutSummary(Guid id, CancellationToken ct) => sender.Send(new GetCheckOutSummaryQuery(id), ct);

    /// <summary>
    /// Settles each window (payment, pre-authorisation capture or city ledger), requires zero on all of them (409 balance_due), invoices,
    /// closes the folios and sets the rooms dirty. City ledger needs billing.cityledger and a company payee.
    /// </summary>
    [HttpPost("reservations/{id:guid}/check-out")]
    [HasPermission(Permissions.FrontDesk.CheckOut)]
    public Task<CheckOutResponse> CheckOut(Guid id, [FromBody] CheckOutRequest r, CancellationToken ct) => sender.Send(new CheckOutCommand(id, r), ct);

    /// <summary>Check-out with no settlement input: balances go to the pre-authorisation or, for company windows, the city ledger.</summary>
    [HttpPost("reservations/{id:guid}/express-check-out")]
    [HasPermission(Permissions.FrontDesk.CheckOut)]
    public Task<CheckOutResponse> ExpressCheckOut(Guid id, [FromBody] ExpressCheckOutRequest r, CancellationToken ct) =>
        sender.Send(new ExpressCheckOutCommand(id, r), ct);

    // ---------- Walk-ins and no-shows ----------

    /// <summary>Guest, booking for tonight, documents, room, payment and check-in in one call; nothing is kept if a step fails.</summary>
    [HttpPost("walk-ins")]
    [HasPermission(Permissions.FrontDesk.WalkIn)]
    public Task<WalkInResponse> WalkIn([FromBody] WalkInRequest r, CancellationToken ct) => sender.Send(new WalkInCommand(r), ct);

    /// <summary>Back to Confirmed (availability checked); the penalty is voided the same business day, adjusted later. Also needs folio.adjust.</summary>
    [HttpPost("no-shows/{id:guid}/undo")]
    [HasPermission(Permissions.FrontDesk.NoShow)]
    public async Task<IActionResult> UndoNoShow(Guid id, [FromBody] ReasonRequest r, CancellationToken ct)
    {
        await sender.Send(new UndoNoShowCommand(id, r.Reason), ct);
        return NoContent();
    }

    // ---------- Mid-stay changes (Phase 7) ----------

    /// <summary>
    /// Moves an in-house room line to another room. The old room becomes Vacant Dirty with a departure clean; the folio continues. Another type
    /// needs availability from the business date (409 no_availability). rate Keep (default) keeps the prices; Reprice re-quotes the unposted nights
    /// from today on ratePlanId (default the line's plan). 409 room_taken / room_unavailable; 422 room_not_ready unless force.
    /// </summary>
    [HttpPost("reservations/{id:guid}/rooms/{lineId:guid}/move")]
    [HasPermission(Permissions.FrontDesk.RoomMove)]
    public Task<Pms.Contracts.Housekeeping.MoveRoomResponse> Move(Guid id, Guid lineId, [FromBody] Pms.Contracts.Housekeeping.MoveRoomRequest r,
        CancellationToken ct) => sender.Send(new MoveRoomCommand(id, lineId, r), ct);

    /// <summary>Prices the extra nights of an extension, checks availability and rate rules (length of stay on the whole stay), and the deposit top-up.</summary>
    [HttpGet("reservations/{id:guid}/extend/quote")]
    [HasPermission(Permissions.Reservations.Update)]
    public Task<Pms.Contracts.Housekeeping.ExtensionQuote> ExtensionQuote(Guid id, [FromQuery] DateOnly newDeparture, [FromQuery] Guid? ratePlanId,
        CancellationToken ct) => sender.Send(new GetExtensionQuoteQuery(id, newDeparture, ratePlanId), ct);

    /// <summary>
    /// Extends an in-house stay. 409 no_availability when a night is short (overbook=true needs reservations.overbook); 422 restriction_violated.
    /// An optional payment is posted to the first room's folio afterwards (payments.post); the extension stands if it fails.
    /// </summary>
    [HttpPost("reservations/{id:guid}/extend")]
    [HasPermission(Permissions.Reservations.Update)]
    public Task<Pms.Contracts.Housekeeping.ExtendStayResponse> Extend(Guid id, [FromBody] Pms.Contracts.Housekeeping.ExtendStayRequest r, CancellationToken ct) =>
        sender.Send(new ExtendStayCommand(id, r), ct);

    /// <summary>
    /// Agrees a late check-out time on the departure date and posts the fee (code 1030) now. Fee empty: the suggested fee; less needs folio.adjust
    /// and waiverReason. until null removes the agreement (a posted fee stays; adjust the folio).
    /// </summary>
    [HttpPut("reservations/{id:guid}/late-check-out")]
    [HasPermission(Permissions.FrontDesk.CheckOut)]
    public Task<Pms.Contracts.Housekeeping.LateCheckOutResponse> LateCheckOut(Guid id, [FromBody] Pms.Contracts.Housekeeping.LateCheckOutRequest r,
        CancellationToken ct) => sender.Send(new SetLateCheckOutCommand(id, r), ct);
}
