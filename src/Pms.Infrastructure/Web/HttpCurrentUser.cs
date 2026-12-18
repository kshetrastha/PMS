using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Pms.Application.Common.Interfaces;
using Pms.Domain.Common;

namespace Pms.Infrastructure.Web;

/// <summary>
/// The property selected for this request. The API sets it from the X-Property-Id header after checking the caller's
/// access (PropertyHeaderMiddleware); background jobs set it explicitly. Null means no property is selected.
/// </summary>
public sealed class PropertyContext
{
    public Guid? PropertyId { get; set; }
}

public sealed class HttpCurrentUser(IHttpContextAccessor accessor, PropertyContext propertyContext) : ICurrentUser
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true && ActorId is not null;

    public Guid? ActorId =>
        Guid.TryParse(Principal?.FindFirstValue(ClaimTypes.NameIdentifier) ?? Principal?.FindFirstValue("sub"), out var id) ? id : null;

    public ActorType ActorType =>
        Principal?.Identity?.IsAuthenticated == true && Enum.TryParse<ActorType>(Principal.FindFirstValue(PmsClaimTypes.ActorType), out var t)
            ? t
            : Principal?.Identity?.IsAuthenticated == true ? ActorType.User : ActorType.System;

    public string? UserName => Principal?.Identity?.Name;

    public Guid? PropertyId => propertyContext.PropertyId;

    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public string? CorrelationId => accessor.HttpContext?.Items[CorrelationIdMiddleware.ItemKey] as string;
}
