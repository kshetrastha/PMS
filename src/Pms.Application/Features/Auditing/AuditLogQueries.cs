using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Contracts.Auditing;
using Pms.Contracts.Common;
using Pms.Contracts.Security;
using Pms.Domain.Auditing;
using Pms.Domain.Common;

namespace Pms.Application.Features.Auditing;

// Phase 10 (finding F3): read-only access to the audit trail (doc 10). Rows of the selected property, or, with users.manage,
// the rows that belong to no property. Nothing here changes data, and the table itself is insert-only.

public sealed record GetAuditLogsQuery : PagedQuery, IRequest<PagedResponse<AuditLogItem>>, IRequirePermission
{
    public string? Entity { get; init; }
    public string? EntityId { get; init; }
    public Guid? UserId { get; init; }
    public string? Action { get; init; }
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }
    public DateOnly? FromDate { get; init; }
    public DateOnly? ToDate { get; init; }
    public bool System { get; init; }
    public string RequiredPermission => Permissions.Admin.AuditRead;

    public static readonly SortMap<AuditLog> Sorts = new("timestamp",
        SortMap<AuditLog>.Key("timestamp", a => a.TimestampUtc).Then(a => a.Id),
        SortMap<AuditLog>.Key("entity", a => a.EntityName).Then(a => a.TimestampUtc),
        SortMap<AuditLog>.Key("action", a => a.Action).Then(a => a.TimestampUtc));
}

internal sealed class GetAuditLogsQueryValidator : AbstractValidator<GetAuditLogsQuery>
{
    public GetAuditLogsQueryValidator()
    {
        RuleFor(x => x.Action).Must(a => a is null || Enum.TryParse<AuditAction>(a, true, out _))
            .WithMessage($"Action must be one of: {string.Join(", ", Enum.GetNames<AuditAction>())}.");
        RuleFor(x => x.ToUtc).GreaterThan(x => x.FromUtc).When(x => x.FromUtc is not null && x.ToUtc is not null)
            .WithMessage("'To' must be after 'From'.");
        RuleFor(x => x.ToDate).GreaterThanOrEqualTo(x => x.FromDate).When(x => x.FromDate is not null && x.ToDate is not null)
            .WithMessage("'To' must not be before 'From'.");
        RuleFor(x => x.Entity).MaximumLength(100);
        RuleFor(x => x.EntityId).MaximumLength(200);
    }
}

internal sealed class GetAuditLogsQueryHandler(IPmsDbContext db, ICurrentUser user, IPermissionService permissions)
    : IRequestHandler<GetAuditLogsQuery, PagedResponse<AuditLogItem>>
{
    public async Task<PagedResponse<AuditLogItem>> Handle(GetAuditLogsQuery request, CancellationToken ct)
    {
        var rows = await AuditScope.RowsAsync(db, user, permissions, request.System, ct);
        if (request.Entity is { Length: > 0 } entity) rows = rows.Where(a => a.EntityName == entity.Trim());
        if (request.EntityId is { Length: > 0 } entityId) rows = rows.Where(a => a.EntityId == entityId.Trim());
        if (request.UserId is { } uid) rows = rows.Where(a => a.UserId == uid);
        if (request.Action is { } action && Enum.TryParse<AuditAction>(action, true, out var act)) rows = rows.Where(a => a.Action == act);
        if (request.FromUtc is { } from) rows = rows.Where(a => a.TimestampUtc >= DateTime.SpecifyKind(from, DateTimeKind.Utc));
        if (request.ToUtc is { } to) rows = rows.Where(a => a.TimestampUtc < DateTime.SpecifyKind(to, DateTimeKind.Utc));
        if (request.FromDate is not null || request.ToDate is not null)
        {
            var zone = request.System ? TimeZoneInfo.Utc
                : LocalTime.Zone(await db.Properties.AsNoTracking().Where(p => p.Id == user.PropertyId).Select(p => p.TimeZoneId).SingleAsync(ct));
            if (request.FromDate is { } fd) { var u = LocalTime.StartOfDayUtc(fd, zone); rows = rows.Where(a => a.TimestampUtc >= u); }
            if (request.ToDate is { } td) { var u = LocalTime.StartOfDayUtc(td.AddDays(1), zone); rows = rows.Where(a => a.TimestampUtc < u); }
        }
        if (request.Term is { } term) rows = rows.Where(a => a.EntityId == term || a.CorrelationId == term);

        var page = await GetAuditLogsQuery.Sorts.Apply(rows, request).ToPagedResultAsync(request, ct);
        var actors = await AuditScope.ActorNamesAsync(db, page.Items, ct);
        return page.Map(a => AuditScope.Item(a, actors));
    }
}

public sealed record GetAuditLogQuery(Guid Id) : IRequest<AuditLogDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.AuditRead;
}

internal sealed class GetAuditLogQueryHandler(IPmsDbContext db, ICurrentUser user, IPermissionService permissions)
    : IRequestHandler<GetAuditLogQuery, AuditLogDetail>
{
    public async Task<AuditLogDetail> Handle(GetAuditLogQuery request, CancellationToken ct)
    {
        var row = await db.AuditLogs.AsNoTracking().SingleOrDefaultAsync(a => a.Id == request.Id, ct)
                  ?? throw new NotFoundException("Audit log entry", request.Id);
        // Same scope as the list: another property's row, or a system row without users.manage, does not exist for this caller.
        if (row.PropertyId is null ? !await permissions.HasPermissionAsync(Permissions.Admin.UsersManage, ct) : row.PropertyId != user.PropertyId)
            throw new NotFoundException("Audit log entry", request.Id);
        var actors = await AuditScope.ActorNamesAsync(db, [row], ct);
        return new AuditLogDetail(AuditScope.Item(row, actors), row.OldValues, row.NewValues);
    }
}

public sealed record GetAuditEntityTypesQuery(bool System) : IRequest<AuditLogEntityTypes>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.AuditRead;
}

internal sealed class GetAuditEntityTypesQueryHandler(IPmsDbContext db, ICurrentUser user, IPermissionService permissions)
    : IRequestHandler<GetAuditEntityTypesQuery, AuditLogEntityTypes>
{
    public async Task<AuditLogEntityTypes> Handle(GetAuditEntityTypesQuery request, CancellationToken ct) =>
        new(await (await AuditScope.RowsAsync(db, user, permissions, request.System, ct)).Select(a => a.EntityName).Distinct().OrderBy(n => n).ToListAsync(ct));
}

internal static class AuditScope
{
    public static async Task<IQueryable<AuditLog>> RowsAsync(IPmsDbContext db, ICurrentUser user, IPermissionService permissions, bool system,
        CancellationToken ct)
    {
        var rows = db.AuditLogs.AsNoTracking();
        if (!system)
        {
            var pid = user.PropertyId ?? throw ForbiddenAccessException.Because("Select a property (X-Property-Id) to read its audit log.");
            return rows.Where(a => a.PropertyId == pid);
        }
        if (!await permissions.HasPermissionAsync(Permissions.Admin.UsersManage, ct))
            throw new ForbiddenAccessException(Permissions.Admin.UsersManage);
        return rows.Where(a => a.PropertyId == null);
    }

    public static async Task<Dictionary<(ActorType, Guid), string>> ActorNamesAsync(IPmsDbContext db, IEnumerable<AuditLog> rows, CancellationToken ct)
    {
        var list = rows.Where(r => r.UserId is not null).Select(r => (r.ActorType, Id: r.UserId!.Value)).Distinct().ToList();
        var userIds = list.Where(x => x.ActorType == ActorType.User).Select(x => x.Id).ToList();
        var clientIds = list.Where(x => x.ActorType == ActorType.ApiClient).Select(x => x.Id).ToList();
        var names = new Dictionary<(ActorType, Guid), string>();
        if (userIds.Count > 0)
            foreach (var u in await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.UserName }).ToListAsync(ct))
                names[(ActorType.User, u.Id)] = u.UserName;
        if (clientIds.Count > 0)
            foreach (var c in await db.ApiClients.AsNoTracking().Where(c => clientIds.Contains(c.Id)).Select(c => new { c.Id, c.Name }).ToListAsync(ct))
                names[(ActorType.ApiClient, c.Id)] = c.Name;
        return names;
    }

    public static AuditLogItem Item(AuditLog a, IReadOnlyDictionary<(ActorType, Guid), string> actors) =>
        new(a.Id, a.TimestampUtc, a.EntityName, a.EntityId, a.Action.ToString(), a.ActorType.ToString(), a.UserId,
            a.UserId is { } id ? actors.GetValueOrDefault((a.ActorType, id), a.ActorType == ActorType.Integration ? "Interface" : "?")
                : a.ActorType == ActorType.System ? "System" : a.ActorType.ToString(),
            a.CorrelationId, a.IpAddress);
}
