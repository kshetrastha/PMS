using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Pms.Infrastructure.Web;

/// <summary>
/// Phase 10 hardening for the API host (S1 response headers, S3 sign-in rate limits, S4 forwarded headers).
/// Configuration keys are documented in docs/operations/CONFIGURATION.md.
/// </summary>
public static class ApiHardening
{
    public const string LoginLimit = "auth-login";
    public const string RefreshLimit = "auth-refresh";
    public const string PasswordLimit = "auth-password";

    /// <summary>
    /// S4: X-Forwarded-For/-Proto are trusted only from <c>ForwardedHeaders:KnownProxies</c> / <c>KnownNetworks</c>: the reverse proxy
    /// and Pms.Web (which passes on the browser's address). Everyone else's header is ignored, so a client cannot pick its own address.
    /// </summary>
    public static IServiceCollection AddPmsForwardedHeaders(this IServiceCollection services, IConfiguration configuration) =>
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
            o.ForwardLimit = configuration.GetValue("ForwardedHeaders:ForwardLimit", 2); // reverse proxy → Pms.Web → API
            foreach (var ip in configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
                o.KnownProxies.Add(IPAddress.Parse(ip));
            foreach (var net in configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [])
                o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(net));
            var hosts = configuration.GetSection("ForwardedHeaders:AllowedHosts").Get<string[]>();
            if (hosts is { Length: > 0 }) o.AllowedHosts = hosts;
        });

    /// <summary>
    /// S3: fixed one-minute windows per client address on the credential endpoints, so passwords and refresh tokens cannot be
    /// guessed quickly. Account lockout (5 failed sign-ins) still applies per user. Limits are read per request from
    /// <c>RateLimits:LoginPerMinute</c> (10), <c>RefreshPerMinute</c> (60) and <c>ChangePasswordPerMinute</c> (5).
    /// </summary>
    public static void AddPmsAuthLimits(this RateLimiterOptions o)
    {
        o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        o.OnRejected = async (ctx, ct) =>
        {
            var http = ctx.HttpContext;
            http.Response.Headers.RetryAfter = "60";
            http.Response.ContentType = "application/problem+json";
            await http.Response.WriteAsJsonAsync(new Dictionary<string, object?>
            {
                ["type"] = "https://tools.ietf.org/html/rfc6585#section-4", ["title"] = "Too many requests.", ["status"] = 429,
                ["detail"] = "Too many attempts. Wait a minute and try again.", ["errorCode"] = "rate_limited",
                ["traceId"] = http.TraceIdentifier, ["correlationId"] = http.Items[CorrelationIdMiddleware.ItemKey] as string,
            }, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json", ct);
        };
        o.AddPolicy(LoginLimit, c => PerClient(c, "RateLimits:LoginPerMinute", 10));
        o.AddPolicy(RefreshLimit, c => PerClient(c, "RateLimits:RefreshPerMinute", 60));
        o.AddPolicy(PasswordLimit, c => PerClient(c, "RateLimits:ChangePasswordPerMinute", 5));
    }

    private static RateLimitPartition<string> PerClient(HttpContext c, string key, int fallback)
    {
        var limit = c.RequestServices.GetRequiredService<IConfiguration>().GetValue(key, fallback);
        return RateLimitPartition.GetFixedWindowLimiter($"{key}|{c.Connection.RemoteIpAddress?.ToString() ?? "unknown"}",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(1, limit), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    }

    /// <summary>
    /// S1: the API serves JSON (and PDFs and CSVs), never pages to frame or scripts to run; token responses are never cached.
    /// Swagger UI (Development only) gets no CSP so it keeps working.
    /// </summary>
    public static IApplicationBuilder UsePmsApiSecurityHeaders(this IApplicationBuilder app) =>
        app.Use((ctx, next) =>
        {
            ctx.Response.OnStarting(() =>
            {
                var h = ctx.Response.Headers;
                h["X-Content-Type-Options"] = "nosniff";
                h["X-Frame-Options"] = "DENY";
                h["Referrer-Policy"] = "no-referrer";
                if (!ctx.Request.Path.StartsWithSegments("/swagger"))
                    h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
                if (ctx.Request.Path.StartsWithSegments("/api/v1/auth"))
                    h.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            return next();
        });
}
