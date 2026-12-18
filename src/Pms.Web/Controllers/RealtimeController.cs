using Microsoft.AspNetCore.Mvc;
using Pms.Contracts.Housekeeping;
using Pms.Web.ApiClients;
using Pms.Web.Auth;

namespace Pms.Web.Controllers;

/// <summary>
/// The one place the API access token reaches JavaScript (Phase 7 plan, default 3): the SignalR client connects to the API's hub directly and
/// needs a bearer token. POST with the antiforgery token (same origin only), never cached, and only the short-lived access token: the refresh
/// token stays in the encrypted cookie. A token with under a minute left is refreshed first, through the same coordinator as API calls.
/// </summary>
public sealed class RealtimeController(WebSession session, AuthApiClient auth, TokenRefreshCoordinator coordinator, TimeProvider time,
    IConfiguration configuration) : Controller
{
    [HttpPost]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Token(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        if (session.SelectedPropertyId is not { } propertyId) return NotFound();
        var tokens = await session.GetTokensAsync();
        if (tokens is null) return Unauthorized();
        var access = tokens.AccessToken;
        var expires = tokens.AccessTokenExpiresAtUtc;
        if (expires - time.GetUtcNow().UtcDateTime < TimeSpan.FromSeconds(60))
        {
            var refreshed = await coordinator.RefreshAsync(tokens.RefreshToken, c => auth.RefreshAsync(tokens.RefreshToken, c), ct);
            if (refreshed is null)
            {
                await session.SignOutAsync();
                return Unauthorized();
            }
            await session.UpdateTokensAsync(refreshed);
            access = refreshed.AccessToken;
            expires = refreshed.AccessTokenExpiresAtUtc;
        }
        var api = configuration["Api:PublicUrl"] ?? configuration["Api:BaseUrl"]!;
        return Json(new { accessToken = access, expiresAtUtc = expires, propertyId, hubUrl = new Uri(new Uri(api), RealtimeHub.Path.TrimStart('/')).ToString() });
    }
}
