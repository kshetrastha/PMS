using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Billing;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Reservations;
using Pms.Contracts.Rooms;
using Pms.Contracts.StayView;

namespace Pms.Web.Areas.FrontDesk.Models;

// View models for Stay View. The grid is positioned in half days: a bar runs from the middle of the arrival day to the middle of the
// departure day, so a departure and an arrival fit in one room on one day.

/// <summary>What the signed-in user may do from Stay View (the API checks again).</summary>
public sealed record StayRights(bool Details, bool Create, bool Complimentary, bool Groups, bool Dates, bool Assign, bool Move, bool CheckIn, bool CheckOut,
    bool Cancel, bool Services, bool Payments, bool Block, bool Housekeeping, bool Override)
{
    public bool AnyNew => Create || Block;
    public bool CanChange(ReservationStatus s) => s == ReservationStatus.CheckedIn ? Dates || Move : s == ReservationStatus.Confirmed && (Dates || Assign);
}

internal static class StayFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static readonly ReservationStatus[] GridStatuses = [ReservationStatus.Confirmed, ReservationStatus.CheckedIn, ReservationStatus.CheckedOut];

    public static string Label(ReservationStatus s) => s switch
    {
        ReservationStatus.Confirmed => "Reserved", ReservationStatus.CheckedIn => "In house", ReservationStatus.CheckedOut => "Checked out",
        ReservationStatus.NoShow => "No-show", ReservationStatus.OnHold => "On hold", _ => s.ToString(),
    };
    public static string Css(ReservationStatus? s) => s switch
    {
        ReservationStatus.CheckedIn => "stay-in", ReservationStatus.CheckedOut => "stay-out", _ => "stay-reserved",
    };
    public static string Icon(ReservationStatus? s) => s switch
    {
        ReservationStatus.CheckedIn => "bi-key-fill", ReservationStatus.CheckedOut => "bi-box-arrow-right", _ => "bi-calendar-check",
    };
    public static string Badge(ReservationStatus s) => s switch
    {
        ReservationStatus.CheckedIn => "text-bg-success", ReservationStatus.Confirmed => "text-bg-primary",
        ReservationStatus.Cancelled or ReservationStatus.NoShow => "text-bg-danger", ReservationStatus.CheckedOut => "text-bg-secondary", _ => "text-bg-warning",
    };
    public static (string Css, string Icon) Cleaning(RoomCleaning c) => c switch
    {
        RoomCleaning.Dirty => ("stay-hk-dirty", "bi-exclamation-triangle-fill"), RoomCleaning.Cleaning => ("stay-hk-cleaning", "bi-brush"),
        RoomCleaning.Inspected => ("stay-hk-clean", "bi-check2-all"), _ => ("stay-hk-clean", "bi-check2"),
    };
    public static string Nights(DateOnly from, DateOnly to) { var n = to.DayNumber - from.DayNumber; return n == 1 ? "1 night" : $"{n} nights"; }
    public static string Guests(int adults, int children) => $"{adults} adult{(adults == 1 ? "" : "s")}{(children > 0 ? $", {children} child{(children == 1 ? "" : "ren")}" : "")}";
    public static string Dates(DateOnly from, DateOnly to) => $"{DeskFormat.Short(from)} – {DeskFormat.Date(to)}";
    public static string Signed(decimal v, string currency) => v == 0m ? "no change" : $"{(v > 0 ? "+" : "−")}{DeskFormat.Money(Math.Abs(v), currency)}";
    public static string Half(decimal v) => v.ToString("0.#", Inv);
    public static string Number(decimal v) => v.ToString("0.00", Inv);

    /// <summary>Rooms grouped by type. The value is the room id, or "type|room" for a new booking, where a type without a room is a choice too.</summary>
    public static List<SelectListItem> Rooms(StayViewResponse grid, string? selected, bool withType)
    {
        var items = new List<SelectListItem>();
        foreach (var t in grid.RoomTypes)
        {
            var group = new SelectListGroup { Name = $"{t.Name} ({t.Code})" };
            void Add(string text, string value) => items.Add(new SelectListItem(text, value, value == selected) { Group = group });
            if (withType) Add($"{t.Code}: assign a room later", $"{t.Id}|");
            foreach (var r in t.Rooms) Add($"Room {r.RoomNumber}{(r.Cleaning is RoomCleaning.Dirty or RoomCleaning.Cleaning ? " (not clean now)" : "")}", withType ? $"{t.Id}|{r.RoomId}" : r.RoomId.ToString());
        }
        return items;
    }
}

// ---------- Grid ----------

public sealed record StayDayViewModel(string Weekday, string Day, string Full, bool IsToday, bool IsWeekend);

/// <param name="Start">In days from the first column, in halves; so is <paramref name="End"/>.</param>
/// <param name="Label">One fact a line: read out by screen readers, and shown when the mouse is over the bar.</param>
/// <param name="Drag">What dragging may do: "move" (dates and room), "room" (in house: room and departure) or empty.</param>
public sealed record StayBarViewModel(bool IsBlock, Guid Id, Guid? LineId, string Title, string Css, string Icon, string Start, string End, bool OpenLeft, bool OpenRight,
    bool Dim, bool Due, bool Complimentary, bool Group, string Label, string Drag, string From, string To, string? Arrival, string? Departure, uint? Version, bool CanOpen);

public sealed record StayRowViewModel(Guid RoomId, string Number, int Floor, string Cleaning, string CleaningCss, string CleaningIcon, bool DoNotDisturb, IReadOnlyList<StayBarViewModel> Bars);

public sealed record StayTypeViewModel(Guid Id, string Code, string Name, IReadOnlyList<int> Available, IReadOnlyList<StayRowViewModel> Rooms);

public sealed class StayGridViewModel
{
    public static readonly int[] Ranges = [7, 15, 30];

    public required StayRights Rights { get; init; }
    public required StayViewQuery Filter { get; init; }
    public DateOnly From { get; init; }
    public DateOnly To { get; init; }
    public DateOnly Today { get; init; }
    public int Days { get; init; }
    public string FromIso => DeskFormat.Iso(From);
    public string ToIso => DeskFormat.Iso(To);
    public string RangeText => $"{DeskFormat.Short(From)} – {DeskFormat.Date(To.AddDays(-1))}";
    /// <summary>Column of today, or null when it is not on screen.</summary>
    public int? TodayColumn => Today >= From && Today < To ? Today.DayNumber - From.DayNumber : null;
    public int UnassignedCount { get; init; }
    public bool Filtered => Filter.RoomTypeId is not null || Filter.Floor is not null || Filter.Status is not null || Filter.SourceOfBusinessId is not null;
    public IReadOnlyList<StayDayViewModel> Columns { get; init; } = [];
    public IReadOnlyList<StayTypeViewModel> Types { get; init; } = [];
    public IReadOnlyList<SelectListItem> TypeOptions { get; init; } = [];
    public IReadOnlyList<SelectListItem> FloorOptions { get; init; } = [];
    public IReadOnlyList<SelectListItem> SourceOptions { get; init; } = [];
    public IReadOnlyList<SelectListItem> StatusOptions { get; init; } = [];

    /// <summary>Route values of this view with another start or length; the filters stay.</summary>
    public Dictionary<string, string> Route(DateOnly? from, int days)
    {
        var r = new Dictionary<string, string> { ["days"] = days.ToString(CultureInfo.InvariantCulture) };
        if (from is { } f) r["from"] = DeskFormat.Iso(f);
        if (Filter.RoomTypeId is { } t) r["roomTypeId"] = t.ToString();
        if (Filter.Floor is { } fl) r["floor"] = fl.ToString(CultureInfo.InvariantCulture);
        if (Filter.Status is { } s) r["status"] = s.ToString();
        if (Filter.SourceOfBusinessId is { } b) r["sourceOfBusinessId"] = b.ToString();
        return r;
    }

    public static StayGridViewModel Create(StayViewResponse g, StayViewQuery q, StayRights rights)
    {
        var days = g.To.DayNumber - g.From.DayNumber;
        return new StayGridViewModel
        {
            Rights = rights, Filter = q, From = g.From, To = g.To, Today = g.BusinessDate, Days = days, UnassignedCount = g.UnassignedCount,
            Columns = Enumerable.Range(0, days).Select(i => g.From.AddDays(i)).Select(d => new StayDayViewModel(d.ToString("ddd", CultureInfo.InvariantCulture),
                DeskFormat.Short(d), DeskFormat.Date(d), d == g.BusinessDate, d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)).ToList(),
            Types = g.RoomTypes.Select(t => new StayTypeViewModel(t.Id, t.Code, t.Name, t.Available, t.Rooms.Select(r =>
            {
                var (css, icon) = StayFormat.Cleaning(r.Cleaning);
                return new StayRowViewModel(r.RoomId, r.RoomNumber, r.Floor, r.Cleaning.ToString(), css, icon, r.DoNotDisturb,
                    r.Bars.Select(b => Bar(b, g, days, rights)).ToList());
            }).ToList())).ToList(),
            TypeOptions = g.AllRoomTypes.Select(o => new SelectListItem(o.Name, o.Id.ToString(), o.Id == q.RoomTypeId)).ToList(),
            FloorOptions = g.Floors.Select(f => new SelectListItem($"Floor {f}", f.ToString(CultureInfo.InvariantCulture), f == q.Floor)).ToList(),
            SourceOptions = g.Sources.Select(o => new SelectListItem(o.Name, o.Id.ToString(), o.Id == q.SourceOfBusinessId)).ToList(),
            StatusOptions = StayFormat.GridStatuses.Select(s => new SelectListItem(StayFormat.Label(s), s.ToString(), s == q.Status)).ToList(),
        };
    }

    private static StayBarViewModel Bar(StayBarDto b, StayViewResponse g, int days, StayRights rights)
    {
        var start = b.From.DayNumber - g.From.DayNumber + 0.5m;
        var end = b.To.DayNumber - g.From.DayNumber + 0.5m;
        var block = b.Kind == StayBarKind.Block;
        var lines = new List<string> { block ? $"Out of order: {b.Title}" : b.Title };
        if (block) lines.Add($"{DeskFormat.Date(b.From)} to {DeskFormat.Date(b.To.AddDays(-1))}");
        else
        {
            lines.Add($"{StayFormat.Label(b.Status!.Value)}{(b.Overdue ? ", departure overdue" : "")}{(b.IsCurrent ? "" : ", moved to another room")}");
            lines.Add($"{StayFormat.Dates(b.Arrival!.Value, b.Departure!.Value)}, {StayFormat.Nights(b.Arrival.Value, b.Departure.Value)}");
            lines.Add(StayFormat.Guests(b.Adults, b.Children) + (b.Complimentary ? ", complimentary" : "") + (b.GroupCode is null ? "" : $", group {b.GroupCode}"));
            if (g.ShowsMoney)
            {
                lines.Add($"Source: {b.Source ?? "not set"}");
                if (b.Balance is { } due) lines.Add(due > 0m ? $"Balance due: {DeskFormat.Money(due, g.CurrencyCode)}" : due < 0m ? $"In credit: {DeskFormat.Money(-due, g.CurrencyCode)}" : "Paid");
                if (b.ConfirmationNumber is not null) lines.Add(b.ConfirmationNumber);
            }
        }
        var drag = block || !b.IsCurrent || b.LineId is null || !rights.Details || b.Status is not { } st || !rights.CanChange(st) ? ""
            : st == ReservationStatus.CheckedIn ? "room" : "move";
        return new StayBarViewModel(block, b.Id, b.LineId, b.Title, (block ? "stay-block" : StayFormat.Css(b.Status)) + (b.Overdue ? " stay-overdue" : ""),
            block ? "bi-slash-circle" : StayFormat.Icon(b.Status), StayFormat.Half(Math.Max(0m, start)), StayFormat.Half(Math.Min(days, end)), start < 0m, end > days,
            !b.Matches, b.Balance > 0m, b.Complimentary, b.GroupCode is not null, string.Join('\n', lines), drag,
            DeskFormat.Iso(b.From), DeskFormat.Iso(b.To), b.Arrival is { } a ? DeskFormat.Iso(a) : null, b.Departure is { } d ? DeskFormat.Iso(d) : null, b.Version,
            block ? rights.Block : rights.Details);
    }
}

public sealed record UnassignedRowViewModel(Guid Id, Guid LineId, string Number, string Guest, string Type, string Dates, string Nights, string Guests, string Arrival, string Departure, uint Version);
public sealed record UnassignedViewModel(int Total, IReadOnlyList<UnassignedRowViewModel> Rows, bool CanAssign);

public sealed record StaySearchRowViewModel(Guid Id, string Number, string Guest, string? Phone, string Dates, string Status, string Badge, string? Rooms, string GoTo);

// ---------- Panel ----------

public sealed record StayPanelRoomViewModel(Guid LineId, string Type, string? Room, string Guests, string Rate, string Total);
public sealed record StayLedgerViewModel(string Date, string Description, string Amount, string? Reference);

public sealed record StayBookingPanelViewModel(Guid Id, string Number, ReservationStatus Status, string Guest, Guid GuestId, string? Phone, string? Email, string? Company, string? Group,
    string Dates, string Nights, string? Source, string? Notes, string Guarantee, IReadOnlyList<StayPanelRoomViewModel> Rooms, string RoomTotal, bool RoomOnMaster,
    string ServiceTotal, string PaymentTotal, string Balance, bool Due, bool Credit, IReadOnlyList<StayLedgerViewModel> Services, IReadOnlyList<StayLedgerViewModel> Payments,
    Guid? FolioId, bool ArrivalToday, bool Editable, uint Version, StayRights Rights)
{
    public bool Reserved => Status == ReservationStatus.Confirmed;
    public bool InHouse => Status == ReservationStatus.CheckedIn;
    public bool Open => Reserved || InHouse;

    public static StayBookingPanelViewModel From(StayDetailResponse d, StayRights rights)
    {
        var (r, m) = (d.Reservation, d.Money);
        string M(decimal v) => DeskFormat.Money(v, m.CurrencyCode);
        StayLedgerViewModel L(StayLedgerLine l) => new(DeskFormat.Short(l.Date), l.Description, M(l.Amount), l.Reference);
        return new StayBookingPanelViewModel(r.Id, r.ConfirmationNumber, r.Status, r.BookerName, r.BookerGuestId, d.GuestPhone, d.GuestEmail, r.CompanyName, r.GroupCode,
            StayFormat.Dates(r.Arrival, r.Departure), StayFormat.Nights(r.Arrival, r.Departure), r.Source, r.SpecialRequests, r.Guarantee.ToString(),
            r.Rooms.Where(x => !x.IsCancelled).Select(x => new StayPanelRoomViewModel(x.Id, x.RoomTypeName, x.AssignedRoomNumber,
                StayFormat.Guests(x.Adults, x.Children), x.RatePlanCode, M(x.Total))).ToList(),
            M(m.RoomTotal), m.RoomOnMaster, M(m.Services), M(m.Payments), M(Math.Abs(m.Balance)), m.Balance > 0m, m.Balance < 0m,
            d.Services.Select(L).ToList(), d.Payments.Select(L).ToList(), d.OpenFolioIds.Count > 0 ? d.OpenFolioIds[0] : null,
            r.Arrival <= d.BusinessDate, r.IsModifiable, r.Version, rights);
    }
}

public sealed record StayBlockViewModel(Guid RoomId, Guid PeriodId, string Room, string Reason, string Dates, string? By, bool CanRelease);

// ---------- Forms ----------

public sealed record StayPreviewViewModel(string OldDates, string NewDates, string OldRoom, string NewRoom, string OldTotal, string NewTotal, string Difference, decimal Change, IReadOnlyList<string> Warnings)
{
    public static StayPreviewViewModel From(StayChangeResult r) => new(StayFormat.Dates(r.OldArrival, r.OldDeparture), StayFormat.Dates(r.NewArrival, r.NewDeparture),
        r.OldRoom is null ? $"none ({r.OldRoomType})" : $"{r.OldRoom} ({r.OldRoomType})", r.NewRoom is null ? $"none ({r.NewRoomType})" : $"{r.NewRoom} ({r.NewRoomType})",
        DeskFormat.Money(r.OldTotal, r.CurrencyCode), DeskFormat.Money(r.NewTotal, r.CurrencyCode), StayFormat.Signed(r.Difference, r.CurrencyCode), r.Difference, r.Warnings);
}

/// <summary>Dates and room of one stay. First the price is checked, then the same form confirms it; a drag opens it with the price already checked.</summary>
public sealed class StayChangeViewModel
{
    public Guid Id { get; set; }
    public Guid LineId { get; set; }
    public uint Version { get; set; }
    [Required, DataType(DataType.Date)] public DateOnly? Arrival { get; set; }
    [Required, DataType(DataType.Date)] public DateOnly? Departure { get; set; }
    [Display(Name = "Room")] public Guid? RoomId { get; set; }
    [Display(Name = "If the room type changes")] public MoveRateOption Rate { get; set; } = MoveRateOption.Reprice;
    [StringLength(500), Display(Name = "Reason (optional)")] public string? Reason { get; set; }
    public decimal? ExpectedTotal { get; set; }
    /// <summary>True when the price on show belongs to the values on show; stay-view.js clears it when a field changes.</summary>
    public bool Confirm { get; set; }

    public string Title { get; set; } = "";
    public bool InHouse { get; set; }
    public bool DatesAllowed { get; set; }
    public bool RoomAllowed { get; set; }
    public int RoomCount { get; set; } = 1;
    public List<SelectListItem> Rooms { get; set; } = [];
    public StayPreviewViewModel? Preview { get; set; }

    public StayChangeRequest ToRequest() => new(LineId, Arrival!.Value, Departure!.Value, RoomId, Version, Rate, string.IsNullOrWhiteSpace(Reason) ? null : Reason.Trim(), Confirm ? ExpectedTotal : null);
}

public sealed class StayRoomInput
{
    /// <summary>"type|room"; the room part may be empty.</summary>
    [Required(ErrorMessage = "Choose a room or a room type.")] public string? Room { get; set; }
    [Range(1, 20)] public int Adults { get; set; } = 1;
    [Range(0, 20)] public int Children { get; set; }

    public StayRoomRequest? ToRequest()
    {
        var p = (Room ?? "").Split('|');
        return Guid.TryParse(p[0], out var type) ? new StayRoomRequest(type, p.Length > 1 && Guid.TryParse(p[1], out var room) ? room : null, Adults, Children) : null;
    }
}

public sealed class StayBookingViewModel
{
    public StayBookingKind Kind { get; set; }
    [Required, DataType(DataType.Date)] public DateOnly? Arrival { get; set; }
    [Required, DataType(DataType.Date)] public DateOnly? Departure { get; set; }
    public List<StayRoomInput> Rooms { get; set; } = [];

    [Display(Name = "Returning guest")] public Guid? GuestId { get; set; }
    public string? GuestText { get; set; }
    [StringLength(100), Display(Name = "First name")] public string? FirstName { get; set; }
    [StringLength(100), Display(Name = "Last name")] public string? LastName { get; set; }
    [StringLength(256), EmailAddress] public string? Email { get; set; }
    [StringLength(40)] public string? Phone { get; set; }
    [Display(Name = "Nationality")] public string? Nationality { get; set; }

    [Display(Name = "ID type")] public Pms.Contracts.Guests.IdentityDocumentType DocumentType { get; set; }
    [Display(Name = "Issuing country")] public string? DocumentCountry { get; set; }
    [StringLength(40), Display(Name = "ID number")] public string? DocumentNumber { get; set; }
    [DataType(DataType.Date), Display(Name = "ID expiry date")] public DateOnly? DocumentExpiry { get; set; }
    [Display(Name = "ID photo (JPEG, PNG or PDF, up to 5 MB)")] public IFormFile? DocumentImage { get; set; }

    public Guid? RatePlanId { get; set; }
    public decimal? ExpectedTotal { get; set; }
    [Display(Name = "Source")] public Guid? SourceId { get; set; }
    [Display(Name = "Guarantee")] public GuaranteeType Guarantee { get; set; } = GuaranteeType.CardOnFile;
    [StringLength(2000)] public string? Notes { get; set; }
    [StringLength(100), Display(Name = "Group name")] public string? GroupName { get; set; }

    public StayRights? Rights { get; set; }
    public bool CanReadGuests { get; set; }
    public bool CanAddDocument { get; set; }
    public List<SelectListItem> RoomOptions { get; set; } = [];
    public List<SelectListItem> SourceOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> GuaranteeOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> CountryOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> DocumentTypeOptions { get; set; } = [];
    public StayRatesViewModel Rates { get; set; } = new([], null, null);

    public List<StayRoomRequest> RoomRequests() => Rooms.Select(r => r.ToRequest()).OfType<StayRoomRequest>().ToList();
    public string Heading => Kind switch { StayBookingKind.Group => "New group booking", StayBookingKind.Complimentary => "New complimentary room", _ => "New reservation" };
    /// <summary>One room and its dates, to keep when another kind of booking is chosen.</summary>
    public Guid? FirstRoomId => Rooms.Count > 0 ? Rooms[0].ToRequest()?.RoomId : null;
}

public sealed record StayRateViewModel(Guid Id, string Name, string Code, string Total, string TotalValue, string? Problem);
public sealed record StayRatesViewModel(IReadOnlyList<StayRateViewModel> Rates, Guid? Selected, string? Message)
{
    public static StayRatesViewModel From(IEnumerable<StayRateOption> rates, Guid? selected)
    {
        var list = rates.OrderBy(r => r.Problem is not null).ThenByDescending(r => r.IsStandard).ThenBy(r => r.Total)
            .Select(r => new StayRateViewModel(r.RatePlanId, r.Name, r.Code, DeskFormat.Money(r.Total, r.CurrencyCode), StayFormat.Number(r.Total), r.Problem)).ToList();
        var pick = list.FirstOrDefault(r => r.Id == selected && r.Problem is null) ?? list.FirstOrDefault(r => r.Problem is null);
        return new StayRatesViewModel(list, pick?.Id, list.Count == 0 ? "No rate plan sells this room type." : null);
    }
}

public sealed class StayBlockFormViewModel
{
    [Required(ErrorMessage = "Choose a room."), Display(Name = "Room")] public Guid? RoomId { get; set; }
    [Required, DataType(DataType.Date), Display(Name = "First day")] public DateOnly? StartDate { get; set; }
    [Required, DataType(DataType.Date), Display(Name = "Last day")] public DateOnly? EndDate { get; set; }
    [Required, StringLength(500)] public string Reason { get; set; } = "";
    public StayRights? Rights { get; set; }
    public List<SelectListItem> Rooms { get; set; } = [];
}

public sealed class StayServiceViewModel
{
    public Guid Id { get; set; }
    [Required(ErrorMessage = "Choose a service."), Display(Name = "Service")] public Guid? TransactionCodeId { get; set; }
    [Range(0.01, 1000)] public decimal Quantity { get; set; } = 1m;
    [Required, Range(0.01, 10_000_000), Display(Name = "Unit price")] public decimal? UnitPrice { get; set; }
    [StringLength(200), Display(Name = "Description (optional)")] public string? Description { get; set; }
    public List<SelectListItem> Codes { get; set; } = [];
}

public sealed class StayPaymentViewModel
{
    public Guid Id { get; set; }
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash;
    [Required, Range(0.01, 10_000_000)] public decimal? Amount { get; set; }
    [StringLength(100), Display(Name = "Reference (optional)")] public string? Reference { get; set; }
    [StringLength(128), Display(Name = "Card token")] public string? CardToken { get; set; }
    public string Balance { get; set; } = "";
    public bool Deposit { get; set; }
    public List<SelectListItem> Methods { get; set; } = [];
}

public sealed class StayReasonViewModel
{
    public Guid Id { get; set; }
    [Required, StringLength(500)] public string Reason { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Penalty { get; set; }
    public string? Blocked { get; set; }
}

public sealed record StayCheckViewModel(string Title, bool Passed, string? Message);

public sealed class StayCheckInViewModel
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public List<StayCheckViewModel> Checks { get; set; } = [];
    public string? Fee { get; set; }
    /// <summary>Only the room is not ready, and this user may overrule that.</summary>
    public bool NeedsForce { get; set; }
    /// <summary>Something must be entered (documents, a room, a deposit): the full check-in page does that.</summary>
    public bool NeedsFullPage { get; set; }
    [Display(Name = "Check in anyway. Reason")] [StringLength(500)] public string? ForceReason { get; set; }
}

public sealed class StayCheckOutViewModel
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public bool Early { get; set; }
    public bool MayOverride { get; set; }
    public string? Fee { get; set; }
    public string? Credit { get; set; }
    public string ToPay { get; set; } = "";
    /// <summary>What the user saw; another amount at saving time is shown first.</summary>
    public decimal Due { get; set; }
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash;
    [StringLength(128), Display(Name = "Card token")] public string? CardToken { get; set; }
    [StringLength(500), Display(Name = "Reason for leaving early")] public string? EarlyDepartureReason { get; set; }
    /// <summary>"pay" or "leave".</summary>
    public string Settle { get; set; } = "pay";
    [StringLength(500), Display(Name = "Why the guest leaves with a balance due")] public string? BalanceOverrideReason { get; set; }
    public List<SelectListItem> Methods { get; set; } = [];
}

public sealed class StayRoomStateViewModel
{
    public Guid RoomId { get; set; }
    public string Room { get; set; } = "";
    public HousekeepingState State { get; set; }
}
