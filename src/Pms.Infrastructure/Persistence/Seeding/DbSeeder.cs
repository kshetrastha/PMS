using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pms.Application.Common.Interfaces;
using Pms.Application.Security;
using Pms.Contracts.Security;
using Pms.Domain.Identity;
using Pms.Domain.Properties;

namespace Pms.Infrastructure.Persistence.Seeding;

public sealed class SeedOptions
{
    public const string Section = "Seed";

    /// <summary>Create a first property when none exist (development only).</summary>
    public string? DefaultPropertyCode { get; set; }
    public string DefaultPropertyName { get; set; } = "Main Hotel";
    public string DefaultTimeZoneId { get; set; } = "Asia/Kuala_Lumpur";
    public string DefaultCurrencyCode { get; set; } = "MYR";

    /// <summary>Create the first Admin when no users exist. Supply the password through user-secrets or an environment variable, never appsettings.</summary>
    public string? AdminUserName { get; set; }
    public string? AdminPassword { get; set; }
    public string AdminEmail { get; set; } = "admin@localhost";

    /// <summary>Development only: add demo room types, rooms, amenities and attributes to the default property when it has no room types.</summary>
    public bool DemoData { get; set; }

    /// <summary>With DemoData: also add demo reservations, a group, holds and a waitlist (Phase 4). Tests turn this off and build their own.</summary>
    public bool DemoReservations { get; set; } = true;
}

/// <summary>Idempotent: syncs the permission catalogue and system roles; creates a first property/admin only when empty.</summary>
public sealed class DbSeeder(
    PmsDbContext db, IPasswordHasher hasher, IOptions<SeedOptions> options, ILogger<DbSeeder> logger,
    Application.Features.Guests.ISensitiveDataProtector protector, IDateTimeProvider clock,
    Web.PropertyContext propertyContext, Application.Features.Rates.IRateQuoteService quotes, IBusinessDateProvider businessDates,
    Application.Features.Billing.IBillingDemoSeeder billingDemo, Application.Features.FrontDesk.IFrontDeskDemoSeeder frontDeskDemo,
    Application.Features.Housekeeping.IHousekeepingDemoSeeder housekeepingDemo, Application.Features.Reporting.IReportingDemoSeeder reportingDemo,
    Application.Features.StayView.IStayViewDemoSeeder stayViewDemo)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        await SyncPermissionsAsync(ct);
        await SyncRolesAsync(ct);
        await SeedPropertyAsync(ct);
        await SeedAdminAsync(ct);
        if (options.Value.DemoData)
        {
            await DemoDataSeeder.SeedAsync(db, options.Value, logger, ct);
            await DemoRatesSeeder.SeedAsync(db, options.Value, logger, ct);
            await DemoGuestsSeeder.SeedAsync(db, options.Value, protector, clock.UtcNow, logger, ct);
            if (options.Value.DemoReservations)
            {
                var fresh = await DemoReservationsSeeder.SeedAsync(db, options.Value, propertyContext, quotes, businessDates, clock, logger, ct);
                await SeedDemoBillingAsync(fresh, ct);
            }
        }
    }

    private async Task SeedDemoBillingAsync(bool fillCalendar, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.Value.DefaultPropertyCode)) return;
        var code = options.Value.DefaultPropertyCode.Trim().ToUpperInvariant();
        var pid = await db.Properties.Where(p => p.Code == code).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (pid is null) return;
        var previous = propertyContext.PropertyId;
        propertyContext.PropertyId = pid; // System actor posting to this property.
        try
        {
            var stays = await billingDemo.SeedAsync(pid.Value, ct);
            if (stays > 0) logger.LogInformation("Seeded demo billing for {Stays} in-house stays", stays);
            var desk = await frontDeskDemo.SeedAsync(pid.Value, ct);
            if (desk > 0) logger.LogInformation("Seeded demo front desk data ({Changes} changes)", desk);
            var hk = await housekeepingDemo.SeedAsync(pid.Value, ct);
            if (hk > 0) logger.LogInformation("Seeded demo housekeeping data ({Changes} changes)", hk);
            if (fillCalendar && await stayViewDemo.SeedAsync(pid.Value, ct) is > 0 and var calendar)
                logger.LogInformation("Seeded demo Stay View data ({Changes} changes)", calendar);
            var reports = await reportingDemo.SeedAsync(pid.Value, ct);
            if (reports > 0) logger.LogInformation("Seeded demo reporting data ({Changes} items)", reports);
        }
        finally
        {
            propertyContext.PropertyId = previous;
        }
    }

    private async Task SyncPermissionsAsync(CancellationToken ct)
    {
        var existing = await db.Permissions.ToDictionaryAsync(p => p.Name, ct);
        foreach (var def in Permissions.All)
        {
            if (existing.TryGetValue(def.Name, out var p)) p.Describe(def.Module, def.Description);
            else db.Permissions.Add(new Permission(def.Name, def.Module, def.Description));
        }

        foreach (var orphan in existing.Keys.Except(Permissions.AllNames))
            logger.LogWarning("Permission {Permission} exists in the database but not in the catalogue", orphan);

        await db.SaveChangesAsync(ct);
    }

    private async Task SyncRolesAsync(CancellationToken ct)
    {
        var roles = await db.Roles.Include(r => r.Permissions).ToDictionaryAsync(r => r.Name, ct);
        foreach (var (name, (description, permissions)) in SystemRoles.Matrix)
        {
            if (!roles.TryGetValue(name, out var role))
            {
                role = new Role(name, description, isSystem: true);
                db.Roles.Add(role);
            }
            role.SetPermissions(permissions);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task SeedPropertyAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.DefaultPropertyCode) || await db.Properties.AnyAsync(ct)) return;
        db.Properties.Add(new Property(o.DefaultPropertyCode, o.DefaultPropertyName, o.DefaultTimeZoneId, o.DefaultCurrencyCode));
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Seeded property {Code}", o.DefaultPropertyCode);
    }

    private async Task SeedAdminAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.AdminUserName) || await db.Users.AnyAsync(ct)) return;
        if (string.IsNullOrWhiteSpace(o.AdminPassword))
        {
            logger.LogWarning("No users exist and Seed:AdminPassword is not set; skipping admin seed");
            return;
        }

        var adminRole = await db.Roles.SingleAsync(r => r.Name == SystemRoles.Admin, ct);
        var admin = new User(o.AdminUserName, o.AdminEmail, "Administrator");
        admin.SetPasswordHash(hasher.Hash(o.AdminPassword));
        admin.SetAllPropertiesAccess(true);
        admin.SetRoles([adminRole.Id]);
        db.Users.Add(admin);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Seeded admin user {UserName}", o.AdminUserName);
    }
}
