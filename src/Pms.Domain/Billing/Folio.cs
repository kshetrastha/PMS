using Pms.Domain.Common;
using Pms.Domain.Taxes;

namespace Pms.Domain.Billing;

public enum TransactionCategory
{
    Room = 1,
    FoodAndBeverage = 2,
    Minibar = 3,
    Merchandise = 4,
    Misc = 5,
    Tax = 6,
    ServiceCharge = 7,
    Deposit = 8,
    Payment = 9,
    Refund = 10,
    Adjustment = 11,
}

/// <summary>Which column a code posts to. Either: the balance transfer code, which posts both.</summary>
public enum EntrySide { Debit = 1, Credit = 2, Either = 3 }

public enum PaymentMethod { Cash = 1, Card = 2, BankTransfer = 3, CityLedger = 4, OtaVirtualCard = 5 }

public enum FolioStatus { Open = 1, Closed = 2 }

public enum FolioKind { Reservation = 1, GroupMaster = 2 }

public enum PayeeType { Guest = 1, Company = 2 }

/// <summary>What an entry is, for display, filtering and the correction rules.</summary>
public enum EntryKind
{
    Charge = 1,
    /// <summary>Tax, service charge or package line under its base charge.</summary>
    Child = 2,
    Payment = 3,
    Refund = 4,
    DepositApplied = 5,
    Void = 6,
    Adjustment = 7,
    Allowance = 8,
    Transfer = 9,
}

/// <summary>Keys of the codes the system posts by itself (Phase 5 plan, section 2). Taxes use <c>Tax:&lt;TaxDefinition code&gt;</c>.</summary>
public static class SystemCodeKeys
{
    public const string RoomCharge = "RoomCharge";
    public const string NoShowPenalty = "NoShowPenalty";
    public const string CancellationPenalty = "CancellationPenalty";
    public const string PackageFoodAndBeverage = "PackageFoodAndBeverage";
    public const string PackageMinibar = "PackageMinibar";
    public const string PackageOther = "PackageOther";
    public const string BalanceTransfer = "BalanceTransfer";
    public const string DepositApplied = "DepositApplied";
    public const string Allowance = "Allowance";
    public const string LateCheckOutFee = "LateCheckOutFee";
    public const string EarlyCheckInFee = "EarlyCheckInFee";

    public static string Tax(string taxCode) => "Tax:" + taxCode;
    public static string Payment(PaymentMethod method) => "Payment:" + method;
    public static string Refund(PaymentMethod method) => "Refund:" + method;

    public static string Package(ChargeCategory category) => category switch
    {
        ChargeCategory.FoodAndBeverage => PackageFoodAndBeverage,
        ChargeCategory.Minibar => PackageMinibar,
        _ => PackageOther,
    };
}

/// <summary>A posting code (doc 4, 8(g)): what a ledger line is for, which column it posts to and where it goes in the GL.</summary>
public class TransactionCode : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private TransactionCode() { }

    public TransactionCode(Guid propertyId, string code, string name, TransactionCategory category, EntrySide side,
        ChargeCategory taxCategory, string? revenueAccountCode, string? systemKey = null, bool manualPosting = true, bool priceIncludesTax = false)
    {
        PropertyId = propertyId;
        SystemKey = Text.Clean(systemKey);
        Update(code, name, category, side, taxCategory, revenueAccountCode, manualPosting, priceIncludesTax);
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public TransactionCategory Category { get; private set; }
    public EntrySide Side { get; private set; }
    /// <summary>Which Phase 2 tax categories apply. None: not taxable.</summary>
    public ChargeCategory TaxCategory { get; private set; }
    public string? RevenueAccountCode { get; private set; }
    /// <summary>Set on the codes the system posts by itself; they can be renamed and remapped but not deactivated.</summary>
    public string? SystemKey { get; private set; }
    public bool ManualPosting { get; private set; }
    /// <summary>Prices entered for this code already include their taxes (e.g. POS totals); the taxes are backed out.</summary>
    public bool PriceIncludesTax { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public bool IsSystem => SystemKey is not null;
    public bool IsCharge => Category is TransactionCategory.Room or TransactionCategory.FoodAndBeverage or TransactionCategory.Minibar
        or TransactionCategory.Merchandise or TransactionCategory.Misc;

    public void Update(string code, string name, TransactionCategory category, EntrySide side, ChargeCategory taxCategory,
        string? revenueAccountCode, bool manualPosting, bool priceIncludesTax)
    {
        if (string.IsNullOrWhiteSpace(code)) throw new DomainException("A transaction code needs a code.");
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("A transaction code needs a name.");
        if (!Enum.IsDefined(category)) throw new DomainException("Unknown category.");
        if (!Enum.IsDefined(side)) throw new DomainException("Unknown side.");
        var expected = ExpectedSide(category);
        if (expected is { } e && side != e) throw new DomainException($"{category} codes post as {e}.");
        if (category is TransactionCategory.Tax or TransactionCategory.ServiceCharge or TransactionCategory.Deposit
            or TransactionCategory.Payment or TransactionCategory.Refund or TransactionCategory.Adjustment && taxCategory != ChargeCategory.None)
            throw new DomainException($"{category} codes are not taxed.");
        if (IsSystem && Category != default && category != Category) throw new DomainException("The category of a system code cannot change.");
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Category = category;
        Side = side;
        TaxCategory = taxCategory;
        RevenueAccountCode = Text.Clean(revenueAccountCode);
        ManualPosting = manualPosting && category is not (TransactionCategory.Tax or TransactionCategory.ServiceCharge or TransactionCategory.Deposit);
        PriceIncludesTax = priceIncludesTax && taxCategory != ChargeCategory.None;
    }

    public void SetActive(bool active)
    {
        if (!active && IsSystem) throw new DomainException("A system code cannot be deactivated.");
        IsActive = active;
    }

    /// <summary>The column a category posts to; null for Adjustment, which may be either (allowance credit, transfer both).</summary>
    public static EntrySide? ExpectedSide(TransactionCategory category) => category switch
    {
        TransactionCategory.Deposit or TransactionCategory.Payment => EntrySide.Credit,
        TransactionCategory.Adjustment => null,
        _ => EntrySide.Debit,
    };

    /// <summary>The Phase 2 tax category a code is taxed as.</summary>
    public static ChargeCategory DefaultTaxCategory(TransactionCategory category) => category switch
    {
        TransactionCategory.Room => ChargeCategory.Room,
        TransactionCategory.FoodAndBeverage => ChargeCategory.FoodAndBeverage,
        TransactionCategory.Minibar => ChargeCategory.Minibar,
        TransactionCategory.Merchandise or TransactionCategory.Misc => ChargeCategory.Other,
        _ => ChargeCategory.None,
    };
}

/// <summary>
/// A folio: the bill of one reservation room, or a group's master bill. It holds windows 1..8 (split folios, doc 4(e)).
/// Its balance is never stored: it is always Σ debit − Σ credit of its entries.
/// </summary>
public class Folio : BaseEntity, IPropertyScoped
{
    public const int MaxWindows = 8;

    private readonly List<FolioWindow> _windows = [];

    private Folio() { }

    private Folio(Guid propertyId, string number, FolioKind kind, string currencyCode, Guid? reservationId, Guid? reservationRoomId, Guid? groupId,
        PayeeType payeeType, Guid payeeId)
    {
        PropertyId = propertyId;
        Number = number;
        Kind = kind;
        CurrencyCode = currencyCode;
        ReservationId = reservationId;
        ReservationRoomId = reservationRoomId;
        GroupId = groupId;
        Status = FolioStatus.Open;
        _windows.Add(new FolioWindow(propertyId, Id, 1, payeeType, payeeId));
    }

    public static Folio ForReservationRoom(Guid propertyId, string number, string currencyCode, Guid reservationId, Guid reservationRoomId,
        PayeeType payeeType, Guid payeeId) =>
        new(propertyId, number, FolioKind.Reservation, currencyCode, reservationId, reservationRoomId, null, payeeType, payeeId);

    public static Folio ForGroup(Guid propertyId, string number, string currencyCode, Guid groupId, PayeeType payeeType, Guid payeeId) =>
        new(propertyId, number, FolioKind.GroupMaster, currencyCode, null, null, groupId, payeeType, payeeId);

    public Guid PropertyId { get; private set; }
    public string Number { get; private set; } = default!;
    public FolioKind Kind { get; private set; }
    public Guid? ReservationId { get; private set; }
    public Guid? ReservationRoomId { get; private set; }
    public Guid? GroupId { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public FolioStatus Status { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    public IReadOnlyCollection<FolioWindow> Windows => _windows;

    public FolioWindow Window(int number) =>
        _windows.SingleOrDefault(w => w.Number == number) ?? throw new DomainException($"Folio {Number} has no window {number}.");

    public FolioWindow AddWindow(PayeeType payeeType, Guid payeeId)
    {
        if (_windows.Count >= MaxWindows) throw new DomainException($"A folio can have at most {MaxWindows} windows.");
        if (Status == FolioStatus.Closed) throw new DomainException("The folio is closed.", "window_closed");
        var window = new FolioWindow(PropertyId, Id, _windows.Max(w => w.Number) + 1, payeeType, payeeId);
        _windows.Add(window);
        return window;
    }

    /// <summary>Gets window <paramref name="number"/>, adding windows up to it if needed (routing to "window 2" of a new folio).</summary>
    public FolioWindow EnsureWindow(int number, PayeeType payeeType, Guid payeeId)
    {
        if (number < 1 || number > MaxWindows) throw new DomainException($"Window numbers run from 1 to {MaxWindows}.");
        while (_windows.Max(w => w.Number) < number) AddWindow(payeeType, payeeId);
        return Window(number);
    }

    /// <summary>Closes the folio when every window is closed (called after a window closes).</summary>
    public void CloseIfAllWindowsClosed(DateTime nowUtc)
    {
        if (Status == FolioStatus.Open && _windows.All(w => w.Status == FolioStatus.Closed))
        {
            Status = FolioStatus.Closed;
            ClosedAtUtc = nowUtc;
        }
    }

    /// <summary>Reopens the folio and the given window (folio.adjust, reason audited by the caller).</summary>
    public void Reopen(int windowNumber)
    {
        Window(windowNumber).Reopen();
        Status = FolioStatus.Open;
        ClosedAtUtc = null;
    }
}

/// <summary>One window (1..8) of a folio, with its own payee. Entries belong to a window.</summary>
public class FolioWindow : BaseEntity, IPropertyScoped
{
    private FolioWindow() { }

    internal FolioWindow(Guid propertyId, Guid folioId, int number, PayeeType payeeType, Guid payeeId)
    {
        PropertyId = propertyId;
        FolioId = folioId;
        Number = number;
        Status = FolioStatus.Open;
        SetPayee(payeeType, payeeId);
    }

    public Guid PropertyId { get; private set; }
    public Guid FolioId { get; private set; }
    public int Number { get; private set; }
    public PayeeType PayeeType { get; private set; }
    public Guid? PayeeGuestId { get; private set; }
    public Guid? PayeeCompanyId { get; private set; }
    public FolioStatus Status { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    public bool IsOpen => Status == FolioStatus.Open;

    public void SetPayee(PayeeType type, Guid payeeId)
    {
        if (payeeId == Guid.Empty) throw new DomainException("Choose a payee.");
        PayeeType = type;
        PayeeGuestId = type == PayeeType.Guest ? payeeId : null;
        PayeeCompanyId = type == PayeeType.Company ? payeeId : null;
    }

    public void EnsureOpen()
    {
        if (!IsOpen) throw new DomainException($"Window {Number} is closed.", "window_closed");
    }

    public void Close(decimal balance, DateTime nowUtc)
    {
        EnsureOpen();
        if (balance != 0m) throw new DomainException($"Window {Number} has a balance of {balance:0.00}; settle or transfer it first.", "balance_not_zero");
        Status = FolioStatus.Closed;
        ClosedAtUtc = nowUtc;
    }

    internal void Reopen()
    {
        if (IsOpen) throw new DomainException($"Window {Number} is already open.");
        Status = FolioStatus.Open;
        ClosedAtUtc = null;
    }
}

/// <summary>
/// Sends charges to another window or folio as they are posted (split folios, doc 4(e)). Matches by category and/or code,
/// optionally within a date range. Rules never move entries already posted: those are transferred.
/// </summary>
public class RoutingRule : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private RoutingRule() { }

    public RoutingRule(Guid propertyId, Guid? reservationId, Guid? reservationRoomId, Guid? groupId, string description,
        IEnumerable<TransactionCategory> categories, IEnumerable<Guid> transactionCodeIds, DateOnly? from, DateOnly? to,
        Guid targetFolioId, int targetWindow)
    {
        if (reservationId is null && groupId is null) throw new DomainException("A routing rule belongs to a reservation or a group.");
        PropertyId = propertyId;
        ReservationId = reservationId;
        ReservationRoomId = reservationRoomId;
        GroupId = groupId;
        Update(description, categories, transactionCodeIds, from, to, targetFolioId, targetWindow);
    }

    public Guid PropertyId { get; private set; }
    public Guid? ReservationId { get; private set; }
    /// <summary>Null: every room of the reservation.</summary>
    public Guid? ReservationRoomId { get; private set; }
    public Guid? GroupId { get; private set; }
    public string Description { get; private set; } = default!;
    public List<TransactionCategory> Categories { get; private set; } = [];
    public List<Guid> TransactionCodeIds { get; private set; } = [];
    public DateOnly? FromDate { get; private set; }
    public DateOnly? ToDate { get; private set; }
    public Guid TargetFolioId { get; private set; }
    public int TargetWindow { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Update(string description, IEnumerable<TransactionCategory> categories, IEnumerable<Guid> transactionCodeIds,
        DateOnly? from, DateOnly? to, Guid targetFolioId, int targetWindow)
    {
        var cats = categories.Distinct().ToList();
        var codes = transactionCodeIds.Distinct().ToList();
        if (cats.Count == 0 && codes.Count == 0) throw new DomainException("Choose at least one category or transaction code.");
        if (cats.Any(c => c is TransactionCategory.Payment or TransactionCategory.Refund or TransactionCategory.Deposit))
            throw new DomainException("Payments, refunds and deposits are never routed.");
        if (from is { } f && to is { } t && t < f) throw new DomainException("The end date cannot be before the start date.");
        if (targetWindow < 1 || targetWindow > Folio.MaxWindows) throw new DomainException($"Window numbers run from 1 to {Folio.MaxWindows}.");
        if (targetFolioId == Guid.Empty) throw new DomainException("Choose a target folio.");
        Description = string.IsNullOrWhiteSpace(description) ? "Routing" : description.Trim();
        Categories = cats;
        TransactionCodeIds = codes;
        FromDate = from;
        ToDate = to;
        TargetFolioId = targetFolioId;
        TargetWindow = targetWindow;
    }

    public void SetActive(bool active) => IsActive = active;

    /// <summary>
    /// Whether this rule takes a charge on <paramref name="code"/> for <paramref name="date"/>, posted for
    /// <paramref name="reservationRoomId"/> of <paramref name="reservationId"/> (in <paramref name="groupId"/>).
    /// </summary>
    public bool Matches(TransactionCode code, DateOnly date, Guid? reservationId, Guid? reservationRoomId, Guid? groupId)
    {
        if (!IsActive) return false;
        if (ReservationId is { } r && r != reservationId) return false;
        if (ReservationRoomId is { } rr && rr != reservationRoomId) return false;
        if (ReservationId is null && GroupId is { } g && g != groupId) return false;
        if (FromDate is { } f && date < f) return false;
        if (ToDate is { } t && date > t) return false;
        if (code.Category is TransactionCategory.Payment or TransactionCategory.Refund or TransactionCategory.Deposit) return false;
        return Categories.Contains(code.Category) || TransactionCodeIds.Contains(code.Id);
    }

    /// <summary>Most specific first: a room rule beats a reservation rule, which beats a group rule.</summary>
    public int Specificity => ReservationRoomId is not null ? 3 : ReservationId is not null ? 2 : 1;
}
