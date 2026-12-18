using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Common;
using Pms.Contracts.Reporting;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Reports.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Reports.Controllers;

// Reports (Phase 8): management dashboard, night audit wizard, reports centre with CSV/PDF downloads, and shift handovers. Controllers call
// ReportingApiClient and map DTOs to view models; every figure, rule and file comes from the API. Permission checks here only hide UI.

internal static class RptWeb
{
    /// <summary>A business refusal (400/409/422) becomes a toast on the next page; anything else throws to the error handling.</summary>
    public static bool Refused<T>(this Controller c, ApiResult<T> r)
    {
        if (r.IsSuccess) return false;
        if ((int)r.StatusCode is 400 or 409 or 422)
        {
            c.Flash(r.Problem!.Message);
            return true;
        }
        _ = r.Value;
        return true;
    }

    /// <summary>Streams a file the API generated; the browser never calls the API itself.</summary>
    public static FileContentResult Download(this Controller c, ApiFile f, string fallbackName)
    {
        c.Response.Headers.CacheControl = "private, no-store";
        c.Response.Headers["X-Content-Type-Options"] = "nosniff";
        return c.File(f.Content, f.ContentType, string.IsNullOrWhiteSpace(f.FileName) ? fallbackName : f.FileName);
    }
}

// ---------- Dashboard ----------

[Area("Reports")]
public sealed class HomeController(ReportingApiClient api, WebSession session) : Controller
{
    /// <summary>The management dashboard for users with financial reports; everyone else goes to the reports centre.</summary>
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if (!await session.HasPermissionAsync(Permissions.Reports.Financial)) return RedirectToAction("Index", "Centre");
        var dashboard = (await api.DashboardAsync(ct)).Value;
        return View(KpiDashboardViewModel.From(dashboard, await session.HasPermissionAsync(Permissions.Reports.NightAuditRun)));
    }
}

// ---------- Night audit ----------

[Area("Reports")]
public sealed class NightAuditController(ReportingApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var status = (await api.AuditStatusAsync(ct)).Value;
        if (status.ActiveRun is { } active) return RedirectToAction(nameof(Run), new { id = active.Id });
        return View(NightAuditViewModel.From(status, await session.HasPermissionAsync(Permissions.Admin.PropertyManage),
            await session.HasPermissionAsync(Permissions.Reports.Financial)));
    }

    [HttpPost]
    public async Task<IActionResult> Start(NightAuditViewModel m, CancellationToken ct)
    {
        var r = await api.StartAuditAsync(m.OverrideReason, ct);
        if (this.Refused(r)) return RedirectToAction(nameof(Index));
        this.Flash("Night audit started.");
        return RedirectToAction(nameof(Run), new { id = r.Value.Id });
    }

    /// <summary>The wizard: the run's steps, polled by night-audit.js through <see cref="State"/> while it runs.</summary>
    [HttpGet]
    public async Task<IActionResult> Run(Guid id, CancellationToken ct) =>
        View(AuditRunPageViewModel.From((await api.AuditRunAsync(id, ct)).Value, await session.HasPermissionAsync(Permissions.Reports.Financial)));

    /// <summary>JSON for the wizard's polling (same-origin MVC action; the browser never calls the API).</summary>
    [HttpGet]
    public async Task<IActionResult> State(Guid id, CancellationToken ct)
    {
        var d = (await api.AuditRunAsync(id, ct)).Value;
        Response.Headers.CacheControl = "no-store";
        return Json(new
        {
            status = d.Run.Status.ToString(),
            statusText = RptFormat.Status(d.Run.Status),
            statusClass = RptFormat.StatusClass(d.Run.Status),
            active = d.Run.Status is AuditRunStatus.Pending or AuditRunStatus.Running,
            steps = d.Steps.OrderBy(s => s.Sequence).Select(AuditStepViewModel.From).Select(s => new
            {
                step = s.Step, title = s.Title, status = s.Status.ToString(), icon = s.Icon, attempts = s.Attempts, message = s.Message, duration = s.Duration,
            }),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Resume(Guid id, CancellationToken ct)
    {
        if (!this.Refused(await api.ResumeAuditAsync(id, ct))) this.Flash("Resuming the night audit.");
        return RedirectToAction(nameof(Run), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Override(Guid id, AuditRunPageViewModel m, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(m.Reason))
        {
            this.Flash("Give the reason to continue.");
            return RedirectToAction(nameof(Run), new { id });
        }
        if (!this.Refused(await api.OverrideAuditAsync(id, m.Reason, ct))) this.Flash("Continuing the night audit.");
        return RedirectToAction(nameof(Run), new { id });
    }

    [HttpGet]
    public async Task<IActionResult> Pack(Guid id, CancellationToken ct) => this.Download((await api.AuditPackAsync(id, ct)).Value, "audit-pack.pdf");

    [HttpGet]
    public async Task<IActionResult> Settings(CancellationToken ct) =>
        PartialView("_SettingsForm", AuditSettingsViewModel.From((await api.AuditSettingsAsync(ct)).Value));

    [HttpPost]
    public async Task<IActionResult> Settings(AuditSettingsViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_SettingsForm", m);
        var r = await api.UpdateAuditSettingsAsync(m.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(r)) return this.InvalidModalForm("_SettingsForm", m);
        return this.ModalSaved("Audit settings saved.");
    }
}

// ---------- Reports centre ----------

[Area("Reports")]
public sealed class CentreController(ReportingApiClient api, RoomTypesApiClient roomTypes, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var catalog = (await api.CatalogAsync(ct)).Value;
        var groups = catalog.GroupBy(r => r.Group)
            .Select(g => new ReportGroupViewModel(g.Key, g.Select(r => new ReportLinkViewModel(r.Name, r.Title, r.Description)).ToList())).ToList();
        return View(new ReportCentreViewModel(groups, await session.HasPermissionAsync(Permissions.Reports.Export)));
    }

    /// <summary>One report as a paged Razor table; filters, sort and pager reload <c>_Table</c> by AJAX.</summary>
    [HttpGet]
    public async Task<IActionResult> Report(string name, [FromQuery] ReportQuery q, CancellationToken ct)
    {
        var r = await api.ReportAsync(name, q, ct);
        if (!r.IsSuccess && (int)r.StatusCode == 400)
        {
            this.Flash(r.Problem!.Message);
            return RedirectToAction(nameof(Report), new { name });
        }
        var result = r.Value;
        var model = ReportPageViewModel.From(result, q, await RoomTypesAsync(result.Report, q.RoomTypeId, ct),
            await session.HasPermissionAsync(Permissions.Reports.Export));
        return Request.IsAjax() ? PartialView("_Table", model) : View(model);
    }

    /// <summary>CSV or PDF generated by the API for the same filters, streamed to the browser.</summary>
    [HttpGet]
    public async Task<IActionResult> Export(string name, ExportFormat format, [FromQuery] ReportQuery q, CancellationToken ct)
    {
        var r = await api.ExportAsync(name, q, format, ct);
        if (!r.IsSuccess && (int)r.StatusCode is 400 or 422)
        {
            this.Flash(r.Problem!.Message);
            return RedirectToAction(nameof(Report), new { name });
        }
        return this.Download(r.Value, $"{name}.{(format == ExportFormat.Pdf ? "pdf" : "csv")}");
    }

    private async Task<IReadOnlyList<SelectListItem>> RoomTypesAsync(ReportInfo info, Guid? selected, CancellationToken ct)
    {
        if ((info.Filters & ReportFilters.RoomType) == 0 || !await session.HasPermissionAsync(Permissions.Rooms.Read)) return [];
        var page = (await roomTypes.ListAsync(new RoomTypeListQuery { PageSize = 100, SortBy = "code" }, ct)).Value;
        return page.Items.Select(t => new SelectListItem($"{t.Code} · {t.Name}", t.Id.ToString(), t.Id == selected)).ToList();
    }
}

// ---------- Shift handovers (6g) ----------

[Area("Reports")]
public sealed class ShiftsController(ReportingApiClient api, WebSession session) : Controller
{
    /// <summary>My shift: open one with a float, see its running totals, add notes, close and hand over; acknowledge shifts handed to me.</summary>
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await MineAsync(null, ct));

    [HttpPost]
    public async Task<IActionResult> Open([Bind(Prefix = "OpenForm")] OpenShiftViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(nameof(Index), await MineAsync(null, ct));
        if (!this.Refused(await api.OpenShiftAsync(new OpenShiftRequest(m.Kind, m.OpeningFloat), ct))) this.Flash("Shift opened.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Close([Bind(Prefix = "CloseForm")] CloseShiftViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(nameof(Index), await MineAsync(m, ct));
        var r = await api.CloseShiftAsync(m.ShiftId, new CloseShiftRequest(m.CountedCash, m.VarianceReason, m.HandoverNotes, m.HandToUserId), ct);
        if (!r.IsSuccess && (int)r.StatusCode is 400 or 409 or 422)
        {
            ModelState.AddModelError(string.Empty, r.Problem!.Message);
            return View(nameof(Index), await MineAsync(m, ct));
        }
        var shift = r.Value.Shift;
        this.Flash(shift.NeedsSignOff ? "Shift closed. The difference is above the limit: a supervisor must sign it off." : "Shift closed.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Note(Guid id, string? note, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(note)) this.Flash("Write the note first.");
        else if (!this.Refused(await api.ShiftNoteAsync(id, note, ct))) this.Flash("Note added.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Acknowledge(Guid id, CancellationToken ct)
    {
        if (!this.Refused(await api.AcknowledgeShiftAsync(id, ct))) this.Flash("Handover acknowledged.");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Supervisors: shifts by status (closed shifts waiting for a sign-off first).</summary>
    [HttpGet]
    public async Task<IActionResult> All([FromQuery] ShiftListQuery q, CancellationToken ct)
    {
        if (q.Status is null && !Request.Query.ContainsKey("status")) q.Status = ShiftStatus.Closed;
        var page = (await api.ShiftsAsync(q, ct)).Value;
        var list = new PagedViewModel<ShiftViewModel>(new PagedResponse<ShiftViewModel>(page.Items.Select(ShiftViewModel.From).ToList(), page.TotalCount,
            page.Page, page.PageSize, page.TotalPages), q, new Dictionary<string, object?> { ["status"] = q.Status });
        var model = new ShiftListViewModel { List = list, Status = q.Status };
        return Request.IsAjax() ? PartialView("_ShiftList", model) : View(model);
    }

    [HttpPost]
    public async Task<IActionResult> SignOff(Guid id, CancellationToken ct)
    {
        if (!this.Refused(await api.SignOffShiftAsync(id, ct))) this.Flash("Shift signed off.");
        return RedirectToAction(nameof(All));
    }

    private async Task<MyShiftViewModel> MineAsync(CloseShiftViewModel? close, CancellationToken ct)
    {
        var current = (await api.CurrentShiftAsync(ct)).Value;
        var colleagues = current.Open is null ? [] : (await api.ColleaguesAsync(ct)).Value;
        return new MyShiftViewModel
        {
            Open = current.Open is null ? null : ShiftViewModel.From(current.Open.Shift),
            Totals = current.Open?.Totals,
            Notes = current.Open?.Notes.Select(n => new ShiftNoteViewModel(n.Note, n.UserName, n.AtUtc)).ToList() ?? [],
            HandedToMe = current.HandedToMe.Select(ShiftViewModel.From).ToList(),
            VarianceThreshold = current.VarianceThreshold,
            Colleagues = colleagues.Select(c => new SelectListItem(c.Name, c.Id.ToString(), c.Id == close?.HandToUserId)).ToList(),
            CloseForm = close ?? new CloseShiftViewModel { ShiftId = current.Open?.Shift.Id ?? Guid.Empty, CountedCash = current.Open?.Totals.ExpectedCash ?? 0m },
            CanSupervise = await session.HasPermissionAsync(Permissions.Reports.Financial),
        };
    }
}
