using System.Net.Http.Headers;
using System.Net.Http.Json;
using Pms.Contracts.Auth;
using Shouldly;

namespace Pms.IntegrationTests.Infrastructure;

public static class ApiHelpers
{
    public static async Task<TokenResponse> LoginAsync(HttpClient client, string userName, string password)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(userName, password), TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TokenResponse>(TestContext.Current.CancellationToken))!;
    }

    /// <summary>A client authenticated as the user, optionally with X-Property-Id.</summary>
    public static async Task<HttpClient> SignedInAsync(this PmsAppFixture app, string userName, string password, Guid? propertyId = null)
    {
        var client = app.ApiClient();
        var tokens = await LoginAsync(client, userName, password);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        if (propertyId is { } p) client.DefaultRequestHeaders.Add("X-Property-Id", p.ToString());
        return client;
    }

    public static async Task<string> ErrorCodeAsync(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken);
        return json.TryGetProperty("errorCode", out var code) ? code.GetString()! : "";
    }
}
