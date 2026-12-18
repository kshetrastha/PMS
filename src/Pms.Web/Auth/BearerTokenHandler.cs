using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Pms.Contracts.Auth;
using Pms.Contracts.Common;
using Pms.Web.ApiClients;

namespace Pms.Web.Auth;

/// <summary>
/// Attaches the session's access token, the selected property (X-Property-Id) and the correlation id to every API call.
/// On a 401 it refreshes the token pair once and retries; if the refresh fails the user is signed out and the 401 is
/// returned (ApiExceptionFilter then sends the browser to the login page).
/// </summary>
public sealed class BearerTokenHandler(IHttpContextAccessor accessor, TokenRefreshCoordinator coordinator) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var http = accessor.HttpContext;
        var session = http?.RequestServices.GetRequiredService<WebSession>();
        var tokens = session is null ? null : await session.GetTokensAsync();
        if (http is null || session is null || tokens is null)
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { RequestMessage = request };

        ForwardClientAddress(request, http);
        Apply(request, http, session, tokens.AccessToken);
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;

        var auth = http.RequestServices.GetRequiredService<AuthApiClient>();
        var refreshed = await coordinator.RefreshAsync(tokens.RefreshToken, ct => auth.RefreshAsync(tokens.RefreshToken, ct), cancellationToken);
        if (refreshed is null)
        {
            await session.SignOutAsync();
            return response;
        }

        response.Dispose();
        await session.UpdateTokensAsync(refreshed);
        Apply(request, http, session, refreshed.AccessToken);
        return await base.SendAsync(request, cancellationToken);
    }

    private static void Apply(HttpRequestMessage request, HttpContext http, WebSession session, string accessToken)
    {
        request.Headers.Authorization = new("Bearer", accessToken);
        request.Headers.Remove(PmsHeaders.PropertyId);
        if (session.SelectedPropertyId is { } propertyId) request.Headers.Add(PmsHeaders.PropertyId, propertyId.ToString());
        request.Headers.Remove(PmsHeaders.CorrelationId);
        if (http.Items[CorrelationIdMiddleware.ItemKey] is string cid) request.Headers.Add(PmsHeaders.CorrelationId, cid);
    }

    /// <summary>
    /// Phase 10 (S3/S4): the Web is the API's proxy for browsers. It passes on the browser's address so the API's per-client limits and
    /// audit rows see the person, not the Web server. The API trusts the header only from its configured proxies (ForwardedHeaders).
    /// </summary>
    internal static void ForwardClientAddress(HttpRequestMessage request, HttpContext? http)
    {
        request.Headers.Remove("X-Forwarded-For");
        if (http?.Connection.RemoteIpAddress is { } ip) request.Headers.TryAddWithoutValidation("X-Forwarded-For", ip.ToString());
    }
}

/// <summary>Adds the correlation id to anonymous API calls too.</summary>
public sealed class CorrelationIdHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext?.Items[CorrelationIdMiddleware.ItemKey] is string cid && !request.Headers.Contains(PmsHeaders.CorrelationId))
            request.Headers.Add(PmsHeaders.CorrelationId, cid);
        BearerTokenHandler.ForwardClientAddress(request, accessor.HttpContext);
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// Refresh tokens are single use. When several requests of one user hit a 401 at once (parallel AJAX calls), only one
/// refresh goes to the API and the others reuse its result; a second refresh with the same token would look like token
/// theft to the API and end the session.
/// </summary>
public sealed class TokenRefreshCoordinator
{
    private static readonly TimeSpan KeepResult = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, Lazy<Task<TokenResponse?>>> _inflight = new();

    public async Task<TokenResponse?> RefreshAsync(string refreshToken, Func<CancellationToken, Task<ApiResult<TokenResponse>>> refresh, CancellationToken ct)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)));
        var lazy = _inflight.GetOrAdd(key, k => new Lazy<Task<TokenResponse?>>(async () =>
        {
            try
            {
                var result = await refresh(CancellationToken.None); // shared: must not be cancelled by one caller
                return result.IsSuccess ? result.Data : null;
            }
            finally
            {
                _ = Task.Delay(KeepResult).ContinueWith(_ => _inflight.TryRemove(k, out var _), TaskScheduler.Default);
            }
        }));
        return await lazy.Value.WaitAsync(ct);
    }
}
