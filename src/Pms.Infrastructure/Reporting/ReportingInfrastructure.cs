using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pms.Application.Features.Reporting;
using Pms.Contracts.Reporting;
using Pms.Infrastructure.Billing;
using Pms.Infrastructure.Persistence;
using Pms.Infrastructure.Reservations;
using D = Pms.Domain.Reporting;

namespace Pms.Infrastructure.Reporting;

/// <summary>
/// Report PDFs with SimplePdf (no third-party package, global rule 13): A4 landscape, a header block on the first page, each sheet as a
/// section with its title, the column header repeated on every page, totals and notes after the rows, and "page n of m" in the footer.
/// </summary>
public sealed class SimplePdfReportRenderer : IReportPdfRenderer
{
    private const float Margin = 32f;
    private const float RowHeight = 13f;
    private const float FontSize = 7.5f;

    public byte[] Render(ReportDocument document)
    {
        var pdf = new SimplePdf(landscape: true);
        var width = pdf.Width - 2 * Margin;
        var bottom = pdf.Height - Margin - 18f;
        var y = 0f;
        var pages = 0;

        void NewPage()
        {
            pdf.NewPage();
            pages++;
            pdf.Text(Margin, Margin + 4f, SimplePdf.Fit($"{document.PropertyName} - {document.Title}", width - 120f, 9f, true), 9f, true);
            pdf.Line(Margin, Margin + 9f, Margin + width, Margin + 9f);
            y = Margin + 24f;
        }

        NewPage();
        pdf.Text(Margin, y, SimplePdf.Fit(document.Title, width, 15f, true), 15f, true);
        y += 18f;
        foreach (var line in document.Header)
        {
            pdf.Text(Margin, y, SimplePdf.Fit(line, width, 8.5f), 8.5f);
            y += 12f;
        }
        pdf.Text(Margin, y, $"Amounts in {document.CurrencyCode}.", 8.5f);
        y += 18f;

        foreach (var sheet in document.Sheets)
        {
            var widths = Widths(sheet, width);
            void Header()
            {
                var x = Margin;
                for (var i = 0; i < sheet.Columns.Count; i++)
                {
                    var c = sheet.Columns[i];
                    var right = IsNumber(c.Kind);
                    var text = SimplePdf.Fit(c.Header, widths[i] - 12f, FontSize, true);
                    pdf.Text(right ? x + widths[i] - 10f : x + 2f, y, text, FontSize, true, right ? SimplePdf.Align.Right : SimplePdf.Align.Left);
                    x += widths[i];
                }
                pdf.Line(Margin, y + 3f, Margin + width, y + 3f);
                y += RowHeight;
            }
            void Row(ReportRow row, bool bold)
            {
                if (y > bottom) { NewPage(); Header(); }
                var x = Margin;
                for (var i = 0; i < sheet.Columns.Count; i++)
                {
                    var c = sheet.Columns[i];
                    var right = IsNumber(c.Kind);
                    var text = SimplePdf.Fit(Cell.Display(i < row.Cells.Count ? row.Cells[i] : null, c.Kind), widths[i] - 12f, FontSize, bold);
                    pdf.Text(right ? x + widths[i] - 10f : x + 2f, y, text, FontSize, bold, right ? SimplePdf.Align.Right : SimplePdf.Align.Left);
                    x += widths[i];
                }
                y += RowHeight;
            }

            if (y > bottom - 60f) NewPage();
            pdf.Text(Margin, y, SimplePdf.Fit(sheet.Title, width, 11f, true), 11f, true);
            y += 15f;
            Header();
            if (sheet.Rows.Count == 0)
            {
                pdf.Text(Margin + 2f, y, "Nothing to show.", FontSize);
                y += RowHeight;
            }
            foreach (var row in sheet.Rows) Row(row, false);
            if (sheet.Totals is not null)
            {
                pdf.Line(Margin, y - RowHeight + 3f, Margin + width, y - RowHeight + 3f);
                Row(sheet.Totals, true);
            }
            foreach (var note in sheet.Notes)
            {
                if (y > bottom) NewPage();
                pdf.Text(Margin, y + 2f, SimplePdf.Fit(note, width, 7f), 7f);
                y += 11f;
            }
            y += 14f;
        }

        // Footer: page numbers need the final count, so they are drawn last on each page.
        return pdf.SaveWithFooter((page, total) => $"Page {page} of {total}", Margin);
    }

    private static bool IsNumber(ReportColumnKind kind) => kind is ReportColumnKind.Integer or ReportColumnKind.Decimal or ReportColumnKind.Money or ReportColumnKind.Percent;

    /// <summary>
    /// Each column gets the width of its widest text (header or one of the first 500 cells, as displayed), capped so one long column cannot
    /// crowd the others out; then all are scaled to the page. Cells wider than their column are shortened with an ellipsis.
    /// </summary>
    private static float[] Widths(ReportSheet sheet, float total)
    {
        const float pad = 16f; // room for the gap after right-aligned numbers
        var cap = total * 0.3f;
        var rows = sheet.Rows.Take(500).Concat(sheet.Totals is null ? [] : [sheet.Totals]).ToList();
        var natural = sheet.Columns.Select((c, i) =>
        {
            var widest = SimplePdf.Measure(c.Header, FontSize, true);
            foreach (var r in rows)
                if (i < r.Cells.Count) widest = Math.Max(widest, SimplePdf.Measure(Cell.Display(r.Cells[i], c.Kind), FontSize));
            return Math.Min(cap, widest + pad);
        }).ToArray();
        var sum = natural.Sum();
        return sum <= 0f ? natural : natural.Select(w => w / sum * total).ToArray();
    }
}

/// <summary>An in-process queue of audit runs to execute (manual runs, resumes and overrides).</summary>
public sealed class NightAuditQueue : INightAuditQueue
{
    private readonly Channel<(Guid PropertyId, Guid RunId)> _channel = Channel.CreateUnbounded<(Guid, Guid)>();

    public ChannelReader<(Guid PropertyId, Guid RunId)> Reader => _channel.Reader;

    public void Enqueue(Guid propertyId, Guid runId) => _channel.Writer.TryWrite((propertyId, runId));
}

/// <summary>
/// Executes queued audit runs in the background, each in its own scope (System actor, property selected) under the same per-property
/// advisory lock as the scheduled <c>night-audit</c> job, so a run never executes twice at once. On start it marks runs left Running by a
/// stopped process as Failed (they can be resumed) and picks up Pending ones.
/// </summary>
public sealed class NightAuditWorker(NightAuditQueue queue, IServiceScopeFactory scopes, ILogger<NightAuditWorker> logger) : BackgroundService
{

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Recovery runs beside the queue and retries: the database may not be ready yet (e.g. migrations still running). It only touches runs
        // with no activity since this worker started, so a late retry never takes a run this process is executing.
        DateTime startedAt;
        await using (var scope = scopes.CreateAsyncScope())
            startedAt = scope.ServiceProvider.GetRequiredService<Pms.Application.Common.Interfaces.IDateTimeProvider>().UtcNow;
        _ = Task.Run(async () =>
        {
            for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
            {
                try
                {
                    await RecoverAsync(startedAt, stoppingToken);
                    return;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    if (attempt >= 5)
                    {
                        logger.LogError(ex, "Night audit recovery failed");
                        return;
                    }
                    logger.LogWarning("Night audit recovery could not run yet (attempt {Attempt}); retrying", attempt);
                    await Task.Delay(TimeSpan.FromSeconds(10 * attempt), stoppingToken);
                }
            }
        }, stoppingToken);

        await foreach (var (propertyId, runId) in queue.Reader.ReadAllAsync(stoppingToken))
        {
            var job = new ReservationJob("night-audit", TimeSpan.Zero,
                async (s, p, ct) => await s.GetRequiredService<NightAuditEngine>().ExecuteAsync(runId, ct) ? 1 : 0);
            for (var attempt = 0; attempt < 30 && !stoppingToken.IsCancellationRequested; attempt++)
            {
                if (await ReservationJobRunner.RunAsync(scopes, job, propertyId, logger, stoppingToken) > 0 || !await IsPendingAsync(runId, stoppingToken)) break;
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken); // the scheduled job holds the lock: try again shortly
            }
        }
    }

    private async Task<bool> IsPendingAsync(Guid runId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        return await db.AuditRuns.IgnoreQueryFilters([PmsDbContext.PropertyFilter]) // by id, for the worker that has no property yet
            .AnyAsync(r => r.Id == runId && (r.Status == D.AuditRunStatus.Pending || r.Status == D.AuditRunStatus.Running), ct);
    }

    private async Task RecoverAsync(DateTime workerStartedAt, CancellationToken ct)
    {
        List<(Guid PropertyId, Guid RunId)> pending;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            var clock = scope.ServiceProvider.GetRequiredService<Pms.Application.Common.Interfaces.IDateTimeProvider>();
            // All properties: the worker starts before any property is selected.
            var runs = await db.AuditRuns.IgnoreQueryFilters([PmsDbContext.PropertyFilter]).Include(r => r.Steps)
                .Where(r => r.Status == D.AuditRunStatus.Running || r.Status == D.AuditRunStatus.Pending).ToListAsync(ct);
            runs = runs.Where(r => LastActivity(r) < workerStartedAt).ToList();
            pending = runs.Where(r => r.Status == D.AuditRunStatus.Pending).Select(r => (r.PropertyId, r.Id)).ToList();
            foreach (var run in runs.Where(r => r.Status == D.AuditRunStatus.Running))
            {
                foreach (var step in run.Steps.Where(s => s.Status == D.AuditStepStatus.Running))
                    step.Fail(clock.UtcNow, "Interrupted: the server stopped during this step. Resume to try again.");
                run.Fail(clock.UtcNow);
                logger.LogWarning("Night audit {RunId} was interrupted and is marked failed", run.Id);
            }
            if (runs.Count > 0) await db.SaveChangesAsync(ct);
        }
        foreach (var (p, r) in pending) queue.Enqueue(p, r);
    }

    private static DateTime LastActivity(D.AuditRun run) =>
        run.Steps.SelectMany(s => new[] { s.StartedAtUtc, s.FinishedAtUtc }).Where(t => t is not null).Select(t => t!.Value).Append(run.StartedAtUtc).Max();
}
