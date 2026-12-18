using Microsoft.AspNetCore.Mvc;
using Pms.Contracts.Auditing;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Admin.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Admin.Controllers;

/// <summary>Admin › Audit log (Phase 10, F3): a read-only view over GET /api/v1/audit-logs. The API decides what each user may see.</summary>
[Area("Admin")]
public sealed class AuditLogsController(AuditLogsApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] AuditLogListQuery query, CancellationToken ct)
    {
        var canSeeSystem = await session.HasPermissionAsync(Permissions.Admin.UsersManage);
        if (!canSeeSystem) query.System = false;
        query.SortBy ??= "timestamp";
        query.SortDir ??= "desc";
        var page = (await api.ListAsync(query, ct)).Value;
        var list = new PagedViewModel<AuditLogRowViewModel>(
            new(page.Items.Select(AuditLogRowViewModel.From).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages),
            query,
            new Dictionary<string, object?>
            {
                ["entity"] = query.Entity, ["action"] = query.Action, ["entityId"] = query.EntityId,
                ["fromDate"] = query.FromDate?.ToString("yyyy-MM-dd"), ["toDate"] = query.ToDate?.ToString("yyyy-MM-dd"),
                ["system"] = query.System ? "true" : null,
            });
        if (Request.IsAjax()) return PartialView("_List", new AuditLogsIndexViewModel(list, query, [], canSeeSystem));
        var entities = (await api.EntitiesAsync(query.System, ct)).Value.Entities;
        return View(new AuditLogsIndexViewModel(list, query, entities, canSeeSystem));
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, CancellationToken ct) =>
        PartialView("_Details", AuditLogDetailViewModel.From((await api.GetAsync(id, ct)).Value));
}
