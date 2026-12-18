using Pms.Domain.Common;

namespace Pms.Application.Common.Interfaces;

/// <summary>Who is acting on this request, and for which property. Populated by the host from the auth principal.</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    /// <summary>User id or API client id, depending on <see cref="ActorType"/>.</summary>
    Guid? ActorId { get; }
    ActorType ActorType { get; }
    Guid? UserId => ActorType == ActorType.User ? ActorId : null;
    string? UserName { get; }
    /// <summary>The selected property. Null means none: property-scoped queries then return nothing.</summary>
    Guid? PropertyId { get; }
    string? IpAddress { get; }
    string? CorrelationId { get; }
}
