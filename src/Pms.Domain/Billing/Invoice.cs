using Pms.Domain.Common;

namespace Pms.Domain.Billing;

public enum InvoiceType { Invoice = 1, CreditNote = 2 }

public enum InvoiceLineKind { Charge = 1, Tax = 2, Settlement = 3 }

/// <summary>Who an invoice is addressed to, copied when it is issued so it never changes afterwards.</summary>
public sealed record PartySnapshot(string Name, string? Address, string? RegistrationNo, string? SstRegistrationNo, string? TourismTaxRegistrationNo = null,
    string? Email = null);

/// <summary>
/// An issued tax invoice or credit note for one folio window (doc 4(g)). Insert-only: corrections are credit notes. The number is taken from
/// a gap-free sequence inside the issuing transaction. The PDF is rendered from these stored values.
/// </summary>
public class Invoice : BaseEntity, IPropertyScoped, IImmutableFinancialEntity
{
    public const int TemplateVersionCurrent = 1;

    private readonly List<InvoiceLine> _lines = [];
    private readonly List<InvoiceTaxLine> _taxLines = [];

    private Invoice() { }

    public Guid PropertyId { get; private set; }
    public string Number { get; private set; } = default!;
    public InvoiceType Type { get; private set; }
    public int SequenceYear { get; private set; }
    public int SequenceNumber { get; private set; }
    public Guid FolioId { get; private set; }
    public Guid WindowId { get; private set; }
    public int WindowNumber { get; private set; }
    public string FolioNumber { get; private set; } = default!;
    public Guid? ReservationId { get; private set; }
    public string? ConfirmationNumber { get; private set; }
    public string? GuestName { get; private set; }
    public string? RoomNumber { get; private set; }
    public DateOnly? Arrival { get; private set; }
    public DateOnly? Departure { get; private set; }
    public DateOnly IssueDate { get; private set; }
    public DateTime PostedAtUtc { get; private set; }
    public Guid? IssuedBy { get; private set; }
    public string CurrencyCode { get; private set; } = default!;

    public PayeeType PayeeType { get; private set; }
    public Guid? PayeeGuestId { get; private set; }
    public Guid? PayeeCompanyId { get; private set; }
    public string PayeeName { get; private set; } = default!;
    public string? PayeeAddress { get; private set; }
    public string? PayeeRegistrationNo { get; private set; }
    public string? PayeeSstRegistrationNo { get; private set; }
    public string? PayeeEmail { get; private set; }

    public string SellerName { get; private set; } = default!;
    public string? SellerAddress { get; private set; }
    public string? SellerRegistrationNo { get; private set; }
    public string? SellerSstRegistrationNo { get; private set; }
    public string? SellerTourismTaxRegistrationNo { get; private set; }

    /// <summary>Charges and allowances without tax lines.</summary>
    public decimal Subtotal { get; private set; }
    public decimal TaxTotal { get; private set; }
    /// <summary>Subtotal + taxes.</summary>
    public decimal Total { get; private set; }
    /// <summary>Payments, deposits and refunds on the window when issued (credits positive).</summary>
    public decimal Settled { get; private set; }
    public decimal BalanceDue { get; private set; }

    /// <summary>For a credit note: the invoice it reverses.</summary>
    public Guid? CreditedInvoiceId { get; private set; }
    public string? Reason { get; private set; }
    public int TemplateVersion { get; private set; }

    public IReadOnlyCollection<InvoiceLine> Lines => _lines;
    public IReadOnlyCollection<InvoiceTaxLine> TaxLines => _taxLines;

    public static string FormatNumber(string propertyCode, InvoiceType type, int year, int number) =>
        $"{propertyCode.ToUpperInvariant()}-{(type == InvoiceType.Invoice ? "INV" : "CN")}-{year:0000}-{number:000000}";

    /// <summary>
    /// Issues an invoice for the uninvoiced charge lines of a window. <paramref name="charges"/> are the window's live charge, child and
    /// allowance entries not yet on an invoice; <paramref name="settlements"/> are its payments, deposits and refunds.
    /// </summary>
    public static Invoice Issue(string propertyCode, int number, Folio folio, FolioWindow window, IReadOnlyList<FolioEntry> charges,
        IReadOnlyList<FolioEntry> settlements, decimal windowBalance, PartySnapshot seller, PartySnapshot payee, StayInfo? stay, PostingContext ctx)
    {
        if (charges.Count == 0) throw new DomainException("There is nothing new to invoice in this window.", "nothing_to_invoice");
        var inv = New(propertyCode, InvoiceType.Invoice, number, folio, window, seller, payee, stay, ctx, null);
        var line = 0;
        foreach (var e in charges.OrderBy(e => e.ServiceDate).ThenBy(e => e.PostedAtUtc).ThenBy(e => e.ParentEntryId is null ? 0 : 1))
            inv._lines.Add(new InvoiceLine(inv, ++line, e.Id, e.ServiceDate, e.Code, e.Description, e.Quantity, e.UnitPrice, e.Net,
                e.TaxCode is null ? InvoiceLineKind.Charge : InvoiceLineKind.Tax, e.TaxCode));
        foreach (var e in settlements.OrderBy(e => e.PostedAtUtc))
            inv._lines.Add(new InvoiceLine(inv, ++line, e.Id, e.ServiceDate, e.Code, e.Description, 1m, null, e.Net, InvoiceLineKind.Settlement, null));

        foreach (var g in charges.Where(e => e.TaxCode is not null).GroupBy(e => e.TaxCode!).OrderBy(g => g.Key, StringComparer.Ordinal))
            inv._taxLines.Add(new InvoiceTaxLine(inv, g.Key, g.First().Description, g.Sum(e => e.Net)));

        inv.TaxTotal = charges.Where(e => e.TaxCode is not null).Sum(e => e.Net);
        inv.Subtotal = charges.Where(e => e.TaxCode is null).Sum(e => e.Net);
        inv.Total = inv.Subtotal + inv.TaxTotal;
        inv.Settled = -settlements.Sum(e => e.Net);
        inv.BalanceDue = windowBalance;
        return inv;
    }

    /// <summary>A full reversal of <paramref name="original"/> with its own number from the credit-note sequence.</summary>
    public static Invoice CreditNoteFor(Invoice original, string propertyCode, int number, Folio folio, FolioWindow window, string reason, PostingContext ctx)
    {
        if (original.Type != InvoiceType.Invoice) throw new DomainException("Only an invoice can be credited.");
        var r = Text.Clean(reason) ?? throw new DomainException("A reason is required.");
        var payee = new PartySnapshot(original.PayeeName, original.PayeeAddress, original.PayeeRegistrationNo, original.PayeeSstRegistrationNo, null,
            original.PayeeEmail);
        var seller = new PartySnapshot(original.SellerName, original.SellerAddress, original.SellerRegistrationNo, original.SellerSstRegistrationNo,
            original.SellerTourismTaxRegistrationNo);
        var stay = original.ConfirmationNumber is null && original.GuestName is null ? null
            : new StayInfo(original.ReservationId, original.ConfirmationNumber, original.GuestName, original.RoomNumber, original.Arrival, original.Departure);
        var cn = New(propertyCode, InvoiceType.CreditNote, number, folio, window, seller, payee, stay, ctx, r.Length > FolioEntry.MaxReasonLength ? r[..FolioEntry.MaxReasonLength] : r);
        cn.PayeeType = original.PayeeType;
        cn.PayeeGuestId = original.PayeeGuestId;
        cn.PayeeCompanyId = original.PayeeCompanyId;
        cn.CreditedInvoiceId = original.Id;
        var n = 0;
        foreach (var l in original._lines.Where(l => l.Kind != InvoiceLineKind.Settlement).OrderBy(l => l.LineNumber))
            cn._lines.Add(new InvoiceLine(cn, ++n, l.FolioEntryId, l.Date, l.Code, l.Description, l.Quantity, l.UnitPrice, -l.Amount, l.Kind, l.TaxCode));
        foreach (var t in original._taxLines) cn._taxLines.Add(new InvoiceTaxLine(cn, t.TaxCode, t.Name, -t.Amount));
        cn.Subtotal = -original.Subtotal;
        cn.TaxTotal = -original.TaxTotal;
        cn.Total = -original.Total;
        cn.Settled = 0m;
        cn.BalanceDue = 0m;
        return cn;
    }

    private static Invoice New(string propertyCode, InvoiceType type, int number, Folio folio, FolioWindow window, PartySnapshot seller,
        PartySnapshot payee, StayInfo? stay, PostingContext ctx, string? reason)
    {
        var year = ctx.BusinessDate.Year;
        return new Invoice
        {
            PropertyId = ctx.PropertyId,
            Number = FormatNumber(propertyCode, type, year, number),
            Type = type,
            SequenceYear = year,
            SequenceNumber = number,
            FolioId = folio.Id,
            WindowId = window.Id,
            WindowNumber = window.Number,
            FolioNumber = folio.Number,
            ReservationId = stay?.ReservationId ?? folio.ReservationId,
            ConfirmationNumber = stay?.ConfirmationNumber,
            GuestName = stay?.GuestName,
            RoomNumber = stay?.RoomNumber,
            Arrival = stay?.Arrival,
            Departure = stay?.Departure,
            IssueDate = ctx.BusinessDate,
            PostedAtUtc = ctx.NowUtc,
            IssuedBy = ctx.ActorId,
            CurrencyCode = folio.CurrencyCode,
            PayeeType = window.PayeeType,
            PayeeGuestId = window.PayeeGuestId,
            PayeeCompanyId = window.PayeeCompanyId,
            PayeeName = payee.Name,
            PayeeAddress = payee.Address,
            PayeeRegistrationNo = payee.RegistrationNo,
            PayeeSstRegistrationNo = payee.SstRegistrationNo,
            PayeeEmail = payee.Email,
            SellerName = seller.Name,
            SellerAddress = seller.Address,
            SellerRegistrationNo = seller.RegistrationNo,
            SellerSstRegistrationNo = seller.SstRegistrationNo,
            SellerTourismTaxRegistrationNo = seller.TourismTaxRegistrationNo,
            Reason = reason,
            TemplateVersion = TemplateVersionCurrent,
        };
    }
}

public sealed record StayInfo(Guid? ReservationId, string? ConfirmationNumber, string? GuestName, string? RoomNumber, DateOnly? Arrival, DateOnly? Departure);

/// <summary>One line of an issued invoice. Its row in this table is what marks the folio entry as invoiced. Insert-only.</summary>
public class InvoiceLine : IPropertyScoped, IImmutableFinancialEntity
{
    private InvoiceLine() { }

    internal InvoiceLine(Invoice invoice, int lineNumber, Guid folioEntryId, DateOnly date, string code, string description, decimal quantity,
        decimal? unitPrice, decimal amount, InvoiceLineKind kind, string? taxCode)
    {
        Id = Guid.CreateVersion7();
        PropertyId = invoice.PropertyId;
        InvoiceId = invoice.Id;
        LineNumber = lineNumber;
        FolioEntryId = folioEntryId;
        Date = date;
        Code = code;
        Description = description;
        Quantity = quantity;
        UnitPrice = unitPrice;
        Amount = amount;
        Kind = kind;
        TaxCode = taxCode;
        PostedAtUtc = invoice.PostedAtUtc;
        IsCreditNote = invoice.Type == InvoiceType.CreditNote;
    }

    public Guid Id { get; private set; }
    public Guid PropertyId { get; private set; }
    public Guid InvoiceId { get; private set; }
    public int LineNumber { get; private set; }
    public Guid FolioEntryId { get; private set; }
    public DateOnly Date { get; private set; }
    public string Code { get; private set; } = default!;
    public string Description { get; private set; } = default!;
    public decimal Quantity { get; private set; }
    public decimal? UnitPrice { get; private set; }
    /// <summary>Debit − credit of the entry (negative on a credit note).</summary>
    public decimal Amount { get; private set; }
    public InvoiceLineKind Kind { get; private set; }
    public string? TaxCode { get; private set; }
    public bool IsCreditNote { get; private set; }
    public DateTime PostedAtUtc { get; private set; }
}

/// <summary>Total per tax code on an issued invoice (the sum of its tax lines, never recalculated). Insert-only.</summary>
public class InvoiceTaxLine : IPropertyScoped, IImmutableFinancialEntity
{
    private InvoiceTaxLine() { }

    internal InvoiceTaxLine(Invoice invoice, string taxCode, string name, decimal amount)
    {
        Id = Guid.CreateVersion7();
        PropertyId = invoice.PropertyId;
        InvoiceId = invoice.Id;
        TaxCode = taxCode;
        Name = name;
        Amount = amount;
        PostedAtUtc = invoice.PostedAtUtc;
    }

    public Guid Id { get; private set; }
    public Guid PropertyId { get; private set; }
    public Guid InvoiceId { get; private set; }
    public string TaxCode { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public decimal Amount { get; private set; }
    public DateTime PostedAtUtc { get; private set; }
}

/// <summary>Gap-free number sequence per property, document type and year. Incremented in SQL inside the issuing transaction.</summary>
public class DocumentSequence : Reservations.ITechnicalRecord
{
    public const string Invoice = "INV";
    public const string CreditNote = "CN";
    public const string Folio = "FOLIO";
    public const string MaintenanceTicket = "MT";

    public Guid PropertyId { get; private set; }
    public string DocumentType { get; private set; } = default!;
    public int Year { get; private set; }
    public int LastNumber { get; private set; }
}
