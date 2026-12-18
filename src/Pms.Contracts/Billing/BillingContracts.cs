using System.Text.Json.Serialization;
using Pms.Contracts.Common;

namespace Pms.Contracts.Billing;

// Billing and folios (doc 4(a)–(g), 8(g), 10). Wire enums mirror the domain values.

[JsonConverter(typeof(JsonStringEnumConverter<TransactionCategory>))]
public enum TransactionCategory { Room = 1, FoodAndBeverage, Minibar, Merchandise, Misc, Tax, ServiceCharge, Deposit, Payment, Refund, Adjustment }

[JsonConverter(typeof(JsonStringEnumConverter<EntrySide>))]
public enum EntrySide { Debit = 1, Credit, Either }

[JsonConverter(typeof(JsonStringEnumConverter<TaxCategory>))]
public enum TaxCategory { None, Room, FoodAndBeverage, Minibar, Other }

[JsonConverter(typeof(JsonStringEnumConverter<PaymentMethod>))]
public enum PaymentMethod { Cash = 1, Card, BankTransfer, CityLedger, OtaVirtualCard }

[JsonConverter(typeof(JsonStringEnumConverter<FolioStatus>))]
public enum FolioStatus { Open = 1, Closed }

[JsonConverter(typeof(JsonStringEnumConverter<FolioKind>))]
public enum FolioKind { Reservation = 1, GroupMaster }

[JsonConverter(typeof(JsonStringEnumConverter<PayeeType>))]
public enum PayeeType { Guest = 1, Company }

[JsonConverter(typeof(JsonStringEnumConverter<EntryKind>))]
public enum EntryKind { Charge = 1, Child, Payment, Refund, DepositApplied, Void, Adjustment, Allowance, Transfer }

[JsonConverter(typeof(JsonStringEnumConverter<DepositEntryKind>))]
public enum DepositEntryKind { Received = 1, Refunded, Void, AppliedToFolio }

[JsonConverter(typeof(JsonStringEnumConverter<InvoiceType>))]
public enum InvoiceType { Invoice = 1, CreditNote }

[JsonConverter(typeof(JsonStringEnumConverter<InvoiceLineKind>))]
public enum InvoiceLineKind { Charge = 1, Tax, Settlement }

/// <summary>Error codes the billing endpoints return in ProblemDetails.errorCode.</summary>
public static class BillingErrorCodes
{
    public const string NotSameBusinessDate = "not_same_business_date";
    public const string AlreadyVoided = "already_voided";
    public const string InvoicedEntry = "invoiced_entry";
    public const string WindowClosed = "window_closed";
    public const string BalanceNotZero = "balance_not_zero";
    public const string RefundExceedsPayment = "refund_exceeds_payment";
    public const string NothingToInvoice = "nothing_to_invoice";
    /// <summary>402: the payment gateway declined.</summary>
    public const string PaymentDeclined = "payment_declined";
}

// ---------- Transaction codes ----------

public sealed class TransactionCodeListQuery : ListQuery
{
    public TransactionCategory? Category { get; set; }
    public bool? ManualOnly { get; set; }
    public bool IncludeInactive { get; set; }
}

public sealed record TransactionCodeDto(Guid Id, string Code, string Name, TransactionCategory Category, EntrySide Side, TaxCategory TaxCategory,
    string? RevenueAccountCode, string? SystemKey, bool ManualPosting, bool PriceIncludesTax, bool IsActive, IReadOnlyList<string> ApplicableTaxes);

public sealed record TransactionCodeRequest(string Code, string Name, TransactionCategory Category, EntrySide Side, TaxCategory TaxCategory,
    string? RevenueAccountCode, bool ManualPosting, bool PriceIncludesTax);

// ---------- Folios ----------

public sealed class FolioListQuery : ListQuery
{
    public FolioStatus? Status { get; set; }
    /// <summary>Only folios whose balance is not zero.</summary>
    public bool? WithBalance { get; set; }
    public Guid? ReservationId { get; set; }
    public Guid? GroupId { get; set; }
}

public sealed record FolioListItem(Guid Id, string Number, FolioKind Kind, FolioStatus Status, Guid? ReservationId, string? ConfirmationNumber,
    Guid? GroupId, string? GroupCode, string? GuestName, string? RoomNumber, DateOnly? Arrival, DateOnly? Departure, decimal Balance, string CurrencyCode,
    DateTime CreatedAtUtc);

public sealed record FolioWindowDto(Guid Id, int Number, PayeeType PayeeType, Guid PayeeId, string PayeeName, FolioStatus Status, decimal Debits,
    decimal Credits, decimal Balance, int UninvoicedLines);

public sealed record FolioDetail(Guid Id, string Number, FolioKind Kind, FolioStatus Status, string CurrencyCode, Guid? ReservationId,
    Guid? ReservationRoomId, string? ConfirmationNumber, string? ReservationStatus, Guid? GroupId, string? GroupCode, string? GuestName,
    string? CompanyName, string? RoomNumber, string? RoomType, DateOnly? Arrival, DateOnly? Departure, decimal Balance, DateOnly BusinessDate,
    IReadOnlyList<FolioWindowDto> Windows);

/// <param name="RunningBalance">The window balance after this line (lines in posting order).</param>
public sealed record FolioEntryDto(Guid Id, int WindowNumber, DateOnly BusinessDate, DateOnly ServiceDate, DateTime PostedAtUtc, string? PostedBy,
    Guid TransactionCodeId, string Code, string Description, TransactionCategory Category, EntryKind Kind, decimal Debit, decimal Credit,
    decimal Quantity, decimal? UnitPrice, string? Reference, string? SourceSystem, string? Reason, Guid? ParentEntryId, string? TaxCode,
    Guid? VoidOfEntryId, Guid? AdjustmentOfEntryId, Guid? TransferOfEntryId, Guid? RefundOfEntryId, Guid? TransferId, PaymentMethod? PaymentMethod,
    string? CardBrand, string? CardLast4, bool IsVoided, bool IsTransferred, string? InvoiceNumber, decimal Refundable, decimal RunningBalance,
    bool CanVoid, bool CanAdjust, bool CanTransfer, bool CanRefund);

public sealed record OpenFolioRequest(Guid? ReservationRoomId);

public sealed record OpenFoliosResponse(IReadOnlyList<Guid> FolioIds);

public sealed record WindowRequest(PayeeType PayeeType, Guid PayeeId);


/// <summary>A manual or POS charge. Amount = quantity × unit price; taxes are added (or backed out when the code's prices include tax).</summary>
public sealed record PostChargeRequest(Guid TransactionCodeId, decimal Quantity, decimal UnitPrice, int? WindowNumber, string? Description,
    string? Reference, DateOnly? ServiceDate);

/// <summary>POS posting (idempotent by SourceSystem + IdempotencyKey). The folio is found by id or by an in-house room number.</summary>
public sealed record ExternalPostingRequest(Guid? FolioId, string? RoomNumber, string TransactionCode, decimal Quantity, decimal UnitPrice,
    string SourceSystem, string IdempotencyKey, string? Reference, string? Description);

/// <param name="Lines">The charge first, then its tax lines.</param>
public sealed record PostingResponse(Guid FolioId, int WindowNumber, IReadOnlyList<Guid> EntryIds, decimal Total, bool AlreadyPosted);

/// <param name="CardToken">A gateway token for card payments; never a card number.</param>
/// <param name="StoredCardId">Phase 9: charge a card on file instead of a one-off token.</param>
public sealed record PaymentRequest(PaymentMethod Method, decimal Amount, int? WindowNumber, string? Reference, string? CardToken, Guid? StoredCardId = null);

public sealed record AdjustRequest(decimal Amount, string Reason);

public sealed record AllowanceRequest(Guid? TransactionCodeId, decimal Amount, int? WindowNumber, string Reason);

public sealed record TransferRequest(Guid TargetFolioId, int TargetWindowNumber, string Reason);

public sealed record BalanceTransferRequest(int FromWindowNumber, Guid TargetFolioId, int TargetWindowNumber, decimal Amount, string Reason);

public sealed record RefundRequest(decimal Amount, string Reason);

// ---------- Routing ----------

public sealed record RoutingRuleDto(Guid Id, Guid? ReservationId, Guid? ReservationRoomId, Guid? GroupId, string Description,
    IReadOnlyList<TransactionCategory> Categories, IReadOnlyList<Guid> TransactionCodeIds, IReadOnlyList<string> TransactionCodes, DateOnly? FromDate,
    DateOnly? ToDate, Guid TargetFolioId, string TargetFolioNumber, int TargetWindow, bool IsActive);

/// <param name="AllRooms">Applies to every room of the folio's reservation (otherwise only to the folio's room).</param>
public sealed record RoutingRuleRequest(string Description, IReadOnlyList<TransactionCategory>? Categories, IReadOnlyList<Guid>? TransactionCodeIds,
    DateOnly? FromDate, DateOnly? ToDate, Guid TargetFolioId, int TargetWindow, bool AllRooms);

// ---------- Deposits ----------

public sealed record DepositEntryDto(Guid Id, DepositEntryKind Kind, decimal Amount, PaymentMethod? Method, DateOnly BusinessDate,
    DateTime PostedAtUtc, string? PostedBy, string? Reference, string? Reason, Guid? RelatedEntryId, string? CardBrand, string? CardLast4,
    decimal Refundable, bool CanVoid);

public sealed record DepositSummary(Guid ReservationId, string ConfirmationNumber, string CurrencyCode, decimal Required, DateOnly? DueDate,
    decimal Held, decimal Applied, bool HasFolio, IReadOnlyList<DepositEntryDto> Entries);

public sealed record TakeDepositRequest(PaymentMethod Method, decimal Amount, string? Reference, string? CardToken, Guid? StoredCardId = null);

// ---------- Room charges ----------

public sealed record RoomChargeRunRequest(DateOnly? BusinessDate);

public sealed record RoomChargeRunLine(Guid ReservationId, string ConfirmationNumber, Guid ReservationRoomId, string? RoomNumber, DateOnly Night,
    decimal Amount, bool Posted, string? Note);

public sealed record RoomChargeRunResponse(DateOnly BusinessDate, int Posted, int Skipped, IReadOnlyList<RoomChargeRunLine> Lines);

// ---------- Invoices ----------

public sealed class InvoiceListQuery : ListQuery
{
    public InvoiceType? Type { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public Guid? FolioId { get; set; }
    public Guid? ReservationId { get; set; }
}

public sealed record InvoiceListItem(Guid Id, string Number, InvoiceType Type, DateOnly IssueDate, string PayeeName, string FolioNumber,
    int WindowNumber, string? ConfirmationNumber, decimal Total, decimal TaxTotal, decimal BalanceDue, string CurrencyCode, bool IsCredited,
    string? CreditedByNumber);

public sealed record InvoiceLineDto(int LineNumber, DateOnly Date, string Code, string Description, decimal Quantity, decimal? UnitPrice,
    decimal Amount, InvoiceLineKind Kind, string? TaxCode);

public sealed record InvoiceTaxLineDto(string TaxCode, string Name, decimal Amount);

public sealed record InvoiceDetail(Guid Id, string Number, InvoiceType Type, DateOnly IssueDate, DateTime IssuedAtUtc, string? IssuedBy,
    string CurrencyCode, Guid FolioId, string FolioNumber, int WindowNumber, Guid? ReservationId, string? ConfirmationNumber, string? GuestName,
    string? RoomNumber, DateOnly? Arrival, DateOnly? Departure,
    PayeeType PayeeType, string PayeeName, string? PayeeAddress, string? PayeeRegistrationNo, string? PayeeSstRegistrationNo,
    string SellerName, string? SellerAddress, string? SellerRegistrationNo, string? SellerSstRegistrationNo, string? SellerTourismTaxRegistrationNo,
    decimal Subtotal, decimal TaxTotal, decimal Total, decimal Settled, decimal BalanceDue,
    Guid? CreditedInvoiceId, string? CreditedInvoiceNumber, Guid? CreditNoteId, string? CreditNoteNumber, string? Reason,
    IReadOnlyList<InvoiceLineDto> Lines, IReadOnlyList<InvoiceTaxLineDto> TaxLines);

/// <summary>What an invoice for the window would contain now (nothing is saved and no number is taken).</summary>
public sealed record InvoicePreview(string PayeeName, IReadOnlyList<InvoiceLineDto> Lines, IReadOnlyList<InvoiceTaxLineDto> TaxLines,
    decimal Subtotal, decimal TaxTotal, decimal Total, decimal Settled, decimal BalanceDue);

public sealed record IssueInvoiceResponse(Guid Id, string Number);
