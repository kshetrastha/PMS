using Pms.Domain.Common;

namespace Pms.Domain.Reservations;

public enum ReservationStatus { Tentative, OnHold, Confirmed, CheckedIn, CheckedOut, Cancelled, NoShow }

/// <summary>How the booking is guaranteed. No card data is ever stored: CardOnFile is only a flag.</summary>
public enum GuaranteeType { None, Deposit, Company, TravelAgent, CardOnFile }

/// <summary>The reservation status state machine (doc 2(d)). Every allowed move is listed here; anything else is refused.</summary>
public static class ReservationStatusRules
{
    private static readonly IReadOnlyDictionary<ReservationStatus, ReservationStatus[]> Moves = new Dictionary<ReservationStatus, ReservationStatus[]>
    {
        [ReservationStatus.Tentative] = [ReservationStatus.Confirmed, ReservationStatus.Cancelled],
        [ReservationStatus.OnHold] = [ReservationStatus.Confirmed, ReservationStatus.Cancelled],
        [ReservationStatus.Confirmed] = [ReservationStatus.CheckedIn, ReservationStatus.Cancelled, ReservationStatus.NoShow],
        [ReservationStatus.CheckedIn] = [ReservationStatus.CheckedOut],
        [ReservationStatus.Cancelled] = [ReservationStatus.Confirmed],
        [ReservationStatus.CheckedOut] = [],
        // Undo of a no-show (Phase 6) puts the booking back to Confirmed.
        [ReservationStatus.NoShow] = [ReservationStatus.Confirmed],
    };

    public static IReadOnlyList<ReservationStatus> AllowedFrom(ReservationStatus from) => Moves[from];

    public static bool CanMove(ReservationStatus from, ReservationStatus to) => Moves[from].Contains(to);

    /// <summary>Statuses that hold rooms: they count as sold in availability and occupancy.</summary>
    public static bool TakesInventory(ReservationStatus status) =>
        status is ReservationStatus.Tentative or ReservationStatus.OnHold or ReservationStatus.Confirmed or ReservationStatus.CheckedIn;

    /// <summary>Statuses in which the booking itself (dates, rooms, details) can still be changed.</summary>
    public static bool IsModifiable(ReservationStatus status) =>
        status is ReservationStatus.Tentative or ReservationStatus.OnHold or ReservationStatus.Confirmed;

    public static readonly ReservationStatus[] InventoryStatuses =
        [ReservationStatus.Tentative, ReservationStatus.OnHold, ReservationStatus.Confirmed, ReservationStatus.CheckedIn];
}

public sealed class InvalidStatusTransitionException(ReservationStatus from, ReservationStatus to)
    : DomainException(
        $"A {from} reservation cannot become {to}. Allowed: {(ReservationStatusRules.AllowedFrom(from) is { Count: > 0 } a ? string.Join(", ", a) : "none")}.",
        "invalid_status_transition")
{
    public ReservationStatus From { get; } = from;
    public ReservationStatus To { get; } = to;
}

/// <summary>
/// A booking (doc 8(e)): one booker, shared dates, one or more rooms. Prices are a per-night snapshot on the rooms, so a rate
/// changed later never changes a booking. Status changes go through the methods below and are recorded in <see cref="History"/>.
/// </summary>
public class Reservation : BaseEntity, IPropertyScoped
{
    public const int MaxNights = 90;
    public const int MaxRooms = 10;
    public const int MaxDaysAhead = 730;
    public const int MaxOptionDays = 14;
    public const int MaxRequestsLength = 2000;

    private readonly List<ReservationRoom> _rooms = [];
    private readonly List<ReservationStatusChange> _history = [];

    private Reservation() { }

    public Reservation(Guid propertyId, string confirmationNumber, Guid bookerGuestId, DateOnly arrival, DateOnly departure, string currencyCode,
        DateOnly bookedOn, ReservationStatus initialStatus, DateTime? optionUntilUtc, DateTime nowUtc, string? reason = null)
    {
        if (initialStatus is not (ReservationStatus.Tentative or ReservationStatus.OnHold or ReservationStatus.Confirmed))
            throw new DomainException("A new reservation must be Tentative, OnHold or Confirmed.");
        PropertyId = propertyId;
        ConfirmationNumber = confirmationNumber;
        BookerGuestId = bookerGuestId;
        CurrencyCode = currencyCode;
        BookedOn = bookedOn;
        SetDatesInternal(arrival, departure, bookedOn);
        Status = initialStatus;
        if (initialStatus == ReservationStatus.OnHold) SetOption(optionUntilUtc, nowUtc);
        else if (optionUntilUtc is not null) throw new DomainException("Only an OnHold reservation has an option date.");
        _history.Add(new ReservationStatusChange(propertyId, Id, null, initialStatus, Text.Clean(reason) ?? "Created"));
    }

    public Guid PropertyId { get; private set; }
    public string ConfirmationNumber { get; private set; } = default!;
    public Guid BookerGuestId { get; private set; }
    public Guid? CompanyId { get; private set; }
    public Guid? SourceOfBusinessId { get; private set; }
    public Guid? ChannelId { get; private set; }
    public Guid? BusinessSegmentId { get; private set; }
    public Guid? GeographicalSegmentId { get; private set; }
    public Guid? GroupId { get; private set; }
    public DateOnly Arrival { get; private set; }
    public DateOnly Departure { get; private set; }
    public TimeOnly? Eta { get; private set; }
    public string? SpecialRequests { get; private set; }
    public GuaranteeType Guarantee { get; private set; }
    public string? ExternalReference { get; private set; }
    /// <summary>Phase 9: the card on file (gateway token) that guarantees the booking.</summary>
    public Guid? GuaranteeCardId { get; private set; }
    /// <summary>Phase 9: a channel booking accepted although the room type was full (the OTA had already sold it; default 4).</summary>
    public bool OverbookedByChannel { get; private set; }
    /// <summary>Phase 9: SHA-256 of the token the booking engine gives the guest to look up or cancel the booking.</summary>
    [Pms.Domain.Common.AuditIgnore] public string? ManageTokenHash { get; private set; }

    public void SetGuaranteeCard(Guid? cardId) => GuaranteeCardId = cardId;
    public void MarkOverbookedByChannel() => OverbookedByChannel = true;
    public void SetManageTokenHash(string hash) => ManageTokenHash = hash;
    public ReservationStatus Status { get; private set; }
    public string? StatusReason { get; private set; }
    /// <summary>OnHold only: when the option lapses and the booking is cancelled automatically.</summary>
    public DateTime? OptionUntilUtc { get; private set; }
    /// <summary>Business date the booking was made; lead time for later re-quotes counts from here.</summary>
    public DateOnly BookedOn { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    /// <summary>Set when the booking was accepted beyond availability (needs reservations.overbook).</summary>
    public string? OverbookReason { get; private set; }
    /// <summary>Set when the booking was accepted despite a restriction (needs rates.override).</summary>
    public string? RestrictionOverrideReason { get; private set; }
    /// <summary>Cancellation or no-show penalty worked out from the snapshotted terms; posted by billing (Phase 5).</summary>
    public decimal? PenaltyAmount { get; private set; }
    public Money? Penalty => PenaltyAmount is { } p ? new Money(p, CurrencyCode) : null;
    public DateTime? CancelledAtUtc { get; private set; }

    public IReadOnlyCollection<ReservationRoom> Rooms => _rooms;
    public IReadOnlyCollection<ReservationStatusChange> History => _history;

    public int Nights => Departure.DayNumber - Arrival.DayNumber;
    public IEnumerable<ReservationRoom> ActiveRooms => _rooms.Where(r => !r.IsCancelled);
    public bool TakesInventory => ReservationStatusRules.TakesInventory(Status);
    public bool IsModifiable => ReservationStatusRules.IsModifiable(Status);

    public Money Total => ActiveRooms.Select(r => r.Total).Aggregate(Money.Zero(CurrencyCode), (a, b) => a + b);

    /// <summary>Sum of the rooms' deposits, due on the earliest of their due dates.</summary>
    public (Money Amount, DateOnly? DueDate) DepositDue
    {
        get
        {
            var rooms = ActiveRooms.Where(r => r.DepositAmount is not null).ToList();
            var amount = new Money(rooms.Sum(r => r.DepositAmount!.Value), CurrencyCode);
            return (amount, rooms.Count == 0 ? null : rooms.Min(r => r.DepositDueDate));
        }
    }

    // ---------- Details ----------

    public void SetDetails(Guid bookerGuestId, Guid? companyId, Guid? sourceOfBusinessId, Guid? channelId, Guid? businessSegmentId,
        Guid? geographicalSegmentId, TimeOnly? eta, string? specialRequests, GuaranteeType guarantee, string? externalReference)
    {
        var requests = Text.Clean(specialRequests);
        if (requests?.Length > MaxRequestsLength) throw new DomainException($"Special requests can be at most {MaxRequestsLength} characters.");
        BookerGuestId = bookerGuestId;
        CompanyId = companyId;
        SourceOfBusinessId = sourceOfBusinessId;
        ChannelId = channelId;
        BusinessSegmentId = businessSegmentId;
        GeographicalSegmentId = geographicalSegmentId;
        Eta = eta;
        SpecialRequests = requests;
        Guarantee = guarantee;
        ExternalReference = Text.Clean(externalReference);
    }

    public void SetGroup(Guid? groupId) => GroupId = groupId;

    public void SetOverbookReason(string? reason) => OverbookReason = Text.Clean(reason);

    public void SetRestrictionOverrideReason(string? reason) => RestrictionOverrideReason = Text.Clean(reason);

    public void ReassignBooker(Guid from, Guid to)
    {
        if (BookerGuestId == from) BookerGuestId = to;
    }

    /// <summary>Change the stay dates (modify). The rooms' nights are replaced by the caller from a fresh quote.</summary>
    public void ChangeDates(DateOnly arrival, DateOnly departure, DateOnly businessDate)
    {
        EnsureModifiable();
        SetDatesInternal(arrival, departure, businessDate);
    }

    private void SetDatesInternal(DateOnly arrival, DateOnly departure, DateOnly businessDate)
    {
        if (departure <= arrival) throw new DomainException("Departure must be after arrival.");
        if (departure.DayNumber - arrival.DayNumber > MaxNights) throw new DomainException($"A stay can be at most {MaxNights} nights.");
        if (arrival < businessDate) throw new DomainException("Arrival cannot be before the current business date.");
        if (arrival.DayNumber - businessDate.DayNumber > MaxDaysAhead) throw new DomainException("Arrival can be at most two years ahead.");
        Arrival = arrival;
        Departure = departure;
    }

    private void SetOption(DateTime? optionUntilUtc, DateTime nowUtc)
    {
        if (optionUntilUtc is not { } until) throw new DomainException("An OnHold reservation needs an option date.");
        if (until <= nowUtc) throw new DomainException("The option date must be in the future.");
        if (until > nowUtc.AddDays(MaxOptionDays)) throw new DomainException($"The option can run for at most {MaxOptionDays} days.");
        OptionUntilUtc = until;
    }

    public void ExtendOption(DateTime optionUntilUtc, DateTime nowUtc)
    {
        if (Status != ReservationStatus.OnHold) throw new DomainException("Only an OnHold reservation has an option date.");
        SetOption(optionUntilUtc, nowUtc);
    }

    // ---------- Rooms ----------

    public ReservationRoom AddRoom(Guid roomTypeId, Guid ratePlanId, int adults, int children)
    {
        EnsureModifiable();
        if (ActiveRooms.Count() >= MaxRooms) throw new DomainException($"A reservation can hold at most {MaxRooms} rooms.");
        var room = new ReservationRoom(PropertyId, Id, _rooms.Count + 1, CurrencyCode, roomTypeId, ratePlanId, adults, children);
        _rooms.Add(room);
        return room;
    }

    /// <summary>Takes one room out of a booking that keeps other rooms. Returns the penalty for that room (Confirmed only).</summary>
    public Money CancelRoom(Guid roomId, DateTime nowUtc)
    {
        EnsureModifiable();
        var room = _rooms.SingleOrDefault(r => r.Id == roomId && !r.IsCancelled) ?? throw new DomainException("That room is not on this reservation.");
        if (ActiveRooms.Count() == 1) throw new DomainException("A reservation needs at least one room. Cancel the reservation instead.");
        var penalty = Status == ReservationStatus.Confirmed ? room.CancellationPenaltyAt(nowUtc) : Money.Zero(CurrencyCode);
        room.Cancel(nowUtc, penalty);
        return penalty;
    }

    private void EnsureModifiable()
    {
        if (!IsModifiable) throw new DomainException($"A {Status} reservation cannot be changed.", "reservation_not_modifiable");
    }

    // ---------- Status transitions ----------

    public void Confirm(string? reason)
    {
        Move(ReservationStatus.Confirmed, reason ?? "Confirmed");
        OptionUntilUtc = null;
    }

    /// <summary>Cancels the booking. Confirmed bookings pay the snapshotted penalty once the free-cancellation time has passed.</summary>
    public Money Cancel(string reason, DateTime nowUtc, DateOnly businessDate)
    {
        RequireReason(reason);
        if (Status == ReservationStatus.Confirmed && businessDate > Arrival)
            throw new DomainException("A booking cannot be cancelled after its arrival date. Mark it as a no-show instead.");
        var penalty = Status == ReservationStatus.Confirmed
            ? ActiveRooms.Select(r => r.CancellationPenaltyAt(nowUtc)).Aggregate(Money.Zero(CurrencyCode), (a, b) => a + b)
            : Money.Zero(CurrencyCode);
        Move(ReservationStatus.Cancelled, reason);
        PenaltyAmount = penalty.Amount;
        CancelledAtUtc = nowUtc;
        OptionUntilUtc = null;
        return penalty;
    }

    /// <summary>The option on an OnHold booking lapsed (run by the option-expiry job as System).</summary>
    public bool ExpireOption(DateTime nowUtc)
    {
        if (Status != ReservationStatus.OnHold || OptionUntilUtc is not { } until || until > nowUtc) return false;
        Move(ReservationStatus.Cancelled, "Option expired");
        PenaltyAmount = 0m;
        CancelledAtUtc = nowUtc;
        OptionUntilUtc = null;
        return true;
    }

    /// <param name="chargePenalty">False for a non-guaranteed booking marked by the no-show job (Phase 6): no penalty is due.</param>
    public Money MarkNoShow(string reason, DateOnly businessDate, bool chargePenalty = true)
    {
        RequireReason(reason);
        if (Status == ReservationStatus.Confirmed && businessDate < Arrival)
            throw new DomainException("A booking can be marked as a no-show only on or after its arrival date.");
        Move(ReservationStatus.NoShow, reason);
        var penalty = new Money(chargePenalty ? ActiveRooms.Sum(r => r.NoShowPenalty ?? 0m) : 0m, CurrencyCode);
        PenaltyAmount = penalty.Amount;
        return penalty;
    }

    /// <summary>Brings a cancelled booking back before arrival. The caller re-checks inventory under the locks; stored prices are kept.</summary>
    public void Reinstate(string reason, DateOnly businessDate)
    {
        RequireReason(reason);
        if (Status == ReservationStatus.Cancelled && businessDate > Arrival)
            throw new DomainException("A cancelled booking can be reinstated only up to its arrival date.");
        Move(ReservationStatus.Confirmed, reason);
        PenaltyAmount = null;
        CancelledAtUtc = null;
    }

    /// <summary>
    /// Puts a physical room on a room line. A minimal hook for Phase 5 tests and demo data; Phase 6 adds the assignment rules (type, status,
    /// conflicts) and its endpoint.
    /// </summary>
    public void AssignRoom(Guid reservationRoomId, Guid? roomId)
    {
        if (Status == ReservationStatus.CheckedIn)
            throw new DomainException("The guest is in house: moving rooms comes with mid-stay changes.", "room_move_not_supported");
        if (Status != ReservationStatus.Confirmed) throw new DomainException($"A {Status} reservation cannot get a room.");
        Line(reservationRoomId).SetAssignedRoom(roomId);
    }

    /// <summary>Moves a line to another room type (upgrade or downgrade); prices stay as booked. The caller moves inventory.</summary>
    public void ChangeLineRoomType(Guid reservationRoomId, Guid roomTypeId, string reason)
    {
        RequireReason(reason);
        if (Status != ReservationStatus.Confirmed) throw new DomainException($"A {Status} reservation cannot change room type here.");
        Line(reservationRoomId).ChangeRoomType(roomTypeId, reason.Trim());
    }


    // ---------- Mid-stay changes (Phase 7) ----------

    /// <summary>
    /// Moves an in-house line to another room (doc 3(c)-1). For another type, only nights from <paramref name="fromDate"/> change type; earlier
    /// nights keep theirs for history and statistics. The caller checks the room, availability and moves inventory.
    /// </summary>
    public void MoveRoom(Guid reservationRoomId, Guid roomId, Guid roomTypeId, DateOnly fromDate, string reason)
    {
        RequireReason(reason);
        if (Status != ReservationStatus.CheckedIn) throw new DomainException("Only an in-house stay can move rooms.", "invalid_status_transition");
        var line = Line(reservationRoomId);
        if (line.AssignedRoomId == roomId) throw new DomainException("The guest is already in that room.", "same_room");
        line.MoveTo(roomId, roomTypeId, fromDate, reason.Trim());
    }

    /// <summary>Extends an in-house stay (doc 3(c)-3). The caller appends the new nights to every line and moves inventory.</summary>
    public void Extend(DateOnly newDeparture)
    {
        if (Status != ReservationStatus.CheckedIn) throw new DomainException("Only an in-house stay can be extended here; use Modify before arrival.",
            "invalid_status_transition");
        Housekeeping.StayChangeRules.CheckExtension(Departure, newDeparture);
        if (newDeparture.DayNumber - Arrival.DayNumber > MaxNights) throw new DomainException($"A stay can be at most {MaxNights} nights.");
        Departure = newDeparture;
    }

    /// <summary>
    /// Moves an in-house departure earlier (Stay View). The caller checks that no dropped night is posted. A departure of today means the guest
    /// is due out now; check-out itself is a separate step.
    /// </summary>
    public void Shorten(DateOnly newDeparture, DateOnly businessDate)
    {
        if (Status != ReservationStatus.CheckedIn) throw new DomainException("Only an in-house stay can be shortened here; use Modify before arrival.",
            "invalid_status_transition");
        if (newDeparture >= Departure) throw new DomainException($"The new departure must be before the current departure ({Departure:yyyy-MM-dd}).", "invalid_range");
        if (newDeparture < businessDate) throw new DomainException($"The departure cannot be before the business date ({businessDate:yyyy-MM-dd}).", "invalid_range");
        if (newDeparture <= Arrival) throw new DomainException("A stay keeps at least one night. Check the guest out instead.", "invalid_range");
        Departure = newDeparture;
        foreach (var room in ActiveRooms)
        {
            room.DropNightsFrom(newDeparture);
            room.SetLateCheckOut(null);
        }
    }

    /// <summary>Gives a range of nights new prices from another rate plan (split-rate stay, doc 3(c)-4).</summary>
    public void RepriceNights(Guid reservationRoomId, IReadOnlyList<ReservationNight> nights)
    {
        if (Status is not (ReservationStatus.Tentative or ReservationStatus.OnHold or ReservationStatus.Confirmed or ReservationStatus.CheckedIn))
            throw new DomainException($"A {Status} reservation cannot be repriced.", "invalid_status_transition");
        Line(reservationRoomId).Reprice(nights);
    }

    public ReservationRoom Line(Guid reservationRoomId) =>
        _rooms.SingleOrDefault(r => r.Id == reservationRoomId && !r.IsCancelled) ?? throw new DomainException("Room line not found.");

    /// <summary>Puts a no-show back to Confirmed (Phase 6 undo). Only while the stay has nights left.</summary>
    public void UndoNoShow(string reason, DateOnly businessDate)
    {
        RequireReason(reason);
        if (Status == ReservationStatus.NoShow && businessDate >= Departure)
            throw new DomainException("The stay has ended: a no-show can be undone only before the departure date.");
        Move(ReservationStatus.Confirmed, reason);
        PenaltyAmount = null;
    }

    /// <summary>Guards for check-in; the action itself comes with room assignment in Phase 6.</summary>
    public void CheckIn(DateOnly businessDate)
    {
        if (Status == ReservationStatus.Confirmed && businessDate != Arrival)
            throw new DomainException("Check-in is possible on the arrival date only.");
        if (Status == ReservationStatus.Confirmed && ActiveRooms.Any(r => r.AssignedRoomId is null))
            throw new DomainException("Assign a room to every room line before check-in.");
        Move(ReservationStatus.CheckedIn, "Checked in");
    }

    public void CheckOut(DateOnly businessDate)
    {
        if (Status == ReservationStatus.CheckedIn && businessDate < Arrival)
            throw new DomainException("Check-out cannot be before the arrival date.");
        Move(ReservationStatus.CheckedOut, "Checked out");
    }

    private void Move(ReservationStatus to, string reason)
    {
        if (!ReservationStatusRules.CanMove(Status, to)) throw new InvalidStatusTransitionException(Status, to);
        _history.Add(new ReservationStatusChange(PropertyId, Id, Status, to, reason.Trim()));
        Status = to;
        StatusReason = reason.Trim();
    }

    private static void RequireReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("A reason is required.");
        if (reason.Trim().Length > ReservationStatusChange.MaxReasonLength)
            throw new DomainException($"The reason can be at most {ReservationStatusChange.MaxReasonLength} characters.");
    }
}

/// <summary>Insert-only timeline of status changes (who and when come from the audit columns).</summary>
public class ReservationStatusChange : BaseEntity, IPropertyScoped
{
    public const int MaxReasonLength = 500;

    private ReservationStatusChange() { }

    internal ReservationStatusChange(Guid propertyId, Guid reservationId, ReservationStatus? from, ReservationStatus to, string reason)
    {
        PropertyId = propertyId;
        ReservationId = reservationId;
        FromStatus = from;
        ToStatus = to;
        Reason = reason.Length > MaxReasonLength ? reason[..MaxReasonLength] : reason;
    }

    public Guid PropertyId { get; private set; }
    public Guid ReservationId { get; private set; }
    public ReservationStatus? FromStatus { get; private set; }
    public ReservationStatus ToStatus { get; private set; }
    public string Reason { get; private set; } = default!;
}

/// <summary>One room of a reservation. Cancelling one room of several keeps the row (rooms are never deleted).</summary>
public class ReservationRoom : BaseEntity, IPropertyScoped
{
    public const int MaxGuestsPerRoom = 6;

    private readonly List<ReservationNight> _nights = [];
    private readonly List<ReservationRoomGuest> _guests = [];

    private ReservationRoom() { }

    internal ReservationRoom(Guid propertyId, Guid reservationId, int lineNumber, string currencyCode, Guid roomTypeId, Guid ratePlanId, int adults, int children)
    {
        PropertyId = propertyId;
        ReservationId = reservationId;
        LineNumber = lineNumber;
        CurrencyCode = currencyCode;
        Total = Money.Zero(currencyCode);
        Configure(roomTypeId, ratePlanId, adults, children);
    }

    public Guid PropertyId { get; private set; }
    public Guid ReservationId { get; private set; }
    public int LineNumber { get; private set; }
    public Guid RoomTypeId { get; private set; }
    public Guid RatePlanId { get; private set; }
    /// <summary>Set by room assignment (Phase 6).</summary>
    public Guid? AssignedRoomId { get; private set; }
    /// <summary>First night in <see cref="AssignedRoomId"/> after a mid-stay move; null when the guest has the room from arrival.</summary>
    public DateOnly? AssignedRoomFrom { get; private set; }
    public int Adults { get; private set; }
    public int Children { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public Money Total { get; private set; } = default!;

    // Snapshotted terms from the quote at booking time (amounts in the reservation's currency).
    public string? DepositPolicyName { get; private set; }
    public decimal? DepositAmount { get; private set; }
    public DateOnly? DepositDueDate { get; private set; }
    public string? CancellationPolicyName { get; private set; }
    public DateTime? FreeCancellationUntilUtc { get; private set; }
    public decimal? CancellationPenalty { get; private set; }
    public decimal? NoShowPenalty { get; private set; }

    public bool IsCancelled { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public decimal? CancelledPenalty { get; private set; }

    public IReadOnlyCollection<ReservationNight> Nights => _nights;
    public IReadOnlyCollection<ReservationRoomGuest> Guests => _guests;

    public bool SameConfiguration(Guid roomTypeId, Guid ratePlanId, int adults, int children) =>
        RoomTypeId == roomTypeId && RatePlanId == ratePlanId && Adults == adults && Children == children;

    public void Configure(Guid roomTypeId, Guid ratePlanId, int adults, int children)
    {
        if (adults < 1) throw new DomainException("A room needs at least one adult.");
        if (children < 0) throw new DomainException("Children cannot be negative.");
        if (adults + children > 20) throw new DomainException("Too many guests for one room.");
        RoomTypeId = roomTypeId;
        RatePlanId = ratePlanId;
        Adults = adults;
        Children = children;
    }

    /// <summary>
    /// Sets the stay's nights. A night already stored keeps its price when <paramref name="keep"/> says so (unchanged configuration);
    /// otherwise it takes the new price. Nights no longer in the stay are removed (child rows, audited as Delete).
    /// </summary>
    public void SetNights(IReadOnlyList<ReservationNight> nights, Func<ReservationNight, bool> keep)
    {
        var dates = nights.Select(n => n.Date).ToHashSet();
        if (dates.Count != nights.Count) throw new DomainException("A night appears twice.");
        if (nights.Any(n => n.Total.CurrencyCode != CurrencyCode)) throw new DomainException("All nights must be in the reservation's currency.");
        _nights.RemoveAll(n => !dates.Contains(n.Date));
        foreach (var n in nights)
        {
            var existing = _nights.SingleOrDefault(x => x.Date == n.Date);
            if (existing is null)
            {
                n.AttachTo(this);
                _nights.Add(n);
            }
            else if (!keep(existing)) existing.CopyPrice(n, RatePlanId);
        }
        foreach (var n in _nights) n.SetRoomType(RoomTypeId);
        Recalculate();
    }

    /// <summary>Puts a hand-set price on one night (the caller checks rates.override and the reason).</summary>
    public void OverrideNight(ReservationNight replacement)
    {
        var existing = _nights.SingleOrDefault(n => n.Date == replacement.Date) ?? throw new DomainException("That night is not part of this room's stay.");
        if (replacement.Total.CurrencyCode != CurrencyCode) throw new DomainException("The price must be in the reservation's currency.");
        existing.CopyPrice(replacement, existing.RatePlanId);
        Recalculate();
    }

    public void SetTerms(string? depositPolicy, decimal? deposit, DateOnly? depositDue, string? cancellationPolicy, DateTime? freeUntilUtc,
        decimal? cancellationPenalty, decimal? noShowPenalty)
    {
        DepositPolicyName = depositPolicy;
        DepositAmount = deposit is > 0 ? deposit : null;
        DepositDueDate = DepositAmount is null ? null : depositDue;
        CancellationPolicyName = cancellationPolicy;
        FreeCancellationUntilUtc = freeUntilUtc;
        CancellationPenalty = cancellationPenalty;
        NoShowPenalty = noShowPenalty;
    }

    public void SetGuests(IReadOnlyList<Guid> guestIds)
    {
        if (guestIds.Count > MaxGuestsPerRoom) throw new DomainException($"At most {MaxGuestsPerRoom} named guests per room.");
        if (guestIds.Distinct().Count() != guestIds.Count) throw new DomainException("A guest is listed twice in one room.");
        _guests.RemoveAll(g => !guestIds.Contains(g.GuestId));
        for (var i = 0; i < guestIds.Count; i++)
        {
            var existing = _guests.SingleOrDefault(g => g.GuestId == guestIds[i]);
            if (existing is null) _guests.Add(new ReservationRoomGuest(PropertyId, Id, guestIds[i], i == 0));
            else existing.SetPrimary(i == 0);
        }
    }

    public int ReplaceGuest(Guid from, Guid to)
    {
        var row = _guests.SingleOrDefault(g => g.GuestId == from);
        if (row is null) return 0;
        var primary = row.IsPrimary;
        _guests.Remove(row);
        var survivor = _guests.SingleOrDefault(g => g.GuestId == to);
        if (survivor is null) _guests.Add(new ReservationRoomGuest(PropertyId, Id, to, primary));
        else if (primary) survivor.SetPrimary(true);
        return 1;
    }

    /// <summary>The penalty for cancelling now: nothing until the free-cancellation time, then the snapshotted amount.</summary>
    public Money CancellationPenaltyAt(DateTime nowUtc) =>
        new(FreeCancellationUntilUtc is { } free && nowUtc > free ? CancellationPenalty ?? 0m : 0m, CurrencyCode);

    internal void SetAssignedRoom(Guid? roomId)
    {
        AssignedRoomId = roomId;
        AssignedRoomFrom = null;
    }

    /// <summary>The booked room type before an upgrade (Phase 6); null when never changed at the desk.</summary>
    public Guid? OriginalRoomTypeId { get; private set; }
    public string? UpgradeReason { get; private set; }
    /// <summary>Room attributes the guest asked for (high floor, quiet …), used by the room suggestions.</summary>
    public List<Guid> RequestedAttributeIds { get; private set; } = [];

    public void SetRequestedAttributes(IEnumerable<Guid> attributeIds) => RequestedAttributeIds = attributeIds.Distinct().ToList();

    internal void ChangeRoomType(Guid roomTypeId, string reason)
    {
        if (roomTypeId == RoomTypeId) return;
        OriginalRoomTypeId ??= RoomTypeId;
        UpgradeReason = reason.Length > 500 ? reason[..500] : reason;
        RoomTypeId = roomTypeId;
        foreach (var n in _nights) n.SetRoomType(roomTypeId);
        if (OriginalRoomTypeId == roomTypeId)
        {
            OriginalRoomTypeId = null;
            UpgradeReason = null;
        }
    }

    /// <summary>Agreed late check-out time on the departure date (Phase 7); the fee is posted when it is agreed.</summary>
    public TimeOnly? LateCheckOutUntil { get; private set; }

    public void SetLateCheckOut(TimeOnly? until) => LateCheckOutUntil = until;

    internal void MoveTo(Guid roomId, Guid roomTypeId, DateOnly fromDate, string reason)
    {
        AssignedRoomId = roomId;
        AssignedRoomFrom = fromDate;
        if (roomTypeId == RoomTypeId) return;
        OriginalRoomTypeId ??= RoomTypeId;
        UpgradeReason = reason.Length > 500 ? reason[..500] : reason;
        RoomTypeId = roomTypeId;
        foreach (var n in _nights.Where(n => n.Date >= fromDate)) n.SetRoomType(roomTypeId);
        if (OriginalRoomTypeId == roomTypeId)
        {
            OriginalRoomTypeId = null;
            UpgradeReason = null;
        }
    }

    /// <summary>Adds nights after the current last night (extension); existing nights are untouched.</summary>
    public void AppendNights(IReadOnlyList<ReservationNight> nights)
    {
        var last = _nights.Count == 0 ? (DateOnly?)null : _nights.Max(n => n.Date);
        foreach (var n in nights.OrderBy(n => n.Date))
        {
            if (last is { } l && n.Date <= l) throw new DomainException("Extension nights must come after the current stay.");
            if (n.Total.CurrencyCode != CurrencyCode) throw new DomainException("All nights must be in the reservation's currency.");
            n.AttachTo(this);
            _nights.Add(n);
            last = n.Date;
        }
        Recalculate();
    }

    internal void DropNightsFrom(DateOnly date)
    {
        _nights.RemoveAll(n => n.Date >= date);
        Recalculate();
    }

    /// <summary>Replaces the price snapshot (and rate plan) of existing nights; room types are untouched.</summary>
    internal void Reprice(IReadOnlyList<ReservationNight> nights)
    {
        foreach (var n in nights)
        {
            var existing = _nights.SingleOrDefault(x => x.Date == n.Date) ?? throw new DomainException($"{n.Date:yyyy-MM-dd} is not part of this room's stay.");
            if (n.Total.CurrencyCode != CurrencyCode) throw new DomainException("All nights must be in the reservation's currency.");
            existing.CopyPrice(n, RatePlanId);
        }
        Recalculate();
    }

    internal void Cancel(DateTime nowUtc, Money penalty)
    {
        IsCancelled = true;
        CancelledAtUtc = nowUtc;
        CancelledPenalty = penalty.Amount;
    }

    private void Recalculate() => Total = new Money(_nights.Sum(n => n.Total.Amount), CurrencyCode);
}

/// <summary>
/// The price snapshot for one night of one room, taken from the rate quote when booked (or re-quoted on modify).
/// A child row keyed by (room, date); replaced when the stay changes, so it is not a soft-deletable entity.
/// </summary>
public class ReservationNight : IPropertyScoped
{
    private ReservationNight() { }

    public ReservationNight(Guid propertyId, DateOnly date, Money price, Money roomRevenue, Money taxes, Money total, string breakdownJson,
        string? manualPriceReason = null)
    {
        PropertyId = propertyId;
        Date = date;
        Price = price;
        RoomRevenue = roomRevenue;
        Taxes = taxes;
        Total = total;
        BreakdownJson = breakdownJson;
        ManualPriceReason = Text.Clean(manualPriceReason);
    }

    public Guid PropertyId { get; private set; }
    public Guid ReservationRoomId { get; private set; }
    /// <summary>Copied from the room so availability can count nights by type without a join.</summary>
    public Guid RoomTypeId { get; private set; }
    public DateOnly Date { get; private set; }
    public Money Price { get; private set; } = default!;
    public Money RoomRevenue { get; private set; } = default!;
    public Money Taxes { get; private set; } = default!;
    public Money Total { get; private set; } = default!;
    /// <summary>The quote's night breakdown (components, taxes, adjustments) as JSON, for folios and the detail page.</summary>
    [AuditIgnore]
    public string BreakdownJson { get; private set; } = "{}";
    /// <summary>Set when someone with rates.override changed this night's price by hand.</summary>
    public string? ManualPriceReason { get; private set; }

    /// <summary>The rate plan this night is priced on (Phase 7 split-rate stays). Starts as the line's plan.</summary>
    public Guid RatePlanId { get; private set; }

    /// <summary>Prices this night on another plan than the line's (split rate); set before the night is attached or repriced.</summary>
    public ReservationNight OnPlan(Guid ratePlanId)
    {
        RatePlanId = ratePlanId;
        return this;
    }

    internal void AttachTo(ReservationRoom room)
    {
        ReservationRoomId = room.Id;
        RoomTypeId = room.RoomTypeId;
        if (RatePlanId == Guid.Empty) RatePlanId = room.RatePlanId;
    }

    internal void SetRoomType(Guid roomTypeId) => RoomTypeId = roomTypeId;

    internal void CopyPrice(ReservationNight from, Guid fallbackPlanId)
    {
        Price = from.Price;
        RoomRevenue = from.RoomRevenue;
        Taxes = from.Taxes;
        Total = from.Total;
        BreakdownJson = from.BreakdownJson;
        ManualPriceReason = from.ManualPriceReason;
        RatePlanId = from.RatePlanId != Guid.Empty ? from.RatePlanId : fallbackPlanId;
    }
}

/// <summary>A guest staying in a reservation room (link row). The first is the primary guest.</summary>
public class ReservationRoomGuest : IPropertyScoped
{
    private ReservationRoomGuest() { }

    internal ReservationRoomGuest(Guid propertyId, Guid reservationRoomId, Guid guestId, bool isPrimary)
    {
        PropertyId = propertyId;
        ReservationRoomId = reservationRoomId;
        GuestId = guestId;
        IsPrimary = isPrimary;
    }

    public Guid PropertyId { get; private set; }
    public Guid ReservationRoomId { get; private set; }
    public Guid GuestId { get; private set; }
    public bool IsPrimary { get; private set; }

    internal void SetPrimary(bool primary) => IsPrimary = primary;
}
