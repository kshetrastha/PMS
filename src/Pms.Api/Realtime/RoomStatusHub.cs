using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Housekeeping;
using Pms.Contracts.Housekeeping;
using Pms.Domain.Common;
using Pms.Infrastructure.Web;

namespace Pms.Api.Realtime;

/// <summary>
/// Live room status (doc 3(a)). Clients join one property group; the API pushes <c>roomStatus</c>, <c>tasksChanged</c> and <c>ticketsChanged</c>
/// after changes are committed. The JWT comes in the access_token query string on this path only; the security-stamp check applies as on every request.
/// </summary>
[Authorize]
public sealed class RoomStatusHub(IPropertyAccessService access) : Hub
{
    public static string Group(Guid propertyId) => $"property:{propertyId}";

    /// <summary>Joins the property's group, leaving any other the connection had joined. Refused without access to the property.</summary>
    public async Task Join(Guid propertyId)
    {
        // Hub methods run outside an HTTP request (always so with long polling), so the caller comes from the connection's own principal.
        var user = Context.User;
        var allowed = Guid.TryParse(user?.FindFirstValue(ClaimTypes.NameIdentifier) ?? user?.FindFirstValue("sub"), out var actorId)
                      && await access.CanAccessAsync(actorId,
                          Enum.TryParse<ActorType>(user?.FindFirstValue(PmsClaimTypes.ActorType), out var type) ? type : ActorType.User,
                          propertyId, Context.ConnectionAborted);
        if (!allowed)
            throw new HubException("You do not have access to this property.");
        if (Context.Items.TryGetValue("property", out var previous) && previous is Guid old && old != propertyId)
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(old));
        Context.Items["property"] = propertyId;
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(propertyId));
    }
}

/// <summary>Sends committed changes to the property's group. Failures are logged by the caller and never fail the request.</summary>
public sealed class HubRealtimePublisher(IHubContext<RoomStatusHub> hub) : IRealtimePublisher
{
    public async Task PublishAsync(Guid propertyId, IReadOnlyList<RoomStatusDto> rooms, bool tasksChanged, bool ticketsChanged, bool staysChanged,
        CancellationToken cancellationToken)
    {
        var group = hub.Clients.Group(RoomStatusHub.Group(propertyId));
        if (rooms.Count > 0) await group.SendAsync(RealtimeHub.RoomStatus, new RoomStatusRealtimeMessage(propertyId, rooms), cancellationToken);
        if (tasksChanged) await group.SendAsync(RealtimeHub.TasksChanged, new { propertyId }, cancellationToken);
        if (ticketsChanged) await group.SendAsync(RealtimeHub.TicketsChanged, new { propertyId }, cancellationToken);
        if (staysChanged) await group.SendAsync(RealtimeHub.StaysChanged, new { propertyId }, cancellationToken);
    }
}
