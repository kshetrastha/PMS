using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Billing.Models;

// View models for the Billing area. Contracts DTOs never reach a view; DataAnnotations are client hints only (the API validates).

internal static class Paged
{
    public static PagedViewModel<TRow> Of<TItem, TRow>(PagedResponse<TItem> page, Func<TItem, TRow> map, ListQuery query, IDictionary<string, object?> filters) =>
        new(new PagedResponse<TRow>(page.Items.Select(map).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages), query, filters);
}

public static class BillFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string Amount(decimal v) => v.ToString("#,##0.00;-#,##0.00", Inv);
    public static string Money(decimal v, string currency) => $"{currency} {Amount(v)}";
    public static string Date(DateOnly d) => d.ToString("d MMM yyyy", Inv);
    public static string Short(DateOnly d) => d.ToString("d MMM", Inv);
    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", Inv);
    public static string Iso(DateTime d) => d.ToString("yyyy-MM-ddTHH:mm:ssZ", Inv);

    public static string Label(Enum value) => value switch
    {
        TransactionCategory.FoodAndBeverage => "F&B",
        TransactionCategory.ServiceCharge => "Service charge",
        TaxCategory.FoodAndBeverage => "F&B",
        PaymentMethod.BankTransfer => "Bank transfer",
        PaymentMethod.CityLedger => "City ledger",
        PaymentMethod.OtaVirtualCard => "OTA virtual card",
        EntryKind.DepositApplied => "Deposit applied",
        EntryKind.Child => "Tax",
        InvoiceType.CreditNote => "Credit note",
        PayeeType.Company => "Company / agent",
        _ => value.ToString(),
    };

    public static List<SelectListItem> Options<TEnum>(TEnum? selected, string? any = null, Func<TEnum, bool>? where = null) where TEnum : struct, Enum
    {
        var list = new List<SelectListItem>();
        if (any is not null) list.Add(new SelectListItem(any, "", selected is null));
        foreach (var v in Enum.GetValues<TEnum>().Where(v => where?.Invoke(v) ?? true))
            list.Add(new SelectListItem(Label(v), v.ToString(), selected is { } s && s.Equals(v)));
        return list;
    }

    public static string KindBadge(EntryKind k) => k switch
    {
        EntryKind.Void => "text-bg-danger",
        EntryKind.Adjustment or EntryKind.Allowance => "text-bg-warning",
        EntryKind.Transfer => "text-bg-info",
        EntryKind.Payment or EntryKind.DepositApplied => "text-bg-success",
        EntryKind.Refund => "text-bg-secondary",
        _ => "text-bg-light border",
    };
}

/// <summary>What the signed-in user may do on billing pages (UI only; the API enforces).</summary>
public sealed record BillingRights(bool Post, bool Pay, bool Void, bool Adjust, bool Refund, bool Split, bool Invoice, bool Credit, bool Setup, bool RoomCharges);

// ---------- Folios ----------

public sealed record FolioRowViewModel(Guid Id, string Number, string Kind, string Status, Guid? ReservationId, string? Confirmation, string? GroupCode,
    string? Guest, string? Room, string? Stay, string Balance, bool HasBalance)
{
    public static FolioRowViewModel From(FolioListItem f) => new(f.Id, f.Number, f.Kind == FolioKind.GroupMaster ? "Group master" : "Room",
        f.Status.ToString(), f.ReservationId, f.ConfirmationNumber, f.GroupCode, f.GuestName, f.RoomNumber,
        f.Arrival is { } a && f.Departure is { } d ? $"{BillFormat.Short(a)} – {BillFormat.Short(d)}" : null,
        BillFormat.Money(f.Balance, f.CurrencyCode), f.Balance != 0m);
}

public sealed record FolioIndexViewModel(PagedViewModel<FolioRowViewModel> List, FolioStatus? Status, bool? WithBalance, List<SelectListItem> StatusOptions);

public sealed record WindowTabViewModel(int Number, string PayeeType, string PayeeName, bool IsOpen, string Debits, string Credits, string Balance,
    decimal BalanceValue, int Uninvoiced);

public sealed record EntryRowViewModel(Guid Id, int Window, string Date, string ServiceDate, string Code, string Description, string Kind, string KindCss,
    bool IsChild, string? Debit, string? Credit, string Running, string? Reference, string? Reason, string? PostedBy, string PostedAt, string? Card,
    string? Invoice, bool IsVoided, bool IsTransferred, bool CanVoid, bool CanAdjust, bool CanTransfer, bool CanRefund, string? Refundable)
{
    public static EntryRowViewModel From(FolioEntryDto e) => new(e.Id, e.WindowNumber, BillFormat.Short(e.BusinessDate), BillFormat.Short(e.ServiceDate),
        e.Code, e.Quantity != 1m ? $"{e.Description} × {e.Quantity:0.###}" : e.Description, BillFormat.Label(e.Kind), BillFormat.KindBadge(e.Kind),
        e.ParentEntryId is not null, e.Debit != 0m ? BillFormat.Amount(e.Debit) : null, e.Credit != 0m ? BillFormat.Amount(e.Credit) : null,
        BillFormat.Amount(e.RunningBalance), e.Reference ?? e.SourceSystem, e.Reason, e.PostedBy, BillFormat.Iso(e.PostedAtUtc),
        e.CardLast4 is { } l4 ? $"{e.CardBrand} •••• {l4}" : e.PaymentMethod is { } m ? BillFormat.Label(m) : null, e.InvoiceNumber, e.IsVoided,
        e.IsTransferred, e.CanVoid, e.CanAdjust, e.CanTransfer, e.CanRefund, e.CanRefund ? BillFormat.Amount(e.Refundable) : null);
}

public sealed record RoutingRowViewModel(Guid Id, string Description, string Applies, string Dates, string Target, bool IsActive);

public sealed record FolioDetailsViewModel(Guid Id, string Number, string Kind, string Status, string Currency, Guid? ReservationId, string? Confirmation,
    string? ReservationStatus, string? GroupCode, string? Guest, string? Company, string? Room, string? Stay, string Balance, string BusinessDate,
    IReadOnlyList<WindowTabViewModel> Windows, int SelectedWindow, IReadOnlyList<EntryRowViewModel> Entries, IReadOnlyList<RoutingRowViewModel> Routing,
    BillingRights Can, bool IsOpen)
{
    public WindowTabViewModel Selected => Windows.Single(w => w.Number == SelectedWindow);
    public IEnumerable<EntryRowViewModel> SelectedEntries => Entries.Where(e => e.Window == SelectedWindow);

    public static FolioDetailsViewModel From(FolioDetail f, IReadOnlyList<FolioEntryDto> entries, IReadOnlyList<RoutingRuleDto> routing, int? window,
        BillingRights can)
    {
        var windows = f.Windows.OrderBy(w => w.Number).Select(w => new WindowTabViewModel(w.Number, BillFormat.Label(w.PayeeType), w.PayeeName,
            w.Status == FolioStatus.Open, BillFormat.Amount(w.Debits), BillFormat.Amount(w.Credits), BillFormat.Amount(w.Balance), w.Balance, w.UninvoicedLines)).ToList();
        var selected = window is { } n && windows.Any(w => w.Number == n) ? n : windows[0].Number;
        return new FolioDetailsViewModel(f.Id, f.Number, f.Kind == FolioKind.GroupMaster ? "Group master folio" : "Room folio", f.Status.ToString(),
            f.CurrencyCode, f.ReservationId, f.ConfirmationNumber, f.ReservationStatus, f.GroupCode, f.GuestName, f.CompanyName,
            f.RoomNumber is null ? f.RoomType : $"{f.RoomNumber} ({f.RoomType})",
            f.Arrival is { } a && f.Departure is { } d ? $"{BillFormat.Date(a)} – {BillFormat.Date(d)}" : null, BillFormat.Money(f.Balance, f.CurrencyCode),
            BillFormat.Date(f.BusinessDate), windows, selected, entries.Select(EntryRowViewModel.From).ToList(),
            routing.Select(r => new RoutingRowViewModel(r.Id, r.Description,
                string.Join(", ", r.Categories.Select(c => BillFormat.Label(c)).Concat(r.TransactionCodes)),
                r.FromDate is null && r.ToDate is null ? "Whole stay" : $"{(r.FromDate is { } x ? BillFormat.Short(x) : "…")} – {(r.ToDate is { } y ? BillFormat.Short(y) : "…")}",
                $"{r.TargetFolioNumber} / window {r.TargetWindow}", r.IsActive)).ToList(),
            can, f.Status == FolioStatus.Open);
    }
}

// ---------- Folio forms (modals) ----------

public sealed class ChargeFormViewModel
{
    public Guid FolioId { get; set; }
    public int WindowNumber { get; set; } = 1;
    public bool AutoRoute { get; set; } = true;
    [Required(ErrorMessage = "Choose a transaction code."), Display(Name = "Transaction code")] public Guid? TransactionCodeId { get; set; }
    [Range(0.001, 10000)] public decimal Quantity { get; set; } = 1m;
    [Required, Range(0, 9999999999999999.99), Display(Name = "Unit price")] public decimal? UnitPrice { get; set; }
    [StringLength(200)] public string? Description { get; set; }
    [StringLength(100), Display(Name = "Reference (check no.)")] public string? Reference { get; set; }
    [Display(Name = "Service date")] public DateOnly? ServiceDate { get; set; }
    public List<SelectListItem> Codes { get; set; } = [];
    public List<SelectListItem> Windows { get; set; } = [];
}

public sealed class PaymentFormViewModel
{
    public Guid FolioId { get; set; }
    public int WindowNumber { get; set; } = 1;
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash;
    [Required, Range(0.01, 9999999999999999.99)] public decimal? Amount { get; set; }
    [StringLength(100)] public string? Reference { get; set; }
    /// <summary>A token from the card terminal or gateway (Phase 9); never a card number.</summary>
    [StringLength(200), Display(Name = "Card token")] public string? CardToken { get; set; }
    public List<SelectListItem> Methods { get; set; } = [];
    public List<SelectListItem> Windows { get; set; } = [];
}

public sealed class AllowanceFormViewModel
{
    public Guid FolioId { get; set; }
    public int WindowNumber { get; set; } = 1;
    [Required, Range(0.01, 9999999999999999.99)] public decimal? Amount { get; set; }
    [Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
    public List<SelectListItem> Windows { get; set; } = [];
}

public sealed class WindowFormViewModel
{
    public Guid FolioId { get; set; }
    /// <summary>0 adds a window; otherwise the window whose payee changes.</summary>
    public int WindowNumber { get; set; }
    public PayeeType PayeeType { get; set; } = PayeeType.Guest;
    [Display(Name = "Guest")] public Guid? GuestId { get; set; }
    [Display(Name = "Company or agent")] public Guid? CompanyId { get; set; }
    public string? GuestText { get; set; }
    public string? CompanyText { get; set; }
}

/// <summary>Adjust (signed amount) or refund (positive amount), each with a reason.</summary>
public sealed class AmountReasonFormViewModel
{
    public Guid Id { get; set; }
    public Guid FolioId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Info { get; set; }
    public string Button { get; set; } = "Save";
    public bool AllowNegative { get; set; }
    [Required, Display(Name = "Amount")] public decimal? Amount { get; set; }
    [Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
}

public sealed class BillingReasonFormViewModel
{
    public Guid Id { get; set; }
    public Guid? FolioId { get; set; }
    public int? WindowNumber { get; set; }
    public string Controller { get; set; } = "Folios";
    public string Action { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Info { get; set; }
    public string Button { get; set; } = "Save";
    public string ButtonCss { get; set; } = "btn-primary";

    /// <summary>Route values of the form action (built from the ids, so they survive a re-render).</summary>
    public Dictionary<string, string> RouteValues() => Controller switch
    {
        "Deposits" => new() { ["reservationId"] = FolioId?.ToString() ?? "", ["entryId"] = Id.ToString() },
        _ when WindowNumber is { } w => new() { ["id"] = Id.ToString(), ["window"] = w.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        _ => new() { ["id"] = Id.ToString() },
    };
    [Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
}

public sealed class TransferFormViewModel
{
    public Guid Id { get; set; }
    public Guid FolioId { get; set; }
    /// <summary>Balance transfer only: the window whose balance moves.</summary>
    public int? FromWindowNumber { get; set; }
    public bool IsBalance { get; set; }
    public string? Info { get; set; }
    [Display(Name = "Target folio")] public Guid? TargetFolioId { get; set; }
    public string? TargetFolioText { get; set; }
    [Range(1, 8), Display(Name = "Target window")] public int TargetWindowNumber { get; set; } = 1;
    [Range(0.01, 9999999999999999.99)] public decimal? Amount { get; set; }
    [Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
}

public sealed class RoutingFormViewModel
{
    public Guid FolioId { get; set; }
    [Required, StringLength(128)] public string Description { get; set; } = string.Empty;
    public List<TransactionCategory> Categories { get; set; } = [];
    [Display(Name = "From")] public DateOnly? FromDate { get; set; }
    [Display(Name = "To")] public DateOnly? ToDate { get; set; }
    [Display(Name = "Target folio")] public Guid? TargetFolioId { get; set; }
    public string? TargetFolioText { get; set; }
    [Range(1, 8), Display(Name = "Target window")] public int TargetWindow { get; set; } = 1;
    [Display(Name = "Every room of the reservation")] public bool AllRooms { get; set; }
    public List<SelectListItem> CategoryOptions { get; set; } = [];
}

public sealed record InvoicePreviewViewModel(Guid FolioId, int WindowNumber, string Payee, string Currency, IReadOnlyList<InvoiceLineRowViewModel> Lines,
    IReadOnlyList<(string Name, string Amount)> Taxes, string Subtotal, string TaxTotal, string Total, string Settled, string BalanceDue, bool Empty);

// ---------- Invoices ----------

public sealed record InvoiceRowViewModel(Guid Id, string Number, string Type, bool IsCredit, string Date, string Payee, string Folio, string? Confirmation,
    string Total, string Tax, string BalanceDue, string? CreditedBy)
{
    public static InvoiceRowViewModel From(InvoiceListItem i) => new(i.Id, i.Number, BillFormat.Label(i.Type), i.Type == InvoiceType.CreditNote,
        BillFormat.Date(i.IssueDate), i.PayeeName, $"{i.FolioNumber} / {i.WindowNumber}", i.ConfirmationNumber, BillFormat.Money(i.Total, i.CurrencyCode),
        BillFormat.Amount(i.TaxTotal), BillFormat.Amount(i.BalanceDue), i.CreditedByNumber);
}

public sealed record InvoiceIndexViewModel(PagedViewModel<InvoiceRowViewModel> List, InvoiceType? Type, DateOnly? From, DateOnly? To, List<SelectListItem> TypeOptions);

public sealed record InvoiceLineRowViewModel(string Date, string Code, string Description, string? Quantity, string? UnitPrice, string Amount, bool IsTax,
    bool IsSettlement);

public sealed record InvoiceDetailsViewModel(Guid Id, string Number, string Type, bool IsCredit, string IssueDate, string IssuedAt, string? IssuedBy,
    string Currency, Guid FolioId, string Folio, Guid? ReservationId, string? Confirmation, string? Guest, string? Room, string? Stay,
    string PayeeType, string PayeeName, string? PayeeAddress, string? PayeeRegistration, string SellerName, string? SellerAddress, string? SellerRegistration,
    IReadOnlyList<InvoiceLineRowViewModel> Lines, IReadOnlyList<(string Name, string Amount)> Taxes, string Subtotal, string TaxTotal, string Total,
    string Settled, string BalanceDue, Guid? CreditedInvoiceId, string? CreditedInvoiceNumber, Guid? CreditNoteId, string? CreditNoteNumber, string? Reason,
    bool CanCredit)
{
    public static InvoiceLineRowViewModel Line(InvoiceLineDto l) => new(BillFormat.Short(l.Date), l.Code, l.Description,
        l.Kind == InvoiceLineKind.Charge ? l.Quantity.ToString("0.###", CultureInfo.InvariantCulture) : null,
        l.UnitPrice is { } u && l.Kind == InvoiceLineKind.Charge ? BillFormat.Amount(u) : null, BillFormat.Amount(l.Amount),
        l.Kind == InvoiceLineKind.Tax, l.Kind == InvoiceLineKind.Settlement);

    public static InvoiceDetailsViewModel From(InvoiceDetail i, bool canCredit)
    {
        static string? Join(params string?[] parts) => parts.Any(p => !string.IsNullOrWhiteSpace(p)) ? string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) : null;
        return new InvoiceDetailsViewModel(i.Id, i.Number, BillFormat.Label(i.Type), i.Type == InvoiceType.CreditNote, BillFormat.Date(i.IssueDate),
            BillFormat.Iso(i.IssuedAtUtc), i.IssuedBy, i.CurrencyCode, i.FolioId, $"{i.FolioNumber} / window {i.WindowNumber}", i.ReservationId,
            i.ConfirmationNumber, i.GuestName, i.RoomNumber,
            i.Arrival is { } a && i.Departure is { } d ? $"{BillFormat.Date(a)} – {BillFormat.Date(d)}" : null,
            BillFormat.Label(i.PayeeType), i.PayeeName, i.PayeeAddress,
            Join(i.PayeeRegistrationNo is null ? null : $"Reg. {i.PayeeRegistrationNo}", i.PayeeSstRegistrationNo is null ? null : $"SST {i.PayeeSstRegistrationNo}"),
            i.SellerName, i.SellerAddress,
            Join(i.SellerRegistrationNo is null ? null : $"Co. {i.SellerRegistrationNo}", i.SellerSstRegistrationNo is null ? null : $"SST {i.SellerSstRegistrationNo}",
                i.SellerTourismTaxRegistrationNo is null ? null : $"Tourism tax {i.SellerTourismTaxRegistrationNo}"),
            i.Lines.Select(Line).ToList(), i.TaxLines.Select(t => (t.Name, BillFormat.Amount(t.Amount))).ToList(), BillFormat.Amount(i.Subtotal),
            BillFormat.Amount(i.TaxTotal), BillFormat.Money(i.Total, i.CurrencyCode), BillFormat.Amount(i.Settled), BillFormat.Money(i.BalanceDue, i.CurrencyCode),
            i.CreditedInvoiceId, i.CreditedInvoiceNumber, i.CreditNoteId, i.CreditNoteNumber, i.Reason,
            canCredit && i.Type == InvoiceType.Invoice && i.CreditNoteId is null);
    }
}

// ---------- Transaction codes ----------

public sealed record CodeRowViewModel(Guid Id, string Code, string Name, string Category, string Side, string Tax, string? Account, bool System, bool Manual,
    bool Inclusive, bool IsActive, string Taxes)
{
    public static CodeRowViewModel From(TransactionCodeDto c) => new(c.Id, c.Code, c.Name, BillFormat.Label(c.Category), c.Side.ToString(),
        BillFormat.Label(c.TaxCategory), c.RevenueAccountCode, c.SystemKey is not null, c.ManualPosting, c.PriceIncludesTax, c.IsActive,
        string.Join(", ", c.ApplicableTaxes));
}

public sealed record CodeIndexViewModel(PagedViewModel<CodeRowViewModel> List, TransactionCategory? Category, bool IncludeInactive,
    List<SelectListItem> CategoryOptions, bool CanSetup);

public sealed class CodeFormViewModel
{
    public Guid? Id { get; set; }
    public bool IsSystem { get; set; }
    [Required, StringLength(16)] public string Code { get; set; } = string.Empty;
    [Required, StringLength(128)] public string Name { get; set; } = string.Empty;
    public TransactionCategory Category { get; set; } = TransactionCategory.Misc;
    public EntrySide Side { get; set; } = EntrySide.Debit;
    [Display(Name = "Taxes as")] public TaxCategory TaxCategory { get; set; } = TaxCategory.Other;
    [StringLength(32), Display(Name = "Revenue / GL account")] public string? RevenueAccountCode { get; set; }
    [Display(Name = "Can be posted by hand")] public bool ManualPosting { get; set; } = true;
    [Display(Name = "Prices include tax")] public bool PriceIncludesTax { get; set; }
    public List<SelectListItem> CategoryOptions { get; set; } = [];
    public List<SelectListItem> SideOptions { get; set; } = [];
    public List<SelectListItem> TaxOptions { get; set; } = [];
}

// ---------- Room charges ----------

public sealed record RoomChargeLineViewModel(Guid ReservationId, string Confirmation, string? Room, string Night, string Amount, bool Posted, string? Note);

public sealed record RoomChargesViewModel(DateOnly? Date, string? BusinessDate, int? Posted, int? Skipped, IReadOnlyList<RoomChargeLineViewModel> Lines);

// ---------- Deposits (on the reservation page) ----------

public sealed class DepositFormViewModel
{
    public Guid ReservationId { get; set; }
    public PaymentMethod Method { get; set; } = PaymentMethod.Card;
    [Required, Range(0.01, 9999999999999999.99)] public decimal? Amount { get; set; }
    [StringLength(100)] public string? Reference { get; set; }
    [StringLength(200), Display(Name = "Card token")] public string? CardToken { get; set; }
    public string? Info { get; set; }
    public List<SelectListItem> Methods { get; set; } = [];
}

public sealed class DepositRefundFormViewModel
{
    public Guid ReservationId { get; set; }
    public Guid EntryId { get; set; }
    public string? Info { get; set; }
    [Required, Range(0.01, 9999999999999999.99)] public decimal? Amount { get; set; }
    [Required, StringLength(500)] public string Reason { get; set; } = string.Empty;
}

// ---------- Reservation page: deposits and folios ----------

public sealed record DepositEntryRowViewModel(Guid Id, string Kind, string KindCss, string Amount, string? Method, string Date, string PostedAt, string? PostedBy,
    string? Reference, string? Reason, string? Card, string? Refundable, bool CanRefund, bool CanVoid);

public sealed record ReservationFolioLinkViewModel(Guid Id, string Number, string Status, string Balance);

/// <summary>The billing panel on the reservation page. Built only for users who can read folios.</summary>
public sealed record ReservationBillingViewModel(Guid ReservationId, string Required, string? DueDate, string Held, string Applied, bool Outstanding,
    IReadOnlyList<DepositEntryRowViewModel> Entries, IReadOnlyList<ReservationFolioLinkViewModel> Folios,
    bool CanTake, bool CanApply, bool CanRefund, bool CanVoid, bool CanOpenFolio)
{
    public static ReservationBillingViewModel From(DepositSummary s, IReadOnlyList<FolioListItem> folios, bool active, bool inHouse, BillingRights can)
    {
        var entries = s.Entries.OrderBy(e => e.PostedAtUtc).Select(e => new DepositEntryRowViewModel(e.Id, BillFormat.Label(e.Kind),
            e.Kind switch
            {
                DepositEntryKind.Received => "text-bg-success",
                DepositEntryKind.AppliedToFolio => "text-bg-primary",
                DepositEntryKind.Refunded => "text-bg-warning",
                _ => "text-bg-secondary",
            },
            BillFormat.Amount(e.Amount), e.Method is { } m ? BillFormat.Label(m) : null, BillFormat.Date(e.BusinessDate), e.PostedAtUtc.ToString("O"), e.PostedBy,
            e.Reference, e.Reason, e.CardBrand is null ? null : $"{e.CardBrand} •••• {e.CardLast4}",
            e.Refundable > 0m ? BillFormat.Amount(e.Refundable) : null, e.Refundable > 0m, e.CanVoid)).ToList();
        return new ReservationBillingViewModel(s.ReservationId, BillFormat.Money(s.Required, s.CurrencyCode), s.DueDate is { } d ? BillFormat.Date(d) : null,
            BillFormat.Amount(s.Held), BillFormat.Amount(s.Applied), s.Required > s.Held + s.Applied, entries,
            folios.Select(f => new ReservationFolioLinkViewModel(f.Id, f.Number, BillFormat.Label(f.Status), BillFormat.Money(f.Balance, f.CurrencyCode))).ToList(),
            can.Pay && active, can.Pay && s.Held > 0m && s.HasFolio, can.Refund, can.Void, can.Post && inHouse && folios.Count == 0);
    }
}
