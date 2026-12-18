using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Pms.Application.Common.Interfaces;
using Pms.Domain.Identity;
using Pms.Domain.Properties;
using Pms.Infrastructure.Persistence;
using Pms.Infrastructure.Persistence.Interceptors;
using Pms.Infrastructure.Services;

namespace Pms.IntegrationTests.Infrastructure;

[CollectionDefinition(Name)]
public sealed class PmsCollection : ICollectionFixture<PmsAppFixture>
{
    public const string Name = "pms";
}

/// <summary>
/// One migrated + seeded database behind Pms.Api, and Pms.Web wired to that API in memory (its typed HttpClients use
/// the API test server as their primary handler), so Web tests go Web => API => PostgreSQL like production.
/// A second API + Web pair issues 2-second access tokens to exercise automatic token refresh.
/// A separate EnsureCreated database holds the test-only model (property-scoped and financial test entities).
/// </summary>
public sealed class PmsAppFixture : IAsyncLifetime
{
    public const string AdminUserName = "admin";
    public const string AdminPassword = "Integration-Test-Pa55!";
    public const string DefaultPassword = "Correct-Horse-Battery-9";
    public const string WebOrigin = "https://web.pms.test";

    private PostgresServer _server = default!;

    public string ConnectionString { get; private set; } = default!;
    public string ModelConnectionString { get; private set; } = default!;
    public WebApplicationFactory<Pms.Api.Program> Api { get; private set; } = default!;
    public WebApplicationFactory<Pms.Web.Program> Web { get; private set; } = default!;
    public WebApplicationFactory<Pms.Api.Program> ShortTokenApi { get; private set; } = default!;
    public WebApplicationFactory<Pms.Web.Program> ShortTokenWeb { get; private set; } = default!;
    public Guid MainPropertyId { get; private set; }
    public Guid OtherPropertyId { get; private set; }

    /// <summary>Where the encrypted ID scans of this test run are written; deleted afterwards.</summary>
    public string IdDocumentsPath { get; } = Path.Combine(Path.GetTempPath(), $"pms-it-docs-{Guid.NewGuid():N}");

    public async ValueTask InitializeAsync()
    {
        _server = await PostgresServer.StartAsync();
        ConnectionString = await _server.CreateDatabaseAsync("app");
        ModelConnectionString = await _server.CreateDatabaseAsync("model");

        var api = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Pms"] = ConnectionString,
            ["Database:MigrateOnStartup"] = "false",
            ["Seed:DefaultPropertyCode"] = "MAIN",
            ["Seed:DefaultPropertyName"] = "Main Hotel",
            ["Seed:AdminUserName"] = AdminUserName,
            ["Seed:AdminPassword"] = AdminPassword,
            ["Seed:DemoData"] = "true",
            // Reservation tests build their own bookings; the job runner is triggered directly.
            ["Seed:DemoReservations"] = "false",
            ["Jobs:Enabled"] = "false",
            ["Jwt:SigningKey"] = "integration-tests-signing-key-0123456789abcdef",
            // Test-only keys: random per run, so nothing encrypted here can be read anywhere else.
            ["Encryption:Keys:t1"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            ["Encryption:ActiveKeyId"] = "t1",
            ["Encryption:HmacKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            ["Storage:IdDocumentsPath"] = IdDocumentsPath,
            // The only browser origin allowed to reach the SignalR hub (Phase 7).
            ["Cors:AllowedOrigins:0"] = WebOrigin,
            // Every test request shares one (unknown) client address: the sign-in limits are tested with their own host.
            ["RateLimits:LoginPerMinute"] = "100000",
            ["RateLimits:RefreshPerMinute"] = "100000",
            ["RateLimits:ChangePasswordPerMinute"] = "100000",
        };
        var shortApi = new Dictionary<string, string?>(api) { ["Jwt:AccessTokenMinutes"] = "0.03", ["Jwt:ClockSkewSeconds"] = "0" };

        Api = new WebApplicationFactory<Pms.Api.Program>().WithWebHostBuilder(b =>
        {
            Configure(b, api);
            b.ConfigureTestServices(s => s.AddScoped<Pms.Application.Features.Reporting.IAuditStepHook, TestAuditStepHook>());
        });
        ShortTokenApi = new WebApplicationFactory<Pms.Api.Program>().WithWebHostBuilder(b => Configure(b, shortApi));
        Web = WebFor(Api);
        ShortTokenWeb = WebFor(ShortTokenApi);

        await Pms.Infrastructure.DependencyInjection.MigrateAndSeedAsync(Api.Services);

        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        MainPropertyId = (await db.Properties.SingleAsync(p => p.Code == "MAIN")).Id;
        var other = new Property("SIDE", "Side Hotel", "Asia/Kuala_Lumpur", "MYR");
        db.Properties.Add(other);
        await db.SaveChangesAsync();
        OtherPropertyId = other.Id;

        await using var model = CreateModelContext(new TestCurrentUser());
        await model.Database.EnsureCreatedAsync();
    }

    private static WebApplicationFactory<Pms.Web.Program> WebFor(WebApplicationFactory<Pms.Api.Program> api) =>
        new WebApplicationFactory<Pms.Web.Program>().WithWebHostBuilder(b =>
        {
            Configure(b, new Dictionary<string, string?> { ["Api:BaseUrl"] = "https://localhost/" });
            b.ConfigureServices(services => services.ConfigureAll<HttpClientFactoryOptions>(o =>
                o.HttpMessageHandlerBuilderActions.Add(h => h.PrimaryHandler = api.Server.CreateHandler())));
        });

    private static void Configure(IWebHostBuilder builder, Dictionary<string, string?> settings)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(settings));
        foreach (var (k, v) in settings) builder.UseSetting(k, v);
    }

    /// <summary>Create a user directly (as the System actor) with the given seeded role and property access.</summary>
    public async Task<User> CreateUserAsync(string role, IEnumerable<Guid>? properties = null, string? userName = null)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var roleId = (await db.Roles.SingleAsync(r => r.Name == role)).Id;

        var user = new User(userName ?? $"{role.ToLowerInvariant()}_{Guid.NewGuid():N}"[..24], "user@example.com", $"{role} User");
        user.SetPasswordHash(hasher.Hash(DefaultPassword));
        user.SetRoles([roleId]);
        user.SetPropertyAccess(properties ?? [MainPropertyId]);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    /// <summary>A PmsDbContext on the migrated database acting as the given user (real interceptor).</summary>
    public PmsDbContext CreateAppContext(ICurrentUser user)
    {
        var options = new DbContextOptionsBuilder<PmsDbContext>()
            .UseNpgsql(ConnectionString).UseSnakeCaseNamingConvention()
            .AddInterceptors(new AuditSaveChangesInterceptor(user, new DateTimeProvider(TimeProvider.System)))
            .Options;
        return new PmsDbContext(options, user);
    }

    public TestPmsDbContext CreateModelContext(ICurrentUser user)
    {
        var options = new DbContextOptionsBuilder<TestPmsDbContext>()
            .UseNpgsql(ModelConnectionString).UseSnakeCaseNamingConvention()
            .AddInterceptors(new AuditSaveChangesInterceptor(user, new DateTimeProvider(TimeProvider.System)))
            .Options;
        return new TestPmsDbContext(options, user);
    }

    public HttpClient WebClient(bool followRedirects = false, bool shortTokens = false) =>
        (shortTokens ? ShortTokenWeb : Web).CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = followRedirects,
            HandleCookies = true,
        });

    public HttpClient ApiClient() => Api.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    public async ValueTask DisposeAsync()
    {
        if (Web is not null) await Web.DisposeAsync();
        if (ShortTokenWeb is not null) await ShortTokenWeb.DisposeAsync();
        if (Api is not null) await Api.DisposeAsync();
        if (ShortTokenApi is not null) await ShortTokenApi.DisposeAsync();
        if (_server is not null) await _server.DisposeAsync();
        try { if (Directory.Exists(IdDocumentsPath)) Directory.Delete(IdDocumentsPath, recursive: true); } catch (IOException) { }
    }
}
