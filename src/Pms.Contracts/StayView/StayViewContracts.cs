using System.Text.Json.Serialization;
using Pms.Contracts.Billing;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Reservations;

namespace Pms.Contracts.StayView;

[JsonConverter(typeof(JsonStringEnumConverter<StayBarKind>))]
public enum StayBarKind { Stay, Block }

/// <summary>What the housekeeping badge beside a room says. Cleaning: an attendant has started the room's task.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomCleaning>))]
public enum RoomCleaning { Clean, Dirty, Inspected, Cleaning }

[JsonConverter(typeof(JsonStringEnumConverter<StayBookingKind>))]
public enum StayBookingKind { Reservation, Complimentary, Group }

public static class StayViewErrorCodes
{
    /// <summary>A complimentary booking needs an active complimentary rate plan that sells the room type.</summary>
    public const string NoComplimentaryPlan = "no_complimentary_plan";
}

// ---------- Grid ----------

public sealed class StayViewQuery
{
    /// <summary>First date shown. Empty: the day before the business date.</summary>
    public DateOnly? From { get; set; }
    /// <summary>7, 15 or 30.</summary>
    public int Days { get; set; } = 15;
    public Guid? RoomTypeId { get; set; }
    public int? Floor { get; set; }
    /// <summary>Status and source do not hide bars (a room would look free): bars that do not match have <c>Matches</c> false.</summary>
    public ReservationStatus? Status { get; set; }
    public Guid? SourceOfBusinessId { get; set; }
}

/// <param name="To">Exclusive.</param>
/// <param name="ShowsMoney">False for users without reservations.read (housekeeping): bars then carry no source, reference or balance.</param>
public sealed record StayViewResponse(DateOnly BusinessDate, DateOnly From, DateOnly To, string CurrencyCode, bool ShowsMoney, int UnassignedCount,
    IReadOnlyList<StayRoomTypeDto> RoomTypes, IReadOnlyList<int> Floors, IReadOnlyList<StayOption> AllRoomTypes, IReadOnlyList<StayOption> Sources);

public sealed record StayOption(Guid Id, string Name);

/// <param name="Available">Rooms left to sell per date, from <c>From</c>. Negative when overbooked.</param>
public sealed record StayRoomTypeDto(Guid Id, string Code, string Name, IReadOnlyList<int> Available, IReadOnlyList<StayRoomRow> Rooms);

public sealed record StayRoomRow(Guid RoomId, string RoomNumber, int Floor, RoomCleaning Cleaning, bool Occupied, bool DoNotDisturb, IReadOnlyList<StayBarDto> Bars);

/// <param name="Id">Reservation id, or the status period id of a block.</param>
/// <param name="From">First night in this room.</param>
/// <param name="To">Exclusive: the day the room is free again.</param>
/// <param name="IsCurrent">False for the earlier part of a stay that has since moved to another room.</param>
/// <param name="Overdue">In house after the departure date.</param>
public sealed record StayBarDto(StayBarKind Kind, Guid Id, Guid? LineId, string Title, DateOnly From, DateOnly To, bool IsCurrent, bool Matches,
    ReservationStatus? Status = null, DateOnly? Arrival = null, DateOnly? Departure = null, int Adults = 0, int Children = 0,
    string? ConfirmationNumber = null, string? Source = null, string? GroupCode = null, bool Complimentary = false, bool Overdue = false,
    decimal? Balance = null, uint? Version = null);

// ---------- Finding ----------

public sealed record StaySearchResult(Guid ReservationId, string ConfirmationNumber, string GuestName, string? Phone, DateOnly Arrival, DateOnly Departure,
    ReservationStatus Status, string? RoomNumbers);

public sealed record UnassignedStay(Guid ReservationId, Guid LineId, string ConfirmationNumber, string GuestName, Guid RoomTypeId, string RoomTypeCode,
    DateOnly Arrival, DateOnly Departure, int Adults, int Children, string? Source, uint Version);

public sealed record UnassignedStaysResponse(int TotalCount, IReadOnlyList<UnassignedStay> Items);

// ---------- One booking ----------

/// <param name="RoomTotal">Every night with its taxes, posted or still to come.</param>
/// <param name="Services">Everything else charged to the stay, with taxes.</param>
/// <param name="Payments">Deposits held and payments, less refunds.</param>
/// <param name="RoomOnMaster">The group's master folio pays for the room, so it is not part of the balance.</param>
public sealed record StayMoney(string CurrencyCode, decimal RoomTotal, decimal Services, decimal Payments, decimal Balance, bool RoomOnMaster);

public sealed record StayLedgerLine(Guid Id, DateOnly Date, string Description, decimal Amount, string? Reference);

public sealed record StayDetailResponse(ReservationResponse Reservation, DateOnly BusinessDate, string? GuestPhone, string? GuestEmail, StayMoney Money,
    IReadOnlyList<StayLedgerLine> Services, IReadOnlyList<StayLedgerLine> Payments, IReadOnlyList<Guid> OpenFolioIds);

/// <summary>Adds a service to the stay's folio (opened when needed). Taxes and routing follow the transaction code.</summary>
public sealed record AddServiceRequest(Guid TransactionCodeId, decimal Quantity, decimal UnitPrice, string? Description = null, Guid? LineId = null);

/// <summary>Before check-in this is held as a deposit; afterwards it is a folio payment.</summary>
public sealed record AddPaymentRequest(PaymentMethod Method, decimal Amount, string? Reference = null, string? CardToken = null);

// ---------- Changing dates or room ----------

/// <summary>
/// One change to a stay, whichever way it was made (drag or form). Dates apply to the whole booking; the room to <paramref name="LineId"/>.
/// In house the arrival is fixed.
/// </summary>
/// <param name="RoomId">The room to be in afterwards. Empty keeps the current one.</param>
/// <param name="Rate">When the new room is of another type: keep the booked prices, or price the coming nights for the new type.</param>
/// <param name="ExpectedTotal">The total shown in the preview; the change fails when it differs.</param>
public sealed record StayChangeRequest(Guid LineId, DateOnly Arrival, DateOnly Departure, Guid? RoomId, uint Version,
    MoveRateOption Rate = MoveRateOption.Reprice, string? Reason = null, decimal? ExpectedTotal = null);

/// <param name="Warnings">Things to know before confirming, e.g. the room is not clean yet.</param>
public sealed record StayChangeResult(Guid ReservationId, string ConfirmationNumber, string GuestName, DateOnly OldArrival, DateOnly OldDeparture,
    DateOnly NewArrival, DateOnly NewDeparture, string? OldRoom, string? NewRoom, string OldRoomType, string NewRoomType, decimal OldTotal, decimal NewTotal,
    decimal Difference, string CurrencyCode, IReadOnlyList<string> Warnings);

// ---------- Creating ----------

/// <param name="RoomId">Assigned in the same transaction; empty leaves the booking in the unassigned list.</param>
public sealed record StayRoomRequest(Guid RoomTypeId, Guid? RoomId, int Adults = 1, int Children = 0);

public sealed record StayBookingRequest
{
    public StayBookingKind Kind { get; init; } = StayBookingKind.Reservation;
    /// <summary>An existing guest, or <see cref="NewGuest"/>.</summary>
    public Guid? GuestId { get; init; }
    public WalkInGuest? NewGuest { get; init; }
    public DateOnly Arrival { get; init; }
    public DateOnly Departure { get; init; }
    public List<StayRoomRequest> Rooms { get; init; } = [];
    /// <summary>Not used for a complimentary booking: the property's complimentary plan is taken.</summary>
    public Guid? RatePlanId { get; init; }
    public Guid? SourceOfBusinessId { get; init; }
    public GuaranteeType Guarantee { get; init; }
    public string? Notes { get; init; }
    /// <summary>Group: its name. The guest is the contact person.</summary>
    public string? GroupName { get; init; }
    public decimal? ExpectedTotal { get; init; }
}

public sealed record StayRatesRequest(DateOnly Arrival, DateOnly Departure, List<StayRoomRequest> Rooms, StayBookingKind Kind = StayBookingKind.Reservation);

/// <param name="Problem">Why the plan cannot be sold for this stay; null when it can.</param>
/// <param name="IsStandard">A best available rate: the one to offer first. Corporate and channel rates need a reason to be chosen.</param>
public sealed record StayRateOption(Guid RatePlanId, string Code, string Name, decimal Total, string CurrencyCode, string? Problem, bool IsStandard = false);

public sealed record StayBookingResponse(Guid? GroupId, Guid GuestId, IReadOnlyList<CreateReservationResponse> Reservations, decimal Total, string CurrencyCode,
    IReadOnlyList<string> Warnings);
