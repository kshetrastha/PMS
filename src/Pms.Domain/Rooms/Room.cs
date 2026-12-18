using Pms.Domain.Common;

namespace Pms.Domain.Rooms;

/// <summary>
/// A physical room (doc 7(e)(f), 8(b)). The room number is unique per property (inactive rooms included).
/// Operational status is not stored here: it is the <see cref="RoomStatusPeriod"/> covering the business date,
/// so out-of-order periods can be booked ahead and availability (Phase 2) can read them per date.
/// Occupancy is derived from checked-in assignments, never stored; the housekeeping state is stored (Phase 6).
/// </summary>
public class Room : BaseEntity, IPropertyScoped, ISoftDeletable
{
    public const int MaxRoomNumberLength = 16;

    private readonly List<RoomRoomAttribute> _attributes = [];

    private Room() { }

    public Room(Guid propertyId, string roomNumber, int floor, Guid roomTypeId)
    {
        PropertyId = propertyId;
        RoomNumber = NormalizeNumber(roomNumber);
        Floor = floor;
        RoomTypeId = roomTypeId;
    }

    public Guid PropertyId { get; private set; }
    public string RoomNumber { get; private set; } = default!;
    /// <summary>0 = ground floor; negative = basement.</summary>
    public int Floor { get; private set; }
    public Guid RoomTypeId { get; private set; }
    public string? Notes { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public IReadOnlyCollection<RoomRoomAttribute> Attributes => _attributes;

    public static string NormalizeNumber(string roomNumber)
    {
        var n = roomNumber.Trim().ToUpperInvariant();
        if (n.Length is 0 or > MaxRoomNumberLength) throw new DomainException($"Room number must be 1–{MaxRoomNumberLength} characters.");
        return n;
    }

    public void Update(string roomNumber, int floor, Guid roomTypeId, string? notes)
    {
        RoomNumber = NormalizeNumber(roomNumber);
        Floor = floor;
        RoomTypeId = roomTypeId;
        Notes = Text.Clean(notes);
    }

    public void SetAttributes(IEnumerable<Guid> attributeIds)
    {
        var wanted = attributeIds.ToHashSet();
        _attributes.RemoveAll(a => !wanted.Contains(a.RoomAttributeId));
        foreach (var id in wanted.Where(id => _attributes.All(a => a.RoomAttributeId != id)))
            _attributes.Add(new RoomRoomAttribute(Id, id));
    }

    public void SetActive(bool active) => IsActive = active;

    /// <summary>Clean, Dirty or Inspected (Phase 6). Check-out sets Dirty; the Housekeeping phase builds its task queues on this column.</summary>
    public HousekeepingState HousekeepingState { get; private set; } = HousekeepingState.Clean;
    public DateTime? HousekeepingChangedAtUtc { get; private set; }

    public Guid? HousekeepingChangedBy { get; private set; }
    public DateTime? LastCleanedAtUtc { get; private set; }
    public DateOnly? LastDeepCleanedOn { get; private set; }

    public void SetHousekeepingState(HousekeepingState state, DateTime nowUtc, Guid? by = null)
    {
        if (!Enum.IsDefined(state)) throw new DomainException("Unknown housekeeping state.");
        HousekeepingState = state;
        HousekeepingChangedAtUtc = nowUtc;
        HousekeepingChangedBy = by;
        if (state == HousekeepingState.Clean) LastCleanedAtUtc = nowUtc;
    }

    public void RecordDeepClean(DateOnly businessDate) => LastDeepCleanedOn = businessDate;
}

public enum HousekeepingState { Clean = 0, Dirty = 1, Inspected = 2 }

/// <summary>Link row: an attribute of a room (doc 7(d)).</summary>
public class RoomRoomAttribute
{
    private RoomRoomAttribute() { }
    public RoomRoomAttribute(Guid roomId, Guid roomAttributeId)
    {
        RoomId = roomId;
        RoomAttributeId = roomAttributeId;
    }

    public Guid RoomId { get; private set; }
    public Guid RoomAttributeId { get; private set; }
}

/// <summary>Operational status of a room (doc 3(a)(5)(6), 7(f), 8(b)(4)).</summary>
public enum RoomOperationalStatus
{
    InService = 0,
    /// <summary>Removed from sellable inventory (e.g. renovation, serious defect).</summary>
    OutOfOrder = 1,
    /// <summary>Still sellable but flagged (e.g. minor issue); not assigned unless needed.</summary>
    OutOfService = 2,
}
