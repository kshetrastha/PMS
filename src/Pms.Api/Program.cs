using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Pms.Api.Auth;
using Pms.Api.Infrastructure;
using Pms.Application;
using Pms.Application.Features.Auth;
using Pms.Contracts.Common;
using Pms.Infrastructure;
using Pms.Infrastructure.Web;
using Serilog;
using Serilog.Formatting.Compact;

namespace Pms.Api;

public class Program
{
    private const string SmartScheme = "Smart";
    public const string WebCorsPolicy = "web";
    public const string IbeCorsPolicy = Pms.Infrastructure.Web.IbeCorsPolicyProvider.PolicyName;
    public const string IbeReadLimit = "ibe-read";
    public const string IbeWriteLimit = "ibe-write";

    public static async Task<int> Main(string[] args)
    {
        // Container health check (the runtime image has no curl): GET /health/live on this host, exit 0 or 1.
        if (args.Contains("--healthcheck")) return await HealthProbe.RunAsync(Environment.GetEnvironmentVariable("HEALTHCHECK_URL") ?? "http://localhost:8080/health/live");
        var migrateOnly = args.Contains("--migrate");
        var app = Build(args.Where(a => a != "--migrate").ToArray());
        if (migrateOnly || app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
            await Pms.Infrastructure.DependencyInjection.MigrateAndSeedAsync(app.Services);
        if (migrateOnly) return 0; // release job: migrate (as the owner role) and seed, then exit

        // Insert-only financial tables are only immutable for a role without UPDATE/DELETE (global rule 1).
        if (await Pms.Infrastructure.DependencyInjection.RuntimeRoleProblemAsync(app.Services) is { } problem)
        {
            if (app.Configuration.GetValue<bool>("Database:RequireRestrictedRole"))
                throw new InvalidOperationException(problem + " Use the restricted runtime role (pms_app); see docs/operations/CONFIGURATION.md.");
            if (!app.Environment.IsDevelopment())
                app.Logger.LogWarning("{Problem} Revoked privileges on financial tables do not apply to it.", problem);
        }
        await app.RunAsync();
        return 0;
    }

    public static WebApplication Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Host.UseSerilog((ctx, sp, cfg) => cfg
            .ReadFrom.Configuration(ctx.Configuration)
            .ReadFrom.Services(sp)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("App", "Pms.Api")
            .WriteTo.Console(new RenderedCompactJsonFormatter()));

        var jwt = builder.Configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();

        builder.Services.AddApplication(t => t.RefreshTokenLifetime = TimeSpan.FromHours(jwt.RefreshTokenHours));
        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddPmsAuthorization();
        builder.Services.AddPmsProblemDetails();

        builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.Section));
        builder.Services.AddSingleton<JwtTokenService>();
        builder.Services.AddSingleton<IAccessTokenFactory>(sp => sp.GetRequiredService<JwtTokenService>());

        // Live room status (Phase 7): SignalR hub; CORS for the Pms.Web origin on the hub only (approved default 3).
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<Pms.Application.Features.Housekeeping.IRealtimePublisher, Realtime.HubRealtimePublisher>();
        var webOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        if (webOrigins.Length == 0 && builder.Environment.IsDevelopment()) webOrigins = ["https://localhost:7101"]; // Pms.Web in development
        builder.Services.AddCors(o => o.AddPolicy(WebCorsPolicy, p => p.WithOrigins(webOrigins).AllowAnyHeader().WithMethods("GET", "POST")));
        // Phase 9: the booking engine's CORS origins come from its interface settings; rate limits per key (or address) and route group.
        builder.Services.AddSingleton<Microsoft.AspNetCore.Cors.Infrastructure.ICorsPolicyProvider, Pms.Infrastructure.Web.IbeCorsPolicyProvider>();
        var ibeReads = builder.Configuration.GetValue("Interfaces:IbeReadsPerMinute", 60);
        var ibeWrites = builder.Configuration.GetValue("Interfaces:IbeWritesPerMinute", 10);
        builder.Services.AddPmsForwardedHeaders(builder.Configuration); // Phase 10 (S4)
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPmsAuthLimits(); // Phase 10 (S3): login, refresh, change-password per client address
            static string Partition(HttpContext c) =>
                (c.Request.Headers[PmsHeaders.ApiKey].ToString() is { Length: > 12 } k ? k[..12] : "-") + "|" + c.Connection.RemoteIpAddress;
            o.AddPolicy(IbeReadLimit, c => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(Partition(c),
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions { PermitLimit = ibeReads, Window = TimeSpan.FromMinutes(1) }));
            o.AddPolicy(IbeWriteLimit, c => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(Partition(c),
                _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions { PermitLimit = ibeWrites, Window = TimeSpan.FromMinutes(1) }));
        });

        builder.Services
            .AddAuthentication(SmartScheme)
            .AddPolicyScheme(SmartScheme, "JWT or API key", o => o.ForwardDefaultSelector = ctx =>
                ctx.Request.Path.StartsWithSegments(WebhookSignatureAuthenticationHandler.PathPrefix) ? WebhookSignatureAuthenticationHandler.SchemeName
                : ctx.Request.Headers.ContainsKey(PmsHeaders.ApiKey) ? ApiKeyAuthenticationHandler.SchemeName : JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = string.IsNullOrEmpty(jwt.SigningKey) ? null : JwtTokenService.Key(jwt),
                    ValidateIssuerSigningKey = true,
                    ClockSkew = TimeSpan.FromSeconds(jwt.ClockSkewSeconds),
                    NameClaimType = PmsClaims.Name,
                };
                o.Events = new JwtBearerEvents
                {
                    // SignalR sends the access token in the query string (browsers cannot set headers on WebSockets); only on the hub path.
                    OnMessageReceived = ctx =>
                    {
                        if (ctx.HttpContext.Request.Path.StartsWithSegments(Pms.Contracts.Housekeeping.RealtimeHub.Path) &&
                            ctx.Request.Query["access_token"].ToString() is { Length: > 0 } token)
                            ctx.Token = token;
                        return Task.CompletedTask;
                    },
                    // Reject tokens of users deactivated or whose credentials/access changed since issue.
                    OnTokenValidated = async ctx =>
                    {
                        var sub = ctx.Principal?.FindFirst(PmsClaims.Subject)?.Value;
                        var stamp = ctx.Principal?.FindFirst(PmsClaims.SecurityStamp)?.Value;
                        var sender = ctx.HttpContext.RequestServices.GetRequiredService<ISender>();
                        if (!Guid.TryParse(sub, out var id) || !await sender.Send(new ValidateAccessTokenQuery(id, stamp)))
                            ctx.Fail("Token is no longer valid.");
                    },
                    OnChallenge = ctx =>
                    {
                        if (ctx.AuthenticateFailure is SecurityTokenExpiredException)
                            ctx.Response.Headers["X-Token-Expired"] = "true";
                        return Task.CompletedTask;
                    },
                };
            })
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, null)
            .AddScheme<AuthenticationSchemeOptions, WebhookSignatureAuthenticationHandler>(WebhookSignatureAuthenticationHandler.SchemeName, null);

        builder.Services
            .AddControllers(o => o.Filters.Add<PropertyHeaderFilter>())
            .ConfigureApiBehaviorOptions(o =>
            {
                // Model-binding errors use the same ProblemDetails shape as FluentValidation errors.
                o.InvalidModelStateResponseFactory = ctx =>
                {
                    var problem = new ValidationProblemDetails(ctx.ModelState) { Status = 400, Title = "One or more validation errors occurred." };
                    problem.Extensions["errorCode"] = "validation_failed";
                    problem.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier;
                    if (ctx.HttpContext.Items[CorrelationIdMiddleware.ItemKey] is string cid) problem.Extensions["correlationId"] = cid;
                    return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
                };
            });
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(o =>
        {
            o.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "PMS API", Version = "v1",
                Description = "The PMS API: all business logic and authorization. Pms.Web and external systems both use it. " +
                              "Sign in with POST /api/v1/auth/login, then Authorize with the access token. Send X-Property-Id for property-scoped calls.",
            });
            o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
                Description = "Access token from POST /api/v1/auth/login",
            });
            o.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = PmsHeaders.ApiKey,
                Description = "API key for external systems",
            });
            o.AddSecurityRequirement(doc => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", doc)] = [],
                [new OpenApiSecuritySchemeReference("ApiKey", doc)] = [],
            });
            o.OperationFilter<PropertyHeaderOperationFilter>();
            var xml = Path.Combine(AppContext.BaseDirectory, "Pms.Api.xml");
            if (File.Exists(xml)) o.IncludeXmlComments(xml);
        });

        var app = builder.Build();

        app.UseForwardedHeaders();
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseSerilogRequestLogging(); // outside the exception handler so it logs the final status code
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI();
        }
        else
        {
            app.UseHsts();
        }

        app.UsePmsApiSecurityHeaders(); // Phase 10 (S1)
        app.UseHttpsRedirection();
        app.UseCors();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        app.MapControllers();
        app.MapHub<Realtime.RoomStatusHub>(Pms.Contracts.Housekeeping.RealtimeHub.Path).RequireCors(WebCorsPolicy);
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

        return app;
    }
}
