using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Integrations;
using Pms.Contracts.Common;
using Pms.Contracts.Integrations;
using Pms.Domain.Common;
using Pms.Infrastructure.Security;
using Pms.Infrastructure.Web;

namespace Pms.Api.Auth;

/// <summary>
/// X-Api-Key authentication for external systems (POS, channel manager, booking engine, concierge). Phase 9: an interface key is bound
/// to one property, and a key that requires signatures must also send X-Pms-Timestamp and X-Pms-Signature (HMAC of the body).
/// </summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ApiKeyService keys,
    InterfaceRequestSecrets secrets, IDateTimeProvider clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";
    public const int MaxSignedBodyBytes = 1024 * 1024;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(PmsHeaders.ApiKey, out var values) || string.IsNullOrWhiteSpace(values.ToString()))
            return AuthenticateResult.NoResult();

        var client = await keys.ValidateAsync(values.ToString(), Context.RequestAborted);
        if (client is null) return AuthenticateResult.Fail("Invalid API key.");

        if (client.RequireSignature)
        {
            var body = await SignedBody.ReadAsync(Request, Context.RequestAborted);
            if (body is null) return AuthenticateResult.Fail("The body is too large to sign.");
            if (!IntegrationSecurity.Verify(secrets.ClientSecrets(client), Request.Headers[InterfaceHeaders.Timestamp].ToString(),
                    Request.Headers[InterfaceHeaders.Signature].ToString(), body, clock.UtcNow))
            {
                Context.Items[SignedBody.FailureItem] = true;
                return AuthenticateResult.Fail("Invalid or missing request signature.");
            }
        }

        var claims = new List<Claim>
        {
            new(PmsClaims.Subject, client.Id.ToString()),
            new(PmsClaims.Name, client.Name),
            new(PmsClaimTypes.ActorType, nameof(ActorType.ApiClient)),
        };
        if (client.Kind is not null && client.PropertyId is { } bound) claims.Add(new Claim(PmsClaimTypes.BoundProperty, bound.ToString()));
        var identity = new ClaimsIdentity(claims, SchemeName, PmsClaims.Name, null);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}

/// <summary>
/// Vendor webhooks to /api/v1/webhooks/{configId}: signed with the interface's webhook secret (no API key). The caller becomes the
/// interface itself (actor type Integration), bound to the interface's property.
/// </summary>
public sealed class WebhookSignatureAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, InterfaceRequestSecrets secrets,
    IDateTimeProvider clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "WebhookSignature";
    public const string PathPrefix = "/api/v1/webhooks";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var path = Request.Path.Value ?? "";
        if (!path.StartsWith(PathPrefix + "/", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        if (!Guid.TryParse(path[(PathPrefix.Length + 1)..].Trim('/'), out var configId)) return AuthenticateResult.Fail("Unknown webhook.");
        var target = await secrets.WebhookAsync(configId, Context.RequestAborted);
        if (target?.Secret is null) return AuthenticateResult.Fail("Unknown webhook.");
        var body = await SignedBody.ReadAsync(Request, Context.RequestAborted);
        if (body is null) return AuthenticateResult.Fail("The body is too large.");
        if (!IntegrationSecurity.Verify([target.Secret], Request.Headers[InterfaceHeaders.Timestamp].ToString(),
                Request.Headers[InterfaceHeaders.Signature].ToString(), body, clock.UtcNow))
        {
            Context.Items[SignedBody.FailureItem] = true;
            return AuthenticateResult.Fail("Invalid or missing webhook signature.");
        }

        var identity = new ClaimsIdentity(
        [
            new Claim(PmsClaims.Subject, target.ConfigId.ToString()),
            new Claim(PmsClaims.Name, "webhook"),
            new Claim(PmsClaimTypes.ActorType, nameof(ActorType.Integration)),
            new Claim(PmsClaimTypes.BoundProperty, target.PropertyId.ToString()),
        ], SchemeName, PmsClaims.Name, null);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}

internal static class SignedBody
{
    public const string FailureItem = "pms.signature_failed";
    public const string BodyItem = "pms.raw_body";

    /// <summary>Reads the raw body once (kept for model binding and for the controller); null when larger than 1 MB.</summary>
    public static async Task<string?> ReadAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.HttpContext.Items[BodyItem] is string cached) return cached;
        if (request.ContentLength > ApiKeyAuthenticationHandler.MaxSignedBodyBytes) return null;
        request.EnableBuffering(ApiKeyAuthenticationHandler.MaxSignedBodyBytes);
        using var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var buffer = new char[ApiKeyAuthenticationHandler.MaxSignedBodyBytes + 1];
        var sb = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            sb.Append(buffer, 0, read);
            if (sb.Length > ApiKeyAuthenticationHandler.MaxSignedBodyBytes) return null;
        }
        request.Body.Position = 0;
        var body = sb.ToString();
        request.HttpContext.Items[BodyItem] = body;
        return body;
    }
}
