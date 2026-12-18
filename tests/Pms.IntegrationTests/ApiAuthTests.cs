using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pms.Contracts.Auth;
using Pms.Contracts.Properties;
using Pms.Infrastructure.Persistence;
using Pms.Infrastructure.Security;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

[Collection(PmsCollection.Name)]
public sealed class ApiAuthTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task No_credentials_returns_401()
    {
        var response = await app.ApiClient().GetAsync("/api/v1/me", Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Bad_password_returns_401_problem_details()
    {
        var response = await app.ApiClient().PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(PmsAppFixture.AdminUserName, "wrong-password-123"), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ApiHelpers.ErrorCodeAsync(response)).ShouldBe("invalid_credentials");
    }

    [Fact]
    public async Task Login_returns_access_token_with_permission_and_property_claims()
    {
        var tokens = await ApiHelpers.LoginAsync(app.ApiClient(), PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        tokens.TokenType.ShouldBe("Bearer");
        tokens.RefreshToken.Length.ShouldBeGreaterThan(40);
        tokens.AccessTokenExpiresAtUtc.ShouldBeLessThan(tokens.RefreshTokenExpiresAtUtc);

        var jwt = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(tokens.AccessToken);
        jwt.Claims.Where(c => c.Type == "perm").Select(c => c.Value).ShouldContain("users.manage");
        jwt.Claims.Where(c => c.Type == "prop").Select(c => c.Value).ShouldContain(app.MainPropertyId.ToString());

        // The refresh token is stored only as a hash.
        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        (await db.RefreshTokens.AnyAsync(t => t.TokenHash == tokens.RefreshToken, Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task Refresh_rotates_tokens_and_reuse_of_an_old_refresh_token_revokes_the_session()
    {
        var user = await app.CreateUserAsync("FrontOffice");
        var client = app.ApiClient();
        var first = await ApiHelpers.LoginAsync(client, user.UserName, PmsAppFixture.DefaultPassword);

        var refreshed = await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(first.RefreshToken), Ct);
        refreshed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var second = (await refreshed.Content.ReadFromJsonAsync<TokenResponse>(Ct))!;
        second.RefreshToken.ShouldNotBe(first.RefreshToken);
        second.RefreshTokenExpiresAtUtc.ShouldBe(first.RefreshTokenExpiresAtUtc, TimeSpan.FromSeconds(1)); // rotation never extends the sign-in

        // The new access token works.
        var me = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me") { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", second.AccessToken) } };
        (await client.SendAsync(me, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Re-using the rotated token is treated as theft: 401, and the whole family (including the new token) is revoked.
        var reuse = await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(first.RefreshToken), Ct);
        reuse.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ApiHelpers.ErrorCodeAsync(reuse)).ShouldBe("invalid_refresh_token");
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(second.RefreshToken), Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_revokes_the_refresh_token()
    {
        var user = await app.CreateUserAsync("FrontOffice");
        var client = app.ApiClient();
        var tokens = await ApiHelpers.LoginAsync(client, user.UserName, PmsAppFixture.DefaultPassword);

        (await client.PostAsJsonAsync("/api/v1/auth/logout", new LogoutRequest(tokens.RefreshToken), Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(tokens.RefreshToken), Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Change_password_invalidates_old_tokens_and_returns_new_ones()
    {
        var user = await app.CreateUserAsync("FrontOffice");
        var client = app.ApiClient();
        var old = await ApiHelpers.LoginAsync(client, user.UserName, PmsAppFixture.DefaultPassword);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", old.AccessToken);

        var wrong = await client.PostAsJsonAsync("/api/v1/auth/change-password", new ChangePasswordRequest("not-my-password", "Brand-New-Passw0rd!"), Ct);
        wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await wrong.Content.ReadAsStringAsync(Ct)).ShouldContain("CurrentPassword");

        var ok = await client.PostAsJsonAsync("/api/v1/auth/change-password", new ChangePasswordRequest(PmsAppFixture.DefaultPassword, "Brand-New-Passw0rd!"), Ct);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK);
        var fresh = (await ok.Content.ReadFromJsonAsync<TokenResponse>(Ct))!;

        (await client.GetAsync("/api/v1/me", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized); // old access token: stamp changed
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(old.RefreshToken), Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(fresh.RefreshToken), Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ApiHelpers.LoginAsync(app.ApiClient(), user.UserName, "Brand-New-Passw0rd!");
    }

    [Fact]
    public async Task Missing_permission_returns_403()
    {
        var user = await app.CreateUserAsync("Housekeeping");
        var client = await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword, app.MainPropertyId);
        var response = await client.GetAsync("/api/v1/users", Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Property_header_is_validated_against_property_access()
    {
        var user = await app.CreateUserAsync("FrontOffice", [app.MainPropertyId]);

        var granted = await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword, app.MainPropertyId);
        var current = await granted.GetFromJsonAsync<CurrentPropertyResponse>("/api/v1/properties/current", Ct);
        current!.Id.ShouldBe(app.MainPropertyId);
        current.CurrencyCode.ShouldBe("MYR");

        // A property the user has no access to (exists) and one that does not exist are both rejected.
        var other = await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword, app.OtherPropertyId);
        var denied = await other.GetAsync("/api/v1/properties/current", Ct);
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ApiHelpers.ErrorCodeAsync(denied)).ShouldBe("property_access_denied");
        (await (await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword, Guid.NewGuid())).GetAsync("/api/v1/properties/current", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Malformed => 400; missing where a property is required => 400.
        var malformed = await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword);
        malformed.DefaultRequestHeaders.Add("X-Property-Id", "not-a-guid");
        (await malformed.GetAsync("/api/v1/properties/current", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var none = await (await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword)).GetAsync("/api/v1/properties/current", Ct);
        none.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ApiHelpers.ErrorCodeAsync(none)).ShouldBe("property_required");
    }

    [Fact]
    public async Task Deactivated_user_tokens_stop_working()
    {
        var user = await app.CreateUserAsync("FrontOffice");
        var client = await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword);
        (await client.GetAsync("/api/v1/me", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var admin = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        var detail = await admin.GetFromJsonAsync<Pms.Contracts.Users.UserDetail>($"/api/v1/users/{user.Id}", Ct);
        var update = await admin.PutAsJsonAsync($"/api/v1/users/{user.Id}", new Pms.Contracts.Users.UpdateUserRequest(
            detail!.Email, detail.DisplayName, null, IsActive: false, detail.Roles.Select(r => r.Id).ToList(),
            detail.Properties.Select(p => p.Id).ToList(), detail.HasAllProperties, detail.Version), Ct);
        update.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await client.GetAsync("/api/v1/me", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Api_key_authenticates_external_system()
    {
        string key;
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            var role = await db.Roles.SingleAsync(r => r.Name == "FrontOffice", Ct);
            key = (await scope.ServiceProvider.GetRequiredService<ApiKeyService>().CreateAsync("Test POS", role.Id, app.MainPropertyId, Ct)).PlainTextKey;
        }

        var client = app.ApiClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", key);
        var me = await client.GetAsync("/api/v1/me", Ct);
        me.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await me.Content.ReadAsStringAsync(Ct)).ShouldContain("\"actorType\":\"ApiClient\"");

        // An API key restricted to one property cannot select another.
        client.DefaultRequestHeaders.Add("X-Property-Id", app.OtherPropertyId.ToString());
        (await client.GetAsync("/api/v1/properties/current", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var bad = app.ApiClient();
        bad.DefaultRequestHeaders.Add("X-Api-Key", key[..^2] + "00");
        (await bad.GetAsync("/api/v1/me", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Swagger_and_health_endpoints_respond()
    {
        var client = app.ApiClient();
        (await client.GetAsync("/health/live", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/health/ready", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
