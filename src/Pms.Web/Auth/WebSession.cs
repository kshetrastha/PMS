using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.IdentityModel.JsonWebTokens;
using Pms.Contracts.Auth;
using Pms.Contracts.Common;

namespace Pms.Web.Auth;

public sealed record SessionTokens(string AccessToken, DateTime AccessTokenExpiresAtUtc, string RefreshToken, DateTime RefreshTokenExpiresAtUtc);

/// <summary>
/// The signed-in user's session. The API's access + refresh tokens live inside the encrypted cookie auth ticket
/// (AuthenticationProperties tokens), never in a place browser JS can read. Permissions and allowed properties are read
/// from the access token's claims, for hiding UI only: the API makes every security decision.
/// </summary>
public sealed class WebSession(IHttpContextAccessor accessor, TimeProvider time)
{
    public const string SelectedPropertyClaim = "pms:property";
    private const string AccessToken = "access_token", RefreshToken = "refresh_token", AccessExpires = "expires_at", RefreshExpires = "refresh_expires_at";
    private const string ItemsKey = "pms.session.tokens";
    public const string EndedKey = "pms.session.ended";

    private IReadOnlySet<string>? _permissions;
    private IReadOnlySet<Guid>? _properties;

    private HttpContext Http => accessor.HttpContext ?? throw new InvalidOperationException("No HTTP request.");

    public bool IsAuthenticated => Http.User.Identity?.IsAuthenticated == true;
    public string DisplayName => Http.User.FindFirstValue(PmsClaims.DisplayName) ?? Http.User.Identity?.Name ?? string.Empty;

    public Guid? SelectedPropertyId =>
        Http.Items[SelectedPropertyClaim] as Guid?
        ?? (Guid.TryParse(Http.User.FindFirstValue(SelectedPropertyClaim), out var id) ? id : null);

    public async Task<SessionTokens?> GetTokensAsync()
    {
        if (Http.Items[ItemsKey] is SessionTokens current) return current; // refreshed earlier in this request
        var result = await Http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (!result.Succeeded || result.Properties is null) return null;
        return Read(result.Properties);
    }

    public async Task<IReadOnlySet<string>> GetPermissionsAsync()
    {
        if (_permissions is not null) return _permissions;
        var tokens = await GetTokensAsync();
        _permissions = tokens is null ? new HashSet<string>() : Claims(tokens.AccessToken, PmsClaims.Permission).ToHashSet(StringComparer.Ordinal);
        return _permissions;
    }

    public async Task<bool> HasPermissionAsync(string permission) => (await GetPermissionsAsync()).Contains(permission);

    public async Task<IReadOnlySet<Guid>> GetAllowedPropertyIdsAsync()
    {
        if (_properties is not null) return _properties;
        var tokens = await GetTokensAsync();
        _properties = tokens is null ? new HashSet<Guid>()
            : Claims(tokens.AccessToken, PmsClaims.Property).Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToHashSet();
        return _properties;
    }

    /// <summary>Start a session after login.</summary>
    public Task SignInAsync(TokenResponse tokens, Guid? propertyId) =>
        WriteCookieAsync(ToSession(tokens), propertyId, BuildPrincipal(tokens.AccessToken, propertyId));

    /// <summary>Store a refreshed token pair (keeps the selected property).</summary>
    public Task UpdateTokensAsync(TokenResponse tokens) => WriteCookieAsync(ToSession(tokens), SelectedPropertyId, BuildPrincipal(tokens.AccessToken, SelectedPropertyId));

    /// <summary>Change the selected property (sent to the API as X-Property-Id, which validates it).</summary>
    public async Task SelectPropertyAsync(Guid propertyId)
    {
        var tokens = await GetTokensAsync() ?? throw new InvalidOperationException("Not signed in.");
        await WriteCookieAsync(tokens, propertyId, BuildPrincipal(tokens.AccessToken, propertyId));
    }

    public async Task SignOutAsync()
    {
        Http.Items.Remove(ItemsKey);
        Http.Items[EndedKey] = true;
        _permissions = null;
        _properties = null;
        if (!Http.Response.HasStarted)
            await Http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        Http.User = new ClaimsPrincipal(new ClaimsIdentity());
    }

    private async Task WriteCookieAsync(SessionTokens tokens, Guid? propertyId, ClaimsPrincipal principal)
    {
        Http.Items[ItemsKey] = tokens;
        Http.Items[SelectedPropertyClaim] = propertyId;
        _permissions = null;
        _properties = null;

        var props = new AuthenticationProperties { IsPersistent = false, AllowRefresh = true };
        props.StoreTokens(
        [
            new AuthenticationToken { Name = AccessToken, Value = tokens.AccessToken },
            new AuthenticationToken { Name = RefreshToken, Value = tokens.RefreshToken },
            new AuthenticationToken { Name = AccessExpires, Value = tokens.AccessTokenExpiresAtUtc.ToString("O", CultureInfo.InvariantCulture) },
            new AuthenticationToken { Name = RefreshExpires, Value = tokens.RefreshTokenExpiresAtUtc.ToString("O", CultureInfo.InvariantCulture) },
        ]);

        Http.User = principal;
        if (Http.Response.HasStarted)
        {
            // Too late to update the cookie. The new pair is still used for the rest of this request.
            Http.RequestServices.GetRequiredService<ILogger<WebSession>>()
                .LogWarning("Session tokens changed after the response started; the session cookie was not updated.");
            return;
        }
        await Http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, props);
    }

    /// <summary>Cookie re-validation: the session ends when its refresh token (the sign-in) expires.</summary>
    public static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var tokens = Read(context.Properties);
        var now = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        if (tokens is null || tokens.RefreshTokenExpiresAtUtc <= now)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }

    public DateTime UtcNow => time.GetUtcNow().UtcDateTime;

    private static SessionTokens? Read(AuthenticationProperties props)
    {
        var access = props.GetTokenValue(AccessToken);
        var refresh = props.GetTokenValue(RefreshToken);
        if (string.IsNullOrEmpty(access) || string.IsNullOrEmpty(refresh)) return null;
        return new SessionTokens(access, ParseDate(props.GetTokenValue(AccessExpires)), refresh, ParseDate(props.GetTokenValue(RefreshExpires)));
    }

    private static DateTime ParseDate(string? value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : DateTime.MinValue;

    private static SessionTokens ToSession(TokenResponse t) => new(t.AccessToken, t.AccessTokenExpiresAtUtc, t.RefreshToken, t.RefreshTokenExpiresAtUtc);

    private static IEnumerable<string> Claims(string accessToken, string type)
    {
        // Read only: the token came straight from the API over TLS, and the API validates it on every call.
        var jwt = new JsonWebToken(accessToken);
        return jwt.Claims.Where(c => c.Type == type).Select(c => c.Value);
    }

    private static ClaimsPrincipal BuildPrincipal(string accessToken, Guid? propertyId)
    {
        var jwt = new JsonWebToken(accessToken);
        string Get(string type) => jwt.Claims.FirstOrDefault(c => c.Type == type)?.Value ?? string.Empty;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, Get(PmsClaims.Subject)),
            new(ClaimTypes.Name, Get(PmsClaims.Name)),
            new(PmsClaims.DisplayName, Get(PmsClaims.DisplayName)),
        };
        if (propertyId is { } p) claims.Add(new Claim(SelectedPropertyClaim, p.ToString()));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }
}
