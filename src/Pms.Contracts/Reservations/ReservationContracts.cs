using System.Text.Json.Serialization;
using Pms.Contracts.Common;
using Pms.Contracts.Rates;

namespace Pms.Contracts.Reservations;

// Reservations and inventory (doc 2(a)–(d), 2(g), 8(e), 8(f)). Wire enums mirror the domain values.

[JsonConverter(typeof(JsonStringEnumConverter<ReservationStatus>))]
public enum ReservationStatus { Tentative, OnHold, Confirmed, CheckedIn, CheckedOut, Cancelled, NoShow }

[JsonConverter(typeof(JsonStringEnumConverter<GuaranteeType>))]
public enum GuaranteeType { None, Deposit, Company, TravelAgent, CardOnFile }

[JsonConverter(typeof(JsonStringEnumConverter<GroupStatus>))]
public enum GroupStatus { Active, Released, Cancelled }

[JsonConverter(typeof(JsonStringEnumConverter<HoldStatus>))]
public enum HoldStatus { Active, Released, Expired, Converted }

[JsonConverter(typeof(JsonStringEnumConverter<WaitlistStatus>))]
public enum WaitlistStatus { Waiting, Available, Booked, Expired, Cancelled }

[JsonConverter(typeof(JsonStringEnumConverter<LostDemandKind>))]
public enum LostDemandKind { Denial, Regret }

[JsonConverter(typeof(JsonStringEnumConverter<LostDemandReason>))]
public enum LostDemandReason { NoAvailability, Restriction, Price, Dates, RoomType, Location, Other }

[JsonConverter(typeof(JsonStringEnumConverter<AllocationMode>))]
public enum AllocationMode { Hard, Soft }

/// <summary>Error codes the reservation endpoints return in ProblemDetails.errorCode.</summary>
public static class ReservationErrorCodes
{
    /// <summary>409: not enough rooms on at least one night.</summary>
    public const string NoAvailability = "no_availability";
    /// <summary>422: a rate restriction (min/max stay, CTA, CTD, stop sell) blocks the stay.</summary>
    public const string RestrictionViolated = "restriction_violated";
    /// <summary>409: the price differs from the expected total the caller confirmed.</summary>
    public const string PriceChanged = "price_changed";
    /// <summary>422: the status change is not allowed from the current status.</summary>
    public const string InvalidStatusTransition = "invalid_status_transition";
    public const string NotModifiable = "reservation_not_modifiable";
}

// ---------- Availability ----------

public sealed class AvailabilityQuery
{
    public DateOnly From { get; set; }
    /// <summary>Last night shown (inclusive). At most 62 nights from <see cref="From"/>.</summary>
    public DateOnly To { get; set; }
    public Guid? RoomTypeId { get; set; }
    public Guid? ChannelId { get; set; }
    public Guid? GroupId { get; set; }
}

/// <param name="Sellable">What the given channel or group may sell (equals Available when neither is given). Negative = overbooked.</param>
public sealed record AvailabilityDayDto(DateOnly Date, int OutOfOrder, int Sold, int Held, int Blocked, int Allocated, int Available, int Sellable,
    decimal OccupancyPercent);

public sealed record AvailabilityRoomTypeDto(Guid RoomTypeId, string Code, string Name, int Physical, IReadOnlyList<AvailabilityDayDto> Days);

public sealed record AvailabilityResponse(DateOnly From, DateOnly To, DateOnly BusinessDate, IReadOnlyList<AvailabilityRoomTypeDto> RoomTypes,
    IReadOnlyDictionary<DateOnly, decimal> Occupancy);

public sealed record AvailabilitySearchRequest(DateOnly Arrival, DateOnly Departure, int Adults = 1, int Children = 0, int Rooms = 1,
    Guid? ChannelId = null, Guid? GroupId = null, string? Nationality = null);

public sealed record RateOptionDto(Guid RatePlanId, string RatePlanCode, string RatePlanName, string CurrencyCode, decimal Total, decimal AveragePerNight,
    bool Sellable, IReadOnlyList<string> Violations, QuoteDepositDto? Deposit, QuoteCancellationDto? Cancellation);

/// <param name="Available">Fewest rooms sellable on any night of the stay.</param>
/// <param name="FitsOccupancy">False when the room type cannot take the requested adults and children.</param>
public sealed record AvailabilityOptionDto(Guid RoomTypeId, string RoomTypeCode, string RoomTypeName, int MaxOccupancy, bool FitsOccupancy, int Available,
    IReadOnlyList<RateOptionDto> Rates);

public sealed record AvailabilitySearchResponse(DateOnly Arrival, DateOnly Departure, int Nights, int Rooms, IReadOnlyList<AvailabilityOptionDto> Options);

// ---------- Reservations ----------

public sealed class ReservationListQuery : ListQuery
{
    public ReservationStatus? Status { get; set; }
    public DateOnly? ArrivalFrom { get; set; }
    public DateOnly? ArrivalTo { get; set; }
    public DateOnly? DepartureFrom { get; set; }
    public DateOnly? DepartureTo { get; set; }
    public DateOnly? BookedFrom { get; set; }
    public DateOnly? BookedTo { get; set; }
    public Guid? SourceOfBusinessId { get; set; }
    public Guid? BusinessSegmentId { get; set; }
    public Guid? ChannelId { get; set; }
    public Guid? GroupId { get; set; }
    public Guid? GuestId { get; set; }
}

public sealed record ReservationListItem(Guid Id, string ConfirmationNumber, Guid BookerGuestId, string BookerName, DateOnly Arrival, DateOnly Departure,
    int Nights, int Rooms, string RoomTypes, ReservationStatus Status, string? Source, string? Segment, string? Channel, string? GroupCode,
    decimal Total, string CurrencyCode, DateOnly BookedOn);

/// <summary>A night price set by hand (needs rates.override and a reason).</summary>
public sealed record NightPriceRequest(DateOnly Date, decimal Price);

/// <param name="Id">Existing room line when modifying; null adds a room.</param>
/// <param name="GuestIds">Guests staying in the room; the first is the primary guest. Empty: the booker.</param>
public sealed record ReservationRoomRequest(Guid? Id, Guid RoomTypeId, Guid RatePlanId, int Adults = 1, int Children = 0,
    IReadOnlyList<Guid>? GuestIds = null, IReadOnlyList<NightPriceRequest>? NightPrices = null);

public class ReservationDetailsRequest
{
    public Guid BookerGuestId { get; set; }
    public DateOnly Arrival { get; set; }
    public DateOnly Departure { get; set; }
    public List<ReservationRoomRequest> Rooms { get; set; } = [];
    public Guid? CompanyId { get; set; }
    public Guid? SourceOfBusinessId { get; set; }
    public Guid? ChannelId { get; set; }
    public Guid? BusinessSegmentId { get; set; }
    /// <summary>Null: taken from the booker's nationality via the geographic segments.</summary>
    public Guid? GeographicalSegmentId { get; set; }
    public TimeOnly? Eta { get; set; }
    public string? SpecialRequests { get; set; }
    public GuaranteeType Guarantee { get; set; }
    public string? ExternalReference { get; set; }
    /// <summary>Two-letter country code for tax exemptions; null uses the booker's nationality.</summary>
    public string? Nationality { get; set; }
    /// <summary>Accept the booking beyond availability (needs reservations.overbook).</summary>
    public string? OverbookReason { get; set; }
    /// <summary>Accept the booking despite a rate restriction (needs rates.override).</summary>
    public string? RestrictionOverrideReason { get; set; }
    /// <summary>Reason for a night price set by hand (needs rates.override).</summary>
    public string? PriceOverrideReason { get; set; }
    /// <summary>The total the caller showed the guest. If the new quote differs, the call fails with 409 price_changed.</summary>
    public decimal? ExpectedTotal { get; set; }
}

public sealed class CreateReservationRequest : ReservationDetailsRequest
{
    /// <summary>Tentative, OnHold (needs OptionUntilUtc) or Confirmed (default).</summary>
    public ReservationStatus Status { get; set; } = ReservationStatus.Confirmed;
    public DateTime? OptionUntilUtc { get; set; }
    public Guid? GroupId { get; set; }
    /// <summary>Convert this hold: its rooms are released as the booking takes them.</summary>
    public Guid? HoldId { get; set; }
    /// <summary>Mark this waitlist entry as booked.</summary>
    public Guid? WaitlistEntryId { get; set; }
}

public sealed class UpdateReservationRequest : ReservationDetailsRequest
{
    /// <summary>Required when dates, rooms or prices change.</summary>
    public string? Reason { get; set; }
    public uint Version { get; set; }
}

public sealed record CreateReservationResponse(Guid Id, string ConfirmationNumber, ReservationStatus Status, decimal Total, string CurrencyCode);

public sealed record ReasonRequest(string Reason);

public sealed record ConfirmReservationRequest(string? Reason = null);

public sealed record ReservationNightDto(DateOnly Date, decimal Price, decimal RoomRevenue, decimal Taxes, decimal Total, string? ManualPriceReason);

public sealed record ReservationRoomGuestDto(Guid GuestId, string Name, bool IsPrimary);

public sealed record ReservationRoomDto(Guid Id, int LineNumber, Guid RoomTypeId, string RoomTypeCode, string RoomTypeName, Guid RatePlanId, string RatePlanCode,
    Guid? AssignedRoomId, string? AssignedRoomNumber, int Adults, int Children, decimal Total, bool IsCancelled, decimal? CancelledPenalty,
    string? DepositPolicyName, decimal? DepositAmount, DateOnly? DepositDueDate,
    string? CancellationPolicyName, DateTime? FreeCancellationUntilUtc, decimal? CancellationPenalty, decimal? NoShowPenalty,
    IReadOnlyList<ReservationRoomGuestDto> Guests, IReadOnlyList<ReservationNightDto> Nights);

public sealed record ReservationHistoryItem(DateTime AtUtc, ReservationStatus? From, ReservationStatus To, string Reason, string? By);

public sealed record ReservationResponse(
    Guid Id, string ConfirmationNumber, ReservationStatus Status, string? StatusReason, DateTime? OptionUntilUtc,
    Guid BookerGuestId, string BookerName, Guid? CompanyId, string? CompanyName,
    Guid? SourceOfBusinessId, string? Source, Guid? ChannelId, string? Channel, Guid? BusinessSegmentId, string? BusinessSegment,
    Guid? GeographicalSegmentId, string? GeographicalSegment, Guid? GroupId, string? GroupCode,
    DateOnly Arrival, DateOnly Departure, int Nights, TimeOnly? Eta, string? SpecialRequests, GuaranteeType Guarantee, string? ExternalReference,
    DateOnly BookedOn, string CurrencyCode, decimal Total, decimal DepositDue, DateOnly? DepositDueDate, decimal? Penalty,
    string? OverbookReason, string? RestrictionOverrideReason, DateTime CreatedAtUtc,
    IReadOnlyList<ReservationRoomDto> Rooms, IReadOnlyList<ReservationHistoryItem> History,
    IReadOnlyList<ReservationStatus> AllowedTransitions, bool IsModifiable, uint Version);

public sealed record RoomPenaltyDto(Guid ReservationRoomId, int LineNumber, string RoomTypeCode, decimal Penalty, DateTime? FreeUntilUtc);

/// <param name="IsFree">True when cancelling now costs nothing.</param>
public sealed record CancellationQuoteResponse(ReservationStatus Status, decimal Penalty, string CurrencyCode, bool IsFree, bool CanCancel, string? Reason,
    IReadOnlyList<RoomPenaltyDto> Rooms);

// ---------- Groups ----------

public sealed class GroupListQuery : ListQuery
{
    public GroupStatus? Status { get; set; }
    public DateOnly? ArrivalFrom { get; set; }
    public DateOnly? ArrivalTo { get; set; }
}

/// <param name="CutOffDate">Null: 21 days before arrival (or the business date if that is later).</param>
public sealed record GroupRequest(string Code, string Name, DateOnly Arrival, DateOnly Departure, DateOnly? CutOffDate, Guid RatePlanId,
    Guid? OrganiserGuestId = null, Guid? CompanyId = null, Guid? SourceOfBusinessId = null, Guid? BusinessSegmentId = null,
    bool MasterBilling = false, string? Notes = null, uint Version = 0);

public sealed record GroupListItem(Guid Id, string Code, string Name, DateOnly Arrival, DateOnly Departure, DateOnly CutOffDate, GroupStatus Status,
    int Blocked, int PickedUp, bool MasterBilling, string? Organiser);

public sealed record GroupResponse(Guid Id, string Code, string Name, DateOnly Arrival, DateOnly Departure, DateOnly CutOffDate, GroupStatus Status,
    Guid RatePlanId, string RatePlanCode, Guid? OrganiserGuestId, string? OrganiserName, Guid? CompanyId, string? CompanyName,
    Guid? SourceOfBusinessId, Guid? BusinessSegmentId, bool MasterBilling, string? Notes, DateTime? ReleasedAtUtc,
    bool HoldsInventory, int Reservations, uint Version);

public sealed record GroupBlockCell(Guid RoomTypeId, DateOnly Date, int Rooms);

public sealed record GroupBlocksRequest(IReadOnlyList<GroupBlockCell> Cells);

public sealed record GroupPickupCell(DateOnly Date, int Blocked, int Picked);

public sealed record GroupPickupRow(Guid RoomTypeId, string Code, string Name, int Blocked, int Picked, IReadOnlyList<GroupPickupCell> Days);

public sealed record GroupPickupResponse(Guid GroupId, string Code, DateOnly Arrival, DateOnly Departure, DateOnly CutOffDate, bool HoldsInventory,
    int Blocked, int Picked, IReadOnlyList<GroupPickupRow> RoomTypes);

public sealed record RoomingListRowDto(int Line, string FirstName, string LastName, string? Email, string? Phone, string RoomType,
    DateOnly? Arrival, DateOnly? Departure, int Adults, int Children, string? Requests,
    Guid? MatchedGuestId, string? MatchedGuestName, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

public sealed record RoomingListPreviewResponse(int Rows, int Valid, int Invalid, bool CanCommit, IReadOnlyList<RoomingListRowDto> Lines);

public sealed record RoomingListCommitResponse(int Reservations, int GuestsCreated, int GuestsMatched, IReadOnlyList<string> ConfirmationNumbers);

// ---------- Holds ----------

public sealed class HoldListQuery : ListQuery
{
    public HoldStatus? Status { get; set; }
    public Guid? RoomTypeId { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

/// <param name="ExpiresAtUtc">Null: 24 hours from now.</param>
public sealed record HoldRequest(Guid RoomTypeId, DateOnly Arrival, DateOnly Departure, int Rooms, DateTime? ExpiresAtUtc, string Reason,
    Guid? GuestId = null, Guid? CompanyId = null, Guid? GroupId = null, string? OverbookReason = null);

public sealed record HoldListItem(Guid Id, Guid RoomTypeId, string RoomTypeCode, DateOnly Arrival, DateOnly Departure, int Rooms, DateTime ExpiresAtUtc,
    string Reason, Guid? GuestId, string? HeldFor, HoldStatus Status, bool IsLive, DateTime? ClosedAtUtc, string? CloseReason, Guid? ReservationId,
    DateTime CreatedAtUtc);

// ---------- Waitlist and lost demand ----------

public sealed class WaitlistListQuery : ListQuery
{
    public WaitlistStatus? Status { get; set; }
    public Guid? RoomTypeId { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

public sealed record WaitlistRequest(DateOnly Arrival, DateOnly Departure, Guid RoomTypeId, int Rooms, int Adults, int Children, string ContactName,
    Guid? GuestId = null, string? Phone = null, string? Email = null, Guid? ChannelId = null, string? Notes = null);

/// <param name="AvailableNow">Fewest rooms of the type free on any night of the stay, right now.</param>
public sealed record WaitlistItem(Guid Id, DateOnly Arrival, DateOnly Departure, Guid RoomTypeId, string RoomTypeCode, int Rooms, int Adults, int Children,
    Guid? GuestId, string ContactName, string? Phone, string? Email, string? Channel, string? Notes, WaitlistStatus Status, DateOnly RequestedOn,
    DateTime? AvailableSinceUtc, Guid? ReservationId, int AvailableNow);

/// <param name="Status">Booked or Cancelled.</param>
public sealed record WaitlistStatusRequest(WaitlistStatus Status, Guid? ReservationId = null);

public sealed class LostDemandListQuery : ListQuery
{
    public LostDemandKind? Kind { get; set; }
    public LostDemandReason? Reason { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

public sealed record LostDemandRequest(LostDemandKind Kind, LostDemandReason Reason, DateOnly Arrival, DateOnly Departure, int Rooms = 1, int Adults = 1,
    Guid? RoomTypeId = null, Guid? RatePlanId = null, Guid? GuestId = null, string? ContactName = null, Guid? ChannelId = null,
    decimal? QuotedTotal = null, string? Notes = null);

public sealed record LostDemandItem(Guid Id, LostDemandKind Kind, LostDemandReason Reason, DateOnly Arrival, DateOnly Departure, int Nights, int Rooms,
    int Adults, string? RoomTypeCode, string? RatePlanCode, string? ContactName, string? Channel, decimal? QuotedTotal, string? Notes,
    DateOnly RecordedOn, string? RecordedBy);

// ---------- Channel allocations ----------

public sealed class ChannelAllocationQuery
{
    public Guid? ChannelId { get; set; }
    public DateOnly From { get; set; }
    /// <summary>Last night (inclusive). At most 62 nights.</summary>
    public DateOnly To { get; set; }
}

public sealed record ChannelAllocationCell(DateOnly Date, int Allocated, int Picked, AllocationMode Mode, int ReleaseDays, bool SetsAside);

public sealed record ChannelAllocationRow(Guid ChannelId, string ChannelCode, string ChannelName, bool FreeSell, Guid RoomTypeId, string RoomTypeCode,
    IReadOnlyList<ChannelAllocationCell> Days);

public sealed record ChannelAllocationGridResponse(DateOnly From, DateOnly To, DateOnly BusinessDate, IReadOnlyList<ChannelAllocationRow> Rows);

/// <param name="Weekdays">Days of the week to set (0 = Sunday … 6 = Saturday). Empty or null: every day.</param>
/// <param name="Rooms">Zero clears the allocation for those nights.</param>
public sealed record SetChannelAllocationsRequest(Guid ChannelId, Guid RoomTypeId, DateOnly From, DateOnly To, int Rooms, AllocationMode Mode,
    int ReleaseDays = 7, IReadOnlyList<int>? Weekdays = null);

public sealed record SetChannelAllocationsResponse(int Nights, int Changed);
