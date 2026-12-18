using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Reporting;
using Pms.Contracts.Common;
using Pms.Contracts.Reporting;
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

// Night audit (doc 6(h), plan section 3) for the property selected with X-Property-Id.

[ApiController]
[Route("api/v1/night-audit")]
public sealed class NightAuditController(ISender sender) : ControllerBase
{
    /// <summary>The business date to close, the earliest manual time, the pre-check warnings, the unfinished run (if any) and the last completed one.</summary>
    [HttpGet("status")]
    [HasPermission(Permissions.Reports.NightAuditRun)]
    public Task<NightAuditStatus> Status(CancellationToken ct) => sender.Send(new GetNightAuditStatusQuery(), ct);

    /// <summary>
    /// Starts the audit for the current business date (202; the run executes in the background: poll <c>runs/{id}</c>). With pre-check
    /// warnings an override reason is required (400 without). 422 <c>audit_too_early</c> before the earliest manual time; 409
    /// <c>audit_day_closed</c> or <c>audit_active</c>.
    /// </summary>
    [HttpPost("runs")]
    [HasPermission(Permissions.Reports.NightAuditRun)]
    [ProducesResponseType<AuditRunSummary>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Start(StartAuditRequest request, CancellationToken ct)
    {
        var run = await sender.Send(new StartNightAuditCommand(request), ct);
        return AcceptedAtAction(nameof(Run), new { id = run.Id }, run);
    }

    /// <summary>Paged runs. sortBy: businessDate (default), startedAt, status.</summary>
    [HttpGet("runs")]
    [HasPermission(Permissions.Reports.Financial)]
    public Task<PagedResponse<AuditRunSummary>> Runs([FromQuery] AuditRunListQuery q, CancellationToken ct) =>
        sender.Send(new GetAuditRunsQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, From = q.From, To = q.To, Status = q.Status,
        }, ct);

    /// <summary>A run with its warnings and steps (status, attempts, timings, message and result). The wizard polls this.</summary>
    [HttpGet("runs/{id:guid}")]
    [HasPermission(Permissions.Reports.NightAuditRun)]
    public Task<AuditRunDetails> Run(Guid id, CancellationToken ct) => sender.Send(new GetAuditRunQuery(id), ct);

    /// <summary>Resumes a failed run at its failed step; completed steps never run again (202).</summary>
    [HttpPost("runs/{id:guid}/resume")]
    [HasPermission(Permissions.Reports.NightAuditRun)]
    [ProducesResponseType<AuditRunSummary>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Resume(Guid id, CancellationToken ct) =>
        Accepted(await sender.Send(new ResumeNightAuditCommand(id), ct));

    /// <summary>Gives the reason to continue a run that waits for an override of its pre-check warnings (202).</summary>
    [HttpPost("runs/{id:guid}/override")]
    [HasPermission(Permissions.Reports.NightAuditRun)]
    [ProducesResponseType<AuditRunSummary>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Override(Guid id, OverrideAuditRequest request, CancellationToken ct) =>
        Accepted(await sender.Send(new OverrideNightAuditCommand(id, request), ct));

    /// <summary>The run's audit pack (PDF).</summary>
    [HttpGet("runs/{id:guid}/pack")]
    [HasPermission(Permissions.Reports.Financial)]
    public async Task<IActionResult> Pack(Guid id, CancellationToken ct)
    {
        var file = await sender.Send(new GetAuditPackQuery(id), ct);
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpGet("settings")]
    [HasPermission(Permissions.Reports.NightAuditRun)]
    public Task<AuditSettings> Settings(CancellationToken ct) => sender.Send(new GetAuditSettingsQuery(), ct);

    /// <summary>Occupancy basis (exclude out-of-order rooms), earliest manual audit time (12:00 or later) and the shift variance threshold.</summary>
    [HttpPut("settings")]
    [HasPermission(Permissions.Admin.PropertyManage)]
    public Task<AuditSettings> UpdateSettings(AuditSettings request, CancellationToken ct) => sender.Send(new UpdateAuditSettingsCommand(request), ct);
}

// KPIs (doc 6(a)–(c), plan section 4): closed business dates only, with the same dates last year (− 364 days).

[ApiController]
[Route("api/v1/kpis")]
public sealed class KpisController(ISender sender) : ControllerBase
{
    /// <summary>Occupancy, ADR and RevPAR by day, week or month over closed dates (default: the last 30), with the comparable period.</summary>
    [HttpGet]
    [HasPermission(Permissions.Reports.Financial)]
    public Task<KpiReport> Get([FromQuery] KpiQuery q, CancellationToken ct) => sender.Send(new GetKpiReportQuery(q), ct);

    /// <summary>The management dashboard: last closed day, month and year to date against last year, the last 30 days, and 14 days on the books.</summary>
    [HttpGet("dashboard")]
    [HasPermission(Permissions.Reports.Financial)]
    public Task<KpiDashboard> Dashboard(CancellationToken ct) => sender.Send(new GetKpiDashboardQuery(), ct);
}

// Reports (doc 6(d)–(j), plan section 5). Each report has its own permission (reports.read or reports.financial); exports also need
// reports.export. Files are generated here; Pms.Web only streams them.

[ApiController]
[Route("api/v1/reports")]
public sealed class ReportsController(ISender sender) : ControllerBase
{
    /// <summary>The reports the caller may open, with their filters.</summary>
    [HttpGet]
    [HasPermission(Permissions.Reports.Read)]
    public Task<IReadOnlyList<ReportInfo>> Catalog(CancellationToken ct) => sender.Send(new GetReportCatalogQuery(), ct);

    /// <summary>
    /// One page of a report: columns, rows (invariant strings), totals and notes. Filters: from/to or date, roomTypeId, status, groupBy, search.
    /// The report's own permission applies (403 otherwise).
    /// </summary>
    [HttpGet("{name}")]
    [HasPermission(Permissions.Reports.Read)]
    public Task<ReportResult> Get(string name, [FromQuery] ReportQuery q, CancellationToken ct) =>
        sender.Send(new GetReportQuery(name, RunReportQuery.Of(q)), ct);

    /// <summary>
    /// The whole report as CSV (UTF-8 with BOM, formula cells escaped) or PDF (A4 landscape). At most 50,000 CSV or 5,000 PDF rows;
    /// more is 422 <c>export_too_large</c>.
    /// </summary>
    [HttpGet("{name}/export")]
    [HasPermission(Permissions.Reports.Export)]
    public async Task<IActionResult> Export(string name, [FromQuery] ReportQuery q, [FromQuery] ExportFormat format, CancellationToken ct)
    {
        var file = await sender.Send(new ExportReportQuery(name, RunReportQuery.Of(q), format), ct);
        return File(file.Content, file.ContentType, file.FileName);
    }
}

// Cashier and front-desk shift handovers (doc 6(g), plan section 6).

[ApiController]
[Route("api/v1/shifts")]
public sealed class ShiftsController(ISender sender) : ControllerBase
{
    /// <summary>My open shift with its running totals, and closed shifts handed to me that I have not acknowledged.</summary>
    [HttpGet("current")]
    [HasPermission(Permissions.Reports.ShiftsOperate)]
    public Task<CurrentShift> Current(CancellationToken ct) => sender.Send(new GetCurrentShiftQuery(), ct);

    /// <summary>Colleagues to hand the shift to.</summary>
    [HttpGet("colleagues")]
    [HasPermission(Permissions.Reports.ShiftsOperate)]
    public Task<IReadOnlyList<OptionDto>> Colleagues(CancellationToken ct) => sender.Send(new GetShiftColleaguesQuery(), ct);

    /// <summary>Opens my shift with its float (409 <c>shift_already_open</c> if I have one).</summary>
    [HttpPost("open")]
    [HasPermission(Permissions.Reports.ShiftsOperate)]
    public Task<ShiftDetails> Open(OpenShiftRequest request, CancellationToken ct) => sender.Send(new OpenShiftCommand(request), ct);

    /// <summary>
    /// Closes my shift: expected cash = float + cash payments − cash refunds (mine, during the shift); a non-zero variance needs a reason, and
    /// one above the property's threshold needs a supervisor's sign-off.
    /// </summary>
    [HttpPost("{id:guid}/close")]
    [HasPermission(Permissions.Reports.ShiftsOperate)]
    public Task<ShiftDetails> Close(Guid id, CloseShiftRequest request, CancellationToken ct) => sender.Send(new CloseShiftCommand(id, request), ct);

    /// <summary>A supervisor signs off a closed shift (not their own).</summary>
    [HttpPost("{id:guid}/sign-off")]
    [HasPermission(Permissions.Reports.Financial)]
    public Task<ShiftDetails> SignOff(Guid id, CancellationToken ct) => sender.Send(new SignOffShiftCommand(id), ct);

    /// <summary>The incoming user acknowledges the handover notes.</summary>
    [HttpPost("{id:guid}/acknowledge")]
    [HasPermission(Permissions.Reports.ShiftsOperate)]
    public Task<ShiftDetails> Acknowledge(Guid id, CancellationToken ct) => sender.Send(new AcknowledgeShiftCommand(id), ct);

    /// <summary>Adds a note to a shift (closed shifts are never edited; notes are added).</summary>
    [HttpPost("{id:guid}/notes")]
    [HasPermission(Permissions.Reports.ShiftsOperate)]
    public Task<ShiftDetails> Note(Guid id, ShiftNoteRequest request, CancellationToken ct) => sender.Send(new AddShiftNoteCommand(id, request), ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Reports.ShiftsOperate)]
    public Task<ShiftDetails> Get(Guid id, CancellationToken ct) => sender.Send(new GetShiftQuery(id), ct);

    /// <summary>Paged shifts for supervisors. sortBy: openedAt (default), variance, status.</summary>
    [HttpGet]
    [HasPermission(Permissions.Reports.Financial)]
    public Task<PagedResponse<ShiftDto>> List([FromQuery] ShiftListQuery q, CancellationToken ct) =>
        sender.Send(new GetShiftsQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, From = q.From, To = q.To, Status = q.Status,
        }, ct);
}

// Housekeeping room count (doc 6(j)): what housekeeping saw, compared with front-office occupancy by the discrepancy report.

[ApiController]
[Route("api/v1/housekeeping/room-counts")]
public sealed class RoomCountsController(ISender sender) : ControllerBase
{
    /// <summary>Every room with its latest counted state for the date (default: the business date).</summary>
    [HttpGet]
    [HasPermission(Permissions.Housekeeping.Read)]
    public Task<RoomCountSheet> Get([FromQuery] DateOnly? date, CancellationToken ct) => sender.Send(new GetRoomCountSheetQuery(date), ct);

    /// <summary>Submits observed occupancy for some or all rooms on the business date. A later count for a room replaces the earlier one in the report.</summary>
    [HttpPost]
    [HasPermission(Permissions.Housekeeping.Update)]
    public Task<RoomCountSheet> Submit(RoomCountRequest request, CancellationToken ct) => sender.Send(new SubmitRoomCountCommand(request), ct);
}
