using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Contracts.Rates;
using Pms.Contracts.Reservations;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Reservations.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Reservations.Controllers;

// Reservations and inventory (doc 2(a)–(d), 2(g), 8(e), 8(f)). Controllers call the API clients and map DTOs to view models;
// availability, prices, restrictions and every status rule are decided by the API.

/// <summary>Select-list data from the rooms, rates and guests APIs. A lookup the user may not read comes back empty rather than failing the page.</summary>
public sealed class ReservationLookups(RoomTypesApiClient roomTypes, RatesApiClient rates, GuestsApiClient guests)
{
    private static IReadOnlyList<T> Items<T>(ApiResult<PagedResponse<T>> r) => r.IsSuccess ? r.Value.Items : [];

    public async Task<IReadOnlyList<LookupOption>> RoomTypesAsync(CancellationToken ct) =>
        Items(await roomTypes.ListAsync(new RoomTypeListQuery { PageSize = 100, IsActive = true }, ct))
            .OrderBy(t => t.SortOrder).Select(t => new LookupOption(t.Id, t.Code, $"{t.Name} ({t.Code})")).ToList();

    public async Task<IReadOnlyList<LookupOption>> RatePlansAsync(CancellationToken ct) =>
        Items(await rates.PlansAsync(new RatePlanListQuery { PageSize = 100, IsActive = true }, ct))
            .Select(p => new LookupOption(p.Id, p.Code, $"{p.Name} ({p.Code})")).ToList();

    public async Task<IReadOnlyList<LookupOption>> ChannelsAsync(CancellationToken ct) =>
        Items(await rates.ChannelsAsync(new RatesListQuery { PageSize = 100, IsActive = true }, ct))
            .Select(c => new LookupOption(c.Id, c.Code, $"{c.Name} ({c.Code}){(c.FreeSell ? " · free sell" : "")}")).ToList();

    public async Task<IReadOnlyList<LookupOption>> SourcesAsync(CancellationToken ct) =>
        Items(await guests.LookupsAsync("sources-of-business", new GuestSetupListQuery { PageSize = 100, IsActive = true, SortBy = "sortOrder" }, ct))
            .Select(s => new LookupOption(s.Id, s.Code, $"{s.Name} ({s.Code})")).ToList();

    public async Task<IReadOnlyList<LookupOption>> SegmentsAsync(CancellationToken ct) =>
        Items(await guests.LookupsAsync("business-segments", new GuestSetupListQuery { PageSize = 100, IsActive = true, SortBy = "sortOrder" }, ct))
            .Select(s => new LookupOption(s.Id, s.Code, $"{s.Name} ({s.Code})")).ToList();
}

[Area("Reservations")]
public sealed class HomeController : Controller
{
    [HttpGet] public IActionResult Index() => RedirectToAction("Index", "Reservations");
}

// ---------- Availability calendar ----------

[Area("Reservations")]
public sealed class AvailabilityController(ReservationsApiClient api, RatesApiClient rates, ReservationLookups lookups, WebSession session, TimeProvider clock) : Controller
{
    public const int MaxDays = 31;

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] AvailabilityPageQuery query, CancellationToken ct = default)
    {
        query.Days = Math.Clamp(query.Days, 7, MaxDays);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var result = await LoadAsync(query, query.From ?? today, ct);
        // The business date is only known from the answer; it can differ from the clock.
        if (query.From is null && result.BusinessDate != today) result = await LoadAsync(query, result.BusinessDate, ct);

        var channels = ResFormat.Pick(await lookups.ChannelsAsync(ct), query.ChannelId, "All channels");
        var types = ResFormat.Pick(await lookups.RoomTypesAsync(ct), query.RoomTypeId, "All room types");
        var plans = await lookups.RatePlansAsync(ct);
        Guid? planId = query.Rates == AvailabilityPageQuery.NoRates ? null : Guid.TryParse(query.Rates, out var id) ? id : plans.FirstOrDefault()?.Id;
        // Prices are an extra: without permission to read rates the calendar still shows the rooms.
        var calendar = planId is { } p ? await rates.CalendarAsync(p, result.From, result.To.DayNumber - result.From.DayNumber + 1, ct) : null;
        List<SelectListItem> planOptions = plans.Count == 0 ? [] :
            [new("No prices", AvailabilityPageQuery.NoRates, planId is null), .. ResFormat.Pick(plans, planId, null)];

        var model = AvailabilityViewModel.Create(result, calendar is { IsSuccess: true } ? calendar.Value : null, query, channels, types, planOptions,
            await session.HasPermissionAsync(Permissions.Reservations.Create), await session.HasPermissionAsync(Permissions.Reservations.Holds));
        return Request.IsAjax() ? PartialView("_Calendar", model) : View(model);
    }

    private async Task<AvailabilityResponse> LoadAsync(AvailabilityPageQuery query, DateOnly from, CancellationToken ct)
    {
        if (query.IsMonth) from = new DateOnly(from.Year, from.Month, 1);
        var to = query.IsMonth ? from.AddMonths(1).AddDays(-1) : from.AddDays(query.Days - 1);
        return (await api.AvailabilityAsync(new AvailabilityQuery { From = from, To = to, ChannelId = query.ChannelId, RoomTypeId = query.RoomTypeId }, ct)).Value;
    }
}

// ---------- Reservations ----------

[Area("Reservations")]
public sealed class ReservationsController(
    ReservationsApiClient api, GuestsApiClient guests, ReservationLookups lookups, WebSession session, TimeProvider clock, BillingApiClient billing,
    StayChangesApiClient stay) : Controller
{
    // ---------- List ----------

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] ReservationListQuery query, CancellationToken ct)
    {
        var page = (await api.ListAsync(query, ct)).Value;
        var list = Paged.Of(page, ReservationRowViewModel.From, query, new Dictionary<string, object?>
        {
            ["status"] = query.Status, ["arrivalFrom"] = Iso(query.ArrivalFrom), ["arrivalTo"] = Iso(query.ArrivalTo), ["bookedFrom"] = Iso(query.BookedFrom),
            ["bookedTo"] = Iso(query.BookedTo), ["sourceOfBusinessId"] = query.SourceOfBusinessId, ["businessSegmentId"] = query.BusinessSegmentId,
            ["channelId"] = query.ChannelId, ["groupId"] = query.GroupId, ["guestId"] = query.GuestId,
        });
        if (Request.IsAjax()) return PartialView("_List", new ReservationIndexViewModel(list, query.Status, null, null, null, null, [], [], [], [], query.GroupId, false));
        var model = new ReservationIndexViewModel(list, query.Status, query.ArrivalFrom, query.ArrivalTo, query.BookedFrom, query.BookedTo,
            ResFormat.Options(query.Status, "Any status"), ResFormat.Pick(await lookups.SourcesAsync(ct), query.SourceOfBusinessId, "Any source"),
            ResFormat.Pick(await lookups.SegmentsAsync(ct), query.BusinessSegmentId, "Any segment"),
            ResFormat.Pick(await lookups.ChannelsAsync(ct), query.ChannelId, "Any channel"), query.GroupId,
            await session.HasPermissionAsync(Permissions.Reservations.Create));
        return View(model);
    }

    private static string? Iso(DateOnly? d) => d is { } x ? ResFormat.Iso(x) : null;

    /// <summary>Select2 source for guest pickers (booker, hold, group organiser).</summary>
    [HttpGet]
    public async Task<IActionResult> GuestLookup(string? term, int page = 1, CancellationToken ct = default)
    {
        var result = (await guests.ListAsync(new GuestListQuery { Search = term, Page = page, PageSize = 20, IsActive = true, SortBy = "lastName" }, ct)).Value;
        return Json(new
        {
            results = result.Items.Select(g => new { id = g.Id, text = $"{g.LastName}, {g.FirstName}{(g.Email is null ? "" : $" · {g.Email}")}" }),
            pagination = new { more = result.Page < result.TotalPages },
        });
    }

    // ---------- Booking wizard: dates → room type and rate → guest, deposit and confirm ----------

    [HttpGet]
    public async Task<IActionResult> New([FromQuery] NewBookingQuery query, CancellationToken ct) => View(await WizardAsync(query, null, ct));

    [HttpPost]
    public async Task<IActionResult> New(BookingFormViewModel form, CancellationToken ct)
    {
        var query = new NewBookingQuery
        {
            Arrival = form.Arrival, Departure = form.Departure, Adults = form.Adults, Children = form.Children, Rooms = form.Rooms, ChannelId = form.ChannelId,
            GroupId = form.GroupId, HoldId = form.HoldId, WaitlistEntryId = form.WaitlistEntryId, RoomTypeId = form.RoomTypeId, RatePlanId = form.RatePlanId,
        };
        if (form.GuestId is null && (string.IsNullOrWhiteSpace(form.NewFirstName) || string.IsNullOrWhiteSpace(form.NewLastName)))
            ModelState.AddModelError(nameof(form.GuestId), "Choose a guest or enter a first and last name for a new one.");
        if (!ModelState.IsValid) return View(await WizardAsync(query, form, ct));

        var guestId = form.GuestId;
        if (guestId is null)
        {
            var created = await guests.CreateAsync(new GuestRequest
            {
                FirstName = form.NewFirstName!.Trim(), LastName = form.NewLastName!.Trim(), Email = BookingFormViewModel.Text(form.NewEmail),
                Phones = BookingFormViewModel.Text(form.NewPhone) is { } phone ? [new PhoneDto(PhoneType.Mobile, phone, true)] : [],
                NoContactDetails = BookingFormViewModel.Text(form.NewEmail) is null && BookingFormViewModel.Text(form.NewPhone) is null,
            }, ct);
            if (ModelState.TryAddFormErrors(created)) return View(await WizardAsync(query, form, ct));
            guestId = created.Value.Id;
            form.GuestId = guestId;
            form.GuestName = $"{form.NewLastName}, {form.NewFirstName}";
        }

        var result = await api.CreateAsync(form.ToRequest(guestId.Value, clock.GetUtcNow().UtcDateTime), ct);
        if (ModelState.TryAddFormErrors(result)) return View(await WizardAsync(query, form, ct));
        this.Flash($"Reservation {result.Value.ConfirmationNumber} booked ({ResFormat.Label(result.Value.Status)}, {ResFormat.Money(result.Value.Total, result.Value.CurrencyCode)}).");
        return RedirectToAction(nameof(Details), new { id = result.Value.Id });
    }

    private async Task<NewBookingViewModel> WizardAsync(NewBookingQuery q, BookingFormViewModel? posted, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var business = (await api.AvailabilityAsync(new AvailabilityQuery { From = today, To = today }, ct)).Value.BusinessDate;
        var channels = ResFormat.Pick(await lookups.ChannelsAsync(ct), q.ChannelId, "Direct / front desk");
        string? context = null;
        if (q.GroupId is { } g && await api.GroupAsync(g, ct) is { IsSuccess: true } group) context = $"Booking into group {group.Value.Code} · {group.Value.Name}";
        if (q.HoldId is not null) context = "Converting a hold: its rooms count as free for this booking.";
        if (q.WaitlistEntryId is not null) context = "Booking a waitlist request: it is marked as booked when you confirm.";

        IReadOnlyList<RoomOptionViewModel>? options = null;
        string? error = null;
        if (q.Arrival is { } a && q.Departure is { } d)
        {
            var search = await api.SearchAsync(new AvailabilitySearchRequest(a, d, Math.Max(1, q.Adults), Math.Max(0, q.Children), Math.Max(1, q.Rooms),
                q.ChannelId, q.GroupId), ct);
            if (search.IsSuccess)
                options = search.Value.Options.Select(o => new RoomOptionViewModel(o.RoomTypeId, o.RoomTypeCode, o.RoomTypeName, o.MaxOccupancy, o.FitsOccupancy,
                    o.Available, o.Rates.Select(RateOptionViewModel.From).ToList())).ToList();
            else if ((int)search.StatusCode is 400 or 422)
                error = search.Problem!.Errors?.Values.SelectMany(v => v).FirstOrDefault() ?? search.Problem.Message;
            else _ = search.Value;
        }

        var room = options?.FirstOrDefault(o => o.RoomTypeId == q.RoomTypeId);
        var rate = room?.Rates.FirstOrDefault(r => r.RatePlanId == q.RatePlanId);
        BookingFormViewModel? form = null;
        if (room is not null && rate is not null)
        {
            form = posted ?? new BookingFormViewModel
            {
                Arrival = q.Arrival!.Value, Departure = q.Departure!.Value, Adults = q.Adults, Children = q.Children, Rooms = q.Rooms, ChannelId = q.ChannelId,
                GroupId = q.GroupId, HoldId = q.HoldId, WaitlistEntryId = q.WaitlistEntryId, RoomTypeId = room.RoomTypeId, RatePlanId = rate.RatePlanId,
            };
            // The expected total always follows the quote just shown, so a changed price is visible before the guest agrees to it.
            form.ExpectedTotal = rate.Total * Math.Max(1, q.Rooms);
        }

        return new NewBookingViewModel(q, business, channels, options, room, rate, form, error,
            ResFormat.Pick(await lookups.SourcesAsync(ct), form?.SourceOfBusinessId), ResFormat.Pick(await lookups.SegmentsAsync(ct), form?.BusinessSegmentId),
            await session.HasPermissionAsync(Permissions.Reservations.Overbook), await session.HasPermissionAsync(Permissions.Rates.Override), context);
    }

    // ---------- Detail ----------

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, CancellationToken ct)
    {
        var r = (await api.GetAsync(id, ct)).Value;
        var model = ReservationDetailsViewModel.From(r, await session.HasPermissionAsync(Permissions.Reservations.Update),
            await session.HasPermissionAsync(Permissions.Reservations.Cancel), await session.HasPermissionAsync(Permissions.FrontDesk.NoShow));
        var canAssign = await session.HasPermissionAsync(Permissions.FrontDesk.RoomAssign) && r.Status == ReservationStatus.Confirmed;
        var canIn = await session.HasPermissionAsync(Permissions.FrontDesk.CheckIn) && r.Status == ReservationStatus.Confirmed;
        var canOut = await session.HasPermissionAsync(Permissions.FrontDesk.CheckOut) && r.Status == ReservationStatus.CheckedIn;
        var canUndo = r.Status == ReservationStatus.NoShow && await session.HasPermissionAsync(Permissions.FrontDesk.NoShow)
                      && await session.HasPermissionAsync(Permissions.Billing.FolioAdjust);
        if (canAssign || canIn || canOut || canUndo)
            model = model with
            {
                Desk = new FrontDesk.Models.ReservationDeskViewModel(canAssign, canIn, canOut, canUndo,
                    r.Rooms.Where(x => !x.IsCancelled).Select(x => new FrontDesk.Models.ReservationDeskLine(x.Id, x.LineNumber, x.AssignedRoomNumber)).ToList()),
            };
        model = model with { Stay = await StayController.PanelAsync(stay, session, r, ct) };
        if (!await session.HasPermissionAsync(Permissions.Billing.FolioRead)) return View(model);

        // Billing panel: deposits held against the booking and the stay's folios (Phase 5).
        var deposits = (await billing.DepositsAsync(id, ct)).Value;
        var folios = (await billing.FoliosAsync(new Pms.Contracts.Billing.FolioListQuery { ReservationId = id, PageSize = 20 }, ct)).Value.Items;
        var active = r.Status is ReservationStatus.Confirmed or ReservationStatus.OnHold or ReservationStatus.Tentative or ReservationStatus.CheckedIn;
        return View(model with
        {
            Billing = Billing.Models.ReservationBillingViewModel.From(deposits, folios, active, r.Status == ReservationStatus.CheckedIn,
                await Billing.Controllers.BillingWeb.RightsAsync(session)),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken ct)
    {
        var result = await api.ConfirmAsync(id, null, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 409 or 422) { this.Flash(result.Problem!.Message); return RedirectToAction(nameof(Details), new { id }); }
        _ = result.Value;
        this.Flash("Reservation confirmed.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpGet]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var quote = (await api.CancellationQuoteAsync(id, ct)).Value;
        var info = !quote.CanCancel ? quote.Reason
            : quote.IsFree ? "Cancelling now is free of charge."
            : $"Cancelling now costs {ResFormat.Money(quote.Penalty, quote.CurrencyCode)} under the booked cancellation terms (posted by Billing).";
        return PartialView("_ReasonForm", new ReasonFormViewModel
        {
            Id = id, Action = nameof(Cancel), Title = "Cancel reservation", Info = info, Button = "Cancel reservation", ButtonCss = "btn-danger",
        });
    }

    [HttpPost]
    public async Task<IActionResult> Cancel(Guid id, ReasonFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", model);
        var result = await api.CancelAsync(id, model.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", model);
        return this.ModalSaved(result.Value.Penalty > 0
            ? $"Reservation cancelled. Penalty {ResFormat.Money(result.Value.Penalty, result.Value.CurrencyCode)}."
            : "Reservation cancelled free of charge.");
    }

    [HttpGet]
    public IActionResult NoShow(Guid id) => PartialView("_ReasonForm", new ReasonFormViewModel
    {
        Id = id, Action = nameof(NoShow), Title = "Mark as no-show", Info = "The no-show penalty from the booked terms applies.",
        Button = "Mark as no-show", ButtonCss = "btn-danger", Reason = "Guest did not arrive",
    });

    [HttpPost]
    public async Task<IActionResult> NoShow(Guid id, ReasonFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", model);
        var result = await api.NoShowAsync(id, model.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", model);
        return this.ModalSaved("Marked as no-show.");
    }

    [HttpGet]
    public IActionResult Reinstate(Guid id) => PartialView("_ReasonForm", new ReasonFormViewModel
    {
        Id = id, Action = nameof(Reinstate), Title = "Reinstate reservation", Info = "The rooms must still be free. The stored prices are kept.",
        Button = "Reinstate",
    });

    [HttpPost]
    public async Task<IActionResult> Reinstate(Guid id, ReasonFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", model);
        var result = await api.ReinstateAsync(id, model.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", model);
        return this.ModalSaved("Reservation reinstated.");
    }

    // ---------- Modify ----------

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) =>
        View(await WithOptions(EditReservationViewModel.From((await api.GetAsync(id, ct)).Value), ct));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, EditReservationViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return View(await WithOptions(model, ct));
        var result = await api.UpdateAsync(id, model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return View(await WithOptions(model, ct));
        this.Flash("Reservation updated.");
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<EditReservationViewModel> WithOptions(EditReservationViewModel m, CancellationToken ct)
    {
        m.RoomTypes = await lookups.RoomTypesAsync(ct);
        m.RatePlans = await lookups.RatePlansAsync(ct);
        m.SourceOptions = ResFormat.Pick(await lookups.SourcesAsync(ct), m.SourceOfBusinessId);
        m.SegmentOptions = ResFormat.Pick(await lookups.SegmentsAsync(ct), m.BusinessSegmentId);
        m.ChannelOptions = ResFormat.Pick(await lookups.ChannelsAsync(ct), m.ChannelId, "Direct / front desk");
        m.CanOverbook = await session.HasPermissionAsync(Permissions.Reservations.Overbook);
        m.CanOverride = await session.HasPermissionAsync(Permissions.Rates.Override);
        return m;
    }
}

// ---------- Groups ----------

[Area("Reservations")]
public sealed class GroupsController(ReservationsApiClient api, ReservationLookups lookups, WebSession session) : Controller
{
    private const int MaxCsvBytes = 1024 * 1024;

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] GroupListQuery query, CancellationToken ct)
    {
        var page = (await api.GroupsAsync(query, ct)).Value;
        var model = new GroupIndexViewModel(Paged.Of(page, GroupRowViewModel.From, query, new Dictionary<string, object?> { ["status"] = query.Status }),
            query.Status, ResFormat.Options(query.Status, "Any status"), await session.HasPermissionAsync(Permissions.Reservations.Groups));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    [HttpGet] public async Task<IActionResult> Create(CancellationToken ct) => PartialView("_GroupForm", await WithOptions(new GroupFormViewModel(), ct));

    [HttpPost]
    public async Task<IActionResult> Create(GroupFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_GroupForm", await WithOptions(model, ct));
        var result = await api.CreateGroupAsync(model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_GroupForm", await WithOptions(model, ct));
        return this.ModalSaved($"Group {result.Value.Code} created. Open it to enter the room block.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) =>
        PartialView("_GroupForm", await WithOptions(GroupFormViewModel.From((await api.GroupAsync(id, ct)).Value), ct));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, GroupFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_GroupForm", await WithOptions(model, ct));
        var result = await api.UpdateGroupAsync(id, model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_GroupForm", await WithOptions(model, ct));
        return this.ModalSaved($"Group {model.Code} saved.");
    }

    private async Task<GroupFormViewModel> WithOptions(GroupFormViewModel m, CancellationToken ct)
    {
        m.RatePlanOptions = ResFormat.Pick(await lookups.RatePlansAsync(ct), m.RatePlanId == Guid.Empty ? null : m.RatePlanId, null);
        m.SourceOptions = ResFormat.Pick(await lookups.SourcesAsync(ct), m.SourceOfBusinessId);
        m.SegmentOptions = ResFormat.Pick(await lookups.SegmentsAsync(ct), m.BusinessSegmentId);
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, CancellationToken ct) => View(await DetailsAsync(id, null, [], ct));

    private async Task<GroupDetailsViewModel> DetailsAsync(Guid id, RoomingPreviewViewModel? preview, IReadOnlyList<string> committed, CancellationToken ct)
    {
        var groupTask = api.GroupAsync(id, ct);
        var pickupTask = api.PickupAsync(id, ct);
        var g = (await groupTask).Value;
        var p = (await pickupTask).Value;
        var dates = Enumerable.Range(0, g.Departure.DayNumber - g.Arrival.DayNumber).Select(g.Arrival.AddDays).ToList();
        // Every active room type gets a row, so a block can be started on a type that has none yet.
        var rows = p.RoomTypes.Select(r => new PickupRowViewModel(r.RoomTypeId, r.Code, r.Name, r.Blocked, r.Picked,
            dates.Select(d => r.Days.FirstOrDefault(x => x.Date == d) is { } c ? new PickupCellViewModel(d, c.Blocked, c.Picked) : new PickupCellViewModel(d, 0, 0)).ToList())).ToList();
        foreach (var t in await lookups.RoomTypesAsync(ct))
            if (rows.All(r => r.RoomTypeId != t.Id))
                rows.Add(new PickupRowViewModel(t.Id, t.Code, t.Label, 0, 0, dates.Select(d => new PickupCellViewModel(d, 0, 0)).ToList()));
        return new GroupDetailsViewModel(g.Id, g.Code, g.Name, g.Arrival, g.Departure, g.CutOffDate, g.Status, g.RatePlanCode, g.OrganiserName, g.CompanyName,
            g.MasterBilling, g.Notes, g.HoldsInventory, g.Reservations, p.Blocked, p.Picked, dates, rows, preview, committed,
            await session.HasPermissionAsync(Permissions.Reservations.Groups), await session.HasPermissionAsync(Permissions.Reservations.Create));
    }

    /// <summary>The block grid posts every cell; zero removes a cell. Raising a block is checked against availability by the API.</summary>
    [HttpPost]
    public async Task<IActionResult> Blocks(Guid id, List<GroupBlockCell> cells, CancellationToken ct)
    {
        var result = await api.SetBlocksAsync(id, new GroupBlocksRequest(cells.Where(c => c.Rooms >= 0).ToList()), ct);
        if (!result.IsSuccess && (int)result.StatusCode is 400 or 409 or 422)
            this.Flash($"Block not saved: {result.Problem!.Errors?.Values.SelectMany(v => v).FirstOrDefault() ?? result.Problem.Message}");
        else this.Flash($"Block saved: {result.Value.Blocked} room nights blocked, {result.Value.Picked} picked up.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [RequestSizeLimit(2 * MaxCsvBytes)]
    public async Task<IActionResult> RoomingList(Guid id, IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0 || file.Length > MaxCsvBytes)
        {
            this.Flash("Choose a CSV file of at most 1 MB.");
            return RedirectToAction(nameof(Details), new { id });
        }
        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        var result = await api.PreviewRoomingListAsync(id, bytes, file.FileName, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 400 or 422)
        {
            this.Flash($"Rooming list not read: {result.Problem!.Errors?.Values.SelectMany(v => v).FirstOrDefault() ?? result.Problem.Message}");
            return RedirectToAction(nameof(Details), new { id });
        }
        var p = result.Value;
        var preview = new RoomingPreviewViewModel(p.Rows, p.Valid, p.Invalid, p.CanCommit,
            p.Lines.Select(l => new RoomingRowViewModel(l.Line, $"{l.LastName}, {l.FirstName}", l.Email, l.RoomType,
                l.Arrival is { } a && l.Departure is { } d ? ResFormat.Stay(a, d) : "Group dates", l.Adults, l.Children, l.MatchedGuestName, l.Errors, l.Warnings)).ToList(),
            Path.GetFileName(file.FileName), Convert.ToBase64String(bytes));
        return View("Details", await DetailsAsync(id, preview, [], ct));
    }

    /// <summary>Imports the previewed file (posted back from the preview); all rows or none.</summary>
    [HttpPost]
    [RequestFormLimits(ValueLengthLimit = 3 * MaxCsvBytes)]
    public async Task<IActionResult> CommitRoomingList(Guid id, string content, string? fileName, CancellationToken ct)
    {
        byte[] bytes;
        try { bytes = Convert.FromBase64String(content ?? ""); }
        catch (FormatException) { bytes = []; }
        var result = await api.CommitRoomingListAsync(id, bytes, fileName ?? "rooming-list.csv", ct);
        if (!result.IsSuccess && (int)result.StatusCode is 400 or 409 or 422)
        {
            this.Flash($"Nothing imported: {result.Problem!.Errors?.Values.SelectMany(v => v).FirstOrDefault() ?? result.Problem.Message}");
            return RedirectToAction(nameof(Details), new { id });
        }
        var c = result.Value;
        this.Flash($"{c.Reservations} reservation(s) booked; {c.GuestsCreated} new guest(s), {c.GuestsMatched} matched by email.");
        return View("Details", await DetailsAsync(id, null, c.ConfirmationNumbers, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Release(Guid id, CancellationToken ct)
    {
        _ = (await api.ReleaseGroupAsync(id, ct)).Value;
        this.Flash("Unpicked rooms released to general inventory.");
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var result = await api.CancelGroupAsync(id, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 409 or 422) this.Flash(result.Problem!.Message);
        else { _ = result.Value; this.Flash("Group cancelled."); }
        return RedirectToAction(nameof(Details), new { id });
    }
}

// ---------- Holds ----------

[Area("Reservations")]
public sealed class HoldsController(ReservationsApiClient api, ReservationLookups lookups, WebSession session, TimeProvider clock) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] HoldListQuery query, CancellationToken ct)
    {
        query.Status ??= Request.Query.ContainsKey("status") ? null : HoldStatus.Active;
        var page = (await api.HoldsAsync(query, ct)).Value;
        var model = new HoldIndexViewModel(Paged.Of(page, HoldRowViewModel.From, query, new Dictionary<string, object?> { ["status"] = query.Status }),
            query.Status, ResFormat.Options(query.Status, "Any status"), await session.HasPermissionAsync(Permissions.Reservations.Holds),
            await session.HasPermissionAsync(Permissions.Reservations.Create));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Create(Guid? roomTypeId, DateOnly? arrival, DateOnly? departure, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var a = arrival ?? today;
        var d = departure > a ? departure.Value : a.AddDays(1);
        return PartialView("_HoldForm", await WithOptions(new HoldFormViewModel { RoomTypeId = roomTypeId ?? Guid.Empty, Arrival = a, Departure = d }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Create(HoldFormViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_HoldForm", await WithOptions(model, ct));
        var result = await api.CreateHoldAsync(new HoldRequest(model.RoomTypeId, model.Arrival, model.Departure, model.Rooms,
            clock.GetUtcNow().UtcDateTime.AddHours(model.Hours), model.Reason.Trim(), model.GuestId), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_HoldForm", await WithOptions(model, ct));
        return this.ModalSaved($"{model.Rooms} room(s) held for {model.Hours} hours.");
    }

    private async Task<HoldFormViewModel> WithOptions(HoldFormViewModel m, CancellationToken ct)
    {
        m.RoomTypeOptions = ResFormat.Pick(await lookups.RoomTypesAsync(ct), m.RoomTypeId == Guid.Empty ? null : m.RoomTypeId, null);
        return m;
    }

    [HttpGet]
    public IActionResult Release(Guid id) => PartialView("_ReasonForm", new ReasonFormViewModel
    {
        Id = id, Controller = "Holds", Action = nameof(Release), Title = "Release hold", Info = "The rooms go back to general availability at once.",
        Button = "Release", ButtonCss = "btn-danger", Reason = "No longer needed",
    });

    [HttpPost]
    public async Task<IActionResult> Release(Guid id, ReasonFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        model.Controller = "Holds";
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", model);
        var result = await api.ReleaseHoldAsync(id, model.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", model);
        return this.ModalSaved("Hold released.");
    }
}

// ---------- Waitlist and lost demand ----------

[Area("Reservations")]
public sealed class WaitlistController(ReservationsApiClient api, ReservationLookups lookups, WebSession session, TimeProvider clock) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] WaitlistListQuery query, CancellationToken ct)
    {
        var page = (await api.WaitlistAsync(query, ct)).Value;
        var model = new WaitlistIndexViewModel(Paged.Of(page, WaitlistRowViewModel.From, query, new Dictionary<string, object?> { ["status"] = query.Status }),
            query.Status, ResFormat.Options(query.Status, "Any status"), await session.HasPermissionAsync(Permissions.Reservations.Holds),
            await session.HasPermissionAsync(Permissions.Reservations.Create));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return PartialView("_WaitlistForm", await WithOptions(new WaitlistFormViewModel { Arrival = today, Departure = today.AddDays(1) }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Create(WaitlistFormViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_WaitlistForm", await WithOptions(model, ct));
        var result = await api.CreateWaitlistAsync(new WaitlistRequest(model.Arrival, model.Departure, model.RoomTypeId, model.Rooms, model.Adults, model.Children,
            model.ContactName.Trim(), null, BookingFormViewModel.Text(model.Phone), BookingFormViewModel.Text(model.Email), null, BookingFormViewModel.Text(model.Notes)), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_WaitlistForm", await WithOptions(model, ct));
        if (model.RecordDenial)
            _ = await api.RecordLostDemandAsync(new LostDemandRequest(LostDemandKind.Denial, LostDemandReason.NoAvailability, model.Arrival, model.Departure,
                model.Rooms, model.Adults, model.RoomTypeId, ContactName: model.ContactName.Trim(), Notes: "Put on the waitlist"), ct);
        return this.ModalSaved($"{model.ContactName} added to the waitlist.");
    }

    private async Task<WaitlistFormViewModel> WithOptions(WaitlistFormViewModel m, CancellationToken ct)
    {
        m.RoomTypeOptions = ResFormat.Pick(await lookups.RoomTypesAsync(ct), m.RoomTypeId == Guid.Empty ? null : m.RoomTypeId, null);
        return m;
    }

    [HttpPost]
    public async Task<IActionResult> Close(Guid id, CancellationToken ct)
    {
        _ = (await api.SetWaitlistStatusAsync(id, new WaitlistStatusRequest(WaitlistStatus.Cancelled), ct)).Value;
        this.Flash("Waitlist entry closed.");
        return RedirectToAction(nameof(Index));
    }

    // Lost demand (denials and regrets)

    [HttpGet]
    public async Task<IActionResult> LostDemand([FromQuery] LostDemandListQuery query, CancellationToken ct)
    {
        var page = (await api.LostDemandAsync(query, ct)).Value;
        var model = new LostDemandIndexViewModel(
            Paged.Of(page, LostDemandRowViewModel.From, query, new Dictionary<string, object?> { ["kind"] = query.Kind, ["reason"] = query.Reason }),
            query.Kind, query.Reason, ResFormat.Options(query.Kind, "Denials and regrets"), ResFormat.Options(query.Reason, "Any reason"),
            await session.HasPermissionAsync(Permissions.Reservations.Create));
        return Request.IsAjax() ? PartialView("_LostDemandList", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> RecordLostDemand(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return PartialView("_LostDemandForm", await WithOptions(new LostDemandFormViewModel { Arrival = today, Departure = today.AddDays(1) }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> RecordLostDemand(LostDemandFormViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_LostDemandForm", await WithOptions(model, ct));
        var result = await api.RecordLostDemandAsync(new LostDemandRequest(model.Kind, model.Reason, model.Arrival, model.Departure, model.Rooms, model.Adults,
            model.RoomTypeId, null, null, BookingFormViewModel.Text(model.ContactName), null, model.QuotedTotal, BookingFormViewModel.Text(model.Notes)), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_LostDemandForm", await WithOptions(model, ct));
        return this.ModalSaved($"{ResFormat.Label(model.Kind)} recorded.");
    }

    private async Task<LostDemandFormViewModel> WithOptions(LostDemandFormViewModel m, CancellationToken ct)
    {
        m.RoomTypeOptions = ResFormat.Pick(await lookups.RoomTypesAsync(ct), m.RoomTypeId, "Any");
        return m;
    }
}

// ---------- Channel allocations ----------

[Area("Reservations")]
public sealed class AllocationsController(ReservationsApiClient api, ReservationLookups lookups, WebSession session, TimeProvider clock) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(DateOnly? from, int days = 14, Guid? channelId = null, CancellationToken ct = default)
    {
        days = Math.Clamp(days, 7, 31);
        var start = from ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var grid = (await api.AllocationsAsync(new ChannelAllocationQuery { ChannelId = channelId, From = start, To = start.AddDays(days - 1) }, ct)).Value;
        var dates = Enumerable.Range(0, days).Select(start.AddDays).ToList();
        var rows = grid.Rows.Select(r => new AllocationRowViewModel($"{r.ChannelName} ({r.ChannelCode})", r.FreeSell, r.RoomTypeCode,
            dates.Select(d => r.Days.FirstOrDefault(x => x.Date == d) is { } c
                ? new AllocationCellViewModel(d, c.Allocated, c.Picked, c.Mode, c.SetsAside)
                : new AllocationCellViewModel(d, 0, 0, AllocationMode.Hard, false)).ToList())).ToList();
        return View(new AllocationsViewModel(start, days, channelId, ResFormat.Pick(await lookups.ChannelsAsync(ct), channelId, "All channels"), dates, rows,
            await session.HasPermissionAsync(Permissions.Reservations.ChannelAllocate)));
    }

    [HttpGet]
    public async Task<IActionResult> Set(Guid? channelId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        return PartialView("_AllocationForm", await WithOptions(new AllocationFormViewModel { ChannelId = channelId ?? Guid.Empty, From = today, To = today.AddDays(29) }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Set(AllocationFormViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_AllocationForm", await WithOptions(model, ct));
        var result = await api.SetAllocationsAsync(new SetChannelAllocationsRequest(model.ChannelId, model.RoomTypeId, model.From, model.To, model.Rooms, model.Mode,
            model.ReleaseDays, model.Weekdays.Count == 0 ? null : model.Weekdays), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_AllocationForm", await WithOptions(model, ct));
        return this.ModalSaved($"Allocation set on {result.Value.Changed} of {result.Value.Nights} night(s).");
    }

    private async Task<AllocationFormViewModel> WithOptions(AllocationFormViewModel m, CancellationToken ct)
    {
        m.ChannelOptions = ResFormat.Pick(await lookups.ChannelsAsync(ct), m.ChannelId == Guid.Empty ? null : m.ChannelId, null);
        m.RoomTypeOptions = ResFormat.Pick(await lookups.RoomTypesAsync(ct), m.RoomTypeId == Guid.Empty ? null : m.RoomTypeId, null);
        return m;
    }

    internal static string Day(DateOnly d) => d.ToString("ddd", CultureInfo.InvariantCulture)[..2];
}
