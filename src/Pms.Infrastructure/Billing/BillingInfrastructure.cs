using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Pms.Application.Features.Billing;
using Pms.Contracts.Billing;
using Pms.Infrastructure.Persistence;

namespace Pms.Infrastructure.Billing;

/// <summary>Row locks on folio windows and reservations, plus transaction-scoped advisory locks (Phase 5 plan, section 3).</summary>
internal sealed class FolioLock(PmsDbContext db) : IFolioLock
{
    public async Task LockWindowsAsync(IEnumerable<Guid> windowIds, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var ids = windowIds.Distinct().OrderBy(x => x).ToArray();
        if (ids.Length == 0) return;
        await db.Database.ExecuteSqlRawAsync(
            "SELECT 1 FROM folio_windows WHERE id = ANY(@ids) ORDER BY id FOR UPDATE",
            [new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = ids }], cancellationToken);
    }

    public async Task LockKeyAsync(string key, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var hash = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(@k)",
            [new NpgsqlParameter("k", NpgsqlDbType.Bigint) { Value = hash }], cancellationToken);
    }

    public async Task LockReservationAsync(Guid reservationId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM reservations WHERE id = @id FOR UPDATE",
            [new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = reservationId }], cancellationToken);
    }

    public async Task LockRoomsAsync(IEnumerable<Guid> roomIds, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var ids = roomIds.Distinct().OrderBy(x => x).ToArray();
        if (ids.Length == 0) return;
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM rooms WHERE id = ANY(@ids) ORDER BY id FOR UPDATE",
            [new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = ids }], cancellationToken);
    }

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Folio locks need a transaction: run the work through ITransactionRunner.");
    }
}

/// <summary>
/// Gap-free numbers: the sequence row is created if missing, then incremented and returned in one statement inside the caller's transaction.
/// The row stays locked until commit; a rollback undoes the increment, so a failed issue never leaves a gap.
/// </summary>
internal sealed class DocumentNumbers(PmsDbContext db) : IDocumentNumbers
{
    public async Task<int> NextAsync(Guid propertyId, string documentType, int year, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Document numbers are taken inside the issuing transaction.");
        return await db.Database.SqlQueryRaw<int>(
                """
                INSERT INTO document_sequences (property_id, document_type, year, last_number) VALUES (@property, @type, @year, 1)
                ON CONFLICT (property_id, document_type, year) DO UPDATE SET last_number = document_sequences.last_number + 1
                RETURNING last_number AS "Value"
                """,
                new NpgsqlParameter("property", NpgsqlDbType.Uuid) { Value = propertyId },
                new NpgsqlParameter("type", NpgsqlDbType.Varchar) { Value = documentType },
                new NpgsqlParameter("year", NpgsqlDbType.Integer) { Value = year })
            .AsAsyncEnumerable().FirstAsync(cancellationToken);
    }
}

/// <summary>
/// Stand-in gateway until Phase 9: approves any token except ones starting with "decline", and returns a reference, an authorisation code,
/// a brand and the last four digits derived from the token. It never sees a card number.
/// </summary>
internal sealed class FakePaymentGateway : IPaymentGateway
{
    public Task<GatewayResult> ChargeAsync(GatewayChargeRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Token)) return Task.FromResult(GatewayResult.Declined("A card token is required."));
        if (request.Token.StartsWith("decline", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(GatewayResult.Declined("Declined by the issuer (test token)."));
        var digits = new string(request.Token.Where(char.IsAsciiDigit).ToArray());
        var last4 = digits.Length >= 4 ? digits[^4..] : "4242";
        var brand = request.Token.StartsWith("mc", StringComparison.OrdinalIgnoreCase) ? "Mastercard" : "Visa";
        return Task.FromResult(new GatewayResult(true, "fake_" + Guid.NewGuid().ToString("N")[..16], Random.Shared.Next(100000, 999999).ToString(CultureInfo.InvariantCulture),
            brand, last4, null));
    }

    public Task<GatewayResult> RefundAsync(string gatewayReference, decimal amount, string currencyCode, CancellationToken cancellationToken) =>
        Task.FromResult(gatewayReference.StartsWith("fake_", StringComparison.Ordinal)
            ? new GatewayResult(true, "fakerf_" + Guid.NewGuid().ToString("N")[..16], null, null, null, null)
            : GatewayResult.Declined("Unknown transaction."));

    public Task<GatewayResult> VoidAsync(string gatewayReference, CancellationToken cancellationToken) =>
        Task.FromResult(gatewayReference.StartsWith("fake_", StringComparison.Ordinal)
            ? new GatewayResult(true, gatewayReference, null, null, null, null)
            : GatewayResult.Declined("Unknown transaction."));

    public Task<GatewayResult> AuthorizeAsync(GatewayChargeRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Token)) return Task.FromResult(GatewayResult.Declined("A card token is required."));
        if (request.Token.StartsWith("decline", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(GatewayResult.Declined("Declined by the issuer (test token)."));
        var digits = new string(request.Token.Where(char.IsAsciiDigit).ToArray());
        return Task.FromResult(new GatewayResult(true, "fakeauth_" + Guid.NewGuid().ToString("N")[..16],
            Random.Shared.Next(100000, 999999).ToString(CultureInfo.InvariantCulture),
            request.Token.StartsWith("mc", StringComparison.OrdinalIgnoreCase) ? "Mastercard" : "Visa", digits.Length >= 4 ? digits[^4..] : "4242", null));
    }

    /// <summary>A capture becomes an ordinary card transaction (fake_…), so it can be refunded like a payment.</summary>
    public Task<GatewayResult> CaptureAsync(string authorizationReference, decimal amount, string currencyCode, CancellationToken cancellationToken) =>
        Task.FromResult(authorizationReference.StartsWith("fakeauth_", StringComparison.Ordinal)
            ? new GatewayResult(true, "fake_" + Guid.NewGuid().ToString("N")[..16], null, null, null, null)
            : GatewayResult.Declined("Unknown authorisation."));

    public Task<GatewayResult> ReleaseAsync(string authorizationReference, CancellationToken cancellationToken) =>
        Task.FromResult(authorizationReference.StartsWith("fakeauth_", StringComparison.Ordinal)
            ? new GatewayResult(true, authorizationReference, null, null, null, null)
            : GatewayResult.Declined("Unknown authorisation."));
}

/// <summary>Invoices and folio print-outs as PDF, drawn from the stored values with <see cref="SimplePdf"/>.</summary>
internal sealed class BillingPdfRenderer : IBillingPdfRenderer
{
    private const float Left = 40f, Right = 555f, Bottom = 790f;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public byte[] RenderInvoice(InvoiceDetail i)
    {
        var pdf = new SimplePdf();
        var title = i.Type == InvoiceType.CreditNote ? "CREDIT NOTE" : "TAX INVOICE";
        float y = 0;

        void Header()
        {
            pdf.NewPage();
            y = 50;
            pdf.Text(Left, y, i.SellerName, 15, bold: true);
            pdf.Text(Right, y, title, 15, bold: true, align: SimplePdf.Align.Right);
            y += 16;
            if (i.SellerAddress is { } a) { pdf.Text(Left, y, SimplePdf.Fit(a, 320, 8), 8); }
            pdf.Text(Right, y, i.Number, 10, bold: true, align: SimplePdf.Align.Right);
            y += 12;
            var reg = string.Join("   ", new[] { Label("Company No", i.SellerRegistrationNo), Label("SST No", i.SellerSstRegistrationNo),
                Label("Tourism Tax No", i.SellerTourismTaxRegistrationNo) }.Where(s => s is not null));
            pdf.Text(Left, y, SimplePdf.Fit(reg, 330, 8), 8);
            pdf.Text(Right, y, $"Date {i.IssueDate:dd MMM yyyy}", 9, align: SimplePdf.Align.Right);
            y += 10;
            pdf.Line(Left, y, Right, y, 1f);
            y += 16;
        }

        Header();
        pdf.Text(Left, y, "Bill to", 8, bold: true);
        pdf.Text(330, y, "Stay", 8, bold: true);
        y += 12;
        pdf.Text(Left, y, SimplePdf.Fit(i.PayeeName, 270, 10, true), 10, bold: true);
        pdf.Text(330, y, SimplePdf.Fit(string.Join("  ", new[] { i.ConfirmationNumber, i.GuestName }.Where(s => s is not null)), 225, 9), 9);
        y += 12;
        if (i.PayeeAddress is { } pa) pdf.Text(Left, y, SimplePdf.Fit(pa, 270, 8), 8);
        if (i.Arrival is { } arr && i.Departure is { } dep)
            pdf.Text(330, y, $"{arr:dd MMM yyyy} - {dep:dd MMM yyyy}{(i.RoomNumber is { } rn ? "   Room " + rn : "")}", 9);
        y += 12;
        var payeeReg = string.Join("   ", new[] { Label("Reg No", i.PayeeRegistrationNo), Label("SST No", i.PayeeSstRegistrationNo) }.Where(s => s is not null));
        if (payeeReg.Length > 0) pdf.Text(Left, y, payeeReg, 8);
        pdf.Text(330, y, $"Folio {i.FolioNumber} / window {i.WindowNumber}", 8);
        y += 12;
        if (i.Type == InvoiceType.CreditNote)
        {
            pdf.Text(Left, y, SimplePdf.Fit($"Credits invoice {i.CreditedInvoiceNumber}. Reason: {i.Reason}", Right - Left, 9), 9);
            y += 12;
        }
        y += 8;

        void TableHeader()
        {
            pdf.Text(Left, y, "Date", 8, bold: true);
            pdf.Text(100, y, "Code", 8, bold: true);
            pdf.Text(145, y, "Description", 8, bold: true);
            pdf.Text(440, y, "Qty", 8, bold: true, align: SimplePdf.Align.Right);
            pdf.Text(Right, y, $"Amount ({i.CurrencyCode})", 8, bold: true, align: SimplePdf.Align.Right);
            y += 4;
            pdf.Line(Left, y, Right, y);
            y += 12;
        }

        TableHeader();
        foreach (var l in i.Lines.Where(l => l.Kind != InvoiceLineKind.Settlement))
        {
            if (y > Bottom) { Header(); TableHeader(); }
            var indent = l.Kind == InvoiceLineKind.Tax ? 10f : 0f;
            pdf.Text(Left, y, l.Date.ToString("dd MMM yy", Inv), 8);
            pdf.Text(100, y, l.Code, 8);
            pdf.Text(145 + indent, y, SimplePdf.Fit(l.Description, 270 - indent, 8), 8);
            if (l.Kind == InvoiceLineKind.Charge) pdf.Text(440, y, l.Quantity.ToString("0.###", Inv), 8, align: SimplePdf.Align.Right);
            pdf.Text(Right, y, Money(l.Amount), 8, align: SimplePdf.Align.Right);
            y += 12;
        }
        y += 4;
        pdf.Line(330, y, Right, y);
        y += 14;

        void Total(string label, decimal value, bool bold = false)
        {
            if (y > Bottom) Header();
            pdf.Text(450, y, label, 9, bold, SimplePdf.Align.Right);
            pdf.Text(Right, y, Money(value), 9, bold, SimplePdf.Align.Right);
            y += 13;
        }

        Total("Subtotal", i.Subtotal);
        foreach (var t in i.TaxLines) Total(SimplePdf.Fit(t.Name, 200, 9), t.Amount);
        Total("Total", i.Total, bold: true);
        var settlements = i.Lines.Where(l => l.Kind == InvoiceLineKind.Settlement).ToList();
        if (settlements.Count > 0)
        {
            y += 6;
            foreach (var s in settlements) Total(SimplePdf.Fit($"{s.Description} {s.Date:dd MMM}", 260, 9), s.Amount);
            Total("Balance due", i.BalanceDue, bold: true);
        }

        y = Math.Max(y + 20, 800);
        pdf.Text(Left, Math.Min(y, 815), $"{title} {i.Number}. Issued {i.IssuedAtUtc:yyyy-MM-dd HH:mm} UTC{(i.IssuedBy is { } by ? " by " + by : "")}.", 7);
        return pdf.Save();
    }

    public byte[] RenderFolio(FolioDetail f, int windowNumber, IReadOnlyList<FolioEntryDto> entries)
    {
        var pdf = new SimplePdf();
        var w = f.Windows.Single(x => x.Number == windowNumber);
        float y = 0;

        void Header()
        {
            pdf.NewPage();
            y = 50;
            pdf.Text(Left, y, $"Folio {f.Number} / window {windowNumber}", 14, bold: true);
            pdf.Text(Right, y, "NOT A TAX INVOICE", 10, bold: true, align: SimplePdf.Align.Right);
            y += 14;
            pdf.Text(Left, y, SimplePdf.Fit($"{w.PayeeName}   {f.ConfirmationNumber ?? f.GroupCode}   {f.GuestName}", 380, 9), 9);
            pdf.Text(Right, y, $"Printed for business date {f.BusinessDate:dd MMM yyyy}", 8, align: SimplePdf.Align.Right);
            y += 10;
            pdf.Line(Left, y, Right, y, 1f);
            y += 14;
            pdf.Text(Left, y, "Date", 8, bold: true);
            pdf.Text(92, y, "Code", 8, bold: true);
            pdf.Text(130, y, "Description", 8, bold: true);
            pdf.Text(410, y, "Debit", 8, bold: true, align: SimplePdf.Align.Right);
            pdf.Text(480, y, "Credit", 8, bold: true, align: SimplePdf.Align.Right);
            pdf.Text(Right, y, "Balance", 8, bold: true, align: SimplePdf.Align.Right);
            y += 4;
            pdf.Line(Left, y, Right, y);
            y += 12;
        }

        Header();
        foreach (var e in entries.Where(e => e.WindowNumber == windowNumber))
        {
            if (y > Bottom) Header();
            var indent = e.ParentEntryId is null ? 0f : 10f;
            pdf.Text(Left, y, e.ServiceDate.ToString("dd MMM yy", Inv), 8);
            pdf.Text(92, y, e.Code, 8);
            var desc = e.Description + (e.Kind is EntryKind.Void ? " (void)" : e.IsVoided ? " (voided)" : "");
            pdf.Text(130 + indent, y, SimplePdf.Fit(desc, 230 - indent, 8), 8);
            if (e.Debit != 0) pdf.Text(410, y, Money(e.Debit), 8, align: SimplePdf.Align.Right);
            if (e.Credit != 0) pdf.Text(480, y, Money(e.Credit), 8, align: SimplePdf.Align.Right);
            pdf.Text(Right, y, Money(e.RunningBalance), 8, align: SimplePdf.Align.Right);
            y += 12;
        }
        y += 4;
        pdf.Line(380, y, Right, y);
        y += 14;
        pdf.Text(480, y, $"Balance ({f.CurrencyCode})", 9, bold: true, align: SimplePdf.Align.Right);
        pdf.Text(Right, y, Money(w.Balance), 9, bold: true, align: SimplePdf.Align.Right);
        return pdf.Save();
    }

    private static string Money(decimal v) => v.ToString("#,##0.00;-#,##0.00", Inv);
    private static string? Label(string label, string? value) => string.IsNullOrWhiteSpace(value) ? null : $"{label} {value}";
}
