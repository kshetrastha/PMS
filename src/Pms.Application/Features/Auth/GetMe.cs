using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Contracts.Auth;
using Pms.Contracts.Common;
using Pms.Domain.Common;

namespace Pms.Application.Features.Auth;

public sealed record GetMeQuery : IRequest<MeResponse>;

internal sealed class GetMeQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IPermissionService permissions)
    : IRequestHandler<GetMeQuery, MeResponse>
{
    public async Task<MeResponse> Handle(GetMeQuery request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.ActorId is not { } actorId) throw new UnauthorizedAccessException();

        var perms = (await permissions.GetPermissionsAsync(cancellationToken)).Order().ToList();
        var properties = db.Properties.AsNoTracking().Where(p => p.IsActive);
        string? userName = currentUser.UserName, displayName = null;

        if (currentUser.ActorType == ActorType.User)
        {
            var u = await db.Users.AsNoTracking().Where(x => x.Id == actorId)
                .Select(x => new { x.UserName, x.DisplayName, x.HasAllProperties }).SingleAsync(cancellationToken);
            (userName, displayName) = (u.UserName, u.DisplayName);
            if (!u.HasAllProperties)
                properties = properties.Where(p => db.UserPropertyAccess.Any(a => a.UserId == actorId && a.PropertyId == p.Id));
        }
        else
        {
            var only = await db.ApiClients.Where(c => c.Id == actorId).Select(c => c.PropertyId).SingleOrDefaultAsync(cancellationToken);
            if (only is { } id) properties = properties.Where(p => p.Id == id);
        }

        var list = await properties.OrderBy(p => p.Name).Select(p => new OptionDto(p.Id, p.Name)).ToListAsync(cancellationToken);
        return new MeResponse(actorId, currentUser.ActorType.ToString(), userName, displayName, perms, list);
    }
}
