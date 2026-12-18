namespace Pms.Application.Common.Interfaces;

public enum PasswordCheck { Failed, Success, SuccessRehashNeeded }

public interface IPasswordHasher
{
    string Hash(string password);
    PasswordCheck Verify(string hash, string password);
}

/// <summary>Resolves the current actor's permissions server-side (cached briefly, invalidated on change).</summary>
public interface IPermissionService
{
    Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default);
    Task<IReadOnlySet<string>> GetPermissionsAsync(CancellationToken cancellationToken = default);
    void Invalidate(Guid actorId);
}

public interface IPropertyAccessService
{
    /// <summary>True if the current actor may work in this (active) property.</summary>
    Task<bool> CanAccessAsync(Guid propertyId, CancellationToken cancellationToken = default);

    /// <summary>The same check for a named actor: for callers outside an HTTP request, such as SignalR hub methods.</summary>
    Task<bool> CanAccessAsync(Guid actorId, Domain.Common.ActorType actorType, Guid propertyId, CancellationToken cancellationToken = default);

    /// <summary>Ids of the active properties the current actor may work in.</summary>
    Task<IReadOnlyList<Guid>> GetAccessiblePropertyIdsAsync(CancellationToken cancellationToken = default);
}
