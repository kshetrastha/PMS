using Pms.Domain.Common;

namespace Pms.Domain.Auditing;

/// <summary>
/// Insert-only record of every change. Written by the save interceptor in the same transaction as the change.
/// UPDATE/DELETE/TRUNCATE are blocked by a database trigger and revoked from the runtime role.
/// </summary>
public class AuditLog
{
    private AuditLog() { }

    public AuditLog(
        string entityName, string entityId, AuditAction action,
        string? oldValues, string? newValues,
        Guid? userId, ActorType actorType, Guid? propertyId,
        DateTime timestampUtc, string? correlationId, string? ipAddress)
    {
        EntityName = entityName;
        EntityId = entityId;
        Action = action;
        OldValues = oldValues;
        NewValues = newValues;
        UserId = userId;
        ActorType = actorType;
        PropertyId = propertyId;
        TimestampUtc = timestampUtc;
        CorrelationId = correlationId;
        IpAddress = ipAddress;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public string EntityName { get; private set; } = default!;
    /// <summary>Primary key as text; composite keys are joined with ':'.</summary>
    public string EntityId { get; private set; } = default!;
    public AuditAction Action { get; private set; }
    public string? OldValues { get; private set; }
    public string? NewValues { get; private set; }
    public Guid? UserId { get; private set; }
    public ActorType ActorType { get; private set; }
    public Guid? PropertyId { get; private set; }
    public DateTime TimestampUtc { get; private set; }
    public string? CorrelationId { get; private set; }
    public string? IpAddress { get; private set; }
}
