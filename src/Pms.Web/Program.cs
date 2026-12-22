using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.Extensions.Http.Resilience;
using Pms.Web.ApiClients;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;
using Serilog;
using Serilog.Formatting.Compact;

namespace Pms.Web;

public class Program
{
    public const string AntiforgeryHeader = "RequestVerificationToken";

    public static async Task<int> Main(string[] args)
    {
        // Container health check (the runtime image has no curl): GET /health/live on this host, exit 0 or 1.
        if (args.Contains("--healthcheck")) return await HealthProbe.RunAsync(Environment.GetEnvironmentVariable("HEALTHCHECK_URL") ?? "http://localhost:8080/health/live");
        await Build(args).RunAsync();
        return 0;
    }

    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Host.UseSerilog((ctx, sp, cfg) => cfg
            .ReadFrom.Configuration(ctx.Configuration)
            .ReadFrom.Services(sp)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("App", "Pms.Web")
            .WriteTo.Console(new RenderedCompactJsonFormatter()));

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<WebSession>();
        builder.Services.AddSingleton<TokenRefreshCoordinator>();
        builder.Services.AddTransient<BearerTokenHandler>();
        builder.Services.AddTransient<CorrelationIdHandler>();
        AddApiClients(builder.Services, builder.Configuration);
        builder.AddPmsDataProtection();        // Phase 10 (S2)
        builder.AddPmsForwardedHeaders();      // Phase 10 (S4)
        builder.Services.AddHttpClient(ApiReadyHealthCheck.ClientName, c =>
        {
            c.BaseAddress = new Uri(builder.Configuration["Api:BaseUrl"]!);
            c.Timeout = TimeSpan.FromSeconds(5);
        });
        builder.Services.AddHealthChecks().AddCheck<ApiReadyHealthCheck>("api", tags: ["ready"]);
        builder.Services.AddScoped<Pms.Web.Areas.Reservations.Controllers.ReservationLookups>();

        builder.Services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                // The encrypted ticket holds the API access + refresh tokens. HttpOnly: never readable by browser JS.
                o.Cookie.Name = "pms.auth";
                o.Cookie.HttpOnly = true;
                o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.ExpireTimeSpan = TimeSpan.FromMinutes(60); // idle timeout; the sign-in itself ends when the refresh token expires
                o.SlidingExpiration = true;
                o.LoginPath = "/Account/Login";
                o.LogoutPath = "/Account/Logout";
                o.AccessDeniedPath = "/Account/AccessDenied";
                o.Events.OnValidatePrincipal = WebSession.ValidatePrincipalAsync;
                // AJAX callers get status codes, not HTML redirects (site.js handles 401/403).
                o.Events.OnRedirectToLogin = ctx =>
                {
                    if (ctx.Request.IsAjax()) { ApiExceptionFilter.DisableStatusPages(ctx.HttpContext); ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; }
                    else ctx.Response.Redirect(ctx.RedirectUri);
                    return Task.CompletedTask;
                };
                o.Events.OnRedirectToAccessDenied = ctx =>
                {
                    if (ctx.Request.IsAjax()) { ApiExceptionFilter.DisableStatusPages(ctx.HttpContext); ctx.Response.StatusCode = StatusCodes.Status403Forbidden; }
                    else ctx.Response.Redirect(ctx.RedirectUri);
                    return Task.CompletedTask;
                };
            });

        builder.Services.AddAntiforgery(o =>
        {
            o.HeaderName = AntiforgeryHeader;
            o.Cookie.Name = "pms.af";
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        });

        builder.Services.AddControllersWithViews(o =>
        {
            o.Filters.Add(new AuthorizeFilter());                       // every page needs a session unless [AllowAnonymous]
            o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()); // every POST/PUT/DELETE needs the token
            o.Filters.Add<ApiExceptionFilter>();
            o.Filters.Add<LayoutDataFilter>();
        });

        var app = builder.Build();

        app.UseForwardedHeaders();
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseSerilogRequestLogging(); // outside the exception handler so it logs the final status code
        app.UseExceptionHandler("/Home/Error");
        if (!app.Environment.IsDevelopment()) app.UseHsts();
        app.UseStatusCodePagesWithReExecute("/Home/Status/{0}");

        app.UsePmsSecurityHeaders();           // Phase 10 (S1)
        app.UseHttpsRedirection();
        app.UseStaticFiles();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapControllerRoute("areas", "{area:exists}/{controller=Home}/{action=Index}/{id?}");
        app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
        app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

        return app;
    }

    /// <summary>One typed client per API module: base address from Api:BaseUrl, bearer token + refresh, Polly retries.</summary>
    private static void AddApiClients(IServiceCollection services, IConfiguration configuration)
    {
        var baseUrl = new Uri(configuration["Api:BaseUrl"] ?? throw new InvalidOperationException("Api:BaseUrl is not configured."));
        var timeout = TimeSpan.FromSeconds(configuration.GetValue("Api:TimeoutSeconds", 30));

        void Configure(HttpClient c) { c.BaseAddress = baseUrl; c.DefaultRequestHeaders.Accept.ParseAdd("application/json"); }
        void Resilience(HttpStandardResilienceOptions o)
        {
            o.Retry.DisableForUnsafeHttpMethods(); // never replay POST/PUT/DELETE (no duplicate creates)
            o.Retry.MaxRetryAttempts = 2;
            o.TotalRequestTimeout.Timeout = timeout;
        }

        services.AddHttpClient<AuthApiClient>(Configure)
            .AddHttpMessageHandler<CorrelationIdHandler>()
            .AddStandardResilienceHandler(Resilience);

        foreach (var add in new Func<IServiceCollection, Action<HttpClient>, IHttpClientBuilder>[]
                 {
                     (s, c) => s.AddHttpClient<AccountApiClient>(c),
                     (s, c) => s.AddHttpClient<PropertiesApiClient>(c),
                     (s, c) => s.AddHttpClient<UsersApiClient>(c),
                     (s, c) => s.AddHttpClient<RolesApiClient>(c),
                     (s, c) => s.AddHttpClient<AuditLogsApiClient>(c),
                     (s, c) => s.AddHttpClient<RoomTypesApiClient>(c),
                     (s, c) => s.AddHttpClient<AmenitiesApiClient>(c),
                     (s, c) => s.AddHttpClient<RoomAttributesApiClient>(c),
                     (s, c) => s.AddHttpClient<RoomsApiClient>(c),
                     (s, c) => s.AddHttpClient<StayViewApiClient>(c),
                     (s, c) => s.AddHttpClient<RatesApiClient>(c),
                     (s, c) => s.AddHttpClient<GuestsApiClient>(c),
                     (s, c) => s.AddHttpClient<ReservationsApiClient>(c),
                     (s, c) => s.AddHttpClient<BillingApiClient>(c),
                     (s, c) => s.AddHttpClient<FrontDeskApiClient>(c),
                     (s, c) => s.AddHttpClient<HousekeepingApiClient>(c),
                     (s, c) => s.AddHttpClient<StayChangesApiClient>(c),
                     (s, c) => s.AddHttpClient<ReportingApiClient>(c),
                     (s, c) => s.AddHttpClient<InterfacesApiClient>(c),
                 })
        {
            add(services, Configure)
                .AddHttpMessageHandler<BearerTokenHandler>()
                .AddStandardResilienceHandler(Resilience);
        }
    }
}
