using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Contracts.Common;
using Pms.Contracts.Security;
using Pms.Contracts.Users;
using Pms.Domain.Identity;

namespace Pms.Application.Features.Users;

// Roles and permissions (roles.manage). System roles come from SystemRoles.Matrix and are re-applied by the seeder on every
// start, so the API refuses to change them (409 system_role_read_only): an edit would silently revert. Custom roles are
// created here, hold any catalogue permissions, and are never deleted (no hard deletes): take them off users instead.

/// <summary>Paged roles. sortBy: name (default) | type (system roles first when ascending).</summary>
public sealed record GetRolesQuery : PagedQuery, IRequest<PagedResponse<RoleListItem>>, IRequirePermission
{
    public bool? IsSystem { get; init; }
    public string RequiredPermission => Permissions.Admin.RolesManage;

    public static readonly SortMap<Role> Sorts = new("name",
        SortMap<Role>.Key("name", r => r.Name),
        SortMap<Role>.Key("type", r => !r.IsSystem));
}

internal sealed class GetRolesQueryHandler(IPmsDbContext db) : IRequestHandler<GetRolesQuery, PagedResponse<RoleListItem>>
{
    public async Task<PagedResponse<RoleListItem>> Handle(GetRolesQuery request, CancellationToken cancellationToken)
    {
        var roles = db.Roles.AsNoTracking();
        if (request.IsSystem is { } system) roles = roles.Where(r => r.IsSystem == system);
        if (request.Term is { } term)
        {
            var t = term.ToLower();
            roles = roles.Where(r => r.Name.ToLower().Contains(t) || r.Description.ToLower().Contains(t));
        }

        return await GetRolesQuery.Sorts.Apply(roles, request)
            .Select(r => new RoleListItem(r.Id, r.Name, r.Description, r.IsSystem,
                r.Permissions.Count, db.UserRoles.Count(ur => ur.RoleId == r.Id)))
            .ToPagedResultAsync(request, cancellationToken);
    }
}

public sealed record GetRoleQuery(Guid Id) : IRequest<RoleDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.RolesManage;
}

internal sealed class GetRoleQueryHandler(IPmsDbContext db) : IRequestHandler<GetRoleQuery, RoleDetail>
{
    public async Task<RoleDetail> Handle(GetRoleQuery request, CancellationToken cancellationToken)
    {
        var role = await db.Roles.AsNoTracking().Where(r => r.Id == request.Id)
                       .Select(r => new
                       {
                           r.Id, r.Name, r.Description, r.IsSystem, r.Version,
                           Permissions = r.Permissions.Select(p => p.PermissionName).OrderBy(n => n).ToList(),
                           UserCount = db.UserRoles.Count(ur => ur.RoleId == r.Id),
                       })
                       .SingleOrDefaultAsync(cancellationToken)
                   ?? throw new NotFoundException("Role", request.Id);

        return new RoleDetail(role.Id, role.Name, role.Description, role.IsSystem, role.Permissions, role.UserCount, role.Version);
    }
}

/// <summary>The permission catalogue (Permissions.All, in catalogue order) and the roles that hold each permission.</summary>
public sealed record GetPermissionMatrixQuery : IRequest<PermissionMatrix>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.RolesManage;
}

internal sealed class GetPermissionMatrixQueryHandler(IPmsDbContext db) : IRequestHandler<GetPermissionMatrixQuery, PermissionMatrix>
{
    public async Task<PermissionMatrix> Handle(GetPermissionMatrixQuery request, CancellationToken cancellationToken)
    {
        var roles = await db.Roles.AsNoTracking().OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name)
            .Select(r => new PermissionMatrixRole(r.Id, r.Name, r.IsSystem)).ToListAsync(cancellationToken);
        var held = (await db.RolePermissions.AsNoTracking().Select(rp => new { rp.PermissionName, rp.RoleId }).ToListAsync(cancellationToken))
            .ToLookup(x => x.PermissionName, x => x.RoleId);
        var order = roles.Select((r, i) => (r.Id, i)).ToDictionary(x => x.Id, x => x.i);

        var rows = Permissions.All
            .Select(p => new PermissionMatrixRow(p.Name, p.Module, p.Description, held[p.Name].OrderBy(id => order.GetValueOrDefault(id)).ToList()))
            .ToList();
        return new PermissionMatrix(roles, rows);
    }
}

/// <summary>The fields a role form edits: create and update share one set of rules.</summary>
public interface IRoleFields
{
    string Name { get; }
    string Description { get; }
    IReadOnlyList<string> Permissions { get; }
}

public sealed record CreateRoleCommand(string Name, string Description, IReadOnlyList<string> Permissions)
    : IRequest<Guid>, IRequirePermission, IRoleFields
{
    public string RequiredPermission => Contracts.Security.Permissions.Admin.RolesManage;
}

public sealed record UpdateRoleCommand(Guid Id, string Name, string Description, IReadOnlyList<string> Permissions, uint Version)
    : IRequest, IRequirePermission, IRoleFields
{
    public string RequiredPermission => Contracts.Security.Permissions.Admin.RolesManage;
}

internal abstract class RoleFieldsValidator<T> : AbstractValidator<T> where T : IRoleFields
{
    protected RoleFieldsValidator(IPmsDbContext db, Func<T, Guid?> self)
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Name).MustAsync((cmd, name, ct) => NameIsFreeAsync(db, name, self(cmd), ct))
            .WithMessage("A role with that name already exists.").When(x => !string.IsNullOrWhiteSpace(x.Name));
        RuleFor(x => x.Description).NotNull().MaximumLength(256);
        RuleFor(x => x.Permissions).NotEmpty().WithMessage("Select at least one permission.");
        RuleForEach(x => x.Permissions).Must(p => Permissions.AllNames.Contains(p)).WithMessage("'{PropertyValue}' is not a known permission.");
    }

    /// <summary>Role names are unique ignoring case: "Night auditor" and "night auditor" would be confusing in every picker.</summary>
    private static Task<bool> NameIsFreeAsync(IPmsDbContext db, string name, Guid? except, CancellationToken ct)
    {
        var n = name.Trim().ToLower();
        return db.Roles.AllAsync(r => r.Name.ToLower() != n || r.Id == except, ct);
    }
}

internal sealed class CreateRoleCommandValidator(IPmsDbContext db) : RoleFieldsValidator<CreateRoleCommand>(db, _ => null);

internal sealed class UpdateRoleCommandValidator(IPmsDbContext db) : RoleFieldsValidator<UpdateRoleCommand>(db, x => x.Id);

internal sealed class CreateRoleCommandHandler(IPmsDbContext db) : IRequestHandler<CreateRoleCommand, Guid>
{
    public async Task<Guid> Handle(CreateRoleCommand request, CancellationToken cancellationToken)
    {
        var role = new Role(request.Name.Trim(), request.Description.Trim(), isSystem: false);
        role.SetPermissions(request.Permissions);
        db.Roles.Add(role);
        await db.SaveChangesAsync(cancellationToken);
        return role.Id;
    }
}

internal sealed class UpdateRoleCommandHandler(IPmsDbContext db, IPermissionService permissions) : IRequestHandler<UpdateRoleCommand>
{
    public async Task Handle(UpdateRoleCommand request, CancellationToken cancellationToken)
    {
        var role = await db.Roles.Include(r => r.Permissions).SingleOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Role", request.Id);
        if (role.IsSystem)
            throw new ConflictException("System roles are defined by the application and cannot be changed. Duplicate it to make a custom role.",
                "system_role_read_only");
        if (role.Version != request.Version)
            throw new ConflictException("This role was changed by someone else. Reload and try again.");

        role.UpdateDetails(request.Name.Trim(), request.Description.Trim());
        var changed = role.SetPermissions(request.Permissions);

        var users = new List<User>();
        if (changed)
        {
            // Holders get the new permissions on their next request: the stamp rotation makes their access token stale
            // (the Web refreshes it, and the new token carries the new perm claims), and the cache entries are dropped.
            var userIds = db.UserRoles.Where(ur => ur.RoleId == role.Id).Select(ur => ur.UserId);
            users = await db.Users.Where(u => userIds.Contains(u.Id)).ToListAsync(cancellationToken);
            foreach (var user in users) user.RotateSecurityStamp();
        }

        await db.SaveChangesAsync(cancellationToken);

        if (!changed) return;
        foreach (var user in users) permissions.Invalidate(user.Id);
        foreach (var clientId in await db.ApiClients.Where(c => c.RoleId == role.Id).Select(c => c.Id).ToListAsync(cancellationToken))
            permissions.Invalidate(clientId);
    }
}
