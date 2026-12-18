namespace Pms.Domain.Common;

/// <summary>
/// Reference data that may be retired but never hard-deleted (rooms, rate plans, users...).
/// DeactivatedAtUtc/DeactivatedBy are stamped by the save interceptor when IsActive goes false.
/// Inactive rows are NOT hidden by a global filter: history must still resolve them.
/// </summary>
public interface ISoftDeletable
{
    bool IsActive { get; }
    DateTime? DeactivatedAtUtc { get; }
    Guid? DeactivatedBy { get; }
}
