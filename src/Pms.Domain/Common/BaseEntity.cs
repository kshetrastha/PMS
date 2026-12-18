namespace Pms.Domain.Common;

/// <summary>
/// Base type for every aggregate/entity with a surrogate key. Ids are UUID v7 generated in code,
/// so they are known before SaveChanges (the audit interceptor relies on this).
/// Audit columns are stamped by the persistence interceptor; never set them by hand.
/// </summary>
public abstract class BaseEntity
{
    public Guid Id { get; protected set; } = Guid.CreateVersion7();

    public DateTime CreatedAtUtc { get; private set; }
    public Guid? CreatedBy { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }
    public Guid? UpdatedBy { get; private set; }

    /// <summary>Optimistic concurrency token (PostgreSQL xmin).</summary>
    public uint Version { get; private set; }
}
