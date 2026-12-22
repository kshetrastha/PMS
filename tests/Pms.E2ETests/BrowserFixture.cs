using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Playwright;
using Pms.IntegrationTests.Infrastructure;

namespace Pms.E2ETests;

[CollectionDefinition(Name)]
public sealed class BrowserCollection : ICollectionFixture<BrowserFixture>
{
    public const string Name = "browser";
}

/// <summary>
/// Pms.Web on a real loopback port (HTTPS, throwaway certificate) in front of the integration tests' API and database, and one headless
/// browser. The browser is the installed Microsoft Edge, so nothing is downloaded; set PMS_E2E_CHANNEL to use another one (e.g. chrome).
/// </summary>
public sealed class BrowserFixture : IAsyncLifetime
{
    private WebApplicationFactory<Pms.Web.Program> _web = default!;
    private IPlaywright _playwright = default!;
    private IBrowser _browser = default!;

    public PmsAppFixture App { get; } = new();
    public string BaseUrl { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        await App.InitializeAsync();
        _web = PmsAppFixture.WebFor(App.Api);
        _web.UseKestrel(o => o.Listen(IPAddress.Loopback, 0, l => l.UseHttps(Certificate())));
        _web.StartServer();
        BaseUrl = _web.ClientOptions.BaseAddress.ToString().Replace("127.0.0.1", "localhost").TrimEnd('/');
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new() { Channel = Environment.GetEnvironmentVariable("PMS_E2E_CHANNEL") ?? "msedge", Headless = true });
    }

    /// <summary>A new, separate browser session signed in as a new user of this hotel, on Stay View.</summary>
    public async Task<IPage> OpenAsync(string role, ReservationHotel hotel, bool touch = false, int width = 1440, int height = 900)
    {
        var user = await App.CreateUserAsync(role, [hotel.PropertyId]);
        var context = await _browser.NewContextAsync(new() { BaseURL = BaseUrl, IgnoreHTTPSErrors = true, HasTouch = touch, ViewportSize = new() { Width = width, Height = height } });
        context.SetDefaultTimeout(15_000);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/FrontDesk/StayView");
        await page.GetByLabel("User name").FillAsync(user.UserName);
        await page.GetByLabel("Password", new() { Exact = true }).FillAsync(PmsAppFixture.DefaultPassword);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await page.Locator(".stay-row").First.WaitForAsync();
        return page;
    }

    private static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null); // Windows cannot use the key as created
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null) await _browser.DisposeAsync();
        _playwright?.Dispose();
        if (_web is not null) await _web.DisposeAsync();
        await App.DisposeAsync();
    }
}
