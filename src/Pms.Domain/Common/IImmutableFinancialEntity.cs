namespace Pms.Domain.Common;

/// <summary>
/// A posted financial record (folio line, payment, refund...). Once inserted it can never be updated
/// or deleted: corrections are new rows (void / adjustment) that reference the original.
/// The save interceptor throws <see cref="ImmutableFinancialEntityException"/> on any modify/delete.
/// </summary>
public interface IImmutableFinancialEntity
{
    DateTime PostedAtUtc { get; }
}

/// <summary>Lets an inserted row tell the audit log what business action it represents (e.g. Void, Adjust).</summary>
public interface IAuditActionSource
{
    AuditAction AuditAction { get; }
}
