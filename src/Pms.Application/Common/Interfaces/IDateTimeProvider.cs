namespace Pms.Application.Common.Interfaces;

/// <summary>Wall-clock time. Never use DateTime.Now/UtcNow directly.</summary>
public interface IDateTimeProvider
{
    DateTime UtcNow { get; }
}

/// <summary>
/// The hotel's business (accounting) date: the stored date per property (Phase 8).
/// Only the night audit advances it, one day at a time.
/// </summary>
public interface IBusinessDateProvider
{
    Task<DateOnly> GetBusinessDateAsync(Guid propertyId, CancellationToken cancellationToken = default);

    /// <summary>Forget cached property data (call after the time zone changes).</summary>
    void Invalidate(Guid propertyId);
}
