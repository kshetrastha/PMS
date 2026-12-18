using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Pms.Contracts.Auth;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Phase 10 (S1, S3, health checks): what the hosts send back regardless of the business logic.</summary>
[Collection(PmsCollection.Name)]
public sealed class HardeningTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_api_limits_sign_in_attempts_per_client_with_a_problem_response()
    {
        await using var limited = app.Api.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["RateLimits:LoginPerMinute"] = "3" })));
        using var client = limited.CreateClient();
        var wrong = new LoginRequest($"nobody_{Guid.NewGuid():N}", "Not-The-Password-1"); // no such user: no account is locked

        for (var i = 0; i < 3; i++)
            (await client.PostAsJsonAsync("/api/v1/auth/login", wrong, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var blocked = await client.PostAsJsonAsync("/api/v1/auth/login", wrong, Ct);
        blocked.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        blocked.Headers.RetryAfter.ShouldNotBeNull();
        using var problem = JsonDocument.Parse(await blocked.Content.ReadAsStringAsync(Ct));
        problem.RootElement.GetProperty("errorCode").GetString().ShouldBe("rate_limited");
        problem.RootElement.TryGetProperty("traceId", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task The_api_sends_hardening_headers_and_never_caches_tokens()
    {
        using var client = app.Api.CreateClient();
        var live = await client.GetAsync("/health/live", Ct);
        live.Headers.GetValues("X-Content-Type-Options").ShouldContain("nosniff");
        live.Headers.GetValues("X-Frame-Options").ShouldContain("DENY");
        live.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("frame-ancestors 'none'");

        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword), Ct);
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
        login.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task The_web_sends_a_strict_content_security_policy()
    {
        var web = app.WebClient();
        var page = await web.GetAsync("/Account/Login", Ct);
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        var csp = page.Headers.GetValues("Content-Security-Policy").Single();
        csp.ShouldContain("script-src 'self'");
        csp.ShouldNotContain("script-src 'self' 'unsafe-inline'");
        csp.ShouldContain("frame-ancestors 'none'");
        csp.ShouldContain("object-src 'none'");
        page.Headers.GetValues("X-Content-Type-Options").ShouldContain("nosniff");
        page.Headers.GetValues("Referrer-Policy").ShouldContain("strict-origin-when-cross-origin");
    }

    [Fact]
    public async Task The_web_is_ready_only_when_the_api_is()
    {
        var web = app.WebClient();
        (await web.GetAsync("/health/live", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var ready = await web.GetAsync("/health/ready", Ct);
        ready.StatusCode.ShouldBe(HttpStatusCode.OK, await ready.Content.ReadAsStringAsync(Ct));
        (await app.Api.CreateClient().GetAsync("/health/ready", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
