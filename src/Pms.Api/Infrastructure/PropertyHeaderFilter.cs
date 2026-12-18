using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Pms.Application.Common.Interfaces;
using Pms.Contracts.Common;
using Pms.Infrastructure.Web;

namespace Pms.Api.Infrastructure;

/// <summary>
/// Reads X-Property-Id. Runs after authorization (so anonymous callers get 401, not a property error).
/// Malformed => 400; a property the caller has no access to (or inactive/unknown) => 403. On success it becomes the
/// request's selected property, which drives the EF property query filter and the property-scope write guard.
/// No header => no property selected: property-scoped queries return nothing and operations that need one return 400.
/// </summary>
public sealed class PropertyHeaderFilter(IPropertyAccessService access, PropertyContext propertyContext) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        var raw = http.Request.Headers[PmsHeaders.PropertyId].ToString();
        if (!string.IsNullOrWhiteSpace(raw) && http.User.Identity?.IsAuthenticated == true)
        {
            if (!Guid.TryParse(raw, out var propertyId))
            {
                context.Result = Problem(http, StatusCodes.Status400BadRequest, "invalid_property_header", $"{PmsHeaders.PropertyId} must be a property id.");
                return;
            }
            if (!await access.CanAccessAsync(propertyId, http.RequestAborted))
            {
                context.Result = Problem(http, StatusCodes.Status403Forbidden, "property_access_denied", "You do not have access to this property.");
                return;
            }
            propertyContext.PropertyId = propertyId;
        }
        else if (http.User.Identity?.IsAuthenticated == true && Guid.TryParse(http.User.FindFirst(PmsClaimTypes.BoundProperty)?.Value, out var bound))
        {
            // Phase 9: interface keys and signed webhooks belong to one property; they need not send the header.
            if (!await access.CanAccessAsync(bound, http.RequestAborted))
            {
                context.Result = Problem(http, StatusCodes.Status403Forbidden, "property_access_denied", "This interface is not active for its property.");
                return;
            }
            propertyContext.PropertyId = bound;
        }

        await next();
    }

    private static ObjectResult Problem(HttpContext http, int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Type = $"https://httpstatuses.io/{status}" };
        problem.Extensions["errorCode"] = code;
        problem.Extensions["traceId"] = http.TraceIdentifier;
        if (http.Items[CorrelationIdMiddleware.ItemKey] is string cid) problem.Extensions["correlationId"] = cid;
        return new ObjectResult(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
