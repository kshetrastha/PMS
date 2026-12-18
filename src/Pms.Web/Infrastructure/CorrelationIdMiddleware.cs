using Pms.Contracts.Common;
using Serilog.Context;

namespace Pms.Web;

/// <summary>Takes X-Correlation-Id from the request (or creates one), echoes it, logs it, and forwards it to the API.</summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string ItemKey = "pms.correlation-id";

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[PmsHeaders.CorrelationId].ToString();
        var id = !string.IsNullOrWhiteSpace(incoming) && incoming.Length <= 64 && incoming.All(c => char.IsLetterOrDigit(c) || c is '-' or '_')
            ? incoming
            : Guid.CreateVersion7().ToString("N");
        context.Items[ItemKey] = id;
        context.Response.OnStarting(() => { context.Response.Headers[PmsHeaders.CorrelationId] = id; return Task.CompletedTask; });
        using (LogContext.PushProperty("CorrelationId", id))
            await next(context);
    }
}
