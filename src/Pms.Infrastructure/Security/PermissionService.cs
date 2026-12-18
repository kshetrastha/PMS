using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Pms.Application.Common.Interfaces;
using Pms.Domain.Common;
using Pms.Infrastructure.Persistence;

namespace Pms.Infrastructure.Security;

/// <summary>Per-actor cache generation. Bumping it makes every cached permission/access entry for that actor stale.</summary>
public sealed class SecurityCacheVersion
{
    private readonly ConcurrentDictionary<Guid, int> _versions = new();
    public int Get(Guid actorId) => _versions.GetValueOrDefault(actorId);
    public void Bump(Guid actorId) => _versions.AddOrUpdate(actorId, 1, (_, v) => v + 1);
}

/// <summary>
/// Permissions are read from the database (not from claims) and cached for a minute per actor,
/// so revoking a role takes effect on the next request after <see cref="Invalidate"/> (or within a minute on other nodes).
/// </summary>
public sealed class PermissionService(PmsDbContext db, ICurrentUser currentUser, IMemoryCache cache, SecurityCacheVersion versions)
    : IPermissionService, IPropertyAccessService
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    public async Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) =>
        (await GetPermissionsAsync(cancellationToken)).Contains(permission);

    public async Task<IReadOnlySet<string>> GetPermissionsAsync(CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.ActorId is not { } actorId) return None;
        var key = $"perms:{actorId}:{versions.Get(actorId)}";

        return (await cache.GetOrCreateAsync(key, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = Ttl;
            return await LoadAsync(actorId, currentUser.ActorType, cancellationToken);
        }))!;
    }

    private async Task<IReadOnlySet<string>> LoadAsync(Guid actorId, ActorType actorType, CancellationToken ct)
    {
        List<string> names;
        if (actorType == ActorType.User)
        {
            names = await (from u in db.Users
                           where u.Id == actorId && u.IsActive
                           join ur in db.UserRoles on u.Id equals ur.UserId
                           join rp in db.RolePermissions on ur.RoleId equals rp.RoleId
                           select rp.PermissionName).Distinct().ToListAsync(ct);
        }
        else if (actorType == ActorType.ApiClient)
        {
            names = await (from c in db.ApiClients
                           where c.Id == actorId && c.IsActive
                           join rp in db.RolePermissions on c.RoleId equals rp.RoleId
                           select rp.PermissionName).Distinct().ToListAsync(ct);
        }
        else if (actorType == ActorType.Integration)
        {
            // A signed vendor webhook: the interface config is the actor. Its kind's interface role, plus the webhook permission.
            // Cross-property read: the property is not selected yet when permissions are first loaded (reason: identify the config).
            var kind = await db.IntegrationConfigs.IgnoreQueryFilters([PmsDbContext.PropertyFilter])
                .Where(c => c.Id == actorId && c.IsActive).Select(c => (Domain.Integrations.IntegrationKind?)c.Kind).SingleOrDefaultAsync(ct);
            if (kind is null) return None;
            var role = Application.Security.SystemRoles.ForInterface(kind.Value);
            names = role is null ? [] : await (from r in db.Roles where r.Name == role
                                                join rp in db.RolePermissions on r.Id equals rp.RoleId
                                                select rp.PermissionName).ToListAsync(ct);
            names.Add(Contracts.Security.Permissions.Interfaces.Webhook);
        }
        else
        {
            return None;
        }

        return names.ToHashSet(StringComparer.Ordinal);
    }

    public Task<bool> CanAccessAsync(Guid propertyId, CancellationToken cancellationToken = default) =>
        currentUser.IsAuthenticated && currentUser.ActorId is { } actorId
            ? CanAccessAsync(actorId, currentUser.ActorType, propertyId, cancellationToken)
            : Task.FromResult(false);

    public async Task<bool> CanAccessAsync(Guid actorId, ActorType actorType, Guid propertyId, CancellationToken cancellationToken = default)
    {
        var key = $"access:{actorId}:{propertyId}:{versions.Get(actorId)}";

        return await cache.GetOrCreateAsync(key, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = Ttl;
            var propertyActive = await db.Properties.AnyAsync(p => p.Id == propertyId && p.IsActive, cancellationToken);
            if (!propertyActive) return false;

            return actorType switch
            {
                ActorType.User => await db.Users.AnyAsync(u => u.Id == actorId && u.IsActive &&
                    (u.HasAllProperties || db.UserPropertyAccess.Any(a => a.UserId == actorId && a.PropertyId == propertyId)), cancellationToken),
                ActorType.Integration => await db.IntegrationConfigs.IgnoreQueryFilters([PmsDbContext.PropertyFilter])
                    .AnyAsync(c => c.Id == actorId && c.IsActive && c.PropertyId == propertyId, cancellationToken),
                ActorType.ApiClient => await db.ApiClients.AnyAsync(c => c.Id == actorId && c.IsActive &&
                    (c.PropertyId == null || c.PropertyId == propertyId), cancellationToken),
                _ => false,
            };
        });
    }

    public async Task<IReadOnlyList<Guid>> GetAccessiblePropertyIdsAsync(CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.ActorId is not { } actorId) return [];
        var properties = db.Properties.Where(p => p.IsActive);
        Guid? integrationProperty = currentUser.ActorType == ActorType.Integration
            ? await db.IntegrationConfigs.IgnoreQueryFilters([PmsDbContext.PropertyFilter]).Where(c => c.Id == actorId && c.IsActive)
                .Select(c => (Guid?)c.PropertyId).SingleOrDefaultAsync(cancellationToken)
            : null;
        properties = currentUser.ActorType switch
        {
            ActorType.User => properties.Where(p => db.Users.Any(u => u.Id == actorId && u.IsActive &&
                (u.HasAllProperties || db.UserPropertyAccess.Any(a => a.UserId == actorId && a.PropertyId == p.Id)))),
            ActorType.Integration => properties.Where(p => integrationProperty == p.Id),
            ActorType.ApiClient => properties.Where(p => db.ApiClients.Any(c => c.Id == actorId && c.IsActive &&
                (c.PropertyId == null || c.PropertyId == p.Id))),
            _ => properties.Where(_ => false),
        };
        return await properties.Select(p => p.Id).ToListAsync(cancellationToken);
    }

    public void Invalidate(Guid actorId) => versions.Bump(actorId);
}
