using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Domain.Auditing;
using Pms.Domain.Common;
using Pms.Domain.Properties;

namespace Pms.Infrastructure.Persistence.Interceptors;

/// <summary>
/// One pass over the change tracker before every SaveChanges:
///  1. Guards: audit logs are insert-only; posted financial rows are immutable; entities are never hard-deleted;
///     property-scoped rows can only be written for the selected property.
///  2. Stamps Created/Updated/Deactivated columns.
///  3. Adds AuditLog rows to the same SaveChanges (same transaction).
/// Note: ExecuteUpdate/ExecuteDelete and raw SQL bypass this; financial and audit tables are also protected by DB triggers.
/// </summary>
public sealed class AuditSaveChangesInterceptor(ICurrentUser currentUser, IDateTimeProvider clock) : SaveChangesInterceptor
{
    private static readonly HashSet<string> NotAudited = new(StringComparer.Ordinal)
    {
        nameof(BaseEntity.CreatedAtUtc), nameof(BaseEntity.CreatedBy),
        nameof(BaseEntity.UpdatedAtUtc), nameof(BaseEntity.UpdatedBy), nameof(BaseEntity.Version),
    };

    private static readonly ConcurrentDictionary<(Type, string), bool> IgnoredCache = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is not null) Process(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is not null) Process(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Process(DbContext context)
    {
        context.ChangeTracker.DetectChanges();
        var now = clock.UtcNow;
        var audits = new List<AuditLog>();

        foreach (var entry in context.ChangeTracker.Entries().ToList())
        {
            if (entry.State is EntityState.Detached or EntityState.Unchanged) continue;

            if (entry.Entity is AuditLog)
            {
                if (entry.State != EntityState.Added)
                    throw new InvalidOperationException("Audit logs are insert-only.");
                continue;
            }

            // Lock rows, counters and the channel outbox carry no business data (Phase 4 plan, approved default 5).
            if (entry.Entity is Domain.Reservations.ITechnicalRecord) continue;

            Guard(entry);
            Stamp(entry, now);

            var audit = BuildAudit(entry, now);
            if (audit is not null) audits.Add(audit);
        }

        if (audits.Count > 0) context.Set<AuditLog>().AddRange(audits);
    }

    private void Guard(EntityEntry entry)
    {
        var name = entry.Metadata.ClrType.Name;

        if (entry.Entity is IImmutableFinancialEntity && entry.State is EntityState.Modified or EntityState.Deleted)
            throw new ImmutableFinancialEntityException(name, KeyOf(entry));

        if (entry.Entity is BaseEntity && entry.State == EntityState.Deleted)
            throw new InvalidOperationException($"{name} cannot be deleted. Deactivate it instead.");

        if (entry.Entity is IPropertyScoped)
        {
            var prop = entry.Property(nameof(IPropertyScoped.PropertyId));
            var selected = currentUser.PropertyId;

            if (entry.State == EntityState.Added)
            {
                var value = (Guid)prop.CurrentValue!;
                if (value == Guid.Empty)
                {
                    prop.CurrentValue = selected ?? throw ForbiddenAccessException.Because("No property selected.");
                }
                else if (selected is { } s && s != value)
                {
                    throw ForbiddenAccessException.Because("Cannot write data for a property other than the selected one.");
                }
                else if (selected is null && currentUser.ActorType != ActorType.System)
                {
                    throw ForbiddenAccessException.Because("No property selected.");
                }
            }
            else
            {
                var original = (Guid)prop.OriginalValue!;
                if (prop.IsModified && !Equals(prop.OriginalValue, prop.CurrentValue))
                    throw new InvalidOperationException($"{name}.PropertyId cannot be changed.");
                if (currentUser.ActorType != ActorType.System && selected != original)
                    throw ForbiddenAccessException.Because("Cannot write data for a property other than the selected one.");
            }
        }
    }

    private void Stamp(EntityEntry entry, DateTime now)
    {
        var actor = currentUser.ActorId;

        if (entry.Entity is BaseEntity)
        {
            if (entry.State == EntityState.Added)
            {
                entry.Property(nameof(BaseEntity.CreatedAtUtc)).CurrentValue = now;
                entry.Property(nameof(BaseEntity.CreatedBy)).CurrentValue = actor;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Property(nameof(BaseEntity.CreatedAtUtc)).IsModified = false;
                entry.Property(nameof(BaseEntity.CreatedBy)).IsModified = false;
                entry.Property(nameof(BaseEntity.UpdatedAtUtc)).CurrentValue = now;
                entry.Property(nameof(BaseEntity.UpdatedBy)).CurrentValue = actor;
            }
        }

        if (entry.Entity is ISoftDeletable && entry.State == EntityState.Modified)
        {
            var active = entry.Property(nameof(ISoftDeletable.IsActive));
            if (Equals(active.OriginalValue, true) && Equals(active.CurrentValue, false))
            {
                entry.Property(nameof(ISoftDeletable.DeactivatedAtUtc)).CurrentValue = now;
                entry.Property(nameof(ISoftDeletable.DeactivatedBy)).CurrentValue = actor;
            }
            else if (Equals(active.OriginalValue, false) && Equals(active.CurrentValue, true))
            {
                entry.Property(nameof(ISoftDeletable.DeactivatedAtUtc)).CurrentValue = null;
                entry.Property(nameof(ISoftDeletable.DeactivatedBy)).CurrentValue = null;
            }
        }
    }

    private AuditLog? BuildAudit(EntityEntry entry, DateTime now)
    {
        Dictionary<string, object?>? oldValues = null;
        Dictionary<string, object?>? newValues = null;
        AuditAction action;

        switch (entry.State)
        {
            case EntityState.Added:
                newValues = Values(entry, v => v.Current);
                action = entry.Entity is IAuditActionSource s ? s.AuditAction : AuditAction.Create;
                break;
            case EntityState.Deleted:
                oldValues = Values(entry, v => v.Original);
                action = AuditAction.Delete;
                break;
            case EntityState.Modified:
                oldValues = new();
                newValues = new();
                foreach (var v in AllValues(entry).Where(v => v.IsModified && !Equals(v.Original, v.Current)))
                {
                    oldValues[v.Name] = v.Original;
                    newValues[v.Name] = v.Current;
                }
                if (newValues.Count == 0) return null; // only ignored columns changed (e.g. login counters)
                action = entry.Entity is IAuditActionSource src ? src.AuditAction
                    : newValues.ContainsKey("Status") || newValues.ContainsKey(nameof(ISoftDeletable.IsActive))
                    ? AuditAction.StatusChange
                    : AuditAction.Update;
                break;
            default:
                return null;
        }

        return new AuditLog(
            entry.Metadata.ClrType.Name, KeyOf(entry), action,
            oldValues is null ? null : JsonSerializer.Serialize(oldValues, Json),
            newValues is null ? null : JsonSerializer.Serialize(newValues, Json),
            currentUser.ActorId, currentUser.ActorType, PropertyOf(entry),
            now, currentUser.CorrelationId, currentUser.IpAddress);
    }

    private Guid? PropertyOf(EntityEntry entry) => entry.Entity switch
    {
        IPropertyScoped scoped => scoped.PropertyId,
        Property p => p.Id,
        Domain.Identity.UserPropertyAccess a => a.PropertyId,
        _ => currentUser.PropertyId,
    };

    private static string KeyOf(EntityEntry entry)
    {
        var key = entry.Metadata.FindPrimaryKey();
        if (key is null) return string.Empty;
        return string.Join(':', key.Properties.Select(p =>
        {
            var pe = entry.Property(p.Name);
            return (entry.State == EntityState.Deleted ? pe.OriginalValue : pe.CurrentValue)?.ToString();
        }));
    }

    private sealed record ValueEntry(string Name, object? Original, object? Current, bool IsModified);

    private static Dictionary<string, object?> Values(EntityEntry entry, Func<ValueEntry, object?> pick) =>
        AllValues(entry).ToDictionary(v => v.Name, pick);

    private static IEnumerable<ValueEntry> AllValues(EntityEntry entry)
    {
        var clr = entry.Metadata.ClrType;
        foreach (var p in entry.Properties)
        {
            if (NotAudited.Contains(p.Metadata.Name) || IsIgnored(clr, p.Metadata.Name)) continue;
            yield return new ValueEntry(p.Metadata.Name, p.OriginalValue, p.CurrentValue, p.IsModified);
        }

        foreach (var c in entry.ComplexProperties)
        {
            if (IsIgnored(clr, c.Metadata.Name)) continue;
            foreach (var p in c.Properties)
                yield return new ValueEntry($"{c.Metadata.Name}.{p.Metadata.Name}", p.OriginalValue, p.CurrentValue, p.IsModified);
        }
    }

    private static bool IsIgnored(Type type, string propertyName) =>
        IgnoredCache.GetOrAdd((type, propertyName), static k =>
            k.Item1.GetProperty(k.Item2, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?.IsDefined(typeof(AuditIgnoreAttribute), inherit: true) ?? false);
}
