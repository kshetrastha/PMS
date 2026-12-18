using Pms.Domain.Common;

namespace Pms.Domain.Rooms;

/// <summary>
/// A room out of order or out of service for an inclusive range of business dates, with a reason.
/// Never deleted: returning a room to service early shortens the period (or cancels it if it had not started).
/// Every change is audited as a StatusChange.
/// </summary>
public class RoomStatusPeriod : BaseEntity, IPropertyScoped, IAuditActionSource
{
    public const int MaxReasonLength = 500;

    private RoomStatusPeriod() { }

    public RoomStatusPeriod(Guid propertyId, Guid roomId, RoomOperationalStatus status, DateOnly startDate, DateOnly endDate, string reason, DateOnly businessDate)
    {
        if (status == RoomOperationalStatus.InService)
            throw new DomainException("A status period must be out of order or out of service.");
        if (endDate < startDate) throw new DomainException("The end date cannot be before the start date.");
        if (startDate < businessDate) throw new DomainException("A status period cannot start before the current business date.");
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("A reason is required.");

        PropertyId = propertyId;
        RoomId = roomId;
        Status = status;
        StartDate = startDate;
        EndDate = endDate;
        Reason = reason.Trim();
    }

    public Guid PropertyId { get; private set; }
    public Guid RoomId { get; private set; }
    public RoomOperationalStatus Status { get; private set; }
    /// <summary>First business date affected.</summary>
    public DateOnly StartDate { get; private set; }
    /// <summary>Last business date affected (inclusive).</summary>
    public DateOnly EndDate { get; private set; }
    public string Reason { get; private set; } = default!;

    /// <summary>True when the period was withdrawn before it started; it then affects no date.</summary>
    public bool IsCancelled { get; private set; }
    public DateTime? ReleasedAtUtc { get; private set; }
    public Guid? ReleasedBy { get; private set; }
    public string? ReleaseNote { get; private set; }

    public AuditAction AuditAction => AuditAction.StatusChange;

    public bool Covers(DateOnly date) => !IsCancelled && StartDate <= date && EndDate >= date;
    public bool Overlaps(DateOnly start, DateOnly end) => !IsCancelled && StartDate <= end && EndDate >= start;
    public bool IsOver(DateOnly businessDate) => IsCancelled || EndDate < businessDate;

    /// <summary>Moves the end date of a period that has not ended (Phase 7 maintenance tickets); the caller checks overlaps.</summary>
    public void ChangeEnd(DateOnly endDate)
    {
        if (endDate < StartDate) throw new DomainException("The end date cannot be before the start date.");
        EndDate = endDate;
    }

    /// <summary>Return the room to service from <paramref name="businessDate"/> onwards.</summary>
    public void Release(DateOnly businessDate, DateTime utcNow, Guid? userId, string? note)
    {
        if (IsOver(businessDate)) throw new DomainException("This period has already ended.");
        if (StartDate >= businessDate) IsCancelled = true;
        else EndDate = businessDate.AddDays(-1);
        ReleasedAtUtc = utcNow;
        ReleasedBy = userId;
        ReleaseNote = Text.Clean(note);
    }
}
