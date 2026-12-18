using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pms.Infrastructure.Persistence;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Pms.Web end to end: browser => MVC => typed API client => Pms.Api => PostgreSQL.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebAuthTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Login_then_dashboard_shows_property_and_business_date_from_the_api()
    {
        var client = app.WebClient();
        var login = await WebForms.LoginAsync(client, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        login.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        login.Headers.Location!.ToString().ShouldBe("/");

        var cookie = string.Join(";", login.Headers.GetValues("Set-Cookie"));
        cookie.ShouldContain("pms.auth");
        cookie.ToLowerInvariant().ShouldContain("httponly");

        var html = await client.GetStringAsync("/", Ct);
        html.ShouldContain("data-testid=\"dashboard-property\"");
        html.ShouldContain("Main Hotel");
        html.ShouldContain("Asia/Kuala_Lumpur");
        html.ShouldContain("Administrator");
        // Tokens never reach the page. A JWT always starts with exactly "eyJ"; case-sensitive, so a cache-busting hash such as "?v=...Geyj..." is not a false alarm.
        html.ShouldNotContain("eyJ", Case.Sensitive);
    }

    [Fact]
    public async Task Wrong_password_is_rejected_without_a_session()
    {
        var client = app.WebClient();
        var response = await WebForms.LoginAsync(client, PmsAppFixture.AdminUserName, "definitely-wrong-1");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain("Invalid user name or password.");
        (await client.GetAsync("/", Ct)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task Anonymous_users_are_sent_to_login()
    {
        var response = await app.WebClient().GetAsync("/Admin/Users", Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().ShouldContain("/Account/Login");
    }

    [Fact]
    public async Task Post_without_antiforgery_token_is_rejected()
    {
        var client = app.WebClient();
        await WebForms.LoginAsync(client, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        var response = await client.PostAsync("/Account/Logout", new FormUrlEncodedContent([]), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Missing_permission_is_enforced_by_the_api_and_the_menu_hides_it()
    {
        var user = await app.CreateUserAsync("Housekeeping");
        var client = app.WebClient();
        await WebForms.LoginAsync(client, user.UserName, PmsAppFixture.DefaultPassword);

        var dashboard = await client.GetStringAsync("/", Ct);
        dashboard.ShouldNotContain("href=\"/Admin/Users\"");
        dashboard.ShouldContain("href=\"/Housekeeping\"");

        // The page asks the API, which answers 403 => access denied page.
        var page = await client.GetAsync("/Admin/Users", Ct);
        page.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        page.Headers.Location!.ToString().ShouldContain("/Account/AccessDenied");
        (await client.GetAsync("/Account/AccessDenied", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // AJAX gets the API's 403 ProblemDetails.
        var ajax = new HttpRequestMessage(HttpMethod.Get, "/Admin/Users?page=1") { Headers = { { "X-Requested-With", "XMLHttpRequest" } } };
        var ajaxResponse = await client.SendAsync(ajax, Ct);
        ajaxResponse.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        ajaxResponse.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Users_list_is_server_paged_razor_with_an_ajax_partial()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        for (var i = 0; i < 3; i++) await app.CreateUserAsync("FrontOffice", userName: $"web{tag}_{i}");

        var client = app.WebClient();
        await WebForms.LoginAsync(client, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);

        var page = await client.GetStringAsync($"/Admin/Users?search=web{tag}&pageSize=2&sortBy=userName&sortDir=desc", Ct);
        page.ShouldContain("id=\"users-list\"");
        page.ShouldContain("data-pms-list-filter");
        page.ShouldContain($"web{tag}_2");
        page.ShouldContain($"web{tag}_1");
        page.ShouldNotContain($"web{tag}_0");
        page.ShouldContain("Showing 1–2 of 3");
        page.ShouldNotContain("dataTables");

        var ajax = new HttpRequestMessage(HttpMethod.Get, $"/Admin/Users?search=web{tag}&pageSize=2&page=2&sortBy=userName&sortDir=desc")
        {
            Headers = { { "X-Requested-With", "XMLHttpRequest" } },
        };
        var partial = await (await client.SendAsync(ajax, Ct)).Content.ReadAsStringAsync(Ct);
        partial.ShouldNotContain("<html");                 // _List partial only
        partial.ShouldContain($"web{tag}_0");
        partial.ShouldContain("Showing 3–3 of 3");

        var empty = await client.GetStringAsync("/Admin/Users?search=nobody-matches-this", Ct);
        empty.ShouldContain("No users match these filters.");
    }

    [Fact]
    public async Task Creating_a_user_through_the_modal_maps_api_validation_errors_into_the_form()
    {
        var client = app.WebClient();
        await WebForms.LoginAsync(client, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/Admin/Users/Create");

        // Duplicate user name: rejected by the API's FluentValidation, shown on the field (422 re-render).
        var duplicate = await client.PostAsync("/Admin/Users/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = PmsAppFixture.AdminUserName, ["Email"] = "x@example.com", ["DisplayName"] = "Dup",
            ["Password"] = "A-Long-Enough-Pass1", ["RoleIds"] = await RoleIdAsync("FrontOffice"), ["HasAllProperties"] = "true",
            ["__RequestVerificationToken"] = token,
        }), Ct);
        duplicate.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var html = await duplicate.Content.ReadAsStringAsync(Ct);
        html.ShouldContain("That user name is already taken.");
        html.ShouldNotContain("A-Long-Enough-Pass1");

        var name = $"new_{Guid.NewGuid():N}"[..20];
        var created = await client.PostAsync("/Admin/Users/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserName"] = name, ["Email"] = "new@example.com", ["DisplayName"] = "New Person",
            ["Password"] = "A-Long-Enough-Pass1", ["RoleIds"] = await RoleIdAsync("FrontOffice"), ["PropertyIds"] = app.MainPropertyId.ToString(),
            ["__RequestVerificationToken"] = token,
        }), Ct);
        created.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await created.Content.ReadAsStringAsync(Ct)).ShouldContain("\"success\":true");
    }

    [Fact]
    public async Task Expired_access_token_is_refreshed_automatically()
    {
        var user = await app.CreateUserAsync("Manager");
        var client = app.WebClient(shortTokens: true);
        await WebForms.LoginAsync(client, user.UserName, PmsAppFixture.DefaultPassword);
        (await client.GetStringAsync("/", Ct)).ShouldContain("Main Hotel");

        await Task.Delay(TimeSpan.FromSeconds(3), Ct); // access tokens of this host live ~2 s

        var response = await client.GetAsync("/", Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain("Main Hotel");
        response.Headers.TryGetValues("Set-Cookie", out var cookies).ShouldBeTrue(); // new token pair stored in the cookie
        cookies!.ShouldContain(c => c.StartsWith("pms.auth"));

        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        (await db.RefreshTokens.CountAsync(t => t.UserId == user.Id && t.RevokedReason == "Rotated", Ct)).ShouldBeGreaterThanOrEqualTo(1);

        // And it keeps working with the rotated tokens from the cookie.
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        (await client.GetAsync("/", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task When_refresh_fails_the_user_is_signed_out()
    {
        var user = await app.CreateUserAsync("Manager");
        var client = app.WebClient(shortTokens: true);
        await WebForms.LoginAsync(client, user.UserName, PmsAppFixture.DefaultPassword);
        (await client.GetAsync("/", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Revoke every session of the user in the API (as an admin deactivation would).
        await using (var scope = app.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            foreach (var t in await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAtUtc == null).ToListAsync(Ct))
                t.Revoke(DateTime.UtcNow, "test");
            await db.SaveChangesAsync(Ct);
        }
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);

        var response = await client.GetAsync("/", Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().ShouldContain("/Account/Login");
        (await client.GetAsync("/", Ct)).Headers.Location!.ToString().ShouldContain("/Account/Login"); // cookie cleared
    }

    [Fact]
    public async Task Logout_revokes_the_session_in_the_api()
    {
        var user = await app.CreateUserAsync("FrontOffice");
        var client = app.WebClient();
        await WebForms.LoginAsync(client, user.UserName, PmsAppFixture.DefaultPassword);
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/");

        var logout = await client.PostAsync("/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }), Ct);
        logout.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        (await db.RefreshTokens.Where(t => t.UserId == user.Id).AllAsync(t => t.RevokedAtUtc != null, Ct)).ShouldBeTrue();
        (await client.GetAsync("/", Ct)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    private async Task<string> RoleIdAsync(string name)
    {
        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        return (await db.Roles.SingleAsync(r => r.Name == name, Ct)).Id.ToString();
    }
}
