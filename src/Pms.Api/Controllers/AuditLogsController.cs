using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Auditing;
using Pms.Contracts.Auditing;
using Pms.Contracts.Common;
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

/// <summary>The audit trail (read only). Every change to the database is recorded here in the same transaction; rows are never changed.</summary>
[ApiController]
[Route("api/v1/audit-logs")]
[HasPermission(Permissions.Admin.AuditRead)]
public sealed class AuditLogsController(ISender sender) : ControllerBase
{
    /// <summary>
    /// Paged audit rows of the selected property, newest first. sortBy: timestamp (default), entity, action.
    /// Filters: entity, entityId, userId, action, fromDate and toDate (property-local days) or fromUtc and toUtc, search (an entity id or correlation id).
    /// system=true lists the rows of users, roles, properties and API clients instead (needs users.manage).
    /// </summary>
    [HttpGet]
    [ProducesResponseType<PagedResponse<AuditLogItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<PagedResponse<AuditLogItem>> List([FromQuery] AuditLogListQuery q, CancellationToken ct) =>
        sender.Send(new GetAuditLogsQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir ?? (q.SortBy is null ? "desc" : null), Search = q.Search,
            Entity = q.Entity, EntityId = q.EntityId, UserId = q.UserId, Action = q.Action, FromUtc = q.FromUtc, ToUtc = q.ToUtc, FromDate = q.FromDate, ToDate = q.ToDate, System = q.System,
        }, ct);

    /// <summary>One row with its old and new values.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<AuditLogDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<AuditLogDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetAuditLogQuery(id), ct);

    /// <summary>The entity types present, for the filter list.</summary>
    [HttpGet("entities")]
    [ProducesResponseType<AuditLogEntityTypes>(StatusCodes.Status200OK)]
    public Task<AuditLogEntityTypes> Entities([FromQuery] bool system, CancellationToken ct) => sender.Send(new GetAuditEntityTypesQuery(system), ct);
}
