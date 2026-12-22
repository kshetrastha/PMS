using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Billing;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Guests;
using Pms.Contracts.Reservations;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Contracts.StayView;
using Pms.Web.ApiClients;
using Pms.Web.Areas.FrontDesk.Models;
using Pms.Web.Areas.Guests.Models;
using Pms.Web.Areas.Reservations.Controllers;
using Pms.Web.Areas.Reservations.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.FrontDesk.Controllers;

/// <summary>
/// Stay View: rooms down the side, dates across the top. The grid, side panel and forms are partial views; stay-view.js only moves them around.
/// Every drag opens the same form a user can open from the panel, so there is one way to check a price and one way to save.
/// </summary>
[Area("FrontDesk")]
public sealed class StayViewController(StayViewApiClient api, FrontDeskApiClient desk, ReservationsApiClient reservations, RoomsApiClient rooms,
    BillingApiClient billing, GuestsApiClient guests, ReservationLookups lookups, WebSession session) : Controller
{
    private async Task<StayRights> RightsAsync()
    {
        async Task<bool> Has(string p) => await session.HasPermissionAsync(p);
        var read = await Has(Permissions.Reservations.Read);
        var create = await Has(Permissions.Reservations.Create);
        return new StayRights(read, create, create && await Has(Permissions.Rates.Override), create && await Has(Permissions.Reservations.Groups),
            await Has(Permissions.Reservations.Update), await Has(Permissions.FrontDesk.RoomAssign), await Has(Permissions.FrontDesk.RoomMove),
            await Has(Permissions.FrontDesk.CheckIn), await Has(Permissions.FrontDesk.CheckOut), await Has(Permissions.Reservations.Cancel),
            await Has(Permissions.Billing.FolioPost), await Has(Permissions.Billing.PaymentsPost),
            read && await Has(Permissions.Housekeeping.RoomsOutOfOrder), // housekeeping blocks rooms on its own screens; here it only marks them
            await Has(Permissions.Housekeeping.Update), await Has(Permissions.FrontDesk.Override));
    }

    private static List<SelectListItem> Methods(PaymentMethod selected) =>
        new (string Text, PaymentMethod Value)[] { ("Cash", PaymentMethod.Cash), ("Card", PaymentMethod.Card), ("Bank transfer", PaymentMethod.BankTransfer) }
            .Select(m => new SelectListItem(m.Text, m.Value.ToString(), m.Value == selected)).ToList();

    private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ---------- Grid ----------

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] StayViewQuery q, CancellationToken ct)
    {
        if (!StayGridViewModel.Ranges.Contains(q.Days)) q.Days = 15;
        var model = StayGridViewModel.Create((await api.GridAsync(q, ct)).Value, q, await RightsAsync());
        return Request.IsAjax() ? PartialView("_Grid", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Unassigned(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var r = (await api.UnassignedAsync(from, to, ct)).Value;
        var rights = await RightsAsync();
        return PartialView("_Unassigned", new UnassignedViewModel(r.TotalCount, r.Items.Select(u => new UnassignedRowViewModel(u.ReservationId, u.LineId, u.ConfirmationNumber,
            u.GuestName, u.RoomTypeCode, StayFormat.Dates(u.Arrival, u.Departure), StayFormat.Nights(u.Arrival, u.Departure), StayFormat.Guests(u.Adults, u.Children),
            DeskFormat.Iso(u.Arrival), DeskFormat.Iso(u.Departure), u.Version)).ToList(), rights.Assign));
    }

    [HttpGet]
    public async Task<IActionResult> Search(string? term, CancellationToken ct)
    {
        var found = (await api.SearchAsync(term, ct)).Value;
        return PartialView("_Search", found.Select(r => new StaySearchRowViewModel(r.ReservationId, r.ConfirmationNumber, r.GuestName, r.Phone,
            StayFormat.Dates(r.Arrival, r.Departure), StayFormat.Label(r.Status), StayFormat.Badge(r.Status), r.RoomNumbers, DeskFormat.Iso(r.Arrival.AddDays(-1)))).ToList());
    }

    // ---------- Panel ----------

    [HttpGet]
    public async Task<IActionResult> Panel(Guid id, CancellationToken ct) =>
        PartialView("_Panel", StayBookingPanelViewModel.From((await api.DetailAsync(id, ct)).Value, await RightsAsync()));

    // ---------- Dates and room ----------

    private async Task<StayChangeViewModel> FillAsync(StayChangeViewModel m, CancellationToken ct)
    {
        var r = (await reservations.GetAsync(m.Id, ct)).Value;
        var rights = await RightsAsync();
        var line = r.Rooms.FirstOrDefault(x => x.Id == m.LineId) ?? r.Rooms.First(x => !x.IsCancelled);
        m.LineId = line.Id;
        m.InHouse = r.Status == ReservationStatus.CheckedIn;
        m.Arrival = m.InHouse ? r.Arrival : m.Arrival ?? r.Arrival;
        m.Departure ??= r.Departure;
        m.RoomId ??= line.AssignedRoomId;
        if (m.Version == 0) m.Version = r.Version;
        m.Title = $"{r.BookerName} · {r.ConfirmationNumber}";
        m.RoomCount = r.Rooms.Count(x => !x.IsCancelled);
        m.DatesAllowed = rights.Dates;
        m.RoomAllowed = m.InHouse ? rights.Move : rights.Assign;
        m.Rooms = StayFormat.Rooms((await api.GridAsync(new StayViewQuery { From = m.Arrival, Days = 7 }, ct)).Value, m.RoomId?.ToString(), withType: false);
        return m;
    }

    /// <summary>Shows the price of the change in the form, or why it cannot be done.</summary>
    private async Task PreviewAsync(StayChangeViewModel m, CancellationToken ct)
    {
        m.Confirm = false;
        var preview = await api.PreviewAsync(m.Id, m.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(preview)) return;
        m.Preview = StayPreviewViewModel.From(preview.Value);
        m.ExpectedTotal = preview.Value.NewTotal;
        m.Confirm = true;
    }

    /// <param name="preview">True for a drag: the form opens with the price already checked.</param>
    [HttpGet]
    public async Task<IActionResult> Change(Guid id, Guid lineId, DateOnly? arrival, DateOnly? departure, Guid? roomId, uint version = 0, bool preview = false, CancellationToken ct = default)
    {
        ModelState.Clear();
        var m = await FillAsync(new StayChangeViewModel { Id = id, LineId = lineId, Arrival = arrival, Departure = departure, RoomId = roomId, Version = version }, ct);
        if (preview) await PreviewAsync(m, ct);
        return PartialView("_ChangeForm", m);
    }

    [HttpPost]
    public async Task<IActionResult> Change(StayChangeViewModel m, CancellationToken ct)
    {
        if (ModelState.IsValid && m.Confirm)
        {
            var saved = await api.ChangeAsync(m.Id, m.ToRequest(), ct);
            if (saved.IsSuccess)
            {
                var r = saved.Value;
                var warnings = r.Warnings.Count > 0 ? " " + string.Join(" ", r.Warnings) : "";
                return this.ModalSaved($"{r.GuestName}: {StayFormat.Dates(r.NewArrival, r.NewDeparture)}{(r.NewRoom is null ? "" : $", room {r.NewRoom}")}.{warnings}");
            }
            m.Confirm = false;
            ModelState.Clear(); // the hidden Confirm and total come from the model, not from the post
            ModelState.TryAddFormErrors(saved);
        }
        else if (ModelState.IsValid)
        {
            ModelState.Clear();
            await PreviewAsync(m, ct);
        }
        return this.InvalidModalForm("_ChangeForm", await FillAsync(m, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Unassign(Guid id, Guid lineId, CancellationToken ct)
    {
        _ = (await desk.UnassignAsync(id, lineId, ct)).Value;
        return this.ModalSaved("Room taken off the booking. It is in the unassigned list.");
    }

    // ---------- New booking ----------

    private async Task<StayBookingViewModel> FillAsync(StayBookingViewModel m, CancellationToken ct)
    {
        m.Rights = await RightsAsync();
        m.CanReadGuests = await session.HasPermissionAsync(Permissions.Guests.Read);
        m.CanAddDocument = await session.HasPermissionAsync(Permissions.Guests.Update);
        if (m.Rooms.Count == 0) m.Rooms.Add(new StayRoomInput());
        m.RoomOptions = StayFormat.Rooms((await api.GridAsync(new StayViewQuery { From = m.Arrival, Days = 7 }, ct)).Value, null, withType: true);
        m.SourceOptions = (await lookups.SourcesAsync(ct)).Select(s => new SelectListItem(s.Label, s.Id.ToString(), s.Id == m.SourceId)).ToList();
        m.GuaranteeOptions = ResFormat.Options<GuaranteeType>(m.Guarantee);
        m.CountryOptions = GuestFormat.CountryOptions(null, "Choose…");
        m.DocumentTypeOptions = GuestFormat.Options<IdentityDocumentType>(m.DocumentType);
        m.Rates = await RatesOfAsync(m, ct);
        return m;
    }

    private async Task<StayRatesViewModel> RatesOfAsync(StayBookingViewModel m, CancellationToken ct)
    {
        var requested = m.RoomRequests();
        if (requested.Count == 0) return new StayRatesViewModel([], null, "Choose a room to see the rates.");
        if (m.Arrival is not { } arrival || m.Departure is not { } departure || departure <= arrival) return new StayRatesViewModel([], null, "Choose an arrival and a later departure to see the rates.");
        var r = await api.RatesAsync(new StayRatesRequest(arrival, departure, requested, m.Kind), ct);
        if (!r.IsSuccess && (int)r.StatusCode is 400 or 409 or 422)
            return new StayRatesViewModel([], null, r.Problem!.Errors is { Count: > 0 } e ? string.Join(" ", e.SelectMany(x => x.Value).Distinct()) : r.Problem.Message);
        return StayRatesViewModel.From(r.Value, m.RatePlanId);
    }

    /// <param name="roomId">With the dates: what was clicked or dragged over on the grid.</param>
    [HttpGet]
    public async Task<IActionResult> New(StayBookingKind kind = StayBookingKind.Reservation, Guid? roomId = null, DateOnly? from = null, DateOnly? to = null, CancellationToken ct = default)
    {
        ModelState.Clear();
        var grid = (await api.GridAsync(new StayViewQuery { From = from, Days = 7 }, ct)).Value;
        var arrival = from ?? grid.BusinessDate;
        var type = grid.RoomTypes.FirstOrDefault(t => t.Rooms.Any(r => r.RoomId == roomId));
        var m = new StayBookingViewModel { Kind = kind, Arrival = arrival, Departure = to > arrival ? to : arrival.AddDays(1), Guarantee = kind == StayBookingKind.Complimentary ? GuaranteeType.None : GuaranteeType.CardOnFile };
        if (type is not null) m.Rooms.Add(new StayRoomInput { Room = $"{type.Id}|{roomId}" });
        return PartialView("_BookingForm", await FillAsync(m, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Rates(StayBookingViewModel m, CancellationToken ct)
    {
        ModelState.Clear();
        return PartialView("_Rates", await RatesOfAsync(m, ct));
    }

    [HttpPost]
    [RequestSizeLimit(IdentityDocumentLimits.MaxImageBytes + 512 * 1024)]
    public async Task<IActionResult> New(StayBookingViewModel m, CancellationToken ct)
    {
        if (m.GuestId is null)
        {
            if (Text(m.FirstName) is null) ModelState.AddModelError(nameof(m.FirstName), "Enter the first name, or pick a returning guest.");
            if (Text(m.LastName) is null) ModelState.AddModelError(nameof(m.LastName), "Enter the last name, or pick a returning guest.");
        }
        if (m.Kind != StayBookingKind.Complimentary && m.RatePlanId is null) ModelState.AddModelError(nameof(m.RatePlanId), "Choose a rate.");
        if (m.Kind == StayBookingKind.Group && Text(m.GroupName) is null) ModelState.AddModelError(nameof(m.GroupName), "Name the group.");
        var hasDocument = Text(m.DocumentNumber) is not null || m.DocumentImage is { Length: > 0 };
        if (hasDocument)
        {
            if (Text(m.DocumentNumber) is null) ModelState.AddModelError(nameof(m.DocumentNumber), "Enter the ID number that belongs to the photo.");
            if (Text(m.DocumentCountry) is null) ModelState.AddModelError(nameof(m.DocumentCountry), "Choose the country that issued the ID.");
            if (m.DocumentImage?.Length > IdentityDocumentLimits.MaxImageBytes) ModelState.AddModelError(nameof(m.DocumentImage), "The photo is larger than 5 MB.");
            if (m.DocumentImage is { Length: > 0 } f && !IdentityDocumentLimits.ImageContentTypes.Contains(f.ContentType)) ModelState.AddModelError(nameof(m.DocumentImage), "Use a JPEG, PNG or PDF file.");
        }
        if (!ModelState.IsValid) return await InvalidBookingAsync(m, ct);

        var result = await api.CreateAsync(new StayBookingRequest
        {
            Kind = m.Kind, GuestId = m.GuestId,
            NewGuest = m.GuestId is null ? new WalkInGuest(m.FirstName!.Trim(), m.LastName!.Trim(), Text(m.Email), Text(m.Phone), Text(m.Nationality)) : null,
            Arrival = m.Arrival!.Value, Departure = m.Departure!.Value, Rooms = m.RoomRequests(), RatePlanId = m.Kind == StayBookingKind.Complimentary ? null : m.RatePlanId,
            SourceOfBusinessId = m.SourceId, Guarantee = m.Guarantee, Notes = Text(m.Notes), GroupName = m.Kind == StayBookingKind.Group ? Text(m.GroupName) : null,
            ExpectedTotal = m.ExpectedTotal,
        }, ct);
        MapErrors(result);
        if (ModelState.TryAddFormErrors(result)) return await InvalidBookingAsync(m, ct);

        var made = result.Value;
        var message = $"Booked {string.Join(", ", made.Reservations.Select(r => r.ConfirmationNumber))}: {DeskFormat.Money(made.Total, made.CurrencyCode)}.";
        if (made.Warnings.Count > 0) message += " " + string.Join(" ", made.Warnings);
        // The booking stands even when the document is refused: say so instead of losing either.
        if (hasDocument && await AddDocumentAsync(made.GuestId, m, ct) is { } problem) message += $" The ID was not saved: {problem} Add it on the guest's page.";
        return Json(new { success = true, message, open = made.Reservations[0].Id });
    }

    private async Task<string?> AddDocumentAsync(Guid guestId, StayBookingViewModel m, CancellationToken ct)
    {
        UploadedScan? scan = null;
        if (m.DocumentImage is { Length: > 0 } image)
        {
            using var ms = new MemoryStream();
            await image.CopyToAsync(ms, ct);
            scan = new UploadedScan(ms.ToArray());
        }
        var r = await guests.AddDocumentAsync(guestId, new IdentityDocumentRequest
        {
            Type = m.DocumentType, IssuingCountryCode = m.DocumentCountry!, Number = m.DocumentNumber!.Trim(), ExpiryDate = m.DocumentExpiry,
        }, scan, ct);
        return r.IsSuccess ? null : r.Problem!.Errors is { Count: > 0 } e ? string.Join(" ", e.SelectMany(x => x.Value)) : r.Problem.Message;
    }

    private async Task<IActionResult> InvalidBookingAsync(StayBookingViewModel m, CancellationToken ct)
    {
        // Never send a typed ID number back; browsers do not keep chosen files either, so both are asked for again.
        if (m.DocumentNumber is not null) { m.DocumentNumber = null; ModelState.SetModelValue(nameof(m.DocumentNumber), null, null); }
        foreach (var key in new[] { nameof(m.RatePlanId), nameof(m.ExpectedTotal) })
            if (ModelState[key] is { Errors.Count: 0 }) ModelState.Remove(key); // the rates are priced again
        return this.InvalidModalForm("_BookingForm", await FillAsync(m, ct));
    }

    /// <summary>The API names its own fields; put each message under the field of this form.</summary>
    private static void MapErrors(ApiResult<StayBookingResponse> result)
    {
        if (result.IsSuccess || result.Problem?.Errors is not { } errors) return;
        foreach (var key in errors.Keys.ToList())
        {
            var mapped = key.Replace("NewGuest.NationalityCode", "Nationality").Replace("NewGuest.", "").Replace(".RoomId", ".Room").Replace(".RoomTypeId", ".Room")
                .Replace("SourceOfBusinessId", nameof(StayBookingViewModel.SourceId));
            if (mapped == key) continue;
            errors.Remove(key, out var messages);
            errors[mapped] = errors.TryGetValue(mapped, out var had) ? [.. had, .. messages!] : messages!;
        }
    }

    // ---------- Out-of-order blocks ----------

    private async Task<StayBlockFormViewModel> FillAsync(StayBlockFormViewModel m, CancellationToken ct)
    {
        m.Rights = await RightsAsync();
        m.Rooms = StayFormat.Rooms((await api.GridAsync(new StayViewQuery { From = m.StartDate, Days = 7 }, ct)).Value, m.RoomId?.ToString(), withType: false);
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Block(Guid? roomId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        ModelState.Clear();
        var start = from ?? (await api.GridAsync(new StayViewQuery { Days = 7 }, ct)).Value.BusinessDate;
        return PartialView("_BlockForm", await FillAsync(new StayBlockFormViewModel { RoomId = roomId, StartDate = start, EndDate = to > start ? to.Value.AddDays(-1) : start }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Block(StayBlockFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_BlockForm", await FillAsync(m, ct));
        var r = await rooms.SetStatusAsync(m.RoomId!.Value, new SetRoomStatusRequest(RoomOperationalStatus.OutOfOrder, m.StartDate!.Value, m.EndDate!.Value, m.Reason.Trim()), ct);
        if (ModelState.TryAddFormErrors(r)) return this.InvalidModalForm("_BlockForm", await FillAsync(m, ct));
        return this.ModalSaved("Room blocked.");
    }

    [HttpGet]
    public async Task<IActionResult> BlockPanel(Guid id, Guid roomId, string? room, CancellationToken ct)
    {
        var p = (await rooms.GetStatusPeriodsAsync(roomId, ct)).Value.FirstOrDefault(x => x.Id == id);
        if (p is null) return NotFound();
        return PartialView("_BlockPanel", new StayBlockViewModel(roomId, id, room ?? "", p.Reason, $"{DeskFormat.Date(p.StartDate)} to {DeskFormat.Date(p.EndDate)}", p.CreatedByName,
            (await RightsAsync()).Block && !p.IsCancelled && !p.IsOver));
    }

    [HttpPost]
    public async Task<IActionResult> Release(Guid id, Guid roomId, CancellationToken ct)
    {
        _ = (await rooms.ReleaseStatusAsync(roomId, id, null, ct)).Value;
        return this.ModalSaved("Block released. The room is back in service.");
    }

    // ---------- Services and payments ----------

    private async Task<StayServiceViewModel> FillAsync(StayServiceViewModel m, CancellationToken ct)
    {
        m.Codes = (await billing.CodesAsync(new TransactionCodeListQuery { ManualOnly = true, PageSize = 100, SortBy = "code" }, ct)).Value.Items
            .Where(c => c.Side == EntrySide.Debit)
            .Select(c => new SelectListItem($"{c.Name}{(c.ApplicableTaxes.Count > 0 ? $" (+{string.Join(", ", c.ApplicableTaxes)})" : "")}", c.Id.ToString(), c.Id == m.TransactionCodeId)).ToList();
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Service(Guid id, CancellationToken ct) => PartialView("_ServiceForm", await FillAsync(new StayServiceViewModel { Id = id }, ct));

    [HttpPost]
    public async Task<IActionResult> Service(StayServiceViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_ServiceForm", await FillAsync(m, ct));
        var r = await api.AddServiceAsync(m.Id, new AddServiceRequest(m.TransactionCodeId!.Value, m.Quantity, m.UnitPrice!.Value, Text(m.Description)), ct);
        if (ModelState.TryAddFormErrors(r)) return this.InvalidModalForm("_ServiceForm", await FillAsync(m, ct));
        return this.ModalSaved("Service added.");
    }

    private async Task<StayPaymentViewModel> FillAsync(StayPaymentViewModel m, bool suggest, CancellationToken ct)
    {
        var d = (await api.DetailAsync(m.Id, ct)).Value;
        m.Balance = DeskFormat.Money(d.Money.Balance, d.Money.CurrencyCode);
        m.Deposit = d.Reservation.Status is not (ReservationStatus.CheckedIn or ReservationStatus.CheckedOut);
        if (suggest && d.Money.Balance > 0m) m.Amount = d.Money.Balance;
        m.Methods = Methods(m.Method);
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Payment(Guid id, CancellationToken ct) => PartialView("_PaymentForm", await FillAsync(new StayPaymentViewModel { Id = id }, suggest: true, ct));

    [HttpPost]
    public async Task<IActionResult> Payment(StayPaymentViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_PaymentForm", await FillAsync(m, suggest: false, ct));
        var r = await api.AddPaymentAsync(m.Id, new AddPaymentRequest(m.Method, m.Amount!.Value, Text(m.Reference), m.Method == PaymentMethod.Card ? Text(m.CardToken) : null), ct);
        if (ModelState.TryAddDeskErrors(r)) return this.InvalidModalForm("_PaymentForm", await FillAsync(m, suggest: false, ct));
        return this.ModalSaved("Payment recorded.");
    }

    // ---------- Check-in, check-out, cancel ----------

    private async Task<StayCheckInViewModel> FillAsync(StayCheckInViewModel m, CancellationToken ct)
    {
        var r = (await desk.CheckInReportAsync(m.Id, ct)).Value;
        var failed = r.Checks.Where(c => !c.Passed).ToList();
        m.Title = $"Check in {r.Booker}, room {string.Join(", ", r.Lines.Select(l => l.RoomNumber ?? "not assigned"))}";
        m.Checks = r.Checks.Select(c => new StayCheckViewModel(c.Title, c.Passed, c.Message)).ToList();
        m.Fee = r.SuggestedFee is { } f ? $"{DeskFormat.Money(f.Amount, f.CurrencyCode)} ({f.Reason})" : null;
        m.NeedsForce = failed.Count > 0 && failed.All(c => c.Overridable) && (await RightsAsync()).Override;
        m.NeedsFullPage = (failed.Count > 0 && !m.NeedsForce) || r.Guests.Any(g => g.Required);
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> CheckIn(Guid id, CancellationToken ct) => PartialView("_CheckInForm", await FillAsync(new StayCheckInViewModel { Id = id }, ct));

    [HttpPost]
    public async Task<IActionResult> CheckIn(StayCheckInViewModel m, CancellationToken ct)
    {
        var reason = Text(m.ForceReason);
        var r = await desk.CheckInAsync(m.Id, new CheckInRequest { Force = reason is not null, ForceReason = reason }, ct);
        if (ModelState.TryAddDeskErrors(r)) return this.InvalidModalForm("_CheckInForm", await FillAsync(m, ct));
        _ = r.Value;
        return this.ModalSaved("Checked in.");
    }

    private async Task<(StayCheckOutViewModel Model, List<SettlementRequest> Settlements)> FillAsync(StayCheckOutViewModel m, CancellationToken ct)
    {
        var s = (await desk.CheckOutSummaryAsync(m.Id, ct)).Value;
        var page = CheckOutPageViewModel.From(s, false);
        m.Title = $"Check out {s.Guest}, room {s.RoomNumbers}";
        m.Early = s.EarlyDeparture;
        m.MayOverride = (await RightsAsync()).Override;
        m.Fee = page.SuggestedFee is null ? null : $"{page.SuggestedFee}, {DeskFormat.Money(page.SuggestedFeeWithTax ?? page.SuggestedFeeValue ?? 0m, s.CurrencyCode)} with tax";
        m.Credit = s.Windows.Where(w => w.Balance < 0m).Sum(w => -w.Balance) is > 0m and var credit ? DeskFormat.Money(credit, s.CurrencyCode) : null;
        var settlements = page.Windows.Where(w => w.Amount > 0m).Select(w => new SettlementRequest(w.FolioId, w.WindowNumber, m.Method, w.Amount!.Value,
            m.Method == PaymentMethod.Card ? Text(m.CardToken) : null)).ToList();
        m.Due = settlements.Sum(x => x.Amount);
        m.ToPay = DeskFormat.Money(m.Due, s.CurrencyCode);
        m.Methods = Methods(m.Method);
        return (m, settlements);
    }

    [HttpGet]
    public async Task<IActionResult> CheckOut(Guid id, CancellationToken ct) => PartialView("_CheckOutForm", (await FillAsync(new StayCheckOutViewModel { Id = id }, ct)).Model);

    [HttpPost]
    public async Task<IActionResult> CheckOut(StayCheckOutViewModel m, CancellationToken ct)
    {
        var seen = m.Due;
        var (model, settlements) = await FillAsync(m, ct);
        var leave = m.Settle == "leave";
        if (m.Early && Text(m.EarlyDepartureReason) is null) ModelState.AddModelError(nameof(m.EarlyDepartureReason), "Say why the guest leaves early.");
        if (leave && Text(m.BalanceOverrideReason) is null) ModelState.AddModelError(nameof(m.BalanceOverrideReason), "Give the reason. It is kept with the check-out.");
        if (seen != m.Due)
        {
            ModelState.Remove(nameof(m.Due));
            ModelState.AddModelError(string.Empty, $"The balance changed while this was open. It is now {m.ToPay}. Check it and confirm again.");
        }
        if (!ModelState.IsValid) return this.InvalidModalForm("_CheckOutForm", model);
        var r = await desk.CheckOutAsync(m.Id, new CheckOutRequest
        {
            Settlements = leave ? [] : settlements, EarlyDepartureReason = Text(m.EarlyDepartureReason), BalanceOverrideReason = leave ? Text(m.BalanceOverrideReason) : null,
        }, ct);
        if (ModelState.TryAddDeskErrors(r)) return this.InvalidModalForm("_CheckOutForm", model);
        var invoices = r.Value.Invoices;
        return this.ModalSaved($"Checked out.{(invoices.Count > 0 ? $" Invoice {string.Join(", ", invoices.Select(i => i.Number))} issued." : "")} The room is marked dirty.");
    }

    private async Task<StayReasonViewModel> FillAsync(StayReasonViewModel m, CancellationToken ct)
    {
        var r = (await reservations.GetAsync(m.Id, ct)).Value;
        var q = (await reservations.CancellationQuoteAsync(m.Id, ct)).Value;
        m.Title = $"{r.BookerName} · {r.ConfirmationNumber}";
        m.Penalty = q.IsFree || q.Penalty == 0m ? "Cancelling now is free." : $"Cancelling now costs {DeskFormat.Money(q.Penalty, q.CurrencyCode)}.";
        m.Blocked = q.CanCancel ? null : q.Reason ?? "This booking can no longer be cancelled.";
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) => PartialView("_CancelForm", await FillAsync(new StayReasonViewModel { Id = id }, ct));

    [HttpPost]
    public async Task<IActionResult> Cancel(StayReasonViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_CancelForm", await FillAsync(m, ct));
        var r = await reservations.CancelAsync(m.Id, m.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(r)) return this.InvalidModalForm("_CancelForm", await FillAsync(m, ct));
        return this.ModalSaved("Booking cancelled. The room is free.");
    }

    // ---------- Housekeeping ----------

    [HttpGet]
    public IActionResult RoomState(Guid roomId, string? room, HousekeepingState state) =>
        PartialView("_RoomStateForm", new StayRoomStateViewModel { RoomId = roomId, Room = room ?? "", State = state });

    [HttpPost]
    public async Task<IActionResult> RoomState(StayRoomStateViewModel m, CancellationToken ct)
    {
        var r = await desk.SetHousekeepingStateAsync(m.RoomId, m.State, ct);
        if (ModelState.TryAddFormErrors(r)) return this.InvalidModalForm("_RoomStateForm", m);
        return this.ModalSaved($"Room {m.Room} marked {DeskFormat.Housekeeping(m.State).ToLowerInvariant()}.");
    }
}
