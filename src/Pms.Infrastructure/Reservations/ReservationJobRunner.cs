using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pms.Application.Features.Reservations;
using Pms.Infrastructure.Persistence;
using Pms.Infrastructure.Web;

namespace Pms.Infrastructure.Reservations;

public sealed class JobOptions
{
    public const string Section = "Jobs";
    /// <summary>Run the periodic jobs in this process. Turn off in tests (they trigger jobs directly) or on extra API instances.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>How often the scheduler checks for due jobs.</summary>
    public int TickSeconds { get; set; } = 30;
}

/// <summary>A periodic job: what it is called, how often it runs, and what it does for one property.</summary>
public sealed record ReservationJob(string Name, TimeSpan Every, Func<IServiceProvider, Guid, CancellationToken, Task<int>> Run)
{
    public static readonly IReadOnlyList<ReservationJob> All =
    [
        new("hold-expiry", TimeSpan.FromMinutes(5), (s, p, ct) => s.GetRequiredService<ReservationJobs>().ExpireHoldsAsync(p, ct)),
        new("option-expiry", TimeSpan.FromMinutes(5), (s, p, ct) => s.GetRequiredService<ReservationJobs>().ExpireOptionsAsync(p, ct)),
        new("group-cutoff-release", TimeSpan.FromHours(1), (s, p, ct) => s.GetRequiredService<ReservationJobs>().ReleaseGroupsAtCutOffAsync(p, ct)),
        new("allocation-release", TimeSpan.FromHours(1), (s, p, ct) => s.GetRequiredService<ReservationJobs>().ReleaseAllocationsAsync(p, ct)),
        new("waitlist-matcher", TimeSpan.FromMinutes(15), (s, p, ct) => s.GetRequiredService<ReservationJobs>().MatchWaitlistAsync(p, ct)),
        new("channel-outbox", TimeSpan.FromMinutes(1), (s, p, ct) => s.GetRequiredService<ReservationJobs>().PublishChannelOutboxAsync(p, ct)),
        new("no-show", TimeSpan.FromMinutes(5), (s, p, ct) => s.GetRequiredService<Pms.Application.Features.FrontDesk.FrontDeskJobs>().MarkNoShowsAsync(p, ct)),
        new("auto-assign", TimeSpan.FromMinutes(15), (s, p, ct) => s.GetRequiredService<Pms.Application.Features.FrontDesk.FrontDeskJobs>().AutoAssignAsync(p, ct)),
        new("housekeeping-tasks", TimeSpan.FromMinutes(15), (s, p, ct) => s.GetRequiredService<Pms.Application.Features.Housekeeping.HousekeepingJobs>().GenerateTasksAsync(p, ct)),
        // Phase 8: the scheduled night audit at each property's cut-off (one day per run), under the same lock as manual runs.
        new("night-audit", TimeSpan.FromMinutes(5), (s, p, ct) => s.GetRequiredService<Pms.Application.Features.Reporting.NightAuditJobs>().RunScheduledAsync(p, ct)),
        // Phase 9: interfaces. The outbox is sent every 30 s (the tick); journals after the audit; a full ARI sync nightly; logs kept 90 days.
        new("integration-outbox", TimeSpan.FromSeconds(30), (s, p, ct) => s.GetRequiredService<Pms.Application.Features.Integrations.IntegrationJobs>().DispatchOutboxAsync(p, ct)),
        new("accounting-export", TimeSpan.FromMinutes(15), (s, p, ct) => s.GetRequiredService<Pms.Application.Features.Integrations.IntegrationJobs>().ExportAccountingAsync(p, ct)),
        new("channel-full-sync", TimeSpan.FromHours(24), (s, p, ct) => s.GetRequiredService<Pms.Application.Features.Integrations.IntegrationJobs>().ChannelFullSyncAsync(p, ct)),
        new("integration-log-retention", TimeSpan.FromHours(24), (s, p, ct) => s.GetRequiredService<Pms.Application.Features.Integrations.IntegrationJobs>().PurgeLogsAsync(p, ct)),
    ];
}

/// <summary>
/// The built-in job runner (replaces Hangfire, whose LGPL licence breaks rule 13). Every tick it runs the jobs that are due,
/// for each active property in its own scope (System actor, property selected). A PostgreSQL advisory lock per job and property
/// makes sure only one API instance runs it at a time.
/// </summary>
public sealed class ReservationJobRunner(IServiceScopeFactory scopes, IOptions<JobOptions> options, TimeProvider time, ILogger<ReservationJobRunner> logger)
    : BackgroundService
{
    private readonly Dictionary<string, DateTimeOffset> _lastRun = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("Reservation jobs are disabled (Jobs:Enabled = false)");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.TickSeconds)), time);
        do
        {
            try
            {
                await RunDueAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Reservation job tick failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = ReservationJob.All.Where(j => !_lastRun.TryGetValue(j.Name, out var last) || now - last >= j.Every).ToList();
        if (due.Count == 0) return;

        List<Guid> properties;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            properties = await db.Properties.AsNoTracking().Where(p => p.IsActive).Select(p => p.Id).ToListAsync(ct);
        }
        foreach (var job in due)
        {
            _lastRun[job.Name] = now;
            foreach (var propertyId in properties)
                await RunAsync(scopes, job, propertyId, logger, ct);
        }
    }

    /// <summary>Runs one job for one property in a fresh scope, if no other instance holds its advisory lock. Returns the rows changed.</summary>
    public static async Task<int> RunAsync(IServiceScopeFactory scopes, ReservationJob job, Guid propertyId, ILogger logger, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<PropertyContext>().PropertyId = propertyId;
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        var key = LockKey(job.Name, propertyId);
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var locked = await db.Database.SqlQueryRaw<bool>("SELECT pg_try_advisory_lock({0}) AS \"Value\"", key).SingleAsync(ct);
            if (!locked) return 0;
            try
            {
                var changed = await job.Run(scope.ServiceProvider, propertyId, ct);
                if (changed > 0) logger.LogInformation("Job {Job} changed {Count} row(s) for property {PropertyId}", job.Name, changed, propertyId);
                return changed;
            }
            finally
            {
                await db.Database.SqlQueryRaw<bool>("SELECT pg_advisory_unlock({0}) AS \"Value\"", key).SingleAsync(CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Job {Job} failed for property {PropertyId}", job.Name, propertyId);
            return 0;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static long LockKey(string job, Guid propertyId) =>
        BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes($"pms-job:{job}:{propertyId:N}")), 0);
}
