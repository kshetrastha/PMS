using Pms.Domain.Common;

namespace Pms.Domain.Reservations;

// ---------------------------------------------------------------- Groups (doc 2(b))

public enum GroupStatus { Active, Released, Cancelled }

/// <summary>
/// A group / block master. Blocks set rooms aside per room type and night; the group's own reservations pick them up.
/// After the cut-off date unpicked rooms stop being set aside (availability stops counting them at once; the job only records it).
/// </summary>
public class Group : BaseEntity, IPropertyScoped
{
    public const int DefaultCutOffDays = 21;
    public const int MaxNights = 90;

    private readonly List<GroupBlock> _blocks = [];

    private Group() { }

    public Group(Guid propertyId, string code, string name, DateOnly arrival, DateOnly departure, DateOnly cutOffDate, Guid ratePlanId)
    {
        PropertyId = propertyId;
        Update(code, name, arrival, departure, cutOffDate, ratePlanId);
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public Guid? OrganiserGuestId { get; private set; }
    public Guid? CompanyId { get; private set; }
    public DateOnly Arrival { get; private set; }
    public DateOnly Departure { get; private set; }
    public DateOnly CutOffDate { get; private set; }
    public Guid RatePlanId { get; private set; }
    public Guid? SourceOfBusinessId { get; private set; }
    public Guid? BusinessSegmentId { get; private set; }
    /// <summary>Room and tax charges go to one master folio (used by billing in Phase 5).</summary>
    public bool MasterBilling { get; private set; }
    public string? Notes { get; private set; }
    public GroupStatus Status { get; private set; } = GroupStatus.Active;
    public DateTime? ReleasedAtUtc { get; private set; }

    public IReadOnlyCollection<GroupBlock> Blocks => _blocks;

    /// <summary>Whether unpicked block rooms are still set aside on <paramref name="businessDate"/>.</summary>
    public bool HoldsInventory(DateOnly businessDate) => Status == GroupStatus.Active && businessDate <= CutOffDate;

    public void Update(string code, string name, DateOnly arrival, DateOnly departure, DateOnly cutOffDate, Guid ratePlanId)
    {
        if (departure <= arrival) throw new DomainException("Departure must be after arrival.");
        if (departure.DayNumber - arrival.DayNumber > MaxNights) throw new DomainException($"A group can span at most {MaxNights} nights.");
        if (cutOffDate > arrival) throw new DomainException("The cut-off date cannot be after arrival.");
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        Arrival = arrival;
        Departure = departure;
        CutOffDate = cutOffDate;
        RatePlanId = ratePlanId;
        _blocks.RemoveAll(b => b.Date < arrival || b.Date >= departure);
    }

    public void SetDetails(Guid? organiserGuestId, Guid? companyId, Guid? sourceOfBusinessId, Guid? businessSegmentId, bool masterBilling, string? notes)
    {
        OrganiserGuestId = organiserGuestId;
        CompanyId = companyId;
        SourceOfBusinessId = sourceOfBusinessId;
        BusinessSegmentId = businessSegmentId;
        MasterBilling = masterBilling;
        Notes = Text.Clean(notes);
    }

    /// <summary>Sets the rooms blocked for one type and night. Returns the previous count. Zero removes the line.</summary>
    public int SetBlock(Guid roomTypeId, DateOnly date, int rooms)
    {
        if (Status != GroupStatus.Active) throw new DomainException($"A {Status} group's block cannot be changed.");
        if (date < Arrival || date >= Departure) throw new DomainException("Block nights must fall within the group's dates.");
        if (rooms is < 0 or > 999) throw new DomainException("Block rooms must be between 0 and 999.");
        var line = _blocks.SingleOrDefault(b => b.RoomTypeId == roomTypeId && b.Date == date);
        var before = line?.Rooms ?? 0;
        if (rooms == 0)
        {
            if (line is not null) _blocks.Remove(line);
        }
        else if (line is null) _blocks.Add(new GroupBlock(PropertyId, Id, roomTypeId, date, rooms));
        else line.Rooms = rooms;
        return before;
    }

    /// <summary>Records the cut-off release (or an early manual release). Availability already ignores the rest once past cut-off.</summary>
    public void Release(DateTime nowUtc)
    {
        if (Status != GroupStatus.Active) throw new DomainException($"A {Status} group cannot be released.");
        Status = GroupStatus.Released;
        ReleasedAtUtc = nowUtc;
    }

    public void Cancel()
    {
        if (Status == GroupStatus.Cancelled) throw new DomainException("The group is already cancelled.");
        Status = GroupStatus.Cancelled;
    }

    public void ReplaceOrganiser(Guid from, Guid to)
    {
        if (OrganiserGuestId == from) OrganiserGuestId = to;
    }
}

/// <summary>Rooms blocked for one room type on one night (link row of a group).</summary>
public class GroupBlock : IPropertyScoped
{
    private GroupBlock() { }

    internal GroupBlock(Guid propertyId, Guid groupId, Guid roomTypeId, DateOnly date, int rooms)
    {
        PropertyId = propertyId;
        GroupId = groupId;
        RoomTypeId = roomTypeId;
        Date = date;
        Rooms = rooms;
    }

    public Guid PropertyId { get; private set; }
    public Guid GroupId { get; private set; }
    public Guid RoomTypeId { get; private set; }
    public DateOnly Date { get; private set; }
    public int Rooms { get; internal set; }
}

// ---------------------------------------------------------------- Holds (doc 2(c), 8(f)(1))

public enum HoldStatus { Active, Released, Expired, Converted }

/// <summary>Rooms of one type held for a stay until <see cref="ExpiresAtUtc"/>. Expired holds stop counting at once.</summary>
public class InventoryHold : BaseEntity, IPropertyScoped
{
    public const int DefaultHours = 24;
    public const int MaxDays = 14;
    public const int MaxRooms = 50;

    private InventoryHold() { }

    public InventoryHold(Guid propertyId, Guid roomTypeId, DateOnly arrival, DateOnly departure, int rooms, DateTime expiresAtUtc,
        string reason, DateTime nowUtc, DateOnly businessDate)
    {
        if (departure <= arrival) throw new DomainException("Departure must be after arrival.");
        if (departure.DayNumber - arrival.DayNumber > Reservation.MaxNights) throw new DomainException($"A hold can span at most {Reservation.MaxNights} nights.");
        if (arrival < businessDate) throw new DomainException("Arrival cannot be before the current business date.");
        if (rooms is < 1 or > MaxRooms) throw new DomainException($"A hold is for 1 to {MaxRooms} rooms.");
        if (expiresAtUtc <= nowUtc) throw new DomainException("The expiry must be in the future.");
        if (expiresAtUtc > nowUtc.AddDays(MaxDays)) throw new DomainException($"A hold can last at most {MaxDays} days.");
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("A reason is required.");
        PropertyId = propertyId;
        RoomTypeId = roomTypeId;
        Arrival = arrival;
        Departure = departure;
        Rooms = rooms;
        ExpiresAtUtc = expiresAtUtc;
        Reason = reason.Trim();
    }

    public Guid PropertyId { get; private set; }
    public Guid RoomTypeId { get; private set; }
    public DateOnly Arrival { get; private set; }
    public DateOnly Departure { get; private set; }
    public int Rooms { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public string Reason { get; private set; } = default!;
    public Guid? GuestId { get; private set; }
    public Guid? CompanyId { get; private set; }
    public Guid? GroupId { get; private set; }
    public HoldStatus Status { get; private set; } = HoldStatus.Active;
    public DateTime? ClosedAtUtc { get; private set; }
    public string? CloseReason { get; private set; }
    public Guid? ReservationId { get; private set; }

    public bool IsLive(DateTime nowUtc) => Status == HoldStatus.Active && ExpiresAtUtc > nowUtc;

    public void SetFor(Guid? guestId, Guid? companyId, Guid? groupId)
    {
        GuestId = guestId;
        CompanyId = companyId;
        GroupId = groupId;
    }

    public void Release(string reason, DateTime nowUtc)
    {
        if (Status != HoldStatus.Active) throw new DomainException($"A {Status} hold cannot be released.");
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("A reason is required.");
        Close(HoldStatus.Released, reason.Trim(), nowUtc);
    }

    public bool Expire(DateTime nowUtc)
    {
        if (Status != HoldStatus.Active || ExpiresAtUtc > nowUtc) return false;
        Close(HoldStatus.Expired, "Hold expired", nowUtc);
        return true;
    }

    /// <summary>The hold became a reservation. Its rooms are released in the same transaction the booking takes them.</summary>
    public void Convert(Guid reservationId, DateTime nowUtc)
    {
        if (!IsLive(nowUtc)) throw new DomainException("Only an active, unexpired hold can be converted.");
        ReservationId = reservationId;
        Close(HoldStatus.Converted, "Converted to a reservation", nowUtc);
    }

    public void ReplaceGuest(Guid from, Guid to)
    {
        if (GuestId == from) GuestId = to;
    }

    private void Close(HoldStatus status, string reason, DateTime nowUtc)
    {
        Status = status;
        CloseReason = reason;
        ClosedAtUtc = nowUtc;
    }
}

// ---------------------------------------------------------------- Waitlist and lost demand (doc 2(c), 8(f)(2))

public enum WaitlistStatus { Waiting, Available, Booked, Expired, Cancelled }

public class WaitlistEntry : BaseEntity, IPropertyScoped
{
    private WaitlistEntry() { }

    public WaitlistEntry(Guid propertyId, DateOnly arrival, DateOnly departure, Guid roomTypeId, int rooms, int adults, int children,
        string contactName, DateOnly businessDate)
    {
        if (departure <= arrival) throw new DomainException("Departure must be after arrival.");
        if (arrival < businessDate) throw new DomainException("Arrival cannot be before the current business date.");
        if (rooms is < 1 or > Reservation.MaxRooms) throw new DomainException($"Rooms must be 1 to {Reservation.MaxRooms}.");
        if (adults < 1 || children < 0) throw new DomainException("At least one adult is needed.");
        PropertyId = propertyId;
        Arrival = arrival;
        Departure = departure;
        RoomTypeId = roomTypeId;
        Rooms = rooms;
        Adults = adults;
        Children = children;
        ContactName = contactName.Trim();
        RequestedOn = businessDate;
    }

    public Guid PropertyId { get; private set; }
    public DateOnly Arrival { get; private set; }
    public DateOnly Departure { get; private set; }
    public Guid RoomTypeId { get; private set; }
    public int Rooms { get; private set; }
    public int Adults { get; private set; }
    public int Children { get; private set; }
    public Guid? GuestId { get; private set; }
    public string ContactName { get; private set; } = default!;
    public string? Phone { get; private set; }
    public string? Email { get; private set; }
    public Guid? ChannelId { get; private set; }
    public string? Notes { get; private set; }
    public DateOnly RequestedOn { get; private set; }
    public WaitlistStatus Status { get; private set; } = WaitlistStatus.Waiting;
    public DateTime? AvailableSinceUtc { get; private set; }
    public Guid? ReservationId { get; private set; }

    public void SetContact(Guid? guestId, string? phone, string? email, Guid? channelId, string? notes)
    {
        GuestId = guestId;
        Phone = Text.Clean(phone);
        Email = Text.Clean(email);
        ChannelId = channelId;
        Notes = Text.Clean(notes);
    }

    /// <summary>The matcher found rooms for this stay. Staff contact the guest by hand.</summary>
    public bool MarkAvailable(DateTime nowUtc)
    {
        if (Status != WaitlistStatus.Waiting) return false;
        Status = WaitlistStatus.Available;
        AvailableSinceUtc = nowUtc;
        return true;
    }

    /// <summary>The rooms went again before the guest was reached.</summary>
    public bool MarkWaiting()
    {
        if (Status != WaitlistStatus.Available) return false;
        Status = WaitlistStatus.Waiting;
        AvailableSinceUtc = null;
        return true;
    }

    public void MarkBooked(Guid? reservationId)
    {
        if (Status is not (WaitlistStatus.Waiting or WaitlistStatus.Available)) throw new DomainException($"A {Status} entry cannot be booked.");
        Status = WaitlistStatus.Booked;
        ReservationId = reservationId;
    }

    public void Cancel()
    {
        if (Status is not (WaitlistStatus.Waiting or WaitlistStatus.Available)) throw new DomainException($"A {Status} entry cannot be cancelled.");
        Status = WaitlistStatus.Cancelled;
    }

    public bool Expire(DateOnly businessDate)
    {
        if (Status is not (WaitlistStatus.Waiting or WaitlistStatus.Available) || Arrival >= businessDate) return false;
        Status = WaitlistStatus.Expired;
        return true;
    }

    public void ReplaceGuest(Guid from, Guid to)
    {
        if (GuestId == from) GuestId = to;
    }
}

/// <summary>Denial: we had no room. Regret: we had a room and the guest declined.</summary>
public enum LostDemandKind { Denial, Regret }

public enum LostDemandReason { NoAvailability, Restriction, Price, Dates, RoomType, Location, Other }

/// <summary>A request we could not turn into a booking, kept for demand reporting.</summary>
public class LostDemand : BaseEntity, IPropertyScoped
{
    private LostDemand() { }

    public LostDemand(Guid propertyId, LostDemandKind kind, LostDemandReason reason, DateOnly arrival, DateOnly departure, int rooms, int adults,
        DateOnly recordedOn)
    {
        if (departure <= arrival) throw new DomainException("Departure must be after arrival.");
        if (rooms < 1 || adults < 1) throw new DomainException("Rooms and adults must be at least 1.");
        if (kind == LostDemandKind.Denial && reason is not (LostDemandReason.NoAvailability or LostDemandReason.Restriction or LostDemandReason.Other))
            throw new DomainException("A denial is for no availability, a restriction, or another reason on our side.");
        PropertyId = propertyId;
        Kind = kind;
        Reason = reason;
        Arrival = arrival;
        Departure = departure;
        Rooms = rooms;
        Adults = adults;
        RecordedOn = recordedOn;
    }

    public Guid PropertyId { get; private set; }
    public LostDemandKind Kind { get; private set; }
    public LostDemandReason Reason { get; private set; }
    public DateOnly Arrival { get; private set; }
    public DateOnly Departure { get; private set; }
    public Guid? RoomTypeId { get; private set; }
    public Guid? RatePlanId { get; private set; }
    public int Rooms { get; private set; }
    public int Adults { get; private set; }
    public Guid? GuestId { get; private set; }
    public string? ContactName { get; private set; }
    public Guid? ChannelId { get; private set; }
    public decimal? QuotedTotal { get; private set; }
    public string? Notes { get; private set; }
    public DateOnly RecordedOn { get; private set; }

    public void SetDetails(Guid? roomTypeId, Guid? ratePlanId, Guid? guestId, string? contactName, Guid? channelId, decimal? quotedTotal, string? notes)
    {
        RoomTypeId = roomTypeId;
        RatePlanId = ratePlanId;
        GuestId = guestId;
        ContactName = Text.Clean(contactName);
        ChannelId = channelId;
        QuotedTotal = quotedTotal;
        Notes = Text.Clean(notes);
    }

    public void ReplaceGuest(Guid from, Guid to)
    {
        if (GuestId == from) GuestId = to;
    }
}

// ---------------------------------------------------------------- Channel allocations (doc 2(g))

/// <summary>Hard: rooms set aside for the channel until the release period. Soft: only a cap on what the channel sells.</summary>
public enum AllocationMode { Hard, Soft }

public class ChannelAllocation : BaseEntity, IPropertyScoped
{
    public const int DefaultReleaseDays = 7;

    private ChannelAllocation() { }

    public ChannelAllocation(Guid propertyId, Guid channelId, Guid roomTypeId, DateOnly date, int rooms, AllocationMode mode, int releaseDays)
    {
        PropertyId = propertyId;
        ChannelId = channelId;
        RoomTypeId = roomTypeId;
        Date = date;
        Set(rooms, mode, releaseDays);
    }

    public Guid PropertyId { get; private set; }
    public Guid ChannelId { get; private set; }
    public Guid RoomTypeId { get; private set; }
    public DateOnly Date { get; private set; }
    public int Rooms { get; private set; }
    public AllocationMode Mode { get; private set; }
    public int ReleaseDays { get; private set; }
    /// <summary>When the release job recorded that a hard allocation stopped setting rooms aside.</summary>
    public DateTime? ReleasedAtUtc { get; private set; }

    /// <summary>A hard allocation sets rooms aside while the business date is more than <see cref="ReleaseDays"/> before the night.</summary>
    public bool SetsAside(DateOnly businessDate) => Mode == AllocationMode.Hard && businessDate.DayNumber < Date.DayNumber - ReleaseDays;

    public void Set(int rooms, AllocationMode mode, int releaseDays)
    {
        if (rooms is < 0 or > 999) throw new DomainException("Allocated rooms must be between 0 and 999.");
        if (releaseDays is < 0 or > 365) throw new DomainException("The release period must be 0 to 365 days.");
        Rooms = rooms;
        Mode = mode;
        ReleaseDays = releaseDays;
        ReleasedAtUtc = null;
    }

    public bool MarkReleased(DateOnly businessDate, DateTime nowUtc)
    {
        if (ReleasedAtUtc is not null || Mode != AllocationMode.Hard || Rooms == 0 || SetsAside(businessDate)) return false;
        ReleasedAtUtc = nowUtc;
        return true;
    }
}

// ---------------------------------------------------------------- Technical tables (not audited; see Phase 4 plan, default 5)

/// <summary>Marks a technical row that carries no business data and is not written to the audit log.</summary>
public interface ITechnicalRecord;

/// <summary>Lock row for one room type on one night. Bookings lock these (SELECT … FOR UPDATE) before checking availability.</summary>
public class InventoryDay : ITechnicalRecord
{
    public Guid PropertyId { get; private set; }
    public Guid RoomTypeId { get; private set; }
    public DateOnly Date { get; private set; }
}

/// <summary>Per-property confirmation number counter, incremented atomically in SQL.</summary>
public class ConfirmationCounter : ITechnicalRecord
{
    public Guid PropertyId { get; private set; }
    public int LastNumber { get; private set; }
}

/// <summary>Inventory changed for a room type over a date range. The outbox job hands these to <c>IChannelInventoryPublisher</c>.</summary>
public class ChannelInventoryChange : ITechnicalRecord
{
    private ChannelInventoryChange() { }

    public ChannelInventoryChange(Guid propertyId, Guid roomTypeId, DateOnly from, DateOnly to, string cause, DateTime nowUtc)
    {
        PropertyId = propertyId;
        RoomTypeId = roomTypeId;
        From = from;
        To = to;
        Cause = cause.Length > 64 ? cause[..64] : cause;
        CreatedAtUtc = nowUtc;
    }

    public long Id { get; private set; }
    public Guid PropertyId { get; private set; }
    public Guid RoomTypeId { get; private set; }
    /// <summary>First night affected (inclusive).</summary>
    public DateOnly From { get; private set; }
    /// <summary>Last night affected (inclusive).</summary>
    public DateOnly To { get; private set; }
    public string Cause { get; private set; } = default!;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? PublishedAtUtc { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }

    public void MarkPublished(DateTime nowUtc)
    {
        PublishedAtUtc = nowUtc;
        Attempts++;
        LastError = null;
    }

    public void MarkFailed(string error)
    {
        Attempts++;
        LastError = error.Length > 500 ? error[..500] : error;
    }
}
