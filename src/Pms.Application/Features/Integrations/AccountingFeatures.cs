using System.Globalization;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Guests;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reporting;
using Pms.Contracts.Common;
using Pms.Contracts.Integrations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using B = Pms.Domain.Billing;
using D = Pms.Domain.Integrations;

namespace Pms.Application.Features.Integrations;

// Accounting (doc 9(b)): one balanced journal per closed business date, by GL account, built from the night audit's revenue
// summaries (Phase 8) and the transaction codes' GL accounts (Phase 5). CSV first; vendor adapters receive the same lines.

public sealed record JournalLine(string Account, string Description, decimal Debit, decimal Credit, string? Code);

public sealed record Journal(DateOnly BusinessDate, string CurrencyCode, IReadOnlyList<JournalLine> Lines, IReadOnlyList<string> Warnings)
{
    public decimal TotalDebit => Lines.Sum(l => l.Debit);
    public decimal TotalCredit => Lines.Sum(l => l.Credit);
    public int Unmapped => Lines.Count(l => l.Account == AccountingRules.Unmapped);
}

/// <summary>The payload of an "accounting.journal" outbox message.</summary>
public sealed record AccountingJournalMessage(Guid ExportId, Guid PropertyId, DateOnly BusinessDate, int ExportVersion, string CurrencyCode,
    IReadOnlyList<JournalLine> Lines);

internal static class AccountingRules
{
    public const string Unmapped = "UNMAPPED";
    public const string MessageType = "accounting.journal";
    public const int MaxDatesPerRun = 7;

    public static byte[] Csv(Journal journal, int version)
    {
        var sb = new StringBuilder();
        sb.Append("Date,Account,Description,Debit,Credit,Currency,Code,Reference\r\n");
        var reference = $"PMS-{journal.BusinessDate:yyyyMMdd}-v{version}";
        foreach (var l in journal.Lines)
            sb.Append(string.Join(',', journal.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Q(l.Account), Q(l.Description),
                Cell.Of(l.Debit), Cell.Of(l.Credit), journal.CurrencyCode, Q(l.Code ?? ""), reference)).Append("\r\n");
        return Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    private static string Q(string value) => ReportCsv.Quote(ReportCsv.Protect(value));
}

/// <summary>Builds the journal of one business date. Every line has a debit or a credit; the guest-ledger line balances the folio side.</summary>
public sealed class AccountingJournalBuilder(IPmsDbContext db)
{
    public async Task<Journal> BuildAsync(DateOnly date, AdapterContext settings, CancellationToken ct)
    {
        var close = await db.LedgerCloses.AsNoTracking().Where(c => c.BusinessDate == date).OrderByDescending(c => c.PostedAtUtc).FirstOrDefaultAsync(ct)
                    ?? throw new DomainException($"{date:yyyy-MM-dd} has not been closed by the night audit.", "date_not_closed");
        var guestLedger = settings.Setting("guestLedgerAccount") ?? AccountingRules.Unmapped;
        var depositLedger = settings.Setting("depositLedgerAccount") ?? AccountingRules.Unmapped;
        var depositClearing = settings.Setting("depositClearingAccount") ?? AccountingRules.Unmapped;
        var warnings = new List<string>();

        // The summaries of the latest audit run of that date (a re-run replaces earlier rows only by being newer).
        var runId = close.AuditRunId;
        var rows = await db.DailyRevenueSummaries.AsNoTracking().Where(s => s.BusinessDate == date && s.AuditRunId == runId).ToListAsync(ct);
        var codeIds = rows.Select(r => r.TransactionCodeId).Distinct().ToList();
        var accounts = await db.TransactionCodes.AsNoTracking().Where(c => codeIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.RevenueAccountCode, ct);

        var lines = new List<JournalLine>();
        foreach (var g in rows.GroupBy(r => (r.TransactionCodeId, r.Code)).OrderBy(g => g.Key.Code))
        {
            var net = g.Sum(r => r.Net);
            if (net == 0m) continue;
            var account = accounts.GetValueOrDefault(g.Key.TransactionCodeId) is { Length: > 0 } a ? a : AccountingRules.Unmapped;
            if (account == AccountingRules.Unmapped) warnings.Add($"Transaction code {g.Key.Code} has no GL account.");
            var description = g.First().Description;
            // Charges (net debit on the folio) are revenue credits; payments and refunds (net credit) are debits to their clearing accounts.
            lines.Add(net > 0 ? new JournalLine(account, description, 0m, net, g.Key.Code) : new JournalLine(account, description, -net, 0m, g.Key.Code));
        }
        var folioNet = rows.Sum(r => r.Net);
        if (folioNet != 0m)
            lines.Add(folioNet > 0 ? new JournalLine(guestLedger, "Guest ledger movement", folioNet, 0m, null)
                                   : new JournalLine(guestLedger, "Guest ledger movement", 0m, -folioNet, null));

        // Advance deposits taken or returned before arrival: cash in, deposit ledger liability up.
        var deposits = await db.AdvanceDepositEntries.AsNoTracking().Where(e => e.BusinessDate == date
                && (e.Kind == B.DepositEntryKind.Received || e.Kind == B.DepositEntryKind.Refunded || e.Kind == B.DepositEntryKind.Void))
            .SumAsync(e => e.Kind == B.DepositEntryKind.Received ? e.Amount : -e.Amount, ct);
        if (deposits != 0m)
        {
            var abs = Math.Abs(deposits);
            lines.Add(deposits > 0 ? new JournalLine(depositClearing, "Advance deposits received", abs, 0m, null)
                                   : new JournalLine(depositClearing, "Advance deposits returned", 0m, abs, null));
            lines.Add(deposits > 0 ? new JournalLine(depositLedger, "Advance deposit ledger", 0m, abs, null)
                                   : new JournalLine(depositLedger, "Advance deposit ledger", abs, 0m, null));
        }
        if (guestLedger == AccountingRules.Unmapped || depositLedger == AccountingRules.Unmapped)
            warnings.Add("Set guestLedgerAccount, depositLedgerAccount and depositClearingAccount in the accounting interface settings.");
        return new Journal(date, close.CurrencyCode, lines, warnings.Distinct().ToList());
    }
}

/// <summary>Creates a new export version of a date: stores the CSV, records the export (insert-only) and queues delivery.</summary>
public sealed class AccountingExporter(IPmsDbContext db, AccountingJournalBuilder builder, IntegrationConfigs configs, IDocumentBlobStore blobs,
    IDateTimeProvider clock, ICurrentUser user)
{
    public async Task<D.AccountingExport> ExportAsync(D.IntegrationConfig config, DateOnly date, CancellationToken ct)
    {
        var journal = await builder.BuildAsync(date, configs.Context(config), ct);
        var version = (await db.AccountingExports.Where(e => e.BusinessDate == date).MaxAsync(e => (int?)e.ExportVersion, ct) ?? 0) + 1;
        var documentId = Guid.CreateVersion7();
        var fileName = $"journal-{date:yyyy-MM-dd}-v{version}.csv";
        await blobs.SaveAsync(BlobName(documentId), AccountingRules.Csv(journal, version), ct);
        var export = new D.AccountingExport(config.PropertyId, date, version, config.Adapter, journal.TotalDebit, journal.TotalCredit,
            journal.Lines.Count, journal.Unmapped, journal.Warnings.Count == 0 ? null : string.Join(" ", journal.Warnings), documentId, fileName,
            journal.CurrencyCode, clock.UtcNow);
        db.AccountingExports.Add(export);
        IntegrationOutbox.Enqueue(db, config, AccountingRules.MessageType, $"accounting:{date:yyyy-MM-dd}",
            new AccountingJournalMessage(export.Id, config.PropertyId, date, version, journal.CurrencyCode, journal.Lines), clock.UtcNow, user.CorrelationId);
        if (journal.Unmapped > 0)
            IntegrationAlerts.Raise(db, config.PropertyId, D.IntegrationKind.Accounting, D.AlertSeverity.Warning, "unmapped_gl",
                $"The journal of {date:yyyy-MM-dd} has {journal.Unmapped} line(s) without a GL account.", fileName);
        await db.SaveChangesAsync(ct);
        return export;
    }

    public static string BlobName(Guid documentId) => $"accounting/{documentId:N}.csv";
}

// ---------- Job ----------

public sealed class AccountingJobs(IPmsDbContext db, IntegrationConfigs configs, AccountingExporter exporter)
{
    /// <summary>Exports version 1 of every date closed since the interface was set up (at most 7 per run, oldest first).</summary>
    public async Task<int> ExportClosedDatesAsync(Guid propertyId, CancellationToken ct)
    {
        var config = await configs.ActiveAsync(D.IntegrationKind.Accounting, ct);
        if (config is null) return 0;
        var since = config.CreatedAtUtc;
        var exported = db.AccountingExports.Select(e => e.BusinessDate);
        var dates = await db.LedgerCloses.AsNoTracking().Where(c => c.PostedAtUtc >= since && !exported.Contains(c.BusinessDate))
            .Select(c => c.BusinessDate).Distinct().OrderBy(d => d).Take(AccountingRules.MaxDatesPerRun).ToListAsync(ct);
        foreach (var date in dates) await exporter.ExportAsync(config, date, ct);
        return dates.Count;
    }
}

// ---------- API ----------

public sealed record GetAccountingExportsQuery : PagedQuery, IRequest<PagedResponse<AccountingExportRow>>, IRequirePermission
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public string RequiredPermission => Permissions.Interfaces.AccountingExport;

    internal static readonly SortMap<D.AccountingExport> Sort = new("businessDate",
        SortMap<D.AccountingExport>.Key("businessDate", e => e.BusinessDate).Then(e => e.ExportVersion),
        SortMap<D.AccountingExport>.Key("posted", e => e.PostedAtUtc));
}

internal sealed class GetAccountingExportsQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetAccountingExportsQuery, PagedResponse<AccountingExportRow>>
{
    public async Task<PagedResponse<AccountingExportRow>> Handle(GetAccountingExportsQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var q = db.AccountingExports.AsNoTracking();
        if (request.From is { } f) q = q.Where(e => e.BusinessDate >= f);
        if (request.To is { } t) q = q.Where(e => e.BusinessDate <= t);
        var page = await GetAccountingExportsQuery.Sort.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        var keys = page.Items.Select(e => $"accounting:{e.BusinessDate:yyyy-MM-dd}").Distinct().ToList();
        var messages = await db.OutboxMessages.AsNoTracking().Where(m => m.PropertyId == p && m.MessageType == AccountingRules.MessageType)
            .Where(m => keys.Contains(m.OrderingKey))
            .Select(m => new { m.PayloadJson, m.Status, m.ExternalReference }).ToListAsync(cancellationToken);
        return page.Map(e =>
        {
            var m = messages.FirstOrDefault(x => x.PayloadJson.Contains(e.Id.ToString()));
            return new AccountingExportRow(e.Id, e.BusinessDate, e.ExportVersion, e.Adapter, e.TotalDebit, e.TotalCredit, e.Lines, e.UnmappedLines,
                e.Warnings, e.FileName, e.CurrencyCode, e.PostedAtUtc, m?.Status.Map<OutboxStatus>(), m?.ExternalReference);
        });
    }
}

public sealed record GetAccountingExportFileQuery(Guid Id) : IRequest<ReportFile>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.AccountingExport;
}

internal sealed class GetAccountingExportFileQueryHandler(IPmsDbContext db, IDocumentBlobStore blobs) : IRequestHandler<GetAccountingExportFileQuery, ReportFile>
{
    public async Task<ReportFile> Handle(GetAccountingExportFileQuery request, CancellationToken cancellationToken)
    {
        var e = await db.AccountingExports.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Accounting export", request.Id);
        var bytes = await blobs.ReadAsync(AccountingExporter.BlobName(e.DocumentId), cancellationToken) ?? throw new NotFoundException("Export file", request.Id);
        return new ReportFile(e.FileName, "text/csv", bytes);
    }
}

/// <summary>Exports a closed date again (a new version; earlier versions stay as they were).</summary>
public sealed record RunAccountingExportCommand(DateOnly BusinessDate) : IRequest<RunAccountingExportResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.AccountingExport;
}

internal sealed class RunAccountingExportCommandHandler(IntegrationConfigs configs, AccountingExporter exporter, ICurrentUser user)
    : IRequestHandler<RunAccountingExportCommand, RunAccountingExportResponse>
{
    public async Task<RunAccountingExportResponse> Handle(RunAccountingExportCommand request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var config = await configs.ActiveAsync(D.IntegrationKind.Accounting, cancellationToken)
                     ?? throw new DomainException("Set up and activate an accounting interface first.", IntegrationErrorCodes.NotConfigured);
        var export = await exporter.ExportAsync(config, request.BusinessDate, cancellationToken);
        return new RunAccountingExportResponse(export.Id, export.ExportVersion, export.Lines, export.UnmappedLines);
    }
}

/// <summary>Transaction codes and taxes that would land on UNMAPPED.</summary>
public sealed record GetGlMappingIssuesQuery : IRequest<IReadOnlyList<GlMappingIssue>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.AccountingExport;
}

internal sealed class GetGlMappingIssuesQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetGlMappingIssuesQuery, IReadOnlyList<GlMappingIssue>>
{
    public async Task<IReadOnlyList<GlMappingIssue>> Handle(GetGlMappingIssuesQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var codes = await db.TransactionCodes.AsNoTracking().Where(c => c.IsActive && (c.RevenueAccountCode == null || c.RevenueAccountCode == ""))
            .OrderBy(c => c.Code).Select(c => new GlMappingIssue("TransactionCode", c.Id, c.Code, c.Name)).ToListAsync(cancellationToken);
        var taxes = await db.TaxDefinitions.AsNoTracking().Where(t => t.IsActive && (t.RevenueAccountCode == null || t.RevenueAccountCode == ""))
            .OrderBy(t => t.Code).Select(t => new GlMappingIssue("Tax", t.Id, t.Code, t.Name)).ToListAsync(cancellationToken);
        return [.. codes, .. taxes];
    }
}
