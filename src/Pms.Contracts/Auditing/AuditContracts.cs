using Pms.Contracts.Common;

namespace Pms.Contracts.Auditing;

/// <summary>
/// Audit log filters. Rows belong to the selected property; <see cref="System"/> shows the rows that belong to no property
/// (users, roles, properties, API clients) instead, which needs users.manage as well.
/// </summary>
public sealed class AuditLogListQuery : ListQuery
{
    /// <summary>Entity type, e.g. Reservation, FolioEntry, User (exact).</summary>
    public string? Entity { get; set; }
    /// <summary>The entity's id (exact), e.g. a reservation id.</summary>
    public string? EntityId { get; set; }
    public Guid? UserId { get; set; }
    /// <summary>Create, Update, Void, Adjust, StatusChange, Delete, Merge or SensitiveRead.</summary>
    public string? Action { get; set; }
    /// <summary>From this UTC time (inclusive).</summary>
    public DateTime? FromUtc { get; set; }
    /// <summary>Before this UTC time (exclusive).</summary>
    public DateTime? ToUtc { get; set; }
    /// <summary>From this property-local date (inclusive); with system=true, a UTC date.</summary>
    public DateOnly? FromDate { get; set; }
    /// <summary>Up to and including this property-local date; with system=true, a UTC date.</summary>
    public DateOnly? ToDate { get; set; }
    public bool System { get; set; }
}

public sealed record AuditLogItem(Guid Id, DateTime TimestampUtc, string EntityName, string EntityId, string Action, string ActorType,
    Guid? ActorId, string Actor, string? CorrelationId, string? IpAddress);

/// <summary>One row with its changed values as stored (JSON objects of property → value; secrets are never recorded).</summary>
public sealed record AuditLogDetail(AuditLogItem Item, string? OldValues, string? NewValues);

/// <summary>The entity types that appear in the selected scope, for the filter list.</summary>
public sealed record AuditLogEntityTypes(IReadOnlyList<string> Entities);
