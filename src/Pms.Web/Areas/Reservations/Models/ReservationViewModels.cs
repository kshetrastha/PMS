using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Common;
using Pms.Contracts.Reservations;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Reservations.Models;

// View models for the Reservations area. Contracts DTOs never reach a view; DataAnnotations are client hints only (the API validates).

internal static class Paged
{
    public static PagedViewModel<TRow> Of<TItem, TRow>(PagedResponse<TItem> page, Func<TItem, TRow> map, ListQuery query, IDictionary<string, object?> filters) =>
        new(new PagedResponse<TRow>(page.Items.Select(map).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages), query, filters);
}

public static class ResFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string Money(decimal amount, string currency) => $"{currency} {amount.ToString("#,##0.00", Inv)}";
    public static string Date(DateOnly d) => d.ToString("d MMM yyyy", Inv);
    public static string Short(DateOnly d) => d.ToString("ddd d MMM", Inv);
    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", Inv);
    public static string Stay(DateOnly a, DateOnly d) => $"{Date(a)} – {Date(d)} ({d.DayNumber - a.DayNumber} n)";

    public static string Label(Enum value) => value switch
    {
        ReservationStatus.OnHold => "On hold",
        ReservationStatus.CheckedIn => "Checked in",
        ReservationStatus.CheckedOut => "Checked out",
        ReservationStatus.NoShow => "No-show",
        GuaranteeType.CardOnFile => "Card on file",
        GuaranteeType.TravelAgent => "Travel agent",
        LostDemandReason.NoAvailability => "No availability",
        LostDemandReason.RoomType => "Room type",
        _ => value.ToString(),
    };

    public static string Badge(ReservationStatus s) => s switch
    {
        ReservationStatus.Confirmed => "text-bg-success",
        ReservationStatus.Tentative or ReservationStatus.OnHold => "text-bg-warning",
        ReservationStatus.CheckedIn => "text-bg-primary",
        ReservationStatus.CheckedOut => "text-bg-secondary",
        _ => "text-bg-danger",
    };

    public static string Badge(Enum s) => s.ToString() switch
    {
        "Active" or "Waiting" => "text-bg-primary",
        "Available" => "text-bg-success",
        "Converted" or "Booked" => "text-bg-success",
        _ => "text-bg-secondary",
    };

    public static IReadOnlyList<SelectListItem> Options<T>(T? selected, string? any = null, params T[] only) where T : struct, Enum
    {
        var values = only.Length > 0 ? only : Enum.GetValues<T>();
        var list = new List<SelectListItem>();
        if (any is not null) list.Add(new SelectListItem(any, "", selected is null));
        list.AddRange(values.Select(v => new SelectListItem(Label(v), v.ToString(), selected is { } s && s.Equals(v))));
        return list;
    }

    public static IReadOnlyList<SelectListItem> Pick(IEnumerable<LookupOption> options, Guid? selected, string? any = "—") =>
    [
        .. any is null ? [] : new[] { new SelectListItem(any, "", selected is null) },
        .. options.Select(o => new SelectListItem(o.Label, o.Id.ToString(), o.Id == selected)),
    ];
}

/// <summary>An id and a label for a select list (room types, rate plans, channels, sources, segments).</summary>
public sealed record LookupOption(Guid Id, string Code, string Label);

// ---------- Availability calendar ----------

public sealed record AvailabilityCellViewModel(DateOnly Date, int Available, int Sellable, int Sold, int Held, int Blocked, int Allocated, int OutOfOrder)
{
    public string Css => Sellable < 0 ? "table-danger" : Sellable == 0 ? "table-warning" : "";
    public string Tooltip => $"Sold {Sold} · held {Held} · group blocks {Blocked} · allocations {Allocated} · out of order {OutOfOrder}";
}

public sealed record AvailabilityRowViewModel(Guid RoomTypeId, string Code, string Name, int Physical, IReadOnlyList<AvailabilityCellViewModel> Cells);

public sealed record AvailabilityViewModel(
    DateOnly From, int Days, DateOnly BusinessDate, Guid? ChannelId, IReadOnlyList<SelectListItem> ChannelOptions, IReadOnlyList<DateOnly> Dates,
    IReadOnlyList<AvailabilityRowViewModel> Rows, IReadOnlyList<decimal> Occupancy, bool CanCreate)
{
    public static AvailabilityViewModel Create(AvailabilityResponse r, int days, Guid? channelId, IReadOnlyList<SelectListItem> channels, bool canCreate)
    {
        var dates = Enumerable.Range(0, r.To.DayNumber - r.From.DayNumber + 1).Select(r.From.AddDays).ToList();
        return new AvailabilityViewModel(r.From, days, r.BusinessDate, channelId, channels, dates,
            r.RoomTypes.Select(t => new AvailabilityRowViewModel(t.RoomTypeId, t.Code, t.Name, t.Physical,
                t.Days.Select(d => new AvailabilityCellViewModel(d.Date, d.Available, d.Sellable, d.Sold, d.Held, d.Blocked, d.Allocated, d.OutOfOrder)).ToList())).ToList(),
            dates.Select(d => r.Occupancy.GetValueOrDefault(d)).ToList(), canCreate);
    }
}

// ---------- Reservation list ----------

public sealed record ReservationRowViewModel(Guid Id, string Number, Guid BookerId, string Booker, DateOnly Arrival, DateOnly Departure, int Nights, int Rooms,
    string RoomTypes, ReservationStatus Status, string? Source, string? Segment, string? Channel, string? GroupCode, string Total, DateOnly BookedOn)
{
    public static ReservationRowViewModel From(ReservationListItem r) => new(r.Id, r.ConfirmationNumber, r.BookerGuestId, r.BookerName, r.Arrival, r.Departure,
        r.Nights, r.Rooms, r.RoomTypes, r.Status, r.Source, r.Segment, r.Channel, r.GroupCode, ResFormat.Money(r.Total, r.CurrencyCode), r.BookedOn);
}

public sealed record ReservationIndexViewModel(
    PagedViewModel<ReservationRowViewModel> List, ReservationStatus? Status, DateOnly? ArrivalFrom, DateOnly? ArrivalTo, DateOnly? BookedFrom, DateOnly? BookedTo,
    IReadOnlyList<SelectListItem> StatusOptions, IReadOnlyList<SelectListItem> SourceOptions, IReadOnlyList<SelectListItem> SegmentOptions,
    IReadOnlyList<SelectListItem> ChannelOptions, Guid? GroupId, bool CanCreate);

// ---------- Booking wizard ----------

/// <summary>The wizard's state; everything travels in the query string so each step is a plain GET.</summary>
public sealed class NewBookingQuery
{
    public DateOnly? Arrival { get; set; }
    public DateOnly? Departure { get; set; }
    public int Adults { get; set; } = 2;
    public int Children { get; set; }
    public int Rooms { get; set; } = 1;
    public Guid? ChannelId { get; set; }
    public Guid? GroupId { get; set; }
    public Guid? HoldId { get; set; }
    public Guid? WaitlistEntryId { get; set; }
    public Guid? RoomTypeId { get; set; }
    public Guid? RatePlanId { get; set; }

    public object Route(Guid? roomTypeId = null, Guid? ratePlanId = null) => new
    {
        arrival = Arrival is { } a ? ResFormat.Iso(a) : null, departure = Departure is { } d ? ResFormat.Iso(d) : null,
        adults = Adults, children = Children, rooms = Rooms, channelId = ChannelId, groupId = GroupId, holdId = HoldId,
        waitlistEntryId = WaitlistEntryId, roomTypeId, ratePlanId,
    };
}

public sealed record RateOptionViewModel(Guid RatePlanId, string Code, string Name, decimal Total, string TotalText, string AverageText, bool Sellable,
    IReadOnlyList<string> Violations, string? Deposit, string? Cancellation)
{
    public static RateOptionViewModel From(RateOptionDto r) => new(r.RatePlanId, r.RatePlanCode, r.RatePlanName, r.Total, ResFormat.Money(r.Total, r.CurrencyCode),
        ResFormat.Money(r.AveragePerNight, r.CurrencyCode), r.Sellable, r.Violations,
        r.Deposit is { } d ? $"{ResFormat.Money(d.Amount, r.CurrencyCode)} due {ResFormat.Date(d.DueDate)} ({d.PolicyName})" : null,
        r.Cancellation is { } c ? $"{c.PolicyName}: free until {c.FreeUntilLocal:d MMM yyyy HH:mm}, then {ResFormat.Money(c.Penalty, r.CurrencyCode)}" : null);
}

public sealed record RoomOptionViewModel(Guid RoomTypeId, string Code, string Name, int MaxOccupancy, bool FitsOccupancy, int Available,
    IReadOnlyList<RateOptionViewModel> Rates);

public sealed class BookingFormViewModel
{
    // The chosen stay (hidden fields carried from step 2).
    public DateOnly Arrival { get; set; }
    public DateOnly Departure { get; set; }
    public int Adults { get; set; } = 2;
    public int Children { get; set; }
    public int Rooms { get; set; } = 1;
    public Guid? ChannelId { get; set; }
    public Guid? GroupId { get; set; }
    public Guid? HoldId { get; set; }
    public Guid? WaitlistEntryId { get; set; }
    public Guid RoomTypeId { get; set; }
    public Guid RatePlanId { get; set; }
    /// <summary>The total shown to the guest; the API refuses with price_changed if the quote moved since.</summary>
    public decimal ExpectedTotal { get; set; }

    // Guest: pick an existing profile or create one on the fly.
    [Display(Name = "Guest")] public Guid? GuestId { get; set; }
    public string? GuestName { get; set; }
    [Display(Name = "First name"), StringLength(100)] public string? NewFirstName { get; set; }
    [Display(Name = "Last name"), StringLength(100)] public string? NewLastName { get; set; }
    [Display(Name = "Email"), EmailAddress, StringLength(256)] public string? NewEmail { get; set; }
    [Display(Name = "Phone"), StringLength(32)] public string? NewPhone { get; set; }

    // Deposit, guarantee and booking details.
    public ReservationStatus Status { get; set; } = ReservationStatus.Confirmed;
    [Display(Name = "Option (hours)"), Range(1, 336)] public int OptionHours { get; set; } = 48;
    public GuaranteeType Guarantee { get; set; } = GuaranteeType.CardOnFile;
    [Display(Name = "Source of business")] public Guid? SourceOfBusinessId { get; set; }
    [Display(Name = "Business segment")] public Guid? BusinessSegmentId { get; set; }
    [Display(Name = "ETA")] public TimeOnly? Eta { get; set; }
    [Display(Name = "Special requests"), StringLength(2000)] public string? SpecialRequests { get; set; }
    [Display(Name = "External reference"), StringLength(64)] public string? ExternalReference { get; set; }
    [Display(Name = "Overbook reason"), StringLength(500)] public string? OverbookReason { get; set; }
    [Display(Name = "Restriction override reason"), StringLength(500)] public string? RestrictionOverrideReason { get; set; }

    public CreateReservationRequest ToRequest(Guid guestId, DateTime nowUtc) => new()
    {
        BookerGuestId = guestId, Arrival = Arrival, Departure = Departure,
        Rooms = Enumerable.Range(0, Math.Max(1, Rooms)).Select(_ => new ReservationRoomRequest(null, RoomTypeId, RatePlanId, Adults, Children)).ToList(),
        ChannelId = ChannelId, GroupId = GroupId, HoldId = HoldId, WaitlistEntryId = WaitlistEntryId,
        SourceOfBusinessId = SourceOfBusinessId, BusinessSegmentId = BusinessSegmentId, Eta = Eta, SpecialRequests = Text(SpecialRequests),
        Guarantee = Guarantee, ExternalReference = Text(ExternalReference), OverbookReason = Text(OverbookReason),
        RestrictionOverrideReason = Text(RestrictionOverrideReason), ExpectedTotal = ExpectedTotal, Status = Status,
        OptionUntilUtc = Status == ReservationStatus.OnHold ? nowUtc.AddHours(OptionHours) : null,
    };

    internal static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed record NewBookingViewModel(
    NewBookingQuery Query, DateOnly BusinessDate, IReadOnlyList<SelectListItem> ChannelOptions, IReadOnlyList<RoomOptionViewModel>? Options,
    RoomOptionViewModel? SelectedRoom, RateOptionViewModel? SelectedRate, BookingFormViewModel? Form, string? SearchError,
    IReadOnlyList<SelectListItem> SourceOptions, IReadOnlyList<SelectListItem> SegmentOptions, bool CanOverbook, bool CanOverride, string? Context)
{
    public int Nights => Query.Arrival is { } a && Query.Departure is { } d ? d.DayNumber - a.DayNumber : 0;
    public int Step => Form is not null ? 3 : Options is not null ? 2 : 1;
    public IReadOnlyList<SelectListItem> StatusOptions => ResFormat.Options<ReservationStatus>(Form?.Status, null,
        ReservationStatus.Confirmed, ReservationStatus.Tentative, ReservationStatus.OnHold);
    public IReadOnlyList<SelectListItem> GuaranteeOptions => ResFormat.Options<GuaranteeType>(Form?.Guarantee);
}

// ---------- Reservation detail ----------

public sealed record NightViewModel(DateOnly Date, string Price, string Taxes, string Total, string? ManualReason);

public sealed record RoomLineViewModel(int Line, string RoomType, string RatePlan, string? AssignedRoom, int Adults, int Children, string Total, bool IsCancelled,
    string? Deposit, string? Cancellation, string? NoShow, IReadOnlyList<(Guid Id, string Name, bool Primary)> Guests, IReadOnlyList<NightViewModel> Nights);

public sealed record HistoryViewModel(DateTime AtUtc, string? From, string To, string Reason, string? By);

public sealed record ReservationDetailsViewModel(
    Guid Id, string Number, ReservationStatus Status, string? StatusReason, DateTime? OptionUntilUtc, Guid BookerId, string Booker, string? Company,
    string? Source, string? Channel, string? Segment, string? GeoSegment, Guid? GroupId, string? GroupCode, DateOnly Arrival, DateOnly Departure, int Nights,
    TimeOnly? Eta, string? SpecialRequests, string Guarantee, string? ExternalReference, DateOnly BookedOn, string Total, string? DepositDue, string? Penalty,
    string? OverbookReason, string? RestrictionOverrideReason, IReadOnlyList<RoomLineViewModel> Rooms, IReadOnlyList<HistoryViewModel> History,
    bool CanModify, bool CanConfirm, bool CanCancel, bool CanNoShow, bool CanReinstate)
{
    /// <summary>Deposits and folios; null when the user cannot read folios.</summary>
    public Pms.Web.Areas.Billing.Models.ReservationBillingViewModel? Billing { get; init; }

    /// <summary>Front desk actions (Phase 6); null when the user has none.</summary>
    public Pms.Web.Areas.FrontDesk.Models.ReservationDeskViewModel? Desk { get; init; }

    /// <summary>Mid-stay changes (Phase 7); null when there is nothing to show or do.</summary>
    public StayPanelViewModel? Stay { get; init; }

    public static ReservationDetailsViewModel From(ReservationResponse r, bool update, bool cancel, bool noShow)
    {
        string M(decimal v) => ResFormat.Money(v, r.CurrencyCode);
        bool Allowed(ReservationStatus s) => r.AllowedTransitions.Contains(s);
        return new ReservationDetailsViewModel(r.Id, r.ConfirmationNumber, r.Status, r.StatusReason, r.OptionUntilUtc, r.BookerGuestId, r.BookerName, r.CompanyName,
            r.Source, r.Channel, r.BusinessSegment, r.GeographicalSegment, r.GroupId, r.GroupCode, r.Arrival, r.Departure, r.Nights, r.Eta, r.SpecialRequests,
            ResFormat.Label(r.Guarantee), r.ExternalReference, r.BookedOn, M(r.Total),
            r.DepositDue > 0 ? $"{M(r.DepositDue)}{(r.DepositDueDate is { } dd ? $" by {ResFormat.Date(dd)}" : "")}" : null,
            r.Penalty is { } p ? M(p) : null, r.OverbookReason, r.RestrictionOverrideReason,
            r.Rooms.OrderBy(x => x.LineNumber).Select(x => new RoomLineViewModel(x.LineNumber, $"{x.RoomTypeName} ({x.RoomTypeCode})", x.RatePlanCode,
                x.AssignedRoomNumber, x.Adults, x.Children, M(x.Total), x.IsCancelled,
                x.DepositAmount is { } d ? $"{M(d)}{(x.DepositDueDate is { } due ? $" due {ResFormat.Date(due)}" : "")} · {x.DepositPolicyName}" : null,
                x.CancellationPolicyName is null ? null
                    : $"{x.CancellationPolicyName}: {(x.FreeCancellationUntilUtc is { } f ? $"free until {f:yyyy-MM-dd HH:mm} UTC, then " : "")}{M(x.CancellationPenalty ?? 0)}",
                x.NoShowPenalty is { } ns ? M(ns) : null,
                x.Guests.Select(g => (g.GuestId, g.Name, g.IsPrimary)).ToList(),
                x.Nights.Select(n => new NightViewModel(n.Date, M(n.Price), M(n.Taxes), M(n.Total), n.ManualPriceReason)).ToList())).ToList(),
            r.History.Select(h => new HistoryViewModel(h.AtUtc, h.From is { } f ? ResFormat.Label(f) : null, ResFormat.Label(h.To), h.Reason, h.By)).ToList(),
            update && r.IsModifiable, update && Allowed(ReservationStatus.Confirmed) && r.Status != ReservationStatus.Cancelled,
            cancel && Allowed(ReservationStatus.Cancelled), noShow && Allowed(ReservationStatus.NoShow),
            update && r.Status == ReservationStatus.Cancelled && Allowed(ReservationStatus.Confirmed));
    }
}

/// <summary>Cancel, no-show, reinstate and hold release: a reason, with what it will cost.</summary>
public sealed class ReasonFormViewModel
{
    public Guid Id { get; set; }
    public string Controller { get; set; } = "Reservations";
    public string Action { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Info { get; set; }
    public string Button { get; set; } = "Save";
    public string ButtonCss { get; set; } = "btn-primary";
    [Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
}

// ---------- Modify ----------

public sealed class EditRoomViewModel
{
    public Guid? Id { get; set; }
    public int Line { get; set; }
    [Display(Name = "Room type")] public Guid RoomTypeId { get; set; }
    [Display(Name = "Rate plan")] public Guid RatePlanId { get; set; }
    [Range(1, 10)] public int Adults { get; set; } = 1;
    [Range(0, 10)] public int Children { get; set; }
    /// <summary>The room's guests, comma-separated ids, kept as they are.</summary>
    public string? GuestIds { get; set; }
    [Display(Name = "Remove")] public bool Remove { get; set; }
}

public sealed class EditReservationViewModel
{
    public Guid Id { get; set; }
    public uint Version { get; set; }
    public string Number { get; set; } = string.Empty;
    public Guid BookerGuestId { get; set; }
    public string BookerName { get; set; } = string.Empty;
    public Guid? CompanyId { get; set; }
    public Guid? GeographicalSegmentId { get; set; }
    [Required] public DateOnly Arrival { get; set; }
    [Required] public DateOnly Departure { get; set; }
    public List<EditRoomViewModel> Rooms { get; set; } = [];
    [Display(Name = "Add a room of type")] public Guid? AddRoomTypeId { get; set; }
    [Display(Name = "Rate plan")] public Guid? AddRatePlanId { get; set; }
    [Display(Name = "Adults")] public int AddAdults { get; set; } = 2;
    [Display(Name = "Source of business")] public Guid? SourceOfBusinessId { get; set; }
    [Display(Name = "Business segment")] public Guid? BusinessSegmentId { get; set; }
    [Display(Name = "Channel")] public Guid? ChannelId { get; set; }
    [Display(Name = "ETA")] public TimeOnly? Eta { get; set; }
    [Display(Name = "Special requests"), StringLength(2000)] public string? SpecialRequests { get; set; }
    public GuaranteeType Guarantee { get; set; }
    [Display(Name = "External reference"), StringLength(64)] public string? ExternalReference { get; set; }
    [Display(Name = "Reason for the change"), StringLength(500)] public string? Reason { get; set; }
    [Display(Name = "Overbook reason"), StringLength(500)] public string? OverbookReason { get; set; }
    [Display(Name = "Restriction override reason"), StringLength(500)] public string? RestrictionOverrideReason { get; set; }

    public IReadOnlyList<LookupOption> RoomTypes { get; set; } = [];
    public IReadOnlyList<LookupOption> RatePlans { get; set; } = [];
    public IReadOnlyList<SelectListItem> SourceOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> SegmentOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> ChannelOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> GuaranteeOptions => ResFormat.Options<GuaranteeType>(Guarantee);
    public bool CanOverbook { get; set; }
    public bool CanOverride { get; set; }

    public static EditReservationViewModel From(ReservationResponse r) => new()
    {
        Id = r.Id, Version = r.Version, Number = r.ConfirmationNumber, BookerGuestId = r.BookerGuestId, BookerName = r.BookerName, CompanyId = r.CompanyId,
        GeographicalSegmentId = r.GeographicalSegmentId, Arrival = r.Arrival, Departure = r.Departure,
        Rooms = r.Rooms.Where(x => !x.IsCancelled).OrderBy(x => x.LineNumber).Select(x => new EditRoomViewModel
        {
            Id = x.Id, Line = x.LineNumber, RoomTypeId = x.RoomTypeId, RatePlanId = x.RatePlanId, Adults = x.Adults, Children = x.Children,
            GuestIds = string.Join(",", x.Guests.OrderByDescending(g => g.IsPrimary).Select(g => g.GuestId)),
        }).ToList(),
        SourceOfBusinessId = r.SourceOfBusinessId, BusinessSegmentId = r.BusinessSegmentId, ChannelId = r.ChannelId, Eta = r.Eta,
        SpecialRequests = r.SpecialRequests, Guarantee = r.Guarantee, ExternalReference = r.ExternalReference,
    };

    public UpdateReservationRequest ToRequest()
    {
        var rooms = Rooms.Where(x => !x.Remove).Select(x => new ReservationRoomRequest(x.Id, x.RoomTypeId, x.RatePlanId, x.Adults, x.Children,
            (x.GuestIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList())).ToList();
        if (AddRoomTypeId is { } t && AddRatePlanId is { } p) rooms.Add(new ReservationRoomRequest(null, t, p, AddAdults, 0));
        return new UpdateReservationRequest
        {
            BookerGuestId = BookerGuestId, Arrival = Arrival, Departure = Departure, Rooms = rooms, CompanyId = CompanyId,
            GeographicalSegmentId = GeographicalSegmentId, SourceOfBusinessId = SourceOfBusinessId, BusinessSegmentId = BusinessSegmentId, ChannelId = ChannelId,
            Eta = Eta, SpecialRequests = BookingFormViewModel.Text(SpecialRequests), Guarantee = Guarantee,
            ExternalReference = BookingFormViewModel.Text(ExternalReference), Reason = BookingFormViewModel.Text(Reason),
            OverbookReason = BookingFormViewModel.Text(OverbookReason), RestrictionOverrideReason = BookingFormViewModel.Text(RestrictionOverrideReason),
            Version = Version,
        };
    }
}

// ---------- Groups ----------

public sealed record GroupRowViewModel(Guid Id, string Code, string Name, DateOnly Arrival, DateOnly Departure, DateOnly CutOff, GroupStatus Status,
    int Blocked, int Picked, bool MasterBilling, string? Organiser)
{
    public static GroupRowViewModel From(GroupListItem g) =>
        new(g.Id, g.Code, g.Name, g.Arrival, g.Departure, g.CutOffDate, g.Status, g.Blocked, g.PickedUp, g.MasterBilling, g.Organiser);
    public int PickupPercent => Blocked == 0 ? 0 : (int)Math.Round(Picked * 100m / Blocked, MidpointRounding.AwayFromZero);
}

public sealed record GroupIndexViewModel(PagedViewModel<GroupRowViewModel> List, GroupStatus? Status, IReadOnlyList<SelectListItem> StatusOptions, bool CanManage);

public sealed class GroupFormViewModel
{
    public Guid? Id { get; set; }
    public uint Version { get; set; }
    public bool IsNew => Id is null;
    [Required, StringLength(32)] public string Code { get; set; } = string.Empty;
    [Required, StringLength(200)] public string Name { get; set; } = string.Empty;
    [Required] public DateOnly Arrival { get; set; }
    [Required] public DateOnly Departure { get; set; }
    [Display(Name = "Cut-off date")] public DateOnly? CutOffDate { get; set; }
    [Display(Name = "Rate plan")] public Guid RatePlanId { get; set; }
    [Display(Name = "Organiser")] public Guid? OrganiserGuestId { get; set; }
    public string? OrganiserName { get; set; }
    public Guid? CompanyId { get; set; }
    [Display(Name = "Source of business")] public Guid? SourceOfBusinessId { get; set; }
    [Display(Name = "Business segment")] public Guid? BusinessSegmentId { get; set; }
    [Display(Name = "Master billing (charges go to the group's master account in Billing)")] public bool MasterBilling { get; set; }
    [StringLength(2000)] public string? Notes { get; set; }

    public IReadOnlyList<SelectListItem> RatePlanOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> SourceOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> SegmentOptions { get; set; } = [];

    public static GroupFormViewModel From(GroupResponse g) => new()
    {
        Id = g.Id, Version = g.Version, Code = g.Code, Name = g.Name, Arrival = g.Arrival, Departure = g.Departure, CutOffDate = g.CutOffDate,
        RatePlanId = g.RatePlanId, OrganiserGuestId = g.OrganiserGuestId, OrganiserName = g.OrganiserName, CompanyId = g.CompanyId,
        SourceOfBusinessId = g.SourceOfBusinessId, BusinessSegmentId = g.BusinessSegmentId, MasterBilling = g.MasterBilling, Notes = g.Notes,
    };

    public GroupRequest ToRequest() => new(Code.Trim().ToUpperInvariant(), Name.Trim(), Arrival, Departure, CutOffDate, RatePlanId, OrganiserGuestId, CompanyId,
        SourceOfBusinessId, BusinessSegmentId, MasterBilling, BookingFormViewModel.Text(Notes), Version);
}

public sealed record PickupCellViewModel(DateOnly Date, int Blocked, int Picked);

public sealed record PickupRowViewModel(Guid RoomTypeId, string Code, string Name, int Blocked, int Picked, IReadOnlyList<PickupCellViewModel> Cells);

public sealed record RoomingRowViewModel(int Line, string Name, string? Email, string RoomType, string Stay, int Adults, int Children, string? Matched,
    IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

public sealed record RoomingPreviewViewModel(int Rows, int Valid, int Invalid, bool CanCommit, IReadOnlyList<RoomingRowViewModel> Lines, string FileName,
    string ContentBase64);

public sealed record GroupDetailsViewModel(
    Guid Id, string Code, string Name, DateOnly Arrival, DateOnly Departure, DateOnly CutOff, GroupStatus Status, string RatePlan, string? Organiser,
    string? Company, bool MasterBilling, string? Notes, bool HoldsInventory, int Reservations, int Blocked, int Picked, IReadOnlyList<DateOnly> Dates,
    IReadOnlyList<PickupRowViewModel> Rows, RoomingPreviewViewModel? Preview, IReadOnlyList<string> Committed, bool CanManage, bool CanBook)
{
    public bool IsActive => Status == GroupStatus.Active;
}

// ---------- Holds ----------

public sealed record HoldRowViewModel(Guid Id, Guid RoomTypeId, string RoomType, DateOnly Arrival, DateOnly Departure, int Rooms, DateTime ExpiresAtUtc,
    string Reason, string? HeldFor, Guid? GuestId, HoldStatus Status, bool IsLive, string? CloseReason, Guid? ReservationId)
{
    public static HoldRowViewModel From(HoldListItem h) => new(h.Id, h.RoomTypeId, h.RoomTypeCode, h.Arrival, h.Departure, h.Rooms, h.ExpiresAtUtc, h.Reason,
        h.HeldFor, h.GuestId, h.Status, h.IsLive, h.CloseReason, h.ReservationId);
}

public sealed record HoldIndexViewModel(PagedViewModel<HoldRowViewModel> List, HoldStatus? Status, IReadOnlyList<SelectListItem> StatusOptions,
    bool CanHold, bool CanBook);

public sealed class HoldFormViewModel
{
    [Display(Name = "Room type")] public Guid RoomTypeId { get; set; }
    [Required] public DateOnly Arrival { get; set; }
    [Required] public DateOnly Departure { get; set; }
    [Range(1, 50)] public int Rooms { get; set; } = 1;
    [Display(Name = "Hold for (hours)"), Range(1, 336)] public int Hours { get; set; } = 24;
    [Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
    [Display(Name = "Guest")] public Guid? GuestId { get; set; }
    public string? GuestName { get; set; }
    public IReadOnlyList<SelectListItem> RoomTypeOptions { get; set; } = [];
}

// ---------- Waitlist and lost demand ----------

public sealed record WaitlistRowViewModel(Guid Id, DateOnly Arrival, DateOnly Departure, Guid RoomTypeId, string RoomType, int Rooms, int Adults, int Children,
    string Contact, string? Phone, string? Email, string? Notes, WaitlistStatus Status, DateOnly RequestedOn, int AvailableNow, Guid? ReservationId)
{
    public static WaitlistRowViewModel From(WaitlistItem w) => new(w.Id, w.Arrival, w.Departure, w.RoomTypeId, w.RoomTypeCode, w.Rooms, w.Adults, w.Children,
        w.ContactName, w.Phone, w.Email, w.Notes, w.Status, w.RequestedOn, w.AvailableNow, w.ReservationId);
    public bool IsOpen => Status is WaitlistStatus.Waiting or WaitlistStatus.Available;
}

public sealed record WaitlistIndexViewModel(PagedViewModel<WaitlistRowViewModel> List, WaitlistStatus? Status, IReadOnlyList<SelectListItem> StatusOptions,
    bool CanManage, bool CanBook);

public sealed class WaitlistFormViewModel
{
    [Required] public DateOnly Arrival { get; set; }
    [Required] public DateOnly Departure { get; set; }
    [Display(Name = "Room type")] public Guid RoomTypeId { get; set; }
    [Range(1, 50)] public int Rooms { get; set; } = 1;
    [Range(1, 10)] public int Adults { get; set; } = 2;
    [Range(0, 10)] public int Children { get; set; }
    [Display(Name = "Contact name"), Required, StringLength(200)] public string ContactName { get; set; } = string.Empty;
    [StringLength(32)] public string? Phone { get; set; }
    [EmailAddress, StringLength(256)] public string? Email { get; set; }
    [StringLength(1000)] public string? Notes { get; set; }
    [Display(Name = "Also record the denial as lost demand")] public bool RecordDenial { get; set; } = true;
    public IReadOnlyList<SelectListItem> RoomTypeOptions { get; set; } = [];
}

public sealed record LostDemandRowViewModel(LostDemandKind Kind, string Reason, DateOnly Arrival, DateOnly Departure, int Nights, int Rooms, string? RoomType,
    string? RatePlan, string? Contact, string? Quoted, string? Notes, DateOnly RecordedOn, string? RecordedBy)
{
    public static LostDemandRowViewModel From(LostDemandItem l) => new(l.Kind, ResFormat.Label(l.Reason), l.Arrival, l.Departure, l.Nights, l.Rooms, l.RoomTypeCode,
        l.RatePlanCode, l.ContactName, l.QuotedTotal is { } q ? q.ToString("#,##0.00", CultureInfo.InvariantCulture) : null, l.Notes, l.RecordedOn, l.RecordedBy);
}

public sealed record LostDemandIndexViewModel(PagedViewModel<LostDemandRowViewModel> List, LostDemandKind? Kind, LostDemandReason? Reason,
    IReadOnlyList<SelectListItem> KindOptions, IReadOnlyList<SelectListItem> ReasonOptions, bool CanRecord);

public sealed class LostDemandFormViewModel
{
    public LostDemandKind Kind { get; set; }
    public LostDemandReason Reason { get; set; }
    [Required] public DateOnly Arrival { get; set; }
    [Required] public DateOnly Departure { get; set; }
    [Range(1, 50)] public int Rooms { get; set; } = 1;
    [Range(1, 10)] public int Adults { get; set; } = 2;
    [Display(Name = "Room type")] public Guid? RoomTypeId { get; set; }
    [Display(Name = "Contact name"), StringLength(200)] public string? ContactName { get; set; }
    [Display(Name = "Quoted total"), Range(0, 10_000_000)] public decimal? QuotedTotal { get; set; }
    [StringLength(1000)] public string? Notes { get; set; }
    public IReadOnlyList<SelectListItem> RoomTypeOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> KindOptions => ResFormat.Options<LostDemandKind>(Kind);
    public IReadOnlyList<SelectListItem> ReasonOptions => ResFormat.Options<LostDemandReason>(Reason);
}

// ---------- Channel allocations ----------

public sealed record AllocationCellViewModel(DateOnly Date, int Allocated, int Picked, AllocationMode Mode, bool SetsAside)
{
    public string Css => Allocated == 0 ? "" : Mode == AllocationMode.Hard ? (SetsAside ? "table-info" : "table-light text-body-secondary") : "table-warning";
}

public sealed record AllocationRowViewModel(string Channel, bool FreeSell, string RoomType, IReadOnlyList<AllocationCellViewModel> Cells);

public sealed record AllocationsViewModel(DateOnly From, int Days, Guid? ChannelId, IReadOnlyList<SelectListItem> ChannelOptions, IReadOnlyList<DateOnly> Dates,
    IReadOnlyList<AllocationRowViewModel> Rows, bool CanSet);

public sealed class AllocationFormViewModel
{
    [Display(Name = "Channel")] public Guid ChannelId { get; set; }
    [Display(Name = "Room type")] public Guid RoomTypeId { get; set; }
    [Required] public DateOnly From { get; set; }
    [Required] public DateOnly To { get; set; }
    [Range(0, 500)] public int Rooms { get; set; } = 1;
    public AllocationMode Mode { get; set; } = AllocationMode.Hard;
    [Display(Name = "Release (days before arrival)"), Range(0, 365)] public int ReleaseDays { get; set; } = 7;
    public List<int> Weekdays { get; set; } = [];
    public IReadOnlyList<SelectListItem> ChannelOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> RoomTypeOptions { get; set; } = [];
    public IReadOnlyList<SelectListItem> ModeOptions => ResFormat.Options<AllocationMode>(Mode);
}
