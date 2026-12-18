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

/// <summary>Paged user list. Filtering, sorting and paging run in the database.</summary>
public sealed record GetUsersQuery : PagedQuery, IRequest<PagedResponse<UserListItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public Guid? RoleId { get; init; }
    public string RequiredPermission => Permissions.Admin.UsersManage;

    public static readonly SortMap<User> Sorts = new("userName",
        SortMap<User>.Key("userName", u => u.UserName),
        SortMap<User>.Key("displayName", u => u.DisplayName),
        SortMap<User>.Key("email", u => u.Email),
        SortMap<User>.Key("lastLoginAtUtc", u => u.LastLoginAtUtc));
}

internal sealed class GetUsersQueryHandler(IPmsDbContext db) : IRequestHandler<GetUsersQuery, PagedResponse<UserListItem>>
{
    public async Task<PagedResponse<UserListItem>> Handle(GetUsersQuery request, CancellationToken cancellationToken)
    {
        var users = db.Users.AsNoTracking();
        if (request.IsActive is { } active) users = users.Where(u => u.IsActive == active);
        if (request.RoleId is { } roleId) users = users.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == roleId));
        if (request.Term is { } term)
        {
            var t = term.ToLower();
            users = users.Where(u => u.UserName.ToLower().Contains(t) || u.DisplayName.ToLower().Contains(t) || u.Email.ToLower().Contains(t));
        }

        var page = await GetUsersQuery.Sorts.Apply(users, request)
            .Select(u => new
            {
                u.Id, u.UserName, u.DisplayName, u.Email, u.IsActive, u.LastLoginAtUtc,
                Roles = db.UserRoles.Where(ur => ur.UserId == u.Id)
                    .Join(db.Roles, ur => ur.RoleId, r => r.Id, (_, r) => r.Name).OrderBy(n => n).ToList(),
            })
            .ToPagedResultAsync(request, cancellationToken);

        return page.Map(u => new UserListItem(u.Id, u.UserName, u.DisplayName, u.Email, u.Roles, u.IsActive, u.LastLoginAtUtc));
    }
}

public sealed record GetUserQuery(Guid Id) : IRequest<UserDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.UsersManage;
}

internal sealed class GetUserQueryHandler(IPmsDbContext db) : IRequestHandler<GetUserQuery, UserDetail>
{
    public async Task<UserDetail> Handle(GetUserQuery request, CancellationToken cancellationToken)
    {
        var u = await db.Users.AsNoTracking().Where(x => x.Id == request.Id)
                    .Select(x => new { x.Id, x.UserName, x.Email, x.DisplayName, x.IsActive, x.HasAllProperties, x.Version })
                    .SingleOrDefaultAsync(cancellationToken)
                ?? throw new NotFoundException("User", request.Id);

        var roles = await db.UserRoles.Where(ur => ur.UserId == u.Id).Join(db.Roles, ur => ur.RoleId, r => r.Id, (_, r) => r)
            .OrderBy(r => r.Name).Select(r => new OptionDto(r.Id, r.Name)).ToListAsync(cancellationToken);
        var properties = await db.UserPropertyAccess.Where(a => a.UserId == u.Id).Join(db.Properties, a => a.PropertyId, p => p.Id, (_, p) => p)
            .OrderBy(p => p.Name).Select(p => new OptionDto(p.Id, p.Name)).ToListAsync(cancellationToken);

        return new UserDetail(u.Id, u.UserName, u.Email, u.DisplayName, u.IsActive, u.HasAllProperties, roles, properties, u.Version);
    }
}

/// <summary>Roles for the user form.</summary>
public sealed record GetRoleOptionsQuery : IRequest<IReadOnlyList<OptionDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.UsersManage;
}

internal sealed class GetRoleOptionsQueryHandler(IPmsDbContext db) : IRequestHandler<GetRoleOptionsQuery, IReadOnlyList<OptionDto>>
{
    public async Task<IReadOnlyList<OptionDto>> Handle(GetRoleOptionsQuery request, CancellationToken cancellationToken) =>
        await db.Roles.AsNoTracking().OrderBy(r => r.Name).Select(r => new OptionDto(r.Id, r.Name)).ToListAsync(cancellationToken);
}
