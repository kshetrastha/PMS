using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pms.Application.Common.Interfaces;
using Pms.Infrastructure.Integrations;
using Pms.Infrastructure.Persistence;
using Pms.Infrastructure.Persistence.Interceptors;
using Pms.Infrastructure.Persistence.Seeding;
using Pms.Infrastructure.Reservations;
using Pms.Infrastructure.Security;
using Pms.Infrastructure.Services;
using Pms.Infrastructure.Web;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Pms";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var cs = configuration.GetConnectionString(ConnectionStringName)
                 ?? throw new InvalidOperationException($"Connection string '{ConnectionStringName}' is not configured.");

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
        services.AddMemoryCache();
        services.AddHttpContextAccessor();

        services.AddScoped<PropertyContext>();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();

        services.AddScoped<AuditSaveChangesInterceptor>();
        services.AddScoped<Realtime.RealtimeChanges>();
        services.AddScoped<Realtime.RealtimeSaveInterceptor>();
        services.AddScoped<Realtime.RealtimeTransactionInterceptor>();
        services.AddDbContext<PmsDbContext>((sp, options) =>
        {
            ConfigureNpgsql(options, cs);
            options.AddInterceptors(sp.GetRequiredService<AuditSaveChangesInterceptor>(), sp.GetRequiredService<Realtime.RealtimeSaveInterceptor>(),
                sp.GetRequiredService<Realtime.RealtimeTransactionInterceptor>());
        });
        services.AddScoped<IPmsDbContext>(sp => sp.GetRequiredService<PmsDbContext>());

        services.AddScoped<IBusinessDateProvider, StoredBusinessDateProvider>();
        services.AddScoped<Application.Features.Reservations.ITransactionRunner, TransactionRunner>();
        services.AddScoped<Application.Features.Reservations.IInventoryLock, InventoryLock>();
        services.AddScoped<Application.Features.Reservations.IConfirmationNumberGenerator, ConfirmationNumberGenerator>();
        services.AddScoped<Application.Features.Billing.IFolioLock, Billing.FolioLock>();
        services.AddScoped<Application.Features.Billing.IDocumentNumbers, Billing.DocumentNumbers>();
        services.AddIntegrations(); // Phase 9: adapters, log sink (the routing payment gateway and channel publisher are in Application)
        services.AddSingleton<Application.Features.Billing.IBillingPdfRenderer, Billing.BillingPdfRenderer>();
        services.AddSingleton<Application.Features.FrontDesk.IFrontDeskPdfRenderer, FrontDesk.RegistrationCardRenderer>();
        services.Configure<JobOptions>(configuration.GetSection(JobOptions.Section));
        services.AddHostedService<ReservationJobRunner>();

        // Night audit and reports (Phase 8): the queue and worker run manual audits; the job runner's night-audit job runs scheduled ones.
        services.AddSingleton<Application.Features.Reporting.IReportPdfRenderer, Reporting.SimplePdfReportRenderer>();
        services.AddSingleton<Reporting.NightAuditQueue>();
        services.AddSingleton<Application.Features.Reporting.INightAuditQueue>(s => s.GetRequiredService<Reporting.NightAuditQueue>());
        services.AddHostedService<Reporting.NightAuditWorker>();
        services.AddSingleton<Application.Common.Interfaces.IPasswordHasher, PasswordHasherAdapter>();
        services.AddSingleton<SecurityCacheVersion>();
        services.AddScoped<PermissionService>();
        services.AddScoped<IPermissionService>(sp => sp.GetRequiredService<PermissionService>());
        services.AddScoped<IPropertyAccessService>(sp => sp.GetRequiredService<PermissionService>());
        services.AddScoped<ApiKeyService>();
        services.AddScoped<InterfaceRequestSecrets>();

        // Guest profiles: identity-document encryption (keys from secrets; dev-only keys in Development), scan storage, duplicates.
        services.AddOptions<EncryptionOptions>()
            .Bind(configuration.GetSection(EncryptionOptions.Section))
            .PostConfigure<Microsoft.Extensions.Hosting.IHostEnvironment>((o, env) =>
            {
                if (env.EnvironmentName == "Development" && o.Keys.Count == 0)
                {
                    var dev = EncryptionOptions.DevelopmentDefaults();
                    (o.Keys, o.ActiveKeyId, o.HmacKey) = (dev.Keys, dev.ActiveKeyId, dev.HmacKey);
                }
            })
            .Validate(o => !o.Problems().Any(), "Encryption is not configured: set Encryption:Keys:<id> (32 bytes, base64), Encryption:ActiveKeyId and Encryption:HmacKey in user-secrets or environment variables.")
            .ValidateOnStart();
        services.AddSingleton<Application.Features.Guests.ISensitiveDataProtector, AesGcmSensitiveDataProtector>();
        services.Configure<DocumentStorageOptions>(configuration.GetSection(DocumentStorageOptions.Section));
        services.AddSingleton<Application.Features.Guests.IDocumentBlobStore, FileSystemDocumentBlobStore>();
        services.AddScoped<Application.Features.Guests.IGuestDuplicateFinder, SqlGuestDuplicateFinder>();

        services.Configure<SeedOptions>(configuration.GetSection(SeedOptions.Section));
        services.AddScoped<DbSeeder>();

        services.AddHealthChecks().AddDbContextCheck<PmsDbContext>("database", tags: ["ready"]);
        return services;
    }

    /// <summary>Permission policies, identical in Pms.Web and Pms.Api.</summary>
    public static IServiceCollection AddPmsAuthorization(this IServiceCollection services)
    {
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        return services;
    }

    /// <summary>ProblemDetails + the global exception handler.</summary>
    public static IServiceCollection AddPmsProblemDetails(this IServiceCollection services, Action<PmsExceptionHandlerOptions>? configure = null)
    {
        services.AddProblemDetails();
        services.AddExceptionHandler<GlobalExceptionHandler>();
        services.Configure(configure ?? (_ => { }));
        return services;
    }

    internal static void ConfigureNpgsql(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(PmsDbContext).Assembly.FullName);
                npgsql.MigrationsHistoryTable("__ef_migrations_history");
                npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery); // no cartesian explosion on multiple Includes
            })
            .UseSnakeCaseNamingConvention();

    /// <summary>The owner role's connection string, used only to apply migrations (optional: without it, migrations use <c>Pms</c>).</summary>
    public const string MigrationsConnectionStringName = "PmsMigrations";

    /// <summary>
    /// Apply migrations and run the idempotent seeder. Migrations run as the owner role when <c>ConnectionStrings:PmsMigrations</c>
    /// is set; the seeder always runs through the runtime connection, so it is audited and bound by the same privileges as the API.
    /// </summary>
    public static async Task MigrateAndSeedAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            if (scope.ServiceProvider.GetRequiredService<IConfiguration>().GetConnectionString(MigrationsConnectionStringName) is { Length: > 0 } owner)
                db.Database.SetConnectionString(owner);
            await db.Database.MigrateAsync(ct);
        }
        await using (var scope = services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<DbSeeder>().SeedAsync(ct);
    }

    /// <summary>
    /// Global rule 1 relies on the runtime role lacking UPDATE/DELETE on financial tables. A superuser, or the role that owns
    /// the tables, ignores the revoked privileges. Returns why the runtime connection is too privileged, or null.
    /// </summary>
    public static async Task<string?> RuntimeRoleProblemAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        var row = await db.Database.SqlQueryRaw<RoleRow>("""
            SELECT current_user::text AS name, r.rolsuper AS super,
                   EXISTS (SELECT 1 FROM pg_tables t WHERE t.schemaname = 'public' AND t.tablename = 'audit_logs' AND t.tableowner = current_user) AS owner
            FROM pg_roles r WHERE r.rolname = current_user
            """).SingleAsync(ct);
        return row.Super ? $"The runtime connection uses the superuser '{row.Name}'."
            : row.Owner ? $"The runtime connection uses '{row.Name}', which owns the tables."
            : null;
    }

    private sealed class RoleRow
    {
        public string Name { get; set; } = "";
        public bool Super { get; set; }
        public bool Owner { get; set; }
    }
}
