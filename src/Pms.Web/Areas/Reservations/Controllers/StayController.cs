using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Reservations;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Reservations.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Reservations.Controllers;

// Mid-stay dialogs on the reservation page (doc 3(c)): room move, extension (with a quote first), split rates and late check-out.
// Availability, prices, fees and permissions are the API's; this controller only shows what it says.

[Area("Reservations")]
public sealed class StayController(StayChangesApiClient api, ReservationsApiClient reservations, RoomsApiClient rooms, ReservationLookups lookups,
    WebSession session) : Controller
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The panel's data, for the details page (null when there is nothing to show or do).</summary>
    internal static async Task<StayPanelViewModel?> PanelAsync(StayChangesApiClient api, WebSession session, ReservationResponse r, CancellationToken ct)
    {
        var inHouse = r.Status == ReservationStatus.CheckedIn;
        var update = await session.HasPermissionAsync(Permissions.Reservations.Update);
        var changes = (await api.StayChangesAsync(r.Id, ct)).Value;
        var segments = (await api.RateSegmentsAsync(r.Id, ct)).Value;
        var panel = new StayPanelViewModel
        {
            Id = r.Id,
            CanMove = inHouse && await session.HasPermissionAsync(Permissions.FrontDesk.RoomMove),
            CanExtend = inHouse && update,
            CanRates = update && r.Status is ReservationStatus.Confirmed or ReservationStatus.CheckedIn or ReservationStatus.OnHold or ReservationStatus.Tentative,
            CanLateCheckOut = inHouse && await session.HasPermissionAsync(Permissions.FrontDesk.CheckOut),
            Lines = r.Rooms.Where(x => !x.IsCancelled).OrderBy(x => x.LineNumber).Select(x => new StayLine(x.Id, x.LineNumber, x.AssignedRoomNumber)).ToList(),
            Changes = changes.OrderByDescending(c => c.AtUtc).Select(c => StayPanelViewModel.Row(c, r.CurrencyCode)).ToList(),
            Segments = segments.Select(s => StayPanelViewModel.Segment(s, r.CurrencyCode)).ToList(),
        };
        return panel.Any ? panel : null;
    }

    private async Task<IReadOnlyList<SelectListItem>> PlansAsync(Guid? selected, CancellationToken ct) =>
        (await lookups.RatePlansAsync(ct)).Select(p => new SelectListItem(p.Label, p.Id.ToString(), p.Id == selected)).ToList();

    private string Back(Guid id) => Url.Action("Details", "Reservations", new { id })!;

    // ---------- Move ----------

    [HttpGet]
    public async Task<IActionResult> Move(Guid id, Guid lineId, CancellationToken ct)
    {
        var r = (await reservations.GetAsync(id, ct)).Value;
        var line = r.Rooms.Single(x => x.Id == lineId);
        return PartialView("_MoveForm", await FillAsync(new MoveFormViewModel { Id = id, LineId = lineId, Line = line.LineNumber, CurrentRoom = line.AssignedRoomNumber }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Move(MoveFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_MoveForm", await FillAsync(m, ct));
        var r = await api.MoveAsync(m.Id, m.LineId, new MoveRoomRequest(m.RoomId!.Value, m.Reason.Trim(), m.Rate, m.Rate == MoveRateOption.Reprice ? m.RatePlanId : null, m.Force), ct);
        if (Refused(r)) return this.InvalidModalForm("_MoveForm", await FillAsync(m, ct));
        var v = r.Value;
        return this.ModalSaved($"Moved from {v.FromRoomNumber} to {v.ToRoomNumber}." + (v.NightsRepriced > 0 ? $" {v.NightsRepriced} night(s) repriced." : "")
                               + $" Room {v.FromRoomNumber} is now vacant dirty.");
    }

    private async Task<MoveFormViewModel> FillAsync(MoveFormViewModel m, CancellationToken ct)
    {
        var list = new List<RoomListItem>();
        for (var page = 1; page <= 10; page++)
        {
            var p = (await rooms.ListAsync(new RoomListQuery { Page = page, PageSize = 100, IsActive = true, SortBy = "roomNumber" }, ct)).Value;
            list.AddRange(p.Items);
            if (page >= p.TotalPages) break;
        }
        m.Rooms = list.Where(x => x.RoomNumber != m.CurrentRoom)
            .Select(x => new SelectListItem($"{x.RoomNumber} · {x.RoomTypeCode}{(x.Status == RoomOperationalStatus.InService ? "" : $" · {x.Status}")}", x.Id.ToString(), x.Id == m.RoomId))
            .ToList();
        m.RatePlans = await PlansAsync(m.RatePlanId, ct);
        return m;
    }

    // ---------- Extend ----------

    [HttpGet]
    public async Task<IActionResult> Extend(Guid id, CancellationToken ct)
    {
        var r = (await reservations.GetAsync(id, ct)).Value;
        return PartialView("_ExtendForm", await FillAsync(new ExtendFormViewModel
        {
            Id = id, CurrentDeparture = r.Departure.ToString("ddd d MMM yyyy", Inv), NewDeparture = r.Departure.AddDays(1),
        }, ct));
    }

    /// <summary>Preview (the quote, shown in the dialog) or extend.</summary>
    [HttpPost]
    public async Task<IActionResult> Extend(ExtendFormViewModel m, CancellationToken ct)
    {
        if (m.Preview) ModelState.Remove(nameof(m.Reason));
        if (m.PaymentMethod is not null && m.PaymentAmount is null) ModelState.AddModelError(nameof(m.PaymentAmount), "Enter the amount taken.");
        if (!ModelState.IsValid) return this.InvalidModalForm("_ExtendForm", await FillAsync(m, ct));

        var quote = await api.ExtensionQuoteAsync(m.Id, m.NewDeparture!.Value, m.RatePlanId, ct);
        if (Refused(quote)) return this.InvalidModalForm("_ExtendForm", await FillAsync(m, ct));
        var q = quote.Value;
        string M(decimal v) => $"{q.CurrencyCode} {v.ToString("#,##0.00", Inv)}";
        m.Quote = new ExtensionPreview($"{q.ExtraNights} night(s), to {q.NewDeparture.ToString("ddd d MMM", Inv)}", M(q.ExtraTotal), M(q.NewTotal),
            q.DepositTopUp > 0 ? M(q.DepositTopUp) : null, q.Available, q.Problems,
            q.Nights.Select(n => $"{n.Date.ToString("ddd d MMM", Inv)} · line {n.LineNumber} · {n.RoomTypeCode} · {n.RatePlanCode} · {M(n.Total)}").ToList());
        if (m.Preview)
        {
            m.Preview = false;
            if (m.PaymentAmount is null && q.DepositTopUp > 0) m.PaymentAmount = q.DepositTopUp;
            return this.InvalidModalForm("_ExtendForm", await FillAsync(m, ct)); // re-rendered with the quote (not an error)
        }

        var payment = m.PaymentMethod is { } method ? new ExtensionPayment(method, m.PaymentAmount!.Value, null, m.PaymentReference) : null;
        var r = await api.ExtendAsync(m.Id, new ExtendStayRequest(m.NewDeparture.Value, m.Reason.Trim(), m.RatePlanId, payment, m.Overbook), ct);
        if (Refused(r)) return this.InvalidModalForm("_ExtendForm", await FillAsync(m, ct));
        var v = r.Value;
        return this.ModalSaved($"Stay extended to {v.NewDeparture.ToString("ddd d MMM", Inv)} (+{M(v.ExtraTotal)})." + (v.Paid > 0 ? $" Payment of {M(v.Paid)} posted." : ""));
    }

    private async Task<ExtendFormViewModel> FillAsync(ExtendFormViewModel m, CancellationToken ct)
    {
        m.RatePlans = await PlansAsync(m.RatePlanId, ct);
        m.CanOverbook = await session.HasPermissionAsync(Permissions.Reservations.Overbook);
        return m;
    }

    // ---------- Split rates ----------

    [HttpGet]
    public async Task<IActionResult> Rates(Guid id, Guid lineId, CancellationToken ct)
    {
        var r = (await reservations.GetAsync(id, ct)).Value;
        var line = r.Rooms.Single(x => x.Id == lineId);
        return PartialView("_RatesForm", new RatesFormViewModel
        {
            Id = id, LineId = lineId, Line = line.LineNumber, From = r.Arrival, LastNight = r.Departure.AddDays(-1), RatePlans = await PlansAsync(null, ct),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Rates(RatesFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) { m.RatePlans = await PlansAsync(m.RatePlanId, ct); return this.InvalidModalForm("_RatesForm", m); }
        var r = await api.ChangeRatesAsync(m.Id, m.LineId, new ChangeNightRatesRequest(m.From!.Value, m.LastNight!.Value.AddDays(1), m.RatePlanId!.Value, m.Reason.Trim()), ct);
        if (Refused(r)) { m.RatePlans = await PlansAsync(m.RatePlanId, ct); return this.InvalidModalForm("_RatesForm", m); }
        return this.ModalSaved($"{r.Value.Nights} night(s) repriced; the stay total is now {r.Value.NewTotal.ToString("#,##0.00", Inv)}.");
    }

    // ---------- Late check-out ----------

    [HttpGet]
    public async Task<IActionResult> LateCheckOut(Guid id, CancellationToken ct)
    {
        var r = (await reservations.GetAsync(id, ct)).Value;
        return PartialView("_LateCheckOutForm", new LateCheckOutFormViewModel { Id = id, Departure = r.Departure.ToString("ddd d MMM yyyy", Inv), Until = new TimeOnly(14, 0) });
    }

    [HttpPost]
    public async Task<IActionResult> LateCheckOut(LateCheckOutFormViewModel m, CancellationToken ct)
    {
        if (!m.Remove && m.Until is null) ModelState.AddModelError(nameof(m.Until), "Choose the time the guest will leave.");
        if (!ModelState.IsValid) return this.InvalidModalForm("_LateCheckOutForm", m);
        var r = await api.LateCheckOutAsync(m.Id, new LateCheckOutRequest(m.Remove ? null : m.Until, m.Remove ? null : m.Fee,
            string.IsNullOrWhiteSpace(m.WaiverReason) ? null : m.WaiverReason.Trim()), ct);
        if (Refused(r)) return this.InvalidModalForm("_LateCheckOutForm", m);
        var v = r.Value;
        return this.ModalSaved(v.Until is null ? "Late check-out removed." : $"Late check-out until {v.Until:HH\\:mm} agreed; fee posted {v.FeePosted.ToString("#,##0.00", Inv)}.");
    }

    /// <summary>API refusals into the dialog: field errors (400) under their fields, business refusals (403/409/422) as messages.</summary>
    private bool Refused<T>(ApiResult<T> r)
    {
        if (r.IsSuccess) return false;
        if ((int)r.StatusCode is 403 or 409 or 422)
        {
            var p = r.Problem!;
            if (p.Errors is { Count: > 0 }) foreach (var msg in p.Errors.SelectMany(e => e.Value)) ModelState.AddModelError(string.Empty, msg);
            else ModelState.AddModelError(string.Empty, (int)r.StatusCode == 403 ? "You do not have permission for this." : p.Message);
            return true;
        }
        return ModelState.TryAddFormErrors(r);
    }
}
