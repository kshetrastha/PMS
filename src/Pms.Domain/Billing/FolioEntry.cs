using Pms.Domain.Common;

namespace Pms.Domain.Billing;

/// <summary>Who posts, when, on which business date (passed to every entry built in one operation).</summary>
public sealed record PostingContext(Guid PropertyId, DateOnly BusinessDate, DateTime NowUtc, Guid? ActorId, ActorType ActorType);

/// <summary>Card details a gateway returns. Never a card number: only a reference, the brand and the last four digits.</summary>
public sealed record PaymentDetails(PaymentMethod Method, string? GatewayReference = null, string? AuthorizationCode = null,
    string? CardBrand = null, string? CardLast4 = null);

/// <summary>Everything needed to build a new charge, payment, refund or allowance line.</summary>
public sealed class EntrySpec
{
    public required Folio Folio { get; init; }
    public required FolioWindow Window { get; init; }
    public required TransactionCode Code { get; init; }
    public required EntryKind Kind { get; init; }
    /// <summary>The amount in the code's column (non-negative for charges, payments and refunds).</summary>
    public required decimal Amount { get; init; }
    /// <summary>Only for codes that post either way (balance transfer).</summary>
    public EntrySide? Side { get; init; }
    public decimal Quantity { get; init; } = 1m;
    public decimal? UnitPrice { get; init; }
    public DateOnly? ServiceDate { get; init; }
    public string? Description { get; init; }
    public string? Reference { get; init; }
    public string? SourceSystem { get; init; }
    public string? Reason { get; init; }
    public string? PostingKey { get; init; }
    public FolioEntry? Parent { get; init; }
    public string? TaxCode { get; init; }
    public Guid? ReservationId { get; init; }
    public Guid? ReservationRoomId { get; init; }
    public Guid? RoutedFromFolioId { get; init; }
    public Guid? RefundOfEntryId { get; init; }
    public Guid? DepositEntryId { get; init; }
    public Guid? TransferId { get; init; }
    public PaymentDetails? Payment { get; init; }
}

/// <summary>
/// One ledger line of a folio (doc 8(g), 10(g)). Insert-only: no method changes it after creation, the save interceptor refuses any
/// update or delete, and the database refuses UPDATE, DELETE and TRUNCATE. Corrections are new lines that point at the original:
/// a void (same amounts, opposite sign, same column), an adjustment, a transfer pair or a refund.
/// </summary>
public class FolioEntry : BaseEntity, IPropertyScoped, IImmutableFinancialEntity, IAuditActionSource
{
    public const int MaxReasonLength = 500;
    public const int MaxDescriptionLength = 200;
    public const int MaxReferenceLength = 64;

    private FolioEntry() { }

    public Guid PropertyId { get; private set; }
    /// <summary>Database-assigned insertion order (the ledger's posting order; ids alone are not strictly ordered within a millisecond).</summary>
    public long Sequence { get; private set; }
    public Guid FolioId { get; private set; }
    public Guid WindowId { get; private set; }
    public int WindowNumber { get; private set; }
    public Guid TransactionCodeId { get; private set; }
    /// <summary>Copies of the code at posting time, so the ledger reads the same if the code is renamed later.</summary>
    public string Code { get; private set; } = default!;
    public string Description { get; private set; } = default!;
    public TransactionCategory Category { get; private set; }
    public EntryKind Kind { get; private set; }
    public decimal Debit { get; private set; }
    public decimal Credit { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public decimal Quantity { get; private set; } = 1m;
    public decimal? UnitPrice { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    /// <summary>The night for room charges; otherwise the business date.</summary>
    public DateOnly ServiceDate { get; private set; }
    public DateTime PostedAtUtc { get; private set; }
    public Guid? PostedBy { get; private set; }
    public ActorType ActorType { get; private set; }
    public string? Reference { get; private set; }
    public string? SourceSystem { get; private set; }
    public string? Reason { get; private set; }
    /// <summary>Idempotency key (nightly posting, POS). Unique per property in the database.</summary>
    public string? PostingKey { get; private set; }
    /// <summary>Tax, service-charge and package lines point to their base charge.</summary>
    public Guid? ParentEntryId { get; private set; }
    /// <summary>For tax lines: the Phase 2 tax definition code (SST, TOURISM_TAX...).</summary>
    public string? TaxCode { get; private set; }
    public Guid? VoidOfEntryId { get; private set; }
    public Guid? AdjustmentOfEntryId { get; private set; }
    public Guid? TransferOfEntryId { get; private set; }
    public Guid? RefundOfEntryId { get; private set; }
    /// <summary>Pairs the two sides of a transfer.</summary>
    public Guid? TransferId { get; private set; }
    public Guid? RoutedFromFolioId { get; private set; }
    public Guid? ReservationId { get; private set; }
    public Guid? ReservationRoomId { get; private set; }
    public Guid? DepositEntryId { get; private set; }
    public PaymentMethod? PaymentMethod { get; private set; }
    public string? GatewayReference { get; private set; }
    public string? AuthorizationCode { get; private set; }
    public string? CardBrand { get; private set; }
    public string? CardLast4 { get; private set; }

    /// <summary>Debit − credit.</summary>
    public decimal Net => Debit - Credit;
    public bool IsDebit => Debit != 0m || (Credit == 0m && Category is not (TransactionCategory.Payment or TransactionCategory.Deposit));
    /// <summary>The signed amount in the entry's own column.</summary>
    public decimal Amount => Debit != 0m ? Debit : Credit;

    public AuditAction AuditAction => Kind switch
    {
        EntryKind.Void => AuditAction.Void,
        EntryKind.Adjustment or EntryKind.Allowance => AuditAction.Adjust,
        _ => AuditAction.Create,
    };

    /// <summary>Builds a new charge, child line, payment, refund, deposit application, allowance or balance-transfer line.</summary>
    public static FolioEntry Create(EntrySpec s, PostingContext ctx)
    {
        if (s.Kind is EntryKind.Void or EntryKind.Adjustment) throw new InvalidOperationException("Use VoidOf or AdjustmentOf.");
        if (s.Window.FolioId != s.Folio.Id) throw new InvalidOperationException("The window is not part of the folio.");
        if (s.Folio.PropertyId != ctx.PropertyId) throw new InvalidOperationException("The folio belongs to another property.");
        s.Window.EnsureOpen();
        if (!s.Code.IsActive) throw new DomainException($"Transaction code {s.Code.Code} is inactive.");
        if (s.Kind != EntryKind.Transfer && s.Amount < 0m) throw new DomainException("Amounts cannot be negative; use a void or an adjustment.");
        if (s.Quantity <= 0m) throw new DomainException("The quantity must be positive.");
        var side = s.Code.Side == EntrySide.Either
            ? s.Side ?? throw new InvalidOperationException($"Code {s.Code.Code} needs a side.")
            : s.Code.Side;
        if (s.Kind == EntryKind.Allowance && side != EntrySide.Credit) throw new DomainException("An allowance is a credit.");

        var e = new FolioEntry
        {
            PropertyId = ctx.PropertyId,
            FolioId = s.Folio.Id,
            WindowId = s.Window.Id,
            WindowNumber = s.Window.Number,
            TransactionCodeId = s.Code.Id,
            Code = s.Code.Code,
            Description = Clip(Text.Clean(s.Description) ?? s.Code.Name, MaxDescriptionLength),
            Category = s.Code.Category,
            Kind = s.Kind,
            Debit = side == EntrySide.Debit ? Round(s.Amount) : 0m,
            Credit = side == EntrySide.Credit ? Round(s.Amount) : 0m,
            CurrencyCode = s.Folio.CurrencyCode,
            Quantity = s.Quantity,
            UnitPrice = s.UnitPrice is { } u ? Round(u) : null,
            BusinessDate = ctx.BusinessDate,
            ServiceDate = s.ServiceDate ?? ctx.BusinessDate,
            PostedAtUtc = ctx.NowUtc,
            PostedBy = ctx.ActorId,
            ActorType = ctx.ActorType,
            Reference = ClipOrNull(s.Reference, MaxReferenceLength),
            SourceSystem = ClipOrNull(s.SourceSystem, MaxReferenceLength),
            Reason = ClipOrNull(s.Reason, MaxReasonLength),
            PostingKey = Text.Clean(s.PostingKey),
            ParentEntryId = s.Parent?.Id,
            TaxCode = Text.Clean(s.TaxCode),
            RefundOfEntryId = s.RefundOfEntryId,
            TransferId = s.TransferId,
            RoutedFromFolioId = s.RoutedFromFolioId,
            ReservationId = s.ReservationId ?? s.Folio.ReservationId,
            ReservationRoomId = s.ReservationRoomId ?? s.Folio.ReservationRoomId,
            DepositEntryId = s.DepositEntryId,
            PaymentMethod = s.Payment?.Method,
            GatewayReference = ClipOrNull(s.Payment?.GatewayReference, MaxReferenceLength),
            AuthorizationCode = ClipOrNull(s.Payment?.AuthorizationCode, 32),
            CardBrand = ClipOrNull(s.Payment?.CardBrand, 20),
            CardLast4 = s.Payment?.CardLast4 is { Length: 4 } l4 && l4.All(char.IsAsciiDigit) ? l4 : null,
        };
        if (e.Kind is EntryKind.Payment or EntryKind.DepositApplied && e.Credit == 0m && e.Debit != 0m)
            throw new DomainException("Payments and deposits are credits.");
        return e;
    }

    /// <summary>
    /// The void of <paramref name="original"/>: same code, window and amounts with the opposite sign in the same column, so revenue by code
    /// is a plain sum. Rules about dates, invoices and earlier voids are checked by the caller (it sees the other entries).
    /// </summary>
    public static FolioEntry VoidOf(FolioEntry original, PostingContext ctx, string reason, Guid? parentVoidId)
    {
        if (original.Kind == EntryKind.Void) throw new DomainException("A void cannot be voided.", "already_voided");
        if (original.Kind == EntryKind.Transfer) throw new DomainException("A transfer cannot be voided; transfer it back instead.");
        return original.Mirror(ctx, EntryKind.Void, -1m, RequireReason(reason), e => e.VoidOfEntryId = original.Id, parentVoidId);
    }

    /// <summary>
    /// An adjustment of <paramref name="original"/>: a signed amount in the original's column on the same code (−50.00 reduces a 200.00
    /// room charge). Allowed on any later business date.
    /// </summary>
    public static FolioEntry AdjustmentOf(FolioEntry original, FolioWindow window, decimal signedAmount, PostingContext ctx, string reason,
        Guid? parentAdjustmentId)
    {
        if (original.Kind is not (EntryKind.Charge or EntryKind.Child)) throw new DomainException("Only charges can be adjusted.");
        if (Round(signedAmount) == 0m) throw new DomainException("An adjustment cannot be zero.");
        window.EnsureOpen();
        var e = original.Mirror(ctx, EntryKind.Adjustment, 0m, RequireReason(reason), x => x.AdjustmentOfEntryId = original.Id, parentAdjustmentId);
        if (original.Debit != 0m || original.Credit == 0m) e.Debit = Round(signedAmount);
        else e.Credit = Round(signedAmount);
        e.WindowId = window.Id;
        e.WindowNumber = window.Number;
        e.Quantity = 1m;
        e.UnitPrice = null;
        return e;
    }

    /// <summary>The source side of an entry transfer: the same line with the opposite sign, cancelling it in its window.</summary>
    public static FolioEntry TransferOut(FolioEntry original, FolioWindow source, PostingContext ctx, string reason, Guid transferId, Guid? parentId)
    {
        source.EnsureOpen();
        return original.Mirror(ctx, EntryKind.Transfer, -1m, RequireReason(reason), e =>
        {
            e.TransferOfEntryId = original.Id;
            e.TransferId = transferId;
        }, parentId);
    }

    /// <summary>The target side of an entry transfer: the same line with the same sign in the target window (the breakdown travels).</summary>
    public static FolioEntry TransferIn(FolioEntry original, Folio target, FolioWindow targetWindow, PostingContext ctx, string reason,
        Guid transferId, Guid? parentId)
    {
        targetWindow.EnsureOpen();
        if (target.CurrencyCode != original.CurrencyCode) throw new DomainException("Cannot transfer between folios in different currencies.");
        var e = original.Mirror(ctx, EntryKind.Transfer, 1m, RequireReason(reason), x =>
        {
            x.TransferOfEntryId = original.Id;
            x.TransferId = transferId;
        }, parentId);
        e.FolioId = target.Id;
        e.WindowId = targetWindow.Id;
        e.WindowNumber = targetWindow.Number;
        return e;
    }

    private FolioEntry Mirror(PostingContext ctx, EntryKind kind, decimal factor, string reason, Action<FolioEntry> link, Guid? parentId)
    {
        var e = new FolioEntry
        {
            PropertyId = PropertyId,
            FolioId = FolioId,
            WindowId = WindowId,
            WindowNumber = WindowNumber,
            TransactionCodeId = TransactionCodeId,
            Code = Code,
            Description = Description,
            Category = Category,
            Kind = kind,
            Debit = Debit * factor,
            Credit = Credit * factor,
            CurrencyCode = CurrencyCode,
            Quantity = Quantity,
            UnitPrice = UnitPrice,
            BusinessDate = ctx.BusinessDate,
            ServiceDate = ServiceDate,
            PostedAtUtc = ctx.NowUtc,
            PostedBy = ctx.ActorId,
            ActorType = ctx.ActorType,
            Reference = Reference,
            SourceSystem = SourceSystem,
            Reason = reason,
            ParentEntryId = parentId,
            TaxCode = TaxCode,
            ReservationId = ReservationId,
            ReservationRoomId = ReservationRoomId,
            PaymentMethod = PaymentMethod,
        };
        link(e);
        return e;
    }

    private static string RequireReason(string? reason)
    {
        var r = Text.Clean(reason) ?? throw new DomainException("A reason is required.");
        if (r.Length > MaxReasonLength) throw new DomainException($"The reason can be at most {MaxReasonLength} characters.");
        return r;
    }

    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string Clip(string value, int max) => value.Length > max ? value[..max] : value;
    private static string? ClipOrNull(string? value, int max) => Text.Clean(value) is { } v ? Clip(v, max) : null;
}

public enum DepositEntryKind { Received = 1, Refunded = 2, Void = 3, AppliedToFolio = 4 }

/// <summary>
/// The advance deposit ledger (doc 4(c)): money taken against a reservation before any folio exists. Insert-only.
/// Held = Σ Amount (received positive; refunds, voids and applications negative).
/// </summary>
public class AdvanceDepositEntry : BaseEntity, IPropertyScoped, IImmutableFinancialEntity, IAuditActionSource
{
    private AdvanceDepositEntry() { }

    public Guid PropertyId { get; private set; }
    public Guid ReservationId { get; private set; }
    public DepositEntryKind Kind { get; private set; }
    public decimal Amount { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public PaymentMethod? Method { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public DateTime PostedAtUtc { get; private set; }
    public Guid? PostedBy { get; private set; }
    public ActorType ActorType { get; private set; }
    public string? Reference { get; private set; }
    public string? Reason { get; private set; }
    /// <summary>The receipt a refund or void points to.</summary>
    public Guid? RelatedEntryId { get; private set; }
    /// <summary>The folio credit an application created.</summary>
    public Guid? FolioEntryId { get; private set; }
    public string? GatewayReference { get; private set; }
    public string? AuthorizationCode { get; private set; }
    public string? CardBrand { get; private set; }
    public string? CardLast4 { get; private set; }

    public AuditAction AuditAction => Kind == DepositEntryKind.Void ? AuditAction.Void : AuditAction.Create;

    public static AdvanceDepositEntry Received(Guid reservationId, decimal amount, string currency, PaymentDetails payment, string? reference,
        PostingContext ctx)
    {
        if (FolioEntry.Round(amount) <= 0m) throw new DomainException("A deposit must be more than zero.");
        if (payment.Method == PaymentMethod.CityLedger) throw new DomainException("A deposit cannot be taken on city ledger.");
        return New(reservationId, DepositEntryKind.Received, amount, currency, ctx, payment, reference, null, null);
    }

    /// <summary>Refunds part or all of <paramref name="receipt"/>. <paramref name="refundable"/> is what is left of it (checked by the caller under a lock).</summary>
    public static AdvanceDepositEntry RefundOf(AdvanceDepositEntry receipt, decimal amount, decimal refundable, string reason, string? gatewayReference,
        PostingContext ctx)
    {
        if (receipt.Kind != DepositEntryKind.Received) throw new DomainException("Only a received deposit can be refunded.");
        amount = FolioEntry.Round(amount);
        if (amount <= 0m) throw new DomainException("A refund must be more than zero.");
        if (amount > refundable) throw new DomainException($"At most {refundable:0.00} can be refunded.", "refund_exceeds_payment");
        return New(receipt.ReservationId, DepositEntryKind.Refunded, -amount, receipt.CurrencyCode, ctx,
            new PaymentDetails(receipt.Method ?? PaymentMethod.Cash, gatewayReference, null, receipt.CardBrand, receipt.CardLast4), null, receipt.Id,
            Required(reason));
    }

    public static AdvanceDepositEntry VoidOf(AdvanceDepositEntry receipt, string reason, PostingContext ctx)
    {
        if (receipt.Kind != DepositEntryKind.Received) throw new DomainException("Only a received deposit can be voided.");
        if (receipt.BusinessDate != ctx.BusinessDate)
            throw new DomainException("A deposit can be voided only on the business date it was taken; refund it instead.", "not_same_business_date");
        return New(receipt.ReservationId, DepositEntryKind.Void, -receipt.Amount, receipt.CurrencyCode, ctx,
            new PaymentDetails(receipt.Method ?? PaymentMethod.Cash, receipt.GatewayReference, null, receipt.CardBrand, receipt.CardLast4), null, receipt.Id,
            Required(reason));
    }

    public static AdvanceDepositEntry AppliedToFolio(Guid reservationId, decimal held, string currency, Guid folioEntryId, PostingContext ctx)
    {
        if (held <= 0m) throw new DomainException("No deposit is held.");
        return New(reservationId, DepositEntryKind.AppliedToFolio, -held, currency, ctx, null, null, null, "Applied to folio", folioEntryId);
    }

    private static AdvanceDepositEntry New(Guid reservationId, DepositEntryKind kind, decimal amount, string currency, PostingContext ctx,
        PaymentDetails? payment, string? reference, Guid? related, string? reason, Guid? folioEntryId = null) => new()
    {
        PropertyId = ctx.PropertyId,
        ReservationId = reservationId,
        Kind = kind,
        Amount = FolioEntry.Round(amount),
        CurrencyCode = currency,
        Method = payment?.Method,
        BusinessDate = ctx.BusinessDate,
        PostedAtUtc = ctx.NowUtc,
        PostedBy = ctx.ActorId,
        ActorType = ctx.ActorType,
        Reference = Text.Clean(reference) is { } r ? r[..Math.Min(r.Length, FolioEntry.MaxReferenceLength)] : null,
        Reason = reason,
        RelatedEntryId = related,
        FolioEntryId = folioEntryId,
        GatewayReference = Text.Clean(payment?.GatewayReference),
        AuthorizationCode = Text.Clean(payment?.AuthorizationCode),
        CardBrand = Text.Clean(payment?.CardBrand),
        CardLast4 = payment?.CardLast4 is { Length: 4 } l4 && l4.All(char.IsAsciiDigit) ? l4 : null,
    };

    private static string Required(string? reason)
    {
        var r = Text.Clean(reason) ?? throw new DomainException("A reason is required.");
        return r.Length > FolioEntry.MaxReasonLength ? throw new DomainException($"The reason can be at most {FolioEntry.MaxReasonLength} characters.") : r;
    }
}
