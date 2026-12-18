using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;

namespace Pms.Web.Infrastructure;

/// <summary>
/// Phase 10 hardening for the Web host (S1 security headers, S2 Data Protection keys, S4 forwarded headers).
/// Configuration keys are documented in docs/operations/CONFIGURATION.md.
/// </summary>
public static class HostHardening
{
    /// <summary>
    /// S2: the keys that encrypt the sign-in cookie (with the API tokens inside) and antiforgery tokens. Without a persisted
    /// folder they live in memory, so every restart or second instance signs everyone out. <c>DataProtection:KeysPath</c> is a
    /// volume in Docker; protect it like a secret.
    /// </summary>
    public static void AddPmsDataProtection(this WebApplicationBuilder builder)
    {
        var dp = builder.Services.AddDataProtection().SetApplicationName("Pms.Web");
        if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } path)
            dp.PersistKeysToFileSystem(Directory.CreateDirectory(path));
    }

    /// <summary>S4: trust X-Forwarded-For/-Proto only from the configured reverse proxies, so rate limits, logs and HTTPS see the real client.</summary>
    public static void AddPmsForwardedHeaders(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
            o.ForwardLimit = builder.Configuration.GetValue("ForwardedHeaders:ForwardLimit", 1);
            foreach (var ip in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
                o.KnownProxies.Add(IPAddress.Parse(ip));
            foreach (var net in builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [])
                o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(net));
            var hosts = builder.Configuration.GetSection("ForwardedHeaders:AllowedHosts").Get<string[]>();
            if (hosts is { Length: > 0 }) o.AllowedHosts = hosts;
        });
    }

    /// <summary>
    /// S1: a strict Content-Security-Policy (scripts only from this site; the pages have no inline script by convention) plus the
    /// usual browser hardening headers. The SignalR client may connect to the API's public address for live room status.
    /// Inline styles stay allowed: Bootstrap components and SweetAlert2 set them.
    /// </summary>
    public static IApplicationBuilder UsePmsSecurityHeaders(this WebApplication app)
    {
        var api = app.Configuration["Api:PublicUrl"] ?? app.Configuration["Api:BaseUrl"];
        var connect = "'self'";
        if (Uri.TryCreate(api, UriKind.Absolute, out var u))
        {
            var origin = u.GetLeftPart(UriPartial.Authority);
            var ws = (u.Scheme == Uri.UriSchemeHttps ? "wss://" : "ws://") + u.Authority;
            connect += $" {origin} {ws}";
        }
        var csp = string.Join("; ",
            "default-src 'self'",
            "script-src 'self'",
            "style-src 'self' 'unsafe-inline'",
            "img-src 'self' data: blob:",
            "font-src 'self'",
            $"connect-src {connect}",
            "object-src 'none'",
            "base-uri 'self'",
            "form-action 'self'",
            "frame-ancestors 'none'");

        return app.Use((ctx, next) =>
        {
            ctx.Response.OnStarting(() =>
            {
                var h = ctx.Response.Headers;
                h["Content-Security-Policy"] = csp;
                h["X-Content-Type-Options"] = "nosniff";
                h["X-Frame-Options"] = "DENY";
                h["Referrer-Policy"] = "strict-origin-when-cross-origin";
                h["Permissions-Policy"] = "camera=(self), microphone=(), geolocation=(), payment=(), usb=()";
                h["Cross-Origin-Opener-Policy"] = "same-origin";
                return Task.CompletedTask;
            });
            return next();
        });
    }
}
