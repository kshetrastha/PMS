using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reservations;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.FrontDesk.Models;

// View models for the Front Desk area. Contracts DTOs never reach a view; DataAnnotations are client hints only (the API validates).

internal static class DeskFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string Amount(decimal v) => v.ToString("#,##0.00;-#,##0.00", Inv);
    public static string Money(decimal v, string currency) => $"{currency} {Amount(v)}";
    public static string Date(DateOnly d) => d.ToString("ddd d MMM yyyy", Inv);
    public static string Short(DateOnly d) => d.ToString("d MMM", Inv);
    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", Inv);

    public static PagedViewModel<TRow> Paged<TItem, TRow>(PagedResponse<TItem> page, Func<TItem, TRow> map, ListQuery query, IDictionary<string, object?> filters) =>
        new(new PagedResponse<TRow>(page.Items.Select(map).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages), query, filters);

    public static string Label(FrontDeskListKind k) => k switch
    {
        FrontDeskListKind.InHouse => "In house",
        FrontDeskListKind.NoShows => "No-shows",
        _ => k.ToString(),
    };

    public static string Housekeeping(HousekeepingState s) => s switch
    {
        HousekeepingState.Clean => "Clean",
        HousekeepingState.Inspected => "Inspected",
        _ => "Dirty",
    };
}

/// <summary>What the signed-in user may do at the desk (the API checks again).</summary>
public sealed record DeskRights(bool CheckIn, bool CheckOut, bool WalkIn, bool NoShow, bool Assign, bool FolioRead, bool UndoNoShow, bool Housekeeping, bool Override);

// ---------- Lists ----------

public sealed record DeskRowViewModel(Guid Id, string Number, ReservationStatus Status, string Guest, int Vip, string? Company, string? Group, string Stay,
    int Nights, string RoomTypes, string? Rooms, bool AllAssigned, string Balance, bool HasBalance, string Guarantee, string? Eta, string? Penalty)
{
    public static DeskRowViewModel From(FrontDeskRow r) => new(r.ReservationId, r.ConfirmationNumber, r.Status, r.GuestName, r.VipLevel, r.Company,
        r.GroupCode, $"{DeskFormat.Short(r.Arrival)} – {DeskFormat.Short(r.Departure)}", r.Nights, r.RoomTypes, r.RoomNumbers, r.AllAssigned,
        DeskFormat.Money(r.Balance, r.CurrencyCode), r.Balance != 0m, r.Guarantee.ToString(), r.Eta?.ToString("HH:mm", CultureInfo.InvariantCulture),
        r.Penalty is { } p ? DeskFormat.Money(p, r.CurrencyCode) : null);
}

public sealed record DeskListViewModel(FrontDeskListKind Kind, PagedViewModel<DeskRowViewModel> List, DateOnly? Date, bool? Unassigned, bool? Vip,
    bool? Pending, DeskRights Rights)
{
    public string ContainerId => "desk-list";
    public string Title => DeskFormat.Label(Kind);
}

// ---------- Dashboard ----------

public sealed record RoomStateViewModel(Guid Id, string Number, int Floor, string Type, string Housekeeping, bool OutOfService, string? Reason);

public sealed record DeskDashboardViewModel(string BusinessDate, int ArrivalsExpected, int ArrivalsCheckedIn, int ArrivalsUnassigned, int InHouse,
    int DeparturesDue, int DeparturesCheckedOut, int RoomsNotReady, int RoomsOutOfOrder, int HighBalances, string Threshold, int NoShowsPending,
    int NoShowsToday, IReadOnlyList<RoomStateViewModel> NotReady, IReadOnlyList<DeskRowViewModel> HighBalanceRows, DeskRights Rights)
{
    public static DeskDashboardViewModel From(FrontDeskDashboard d, DeskRights rights) => new(DeskFormat.Date(d.BusinessDate), d.ArrivalsExpected,
        d.ArrivalsCheckedIn, d.ArrivalsUnassigned, d.InHouse, d.DeparturesDue, d.DeparturesCheckedOut, d.RoomsNotReady, d.RoomsOutOfOrder,
        d.BalancesOverThreshold, DeskFormat.Money(d.BalanceThreshold, d.CurrencyCode), d.NoShowsPending, d.NoShowsToday,
        d.RoomsNotReadyList.Select(r => new RoomStateViewModel(r.RoomId, r.RoomNumber, r.Floor, r.RoomTypeCode, DeskFormat.Housekeeping(r.Housekeeping),
            r.OutOfService, r.StatusReason)).ToList(),
        d.HighBalances.Select(DeskRowViewModel.From).ToList(), rights);
}

// ---------- Room assignment ----------

public sealed record SuggestionViewModel(Guid RoomId, string Number, int Floor, string Type, int Score, bool IsUpgrade, bool Ready, bool OutOfService,
    string Housekeeping, string Reasons);

public sealed class AssignFormViewModel
{
    public Guid ReservationId { get; set; }
    public Guid LineId { get; set; }
    public bool IncludeUpgrades { get; set; }

    [Required(ErrorMessage = "Pick a room.")]
    [Display(Name = "Room")]
    public Guid? RoomId { get; set; }

    [StringLength(500)]
    [Display(Name = "Reason for the change of room type")]
    public string? Reason { get; set; }

    [Display(Name = "Assign even if the room is not clean")]
    public bool Force { get; set; }

    public string Title { get; set; } = "";
    public string? Current { get; set; }
    public bool ArrivalToday { get; set; }
    public IReadOnlyList<SuggestionViewModel> Rooms { get; set; } = [];

    public void Fill(RoomSuggestionsResponse s)
    {
        Title = $"{s.ConfirmationNumber} · room {s.LineNumber} · {s.RoomTypeCode} · {DeskFormat.Short(s.Arrival)} – {DeskFormat.Short(s.Departure)}";
        Current = s.AssignedRoomNumber;
        ArrivalToday = s.ArrivalToday;
        Rooms = s.Rooms.Select(r => new SuggestionViewModel(r.RoomId, r.RoomNumber, r.Floor, r.RoomTypeCode, r.Score, r.IsUpgrade, r.Ready, r.OutOfService,
            DeskFormat.Housekeeping(r.Housekeeping), string.Join(" · ", r.Reasons))).ToList();
    }
}

public sealed class ReasonFormViewModel
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public string Action { get; set; } = "";
    public string? Note { get; set; }

    [Required(ErrorMessage = "Give a reason.")]
    [StringLength(500)]
    public string Reason { get; set; } = "";
}

// ---------- Check-in ----------

public sealed record PreCheckViewModel(string Code, string Title, bool Passed, string? Message, bool Overridable, string? FixLabel, string? FixUrl);

public sealed record DocumentOptionViewModel(Guid Id, string Label, bool Counts, string? WhyNot);

public sealed record CheckInGuestViewModel(Guid GuestId, string Name, int Line, bool Primary, bool Required, IReadOnlyList<DocumentOptionViewModel> Documents);

public sealed record CheckInLineViewModel(Guid LineId, int Line, string Type, string? Room, string? Housekeeping, int Adults, int Children, int Unnamed);

public sealed class CheckInFormViewModel
{
    /// <summary>"guestId|documentId" of each document the agent saw.</summary>
    public List<string> Verified { get; set; } = [];

    [Display(Name = "Card token")]
    [StringLength(128)]
    public string? CardToken { get; set; }

    [Display(Name = "Amount to hold")]
    [Range(0.01, 10_000_000)]
    public decimal? PreAuthAmount { get; set; }

    [Display(Name = "Check in although a room is not clean")]
    public bool Force { get; set; }

    [StringLength(500)]
    [Display(Name = "Reason")]
    public string? ForceReason { get; set; }

    [Display(Name = "Early check-in fee")]
    [Range(0, 10_000_000)]
    public decimal? Fee { get; set; }

    [StringLength(500)]
    [Display(Name = "Reason for a lower fee")]
    public string? FeeWaiverReason { get; set; }
}

public sealed class CheckInPageViewModel
{
    public Guid Id { get; init; }
    public string Number { get; init; } = "";
    public ReservationStatus Status { get; init; }
    public string Booker { get; init; } = "";
    public string? Company { get; init; }
    public string Stay { get; init; } = "";
    public bool CanCheckIn { get; init; }
    public IReadOnlyList<PreCheckViewModel> Checks { get; init; } = [];
    public IReadOnlyList<CheckInLineViewModel> Lines { get; init; } = [];
    public IReadOnlyList<CheckInGuestViewModel> Guests { get; init; } = [];
    public string IdRule { get; init; } = "";
    public string Deposit { get; init; } = "";
    public bool HasPreAuthorization { get; init; }
    public string SuggestedHold { get; init; } = "";
    public decimal SuggestedHoldValue { get; init; }
    public string Guarantee { get; init; } = "";
    /// <summary>Early check-in fee the API suggests now (Phase 7); null when none.</summary>
    public string? SuggestedFee { get; init; }
    public decimal? SuggestedFeeValue { get; init; }
    public CheckInFormViewModel Form { get; init; } = new();
    public DeskRights Rights { get; init; } = default!;
}

// ---------- Check-out ----------

public sealed class SettlementInputViewModel
{
    public Guid FolioId { get; set; }
    public int WindowNumber { get; set; }
    public string Label { get; set; } = "";
    public string Balance { get; set; } = "";
    public decimal BalanceValue { get; set; }
    public int Uninvoiced { get; set; }
    public bool IsCompany { get; set; }
    public string? PreAuth { get; set; }
    public decimal? PreAuthAmount { get; set; }
    /// <summary>The late check-out fee with tax that will be posted to this window before settlement (null: none here).</summary>
    public decimal? FeeWithTax { get; set; }
    /// <summary>What to collect on this window: the balance plus the fee posted to it.</summary>
    public decimal ToPay => BalanceValue + (FeeWithTax ?? 0m);

    public PaymentMethod Method { get; set; } = PaymentMethod.Card;
    [Range(0, 10_000_000)]
    public decimal? Amount { get; set; }
    [StringLength(128)]
    public string? CardToken { get; set; }
    public bool UsePreAuthorization { get; set; }
    public bool CityLedger { get; set; }
}

public sealed class CheckOutPageViewModel
{
    public Guid Id { get; set; }
    public string Number { get; set; } = "";
    public string Guest { get; set; } = "";
    public string? Rooms { get; set; }
    public string Stay { get; set; } = "";
    public bool Early { get; set; }
    public string Total { get; set; } = "";
    public bool CanExpress { get; set; }
    public string? ExpressBlocked { get; set; }
    public bool CityLedgerAllowed { get; set; }
    public List<SettlementInputViewModel> Windows { get; set; } = [];

    [StringLength(500)]
    [Display(Name = "Reason for leaving early")]
    public string? EarlyDepartureReason { get; set; }

    /// <summary>Late check-out fee the API suggests (Phase 7), posted at check-out to the first room's folio.</summary>
    public string? SuggestedFee { get; set; }
    public decimal? SuggestedFeeValue { get; set; }
    /// <summary>The suggested fee with tax, and the factor that turns another typed fee into its total with tax.</summary>
    public decimal? SuggestedFeeWithTax { get; set; }
    public decimal FeeTaxFactor { get; set; } = 1m;
    public decimal FeeTaxFixed { get; set; }
    public string Currency { get; set; } = "";
    public string? LateCheckOutUntil { get; set; }

    [Display(Name = "Late check-out fee")]
    [Range(0, 10_000_000)]
    public decimal? Fee { get; set; }

    [StringLength(500)]
    [Display(Name = "Reason for a lower fee")]
    public string? FeeWaiverReason { get; set; }

    public List<SelectListItem> Methods { get; set; } = [];

    public static CheckOutPageViewModel From(CheckOutSummary s, bool cityLedger) => new()
    {
        Id = s.ReservationId, Number = s.ConfirmationNumber, Guest = s.Guest, Rooms = s.RoomNumbers,
        Stay = $"{DeskFormat.Date(s.Arrival)} – {DeskFormat.Date(s.Departure)}", Early = s.EarlyDeparture, Total = DeskFormat.Money(s.TotalBalance, s.CurrencyCode),
        CanExpress = s.CanExpress, ExpressBlocked = s.ExpressBlockedReason, CityLedgerAllowed = cityLedger,
        SuggestedFee = s.SuggestedFee is { } sf ? $"{DeskFormat.Money(sf.Amount, sf.CurrencyCode)} ({sf.Reason})" : null, SuggestedFeeValue = s.SuggestedFee?.Amount,
        SuggestedFeeWithTax = s.SuggestedFeeTarget?.TotalWithTax, FeeTaxFactor = s.SuggestedFeeTarget?.TaxFactor ?? 1m, FeeTaxFixed = s.SuggestedFeeTarget?.TaxFixed ?? 0m, Currency = s.CurrencyCode,
        LateCheckOutUntil = s.LateCheckOutUntil?.ToString("HH:mm", CultureInfo.InvariantCulture),
        Windows = s.Windows.Select(w => new SettlementInputViewModel
        {
            FolioId = w.FolioId, WindowNumber = w.WindowNumber, Label = $"Folio {w.FolioNumber} · window {w.WindowNumber} · {w.PayeeName}",
            Balance = DeskFormat.Money(w.Balance, s.CurrencyCode), BalanceValue = w.Balance, Uninvoiced = w.UninvoicedLines,
            IsCompany = w.PayeeType == PayeeType.Company, PreAuth = w.PreAuthorizationCard, PreAuthAmount = w.PreAuthorizedAmount,
            FeeWithTax = FeeOn(s, w),
            Amount = ToPay(s, w) > 0m ? ToPay(s, w) : null,
            UsePreAuthorization = w.PreAuthorizedAmount >= ToPay(s, w) && ToPay(s, w) > 0m,
            Method = w.PreAuthorizedAmount is not null ? PaymentMethod.Card : PaymentMethod.Cash,
        }).ToList(),
    };

    /// <summary>The late check-out fee with tax when the API says it will be posted to this window.</summary>
    private static decimal? FeeOn(CheckOutSummary s, CheckOutWindowDto w) =>
        s.SuggestedFeeTarget is { } t && t.FolioId == w.FolioId && t.WindowNumber == w.WindowNumber ? t.TotalWithTax : null;

    private static decimal ToPay(CheckOutSummary s, CheckOutWindowDto w) => w.Balance + (FeeOn(s, w) ?? 0m);
}

public sealed record CheckedOutViewModel(Guid Id, string Number, IReadOnlyList<(Guid Id, string Number)> Invoices, string Captured, string Released);

// ---------- Walk-in ----------

public sealed class WalkInDocumentViewModel
{
    public IdentityDocumentTypeOption Type { get; set; } = IdentityDocumentTypeOption.Passport;
    [StringLength(2, MinimumLength = 2)]
    public string? Country { get; set; }
    [StringLength(50)]
    public string? Number { get; set; }
    public DateOnly? Expiry { get; set; }
}

public enum IdentityDocumentTypeOption { Passport, NationalId, DrivingLicence, Other }

/// <summary>One other guest in the room: an existing guest or a new name, with a document when none is on file. Empty rows are ignored.</summary>
public sealed class WalkInCompanionViewModel
{
    public Guid? GuestId { get; set; }
    public string? GuestLabel { get; set; }
    [StringLength(100), Display(Name = "First name")]
    public string? FirstName { get; set; }
    [StringLength(100), Display(Name = "Last name")]
    public string? LastName { get; set; }
    [StringLength(2), Display(Name = "Nationality")]
    public string? Nationality { get; set; }
    public WalkInDocumentViewModel Document { get; set; } = new();

    public bool IsEmpty => GuestId is null && string.IsNullOrWhiteSpace(FirstName) && string.IsNullOrWhiteSpace(LastName)
                           && string.IsNullOrWhiteSpace(Document.Number);
}

public sealed class WalkInViewModel
{
    [Required(ErrorMessage = "Choose a room type.")]
    [Display(Name = "Room type")]
    public Guid? RoomTypeId { get; set; }

    [Required(ErrorMessage = "Choose a rate plan.")]
    [Display(Name = "Rate plan")]
    public Guid? RatePlanId { get; set; }

    [Range(1, 30)]
    public int Nights { get; set; } = 1;
    [Range(1, 10)]
    public int Adults { get; set; } = 1;
    [Range(0, 10)]
    public int Children { get; set; }

    [Display(Name = "Quoted total")]
    public decimal? ExpectedTotal { get; set; }

    [Display(Name = "Existing guest")]
    public Guid? GuestId { get; set; }
    public string? GuestLabel { get; set; }
    [StringLength(100), Display(Name = "First name")]
    public string? FirstName { get; set; }
    [StringLength(100), Display(Name = "Last name")]
    public string? LastName { get; set; }
    [EmailAddress, StringLength(200)]
    public string? Email { get; set; }
    [StringLength(40)]
    public string? Phone { get; set; }
    [StringLength(2), Display(Name = "Nationality")]
    public string? Nationality { get; set; }

    public WalkInDocumentViewModel Document { get; set; } = new();

    /// <summary>The other guests: one row per extra adult or child, up to the room's limit (rows beyond the party size are hidden by the page script).</summary>
    public List<WalkInCompanionViewModel> Companions { get; set; } = [];
    public const int MaxCompanions = 5;

    [Display(Name = "Room (empty: best free room)")]
    public Guid? RoomId { get; set; }

    [Display(Name = "Payment")]
    public string Payment { get; set; } = "Card";
    [Range(0.01, 10_000_000)]
    [Display(Name = "Amount")]
    public decimal? PaymentAmount { get; set; }
    [StringLength(128), Display(Name = "Card token")]
    public string? CardToken { get; set; }
    [StringLength(100)]
    public string? Reference { get; set; }

    public List<SelectListItem> RoomTypes { get; set; } = [];
    public List<SelectListItem> RatePlans { get; set; } = [];
    public string GuestLookupUrl { get; set; } = "";
    public string BusinessDate { get; set; } = "";
}

// ---------- Reservation page ----------

public sealed record ReservationDeskLine(Guid LineId, int LineNumber, string? Room);

public sealed record ReservationDeskViewModel(bool CanAssign, bool CanCheckIn, bool CanCheckOut, bool CanUndoNoShow, IReadOnlyList<ReservationDeskLine> Lines);
