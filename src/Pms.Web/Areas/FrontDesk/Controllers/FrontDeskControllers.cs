using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Billing;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Guests;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.FrontDesk.Models;
using Pms.Web.Areas.Reservations.Controllers;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.FrontDesk.Controllers;

// Front desk (doc 1(a)–(f)). Controllers call FrontDeskApiClient and map DTOs to view models. Pre-checks, room rules, settlement and
// penalties are the API's; this layer only shows what it says.

internal static class DeskWeb
{
    public static async Task<DeskRights> RightsAsync(WebSession s) => new(
        await s.HasPermissionAsync(Permissions.FrontDesk.CheckIn), await s.HasPermissionAsync(Permissions.FrontDesk.CheckOut),
        await s.HasPermissionAsync(Permissions.FrontDesk.WalkIn), await s.HasPermissionAsync(Permissions.FrontDesk.NoShow),
        await s.HasPermissionAsync(Permissions.FrontDesk.RoomAssign), await s.HasPermissionAsync(Permissions.Billing.FolioRead),
        await s.HasPermissionAsync(Permissions.FrontDesk.NoShow) && await s.HasPermissionAsync(Permissions.Billing.FolioAdjust),
        await s.HasPermissionAsync(Permissions.Housekeeping.Update), await s.HasPermissionAsync(Permissions.FrontDesk.Override));

    /// <summary>
    /// API refusals on a page form: field errors (400) under their fields; business refusals (402, 409, 422) as page errors, one per failed check.
    /// Anything else throws (error page / login).
    /// </summary>
    public static bool TryAddDeskErrors<T>(this ModelStateDictionary ms, ApiResult<T> result)
    {
        if (result.IsSuccess) return false;
        var status = (int)result.StatusCode;
        if (status == 400) return ms.TryAddFormErrors(result);
        if (status is 402 or 409 or 422)
        {
            var p = result.Problem!;
            if (p.Errors is { Count: > 0 })
                foreach (var m in p.Errors.SelectMany(e => e.Value)) ms.AddModelError(string.Empty, m);
            else ms.AddModelError(string.Empty, p.Message);
            return true;
        }
        _ = result.Value;
        return true;
    }
}

// ---------- Dashboard ----------

[Area("FrontDesk")]
public sealed class HomeController(FrontDeskApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct) =>
        View(DeskDashboardViewModel.From((await api.DashboardAsync(ct)).Value, await DeskWeb.RightsAsync(session)));

    /// <summary>Auto-assigns tomorrow's arrivals now (the job does it nightly).</summary>
    [HttpPost]
    public async Task<IActionResult> AutoAssign(CancellationToken ct)
    {
        var r = (await api.AutoAssignAsync(null, ct)).Value;
        this.Flash(r.NotAssigned == 0
            ? $"Assigned {r.Assigned} room(s) for {DeskFormat.Date(r.Date)}."
            : $"Assigned {r.Assigned} room(s) for {DeskFormat.Date(r.Date)}; {r.NotAssigned} still need a room: "
              + string.Join("; ", r.Lines.Where(l => l.RoomNumber is null).Take(5).Select(l => $"{l.ConfirmationNumber} ({l.Note})")));
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Housekeeping(Guid roomId, HousekeepingState state, CancellationToken ct)
    {
        var r = await api.SetHousekeepingStateAsync(roomId, state, ct);
        if (!r.IsSuccess && (int)r.StatusCode is 409 or 422) this.Flash(r.Problem!.Message);
        else { _ = r.Value; this.Flash($"Room marked {DeskFormat.Housekeeping(state).ToLowerInvariant()}."); }
        return RedirectToAction(nameof(Index));
    }
}

// ---------- Lists ----------

[Area("FrontDesk")]
public sealed class ListsController(FrontDeskApiClient api, WebSession session) : Controller
{
    [HttpGet] public Task<IActionResult> Arrivals([FromQuery] FrontDeskListQuery q, CancellationToken ct) => List(FrontDeskListKind.Arrivals, q, ct);
    [HttpGet] public Task<IActionResult> InHouse([FromQuery] FrontDeskListQuery q, CancellationToken ct) => List(FrontDeskListKind.InHouse, q, ct);
    [HttpGet] public Task<IActionResult> Departures([FromQuery] FrontDeskListQuery q, CancellationToken ct) => List(FrontDeskListKind.Departures, q, ct);
    [HttpGet] public Task<IActionResult> NoShows([FromQuery] FrontDeskListQuery q, CancellationToken ct) => List(FrontDeskListKind.NoShows, q, ct);

    private async Task<IActionResult> List(FrontDeskListKind kind, FrontDeskListQuery q, CancellationToken ct)
    {
        q.Kind = kind;
        var page = (await api.ListAsync(q, ct)).Value;
        var list = DeskFormat.Paged(page, DeskRowViewModel.From, q, new Dictionary<string, object?>
        {
            ["date"] = q.Date is { } d ? DeskFormat.Iso(d) : null, ["unassigned"] = q.Unassigned, ["vip"] = q.Vip, ["pending"] = q.Pending,
        });
        var model = new DeskListViewModel(kind, list, q.Date, q.Unassigned, q.Vip, q.Pending, await DeskWeb.RightsAsync(session));
        return Request.IsAjax() ? PartialView("_List", model) : View("Index", model);
    }

    // No-show undo (needs folio.adjust as well; the API checks).
    [HttpGet]
    public IActionResult Undo(Guid id, string number) => PartialView("_ReasonForm", new ReasonFormViewModel
    {
        Id = id, Title = $"Undo no-show {number}", Action = nameof(Undo),
        Note = "The booking goes back to Confirmed if rooms are free. The no-show charge is voided today, or adjusted if it was posted earlier.",
    });

    [HttpPost]
    public async Task<IActionResult> Undo(ReasonFormViewModel m, CancellationToken ct)
    {
        m.Action = nameof(Undo);
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", m);
        var r = await api.UndoNoShowAsync(m.Id, m.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(r)) return this.InvalidModalForm("_ReasonForm", m);
        return this.ModalSaved("The no-show was undone.");
    }
}

// ---------- Room assignment ----------

[Area("FrontDesk")]
public sealed class AssignController(FrontDeskApiClient api) : Controller
{
    private async Task<AssignFormViewModel> FillAsync(AssignFormViewModel m, CancellationToken ct)
    {
        m.Fill((await api.SuggestionsAsync(m.ReservationId, m.LineId, m.IncludeUpgrades, ct)).Value);
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Index(Guid reservationId, Guid lineId, bool includeUpgrades = false, CancellationToken ct = default) =>
        PartialView("_AssignForm", await FillAsync(new AssignFormViewModel { ReservationId = reservationId, LineId = lineId, IncludeUpgrades = includeUpgrades }, ct));

    [HttpPost]
    public async Task<IActionResult> Index(AssignFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_AssignForm", await FillAsync(m, ct));
        var r = await api.AssignAsync(m.ReservationId, m.LineId, new AssignRoomRequest(m.RoomId!.Value, m.Reason?.Trim(), m.Force), ct);
        if (ModelState.TryAddFormErrors(r)) return this.InvalidModalForm("_AssignForm", await FillAsync(m, ct));
        var done = r.Value;
        return this.ModalSaved($"Room {done.RoomNumber} assigned.{(done.Warnings.Count > 0 ? " " + string.Join(" ", done.Warnings) : "")}");
    }

    [HttpPost]
    public async Task<IActionResult> Unassign(Guid reservationId, Guid lineId, CancellationToken ct)
    {
        var r = await api.UnassignAsync(reservationId, lineId, ct);
        if (!r.IsSuccess && (int)r.StatusCode is 409 or 422) this.Flash(r.Problem!.Message);
        else { _ = r.Value; this.Flash("Room released."); }
        return RedirectToAction("Details", "Reservations", new { area = "Reservations", id = reservationId });
    }
}

// ---------- Check-in ----------

[Area("FrontDesk")]
public sealed class CheckInController(FrontDeskApiClient api, WebSession session) : Controller
{
    private async Task<CheckInPageViewModel> PageAsync(Guid id, CheckInFormViewModel? form, CancellationToken ct)
    {
        var r = (await api.CheckInReportAsync(id, ct)).Value;
        var assignUrl = r.Lines.FirstOrDefault(l => l.RoomId is null) is { } first
            ? Url.Action("Index", "Assign", new { reservationId = id, lineId = first.ReservationRoomId }) : null;
        var guestUrl = r.Guests.FirstOrDefault(g => g.Required) is { } rg ? Url.Action("Details", "Guests", new { area = "Guests", id = rg.GuestId }) : null;
        string? FixLabel(string code) => code switch
        {
            "room_not_assigned" => "Assign a room", "id_required" => "Open the guest", "guarantee_required" => "Take a deposit",
            "room_not_ready" => "Assign another room", _ => null,
        };
        string? FixUrl(string code) => code switch
        {
            "room_not_assigned" or "room_not_ready" => assignUrl ?? Url.Action("Details", "Reservations", new { area = "Reservations", id }),
            "id_required" => guestUrl, "guarantee_required" => Url.Action("Details", "Reservations", new { area = "Reservations", id }),
            _ => null,
        };
        return new CheckInPageViewModel
        {
            Id = r.ReservationId, Number = r.ConfirmationNumber, Status = r.Status, Booker = r.Booker, Company = r.Company,
            Stay = $"{DeskFormat.Date(r.Arrival)} – {DeskFormat.Date(r.Departure)}", CanCheckIn = r.CanCheckIn,
            Checks = r.Checks.Select(c => new PreCheckViewModel(c.Code, c.Title, c.Passed, c.Message, c.Overridable,
                c.Passed ? null : FixLabel(c.Code), c.Passed ? null : FixUrl(c.Code))).ToList(),
            Lines = r.Lines.Select(l => new CheckInLineViewModel(l.ReservationRoomId, l.LineNumber, l.RoomTypeCode, l.RoomNumber,
                l.Housekeeping is { } h ? DeskFormat.Housekeeping(h) : null, l.Adults, l.Children, l.UnnamedAdults)).ToList(),
            Guests = r.Guests.Select(g => new CheckInGuestViewModel(g.GuestId, g.Name, g.LineNumber, g.IsPrimary, g.Required,
                g.Documents.Select(d => new DocumentOptionViewModel(d.DocumentId,
                    $"{d.Type} {d.IssuingCountryCode} {d.MaskedNumber}{(d.ExpiryDate is { } e ? $" · expires {DeskFormat.Iso(e)}" : "")}{(d.HasScan ? " · scanned" : "")}",
                    d.Counts, d.WhyNot)).ToList())).ToList(),
            IdRule = r.IdRequirement switch
            {
                IdRequirement.None => "No identity documents are required.",
                IdRequirement.PrimaryGuest => "The primary guest of each room shows a document.",
                _ => "Every adult shows a document.",
            } + (r.RequireIdScan ? " A scan is required." : ""),
            Deposit = $"{DeskFormat.Money(r.DepositHeld + r.DepositApplied, r.CurrencyCode)} received of {DeskFormat.Money(r.DepositRequired, r.CurrencyCode)} required",
            HasPreAuthorization = r.HasPreAuthorization, SuggestedHold = DeskFormat.Money(r.SuggestedPreAuthorization, r.CurrencyCode),
            SuggestedHoldValue = r.SuggestedPreAuthorization, Guarantee = r.Guarantee.ToString(),
            SuggestedFee = r.SuggestedFee is { } sf ? $"{DeskFormat.Money(sf.Amount, sf.CurrencyCode)} ({sf.Reason})" : null, SuggestedFeeValue = r.SuggestedFee?.Amount,
            // Documents that count are ticked by default; the agent unticks what they did not see.
            Form = form ?? new CheckInFormViewModel
            {
                Verified = r.Guests.Where(g => g.Required).SelectMany(g => g.Documents.Where(d => d.Counts).Take(1).Select(d => $"{g.GuestId}|{d.DocumentId}")).ToList(),
            },
            Rights = await DeskWeb.RightsAsync(session),
        };
    }

    [HttpGet]
    public async Task<IActionResult> Index(Guid id, CancellationToken ct) => View(await PageAsync(id, null, ct));

    [HttpPost]
    public async Task<IActionResult> Index(Guid id, [Bind(Prefix = "Form")] CheckInFormViewModel form, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(await PageAsync(id, form, ct));
        var verified = form.Verified.Select(v => v.Split('|')).Where(p => p.Length == 2 && Guid.TryParse(p[0], out _) && Guid.TryParse(p[1], out _))
            .Select(p => new VerifiedDocument(Guid.Parse(p[0]), Guid.Parse(p[1]))).ToList();
        var request = new CheckInRequest
        {
            VerifiedDocuments = verified,
            PreAuthorization = string.IsNullOrWhiteSpace(form.CardToken) ? null : new PreAuthorizationRequest(form.CardToken.Trim(), form.PreAuthAmount),
            Force = form.Force, ForceReason = form.ForceReason?.Trim(),
            Fee = form.Fee, FeeWaiverReason = string.IsNullOrWhiteSpace(form.FeeWaiverReason) ? null : form.FeeWaiverReason.Trim(),
        };
        var result = await api.CheckInAsync(id, request, ct);
        if (ModelState.TryAddDeskErrors(result)) return View(await PageAsync(id, form, ct));
        _ = result.Value;
        this.Flash("Checked in. Print the registration card for the guest to sign.");
        return RedirectToAction(nameof(Done), new { id });
    }

    [HttpGet]
    public async Task<IActionResult> Done(Guid id, CancellationToken ct)
    {
        var r = (await api.CheckInReportAsync(id, ct)).Value;
        ViewData["Number"] = r.ConfirmationNumber;
        ViewData["Rooms"] = string.Join(", ", r.Lines.Select(l => l.RoomNumber));
        return View(id);
    }

    [HttpGet]
    public async Task<IActionResult> RegistrationCard(Guid id, CancellationToken ct)
    {
        var file = (await api.RegistrationCardAsync(id, ct)).Value;
        return File(file.Content, "application/pdf", file.FileName ?? "registration-card.pdf");
    }
}

// ---------- Check-out ----------

[Area("FrontDesk")]
public sealed class CheckOutController(FrontDeskApiClient api, WebSession session) : Controller
{
    private static List<SelectListItem> Methods() =>
        [new("Card", nameof(PaymentMethod.Card)), new("Cash", nameof(PaymentMethod.Cash)), new("Bank transfer", nameof(PaymentMethod.BankTransfer))];

    private async Task<CheckOutPageViewModel> PageAsync(Guid id, CheckOutPageViewModel? posted, CancellationToken ct)
    {
        var page = CheckOutPageViewModel.From((await api.CheckOutSummaryAsync(id, ct)).Value, await session.HasPermissionAsync(Permissions.Billing.CityLedger));
        page.Methods = Methods();
        if (posted is null) return page;
        page.EarlyDepartureReason = posted.EarlyDepartureReason;
        page.Fee = posted.Fee;
        page.FeeWaiverReason = posted.FeeWaiverReason;
        foreach (var w in page.Windows)
            if (posted.Windows.FirstOrDefault(p => p.FolioId == w.FolioId && p.WindowNumber == w.WindowNumber) is { } p)
            {
                w.Method = p.Method; w.Amount = p.Amount; w.CardToken = p.CardToken; w.UsePreAuthorization = p.UsePreAuthorization; w.CityLedger = p.CityLedger;
            }
        return page;
    }

    [HttpGet]
    public async Task<IActionResult> Index(Guid id, CancellationToken ct) => View(await PageAsync(id, null, ct));

    [HttpPost]
    public async Task<IActionResult> Index(Guid id, CheckOutPageViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(await PageAsync(id, m, ct));
        var request = new CheckOutRequest
        {
            Settlements = m.Windows.Where(w => !w.CityLedger && w.Amount is > 0m).Select(w => new SettlementRequest(w.FolioId, w.WindowNumber,
                w.Method, w.Amount!.Value, string.IsNullOrWhiteSpace(w.CardToken) ? null : w.CardToken.Trim(), w.UsePreAuthorization)).ToList(),
            CityLedger = m.Windows.Where(w => w.CityLedger).Select(w => new CityLedgerRequest(w.FolioId, w.WindowNumber)).ToList(),
            EarlyDepartureReason = m.EarlyDepartureReason?.Trim(),
            Fee = m.Fee, FeeWaiverReason = string.IsNullOrWhiteSpace(m.FeeWaiverReason) ? null : m.FeeWaiverReason.Trim(),
        };
        var result = await api.CheckOutAsync(id, request, ct);
        if (ModelState.TryAddDeskErrors(result)) return View(await PageAsync(id, m, ct));
        return Done(result.Value);
    }

    [HttpPost]
    public async Task<IActionResult> Express(Guid id, string? earlyDepartureReason, decimal? fee, string? feeWaiverReason, CancellationToken ct)
    {
        var result = await api.ExpressCheckOutAsync(id, new ExpressCheckOutRequest(earlyDepartureReason?.Trim(), fee,
            string.IsNullOrWhiteSpace(feeWaiverReason) ? null : feeWaiverReason.Trim()), ct);
        if (ModelState.TryAddDeskErrors(result))
            return View(nameof(Index), await PageAsync(id, new CheckOutPageViewModel { EarlyDepartureReason = earlyDepartureReason }, ct));
        return Done(result.Value);
    }

    private IActionResult Done(CheckOutResponse r)
    {
        this.Flash($"Checked out.{(r.Invoices.Count > 0 ? $" Invoice {string.Join(", ", r.Invoices.Select(i => i.Number))} issued." : "")}");
        return RedirectToAction(nameof(Finished), new { id = r.ReservationId, invoices = string.Join(',', r.Invoices.Select(i => $"{i.Id}:{i.Number}")) });
    }

    [HttpGet]
    public IActionResult Finished(Guid id, string? invoices)
    {
        var list = (invoices ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':'))
            .Where(p => p.Length == 2 && Guid.TryParse(p[0], out _)).Select(p => (Guid.Parse(p[0]), p[1])).ToList();
        return View(new CheckedOutViewModel(id, "", list, "", ""));
    }
}

// ---------- Walk-in ----------

[Area("FrontDesk")]
public sealed class WalkInController(FrontDeskApiClient api, ReservationLookups lookups) : Controller
{
    private async Task<WalkInViewModel> FillAsync(WalkInViewModel m, CancellationToken ct)
    {
        m.RoomTypes = (await lookups.RoomTypesAsync(ct)).Select(o => new SelectListItem(o.Label, o.Id.ToString(), o.Id == m.RoomTypeId)).ToList();
        m.RoomTypes.Insert(0, new SelectListItem("Choose…", "", m.RoomTypeId is null));
        m.RatePlans = (await lookups.RatePlansAsync(ct)).Select(o => new SelectListItem(o.Label, o.Id.ToString(), o.Id == m.RatePlanId)).ToList();
        m.RatePlans.Insert(0, new SelectListItem("Choose…", "", m.RatePlanId is null));
        m.GuestLookupUrl = Url.Action("GuestLookup", "Reservations", new { area = "Reservations" })!;
        var dash = await api.DashboardAsync(ct);
        m.BusinessDate = dash.IsSuccess ? DeskFormat.Date(dash.Value.BusinessDate) : "";
        while (m.Companions.Count < WalkInViewModel.MaxCompanions) m.Companions.Add(new WalkInCompanionViewModel());
        return m;
    }

    private static List<WalkInCompanion> Companions(WalkInViewModel m) =>
        m.Companions.Where(c => !c.IsEmpty).Select(c => new WalkInCompanion
        {
            GuestId = c.GuestId,
            FirstName = c.GuestId is null ? c.FirstName?.Trim() : null,
            LastName = c.GuestId is null ? c.LastName?.Trim() : null,
            NationalityCode = c.GuestId is null ? c.Nationality?.Trim().ToUpperInvariant() : null,
            Document = string.IsNullOrWhiteSpace(c.Document.Number) ? null : new WalkInCompanionDocument(
                (IdentityDocumentType)(int)c.Document.Type, (c.Document.Country ?? "").Trim().ToUpperInvariant(), c.Document.Number.Trim(), c.Document.Expiry),
        }).ToList();

    /// <summary>
    /// The API numbers companions among the filled rows; the form numbers all rows. Map "Companions[i].X" back to the form's row,
    /// and the API's document field names to the form's.
    /// </summary>
    private static void MapCompanionErrors(WalkInViewModel m, ApiResult<WalkInResponse> result)
    {
        if (result.IsSuccess || result.Problem?.Errors is not { } errors) return;
        var rows = m.Companions.Select((c, i) => (c, i)).Where(x => !x.c.IsEmpty).Select(x => x.i).ToList();
        foreach (var key in errors.Keys.Where(k => k.StartsWith("Companions[", StringComparison.Ordinal)).ToList())
        {
            var close = key.IndexOf(']');
            if (!int.TryParse(key.AsSpan(11, close - 11), out var n) || n >= rows.Count) continue;
            var mapped = $"Companions[{rows[n]}]{key[(close + 1)..]}"
                .Replace(".Document.IssuingCountryCode", ".Document.Country").Replace(".Document.ExpiryDate", ".Document.Expiry")
                .Replace(".NationalityCode", ".Nationality");
            errors.Remove(key, out var messages);
            errors[mapped] = messages!;
        }
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await FillAsync(new WalkInViewModel(), ct));

    [HttpPost]
    public async Task<IActionResult> Index(WalkInViewModel m, CancellationToken ct)
    {
        if (m.GuestId is null && (string.IsNullOrWhiteSpace(m.FirstName) || string.IsNullOrWhiteSpace(m.LastName)))
            ModelState.AddModelError(nameof(m.GuestId), "Pick an existing guest or enter the new guest's first and last name.");
        if (!ModelState.IsValid) return View(await FillAsync(m, ct));

        var hasDoc = !string.IsNullOrWhiteSpace(m.Document.Number);
        PaymentMethod? method = m.Payment switch { "Cash" => PaymentMethod.Cash, "Card" => PaymentMethod.Card, "BankTransfer" => PaymentMethod.BankTransfer, _ => null };
        var preAuth = m.Payment == "PreAuthorize";
        var request = new WalkInRequest
        {
            RoomTypeId = m.RoomTypeId!.Value, RatePlanId = m.RatePlanId!.Value, Nights = m.Nights, Adults = m.Adults, Children = m.Children,
            ExpectedTotal = m.ExpectedTotal, GuestId = m.GuestId,
            NewGuest = m.GuestId is null ? new WalkInGuest(m.FirstName!.Trim(), m.LastName!.Trim(), m.Email, m.Phone, m.Nationality?.Trim().ToUpperInvariant()) : null,
            Companions = Companions(m),
            Documents = hasDoc
                ? [new WalkInDocument(null, (IdentityDocumentType)(int)m.Document.Type, (m.Document.Country ?? "").Trim().ToUpperInvariant(), m.Document.Number!.Trim(), m.Document.Expiry)]
                : [],
            RoomId = m.RoomId, PaymentMethod = method, PaymentAmount = method is null ? null : m.PaymentAmount,
            CardToken = string.IsNullOrWhiteSpace(m.CardToken) ? null : m.CardToken.Trim(), PreAuthorize = preAuth, Reference = m.Reference,
        };
        var result = await api.WalkInAsync(request, ct);
        MapCompanionErrors(m, result);
        if (!result.IsSuccess && (int)result.StatusCode == 400)
        {
            ModelState.TryAddFormErrors(result);
            return View(await FillAsync(m, ct));
        }
        if (ModelState.TryAddDeskErrors(result)) return View(await FillAsync(m, ct));
        var done = result.Value;
        this.Flash($"Walk-in {done.ConfirmationNumber} checked in to room {done.RoomNumber}. Print the registration card for the guest to sign.");
        return RedirectToAction("Done", "CheckIn", new { id = done.ReservationId });
    }
}
