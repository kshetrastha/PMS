using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Contracts.Reporting;
using K = Pms.Contracts.Reporting.ReportColumnKind;

namespace Pms.Application.Features.Reporting;

/// <summary>
/// The night audit's report pack (plan section 3.4): the same reports the reports centre shows, for the closed day, in one PDF.
/// </summary>
public sealed class AuditPackBuilder(IPmsDbContext db, ReportRunner reports, IReportPdfRenderer pdf, IDateTimeProvider clock)
{
    public async Task<byte[]> BuildAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.AuditRuns.AsNoTracking().SingleAsync(r => r.Id == runId, ct);
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == run.PropertyId, ct);
        var day = run.BusinessDate;
        var zone = Features.FrontDesk.PropertyClock.Zone(property);
        RunReportQuery Day(string? status = null) => new() { From = day, To = day, Date = day, Status = status, PageSize = 100 };

        var sheets = new List<ReportSheet>
        {
            await reports.SheetAsync(ReportNames.ManagerFlash, Day(), ct),
            await reports.SheetAsync(ReportNames.RevenueSummary, Day(), ct),
            await LedgerAsync(day, ct),
            await reports.SheetAsync(ReportNames.Arrivals, Day("All"), ct),
            await reports.SheetAsync(ReportNames.Departures, Day("All"), ct),
            await reports.SheetAsync(ReportNames.NoShows, Day(), ct),
            await reports.SheetAsync(ReportNames.InHouse, Day(), ct),
            await reports.SheetAsync(ReportNames.RateDiscrepancies, Day(), ct),
            await reports.SheetAsync(ReportNames.HousekeepingDiscrepancies, Day(), ct),
            Warnings(run.WarningsJson, run.OverrideReason),
        };
        var header = new List<string>
        {
            $"Business date closed: {day:yyyy-MM-dd} ({run.Trigger} run)",
            $"Generated {Cell.Local(clock.UtcNow, zone).Replace('T', ' ')} ({property.TimeZoneId})",
        };
        return pdf.Render(new ReportDocument(property.Name, "Night audit pack", header, property.CurrencyCode, sheets));
    }

    private async Task<ReportSheet> LedgerAsync(DateOnly day, CancellationToken ct)
    {
        var l = await db.LedgerCloses.AsNoTracking().SingleOrDefaultAsync(x => x.BusinessDate == day, ct);
        IReadOnlyList<ReportColumn> columns = [new("item", "Ledger", K.Text, false), new("amount", "Amount", K.Money, false)];
        if (l is null) return new ReportSheet("Ledger close", columns, [], null, ["The day's ledger has not been closed."]);
        ReportRow R(string item, decimal amount) => new([item, Cell.Of(amount)]);
        return new ReportSheet("Ledger close", columns,
        [
            R("Charges (revenue)", l.Charges), R("Payments", l.Payments), R("Refunds", l.Refunds), R("Voids, adjustments and allowances", l.Adjustments),
            R("Net movement on guest folios", l.NetMovement), R("Guest ledger balance", l.GuestLedger), R("Deposit ledger balance", l.DepositLedger),
            R("Moved to city ledger", l.CityLedgerMovement),
        ], null, []);
    }

    private static ReportSheet Warnings(string json, string? reason)
    {
        var warnings = AuditJson.Warnings(json);
        IReadOnlyList<ReportColumn> columns = [new("warning", "Pre-check warning", K.Text, false), new("count", "Count", K.Integer, false), new("items", "Items", K.Text, false)];
        var rows = warnings.Select(w => new ReportRow([w.Message, Cell.Of(w.Count), string.Join(", ", w.Items)])).ToList();
        var notes = new List<string> { warnings.Count == 0 ? "No warnings." : $"Override reason: {reason}" };
        return new ReportSheet("Pre-checks", columns, rows, null, notes);
    }
}
