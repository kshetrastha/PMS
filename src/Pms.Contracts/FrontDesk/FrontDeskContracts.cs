using System.Text.Json.Serialization;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Contracts.Reservations;

namespace Pms.Contracts.FrontDesk;

[JsonConverter(typeof(JsonStringEnumConverter<HousekeepingState>))]
public enum HousekeepingState { Clean, Dirty, Inspected }

[JsonConverter(typeof(JsonStringEnumConverter<IdRequirement>))]
public enum IdRequirement { None, PrimaryGuest, AllAdults }

[JsonConverter(typeof(JsonStringEnumConverter<FrontDeskListKind>))]
public enum FrontDeskListKind { Arrivals, InHouse, Departures, NoShows }

// ---------- Settings ----------

public sealed record FrontDeskSettings(TimeOnly NoShowCutoffTime, TimeOnly AutoAssignTime, IdRequirement IdRequirement, bool RequireIdScan,
    bool AllowEarlyCheckIn, decimal IncidentalHoldPerNight, string? RegistrationTerms, decimal BalanceAlertThreshold, TimeOnly CheckInTime,
    string TimeZoneId, string CurrencyCode);

public sealed record UpdateFrontDeskSettingsRequest(TimeOnly NoShowCutoffTime, TimeOnly AutoAssignTime, IdRequirement IdRequirement, bool RequireIdScan,
    bool AllowEarlyCheckIn, decimal IncidentalHoldPerNight, string? RegistrationTerms, decimal BalanceAlertThreshold);

// ---------- Rooms ----------

public sealed record SetHousekeepingStateRequest(HousekeepingState State);

public sealed record RoomSuggestionDto(Guid RoomId, string RoomNumber, int Floor, Guid RoomTypeId, string RoomTypeCode, int Score, bool IsUpgrade,
    bool Ready, bool OutOfService, HousekeepingState Housekeeping, IReadOnlyList<string> Reasons);

public sealed record RoomSuggestionsResponse(Guid ReservationId, string ConfirmationNumber, Guid ReservationRoomId, int LineNumber, Guid RoomTypeId,
    string RoomTypeCode, DateOnly Arrival, DateOnly Departure, Guid? AssignedRoomId, string? AssignedRoomNumber, bool ArrivalToday,
    IReadOnlyList<RoomSuggestionDto> Rooms);

/// <param name="Force">Assign a dirty room to today's arrival.</param>
/// <param name="Reason">Required for an upgrade (another room type).</param>
public sealed record AssignRoomRequest(Guid RoomId, string? Reason, bool Force = false);

public sealed record AssignRoomResponse(Guid RoomId, string RoomNumber, bool Upgraded, IReadOnlyList<string> Warnings);

public sealed record AutoAssignRequest(DateOnly? Date);

public sealed record AutoAssignLine(Guid ReservationId, string ConfirmationNumber, int LineNumber, string RoomTypeCode, string? RoomNumber, string? Note);

public sealed record AutoAssignResponse(DateOnly Date, int Assigned, int NotAssigned, IReadOnlyList<AutoAssignLine> Lines);

// ---------- Check-in ----------

public sealed record VerifiedDocument(Guid GuestId, Guid DocumentId);

/// <param name="Amount">Empty: the stay balance plus the incidental hold per night.</param>
public sealed record PreAuthorizationRequest(string CardToken, decimal? Amount);

public sealed record CheckInRequest
{
    public List<VerifiedDocument> VerifiedDocuments { get; init; } = [];
    public PreAuthorizationRequest? PreAuthorization { get; init; }
    /// <summary>Check in to a room that is not ready (needs frontdesk.override and a reason).</summary>
    public bool Force { get; init; }
    public string? ForceReason { get; init; }
    /// <summary>Early check-in fee: empty takes the suggested fee; lower needs folio.adjust and a waiver reason.</summary>
    public decimal? Fee { get; init; }
    public string? FeeWaiverReason { get; init; }
}

/// <param name="Code">The error code the check gives when it fails (room_not_assigned, id_required …).</param>
public sealed record PreCheckItem(string Code, string Title, bool Passed, string? Message, bool Overridable);

public sealed record IdDocumentOption(Guid DocumentId, IdentityDocumentType Type, string IssuingCountryCode, string MaskedNumber, DateOnly? ExpiryDate,
    bool HasScan, bool Counts, string? WhyNot);

public sealed record CheckInGuestDto(Guid ReservationRoomId, int LineNumber, Guid GuestId, string Name, bool IsPrimary, bool Required,
    IReadOnlyList<IdDocumentOption> Documents);

public sealed record CheckInLineDto(Guid ReservationRoomId, int LineNumber, Guid RoomTypeId, string RoomTypeCode, Guid? RoomId, string? RoomNumber,
    HousekeepingState? Housekeeping, int Adults, int Children, int UnnamedAdults);

public sealed record CheckInReport(Guid ReservationId, string ConfirmationNumber, ReservationStatus Status, string Booker, string? Company,
    DateOnly Arrival, DateOnly Departure, DateOnly BusinessDate, bool CanCheckIn, IReadOnlyList<PreCheckItem> Checks, IReadOnlyList<CheckInLineDto> Lines,
    IReadOnlyList<CheckInGuestDto> Guests, IdRequirement IdRequirement, bool RequireIdScan, GuaranteeType Guarantee, decimal DepositRequired,
    decimal DepositHeld, decimal DepositApplied, bool HasPreAuthorization, decimal SuggestedPreAuthorization, decimal StayTotal, string CurrencyCode,
    Housekeeping.FeeSuggestionDto? SuggestedFee = null);

public sealed record CheckInResponse(Guid ReservationId, IReadOnlyList<Guid> FolioIds, decimal DepositApplied, Guid? PreAuthorizationId);

// ---------- Check-out ----------

public sealed record CheckOutWindowDto(Guid FolioId, string FolioNumber, int WindowNumber, PayeeType PayeeType, string PayeeName, bool IsOpen,
    decimal Balance, int UninvoicedLines, Guid? PreAuthorizationId, decimal? PreAuthorizedAmount, string? PreAuthorizationCard);

public sealed record CheckOutSummary(Guid ReservationId, string ConfirmationNumber, ReservationStatus Status, string Guest, string? RoomNumbers,
    DateOnly Arrival, DateOnly Departure, DateOnly BusinessDate, bool EarlyDeparture, string CurrencyCode, decimal TotalBalance,
    IReadOnlyList<CheckOutWindowDto> Windows, bool CanExpress, string? ExpressBlockedReason,
    Housekeeping.FeeSuggestionDto? SuggestedFee = null, TimeOnly? LateCheckOutUntil = null, StayFeeTarget? SuggestedFeeTarget = null);

/// <summary>
/// Where the suggested late check-out fee will be posted at settlement, and what it costs with tax: pay this window's balance plus
/// <paramref name="TotalWithTax"/>. Another fee amount F costs F × <paramref name="TaxFactor"/> + <paramref name="TaxFixed"/> with tax.
/// </summary>
public sealed record StayFeeTarget(Guid FolioId, int WindowNumber, decimal TotalWithTax, decimal TaxFactor, decimal TaxFixed);

/// <param name="UsePreAuthorization">Capture the window's pre-authorisation for <paramref name="Amount"/> and release the rest.</param>
public sealed record SettlementRequest(Guid FolioId, int WindowNumber, PaymentMethod Method, decimal Amount, string? CardToken = null,
    bool UsePreAuthorization = false, string? Reference = null);

public sealed record CityLedgerRequest(Guid FolioId, int WindowNumber);

public sealed record CheckOutRequest
{
    public List<SettlementRequest> Settlements { get; init; } = [];
    public List<CityLedgerRequest> CityLedger { get; init; } = [];
    /// <summary>Required when the guest leaves before the departure date.</summary>
    public string? EarlyDepartureReason { get; init; }
    /// <summary>Late check-out fee: empty takes the suggested fee; lower needs folio.adjust and a waiver reason.</summary>
    public decimal? Fee { get; init; }
    public string? FeeWaiverReason { get; init; }
    /// <summary>Let the guest leave with a balance due (needs frontdesk.override). The unpaid folio stays open.</summary>
    public string? BalanceOverrideReason { get; init; }
}

public sealed record ExpressCheckOutRequest(string? EarlyDepartureReason, decimal? Fee = null, string? FeeWaiverReason = null);

public sealed record CheckOutResponse(Guid ReservationId, IReadOnlyList<IssueInvoiceResponse> Invoices, IReadOnlyList<Guid> ClosedFolioIds,
    decimal Captured, decimal Released);

// ---------- Walk-in ----------

public sealed record WalkInGuest(string FirstName, string LastName, string? Email, string? Phone, string? NationalityCode);

/// <param name="GuestId">Empty: the walk-in's own guest (existing or new).</param>
public sealed record WalkInDocument(Guid? GuestId, IdentityDocumentType Type, string IssuingCountryCode, string Number, DateOnly? ExpiryDate);

/// <summary>
/// Another guest sharing the room: an existing guest, or a new one by name. With the property's "all adults" ID rule every adult
/// must be named, adults first, and hold a valid document; children are never asked for one.
/// </summary>
public sealed record WalkInCompanion
{
    public Guid? GuestId { get; init; }
    public string? FirstName { get; init; }
    public string? LastName { get; init; }
    public string? NationalityCode { get; init; }
    /// <summary>Their identity document, when they have none on file.</summary>
    public WalkInCompanionDocument? Document { get; init; }
}

public sealed record WalkInCompanionDocument(IdentityDocumentType Type, string IssuingCountryCode, string Number, DateOnly? ExpiryDate);

public sealed record WalkInRequest
{
    public Guid RoomTypeId { get; init; }
    public Guid RatePlanId { get; init; }
    public int Nights { get; init; } = 1;
    public int Adults { get; init; } = 1;
    public int Children { get; init; }
    /// <summary>The total the guest was quoted; the booking fails if the price changed.</summary>
    public decimal? ExpectedTotal { get; init; }
    public Guid? GuestId { get; init; }
    public WalkInGuest? NewGuest { get; init; }
    /// <summary>The other guests in the room (at most adults + children − 1), adults first.</summary>
    public List<WalkInCompanion> Companions { get; init; } = [];
    /// <summary>Documents of guests who have none on file. Existing valid documents are used automatically.</summary>
    public List<WalkInDocument> Documents { get; init; } = [];
    /// <summary>Empty: the top suggestion of the room type.</summary>
    public Guid? RoomId { get; init; }
    /// <summary>Payment taken as a deposit (Cash, Card, BankTransfer); none when pre-authorising.</summary>
    public PaymentMethod? PaymentMethod { get; init; }
    public decimal? PaymentAmount { get; init; }
    public string? CardToken { get; init; }
    /// <summary>Hold the stay and incidentals on the card instead of taking a payment.</summary>
    public bool PreAuthorize { get; init; }
    public string? Reference { get; init; }
}

public sealed record WalkInResponse(Guid ReservationId, string ConfirmationNumber, Guid GuestId, IReadOnlyList<Guid> FolioIds, Guid RoomId,
    string RoomNumber, decimal Total, string CurrencyCode);

// ---------- Lists and dashboard ----------

public sealed class FrontDeskListQuery : ListQuery
{
    public FrontDeskListKind Kind { get; set; } = FrontDeskListKind.Arrivals;
    /// <summary>Empty: the business date.</summary>
    public DateOnly? Date { get; set; }
    public bool? Unassigned { get; set; }
    public bool? Vip { get; set; }
    public Guid? GroupId { get; set; }
    /// <summary>No-shows: only those still waiting for the cut-off (true) or already marked (false).</summary>
    public bool? Pending { get; set; }
}

public sealed record FrontDeskRow(Guid ReservationId, string ConfirmationNumber, ReservationStatus Status, Guid GuestId, string GuestName, int VipLevel,
    string? Company, string? GroupCode, DateOnly Arrival, DateOnly Departure, int Nights, int Rooms, string RoomTypes, string? RoomNumbers,
    bool AllAssigned, decimal Balance, string CurrencyCode, GuaranteeType Guarantee, TimeOnly? Eta, decimal? Penalty);

public sealed record RoomStateDto(Guid RoomId, string RoomNumber, int Floor, string RoomTypeCode, HousekeepingState Housekeeping, bool Occupied,
    bool OutOfOrder, bool OutOfService, string? StatusReason);

public sealed record FrontDeskDashboard(DateOnly BusinessDate, string CurrencyCode, int ArrivalsExpected, int ArrivalsCheckedIn, int ArrivalsUnassigned,
    int InHouse, int DeparturesDue, int DeparturesCheckedOut, int RoomsNotReady, int RoomsOutOfOrder, int BalancesOverThreshold,
    decimal BalanceThreshold, int NoShowsPending, int NoShowsToday, IReadOnlyList<RoomStateDto> RoomsNotReadyList, IReadOnlyList<FrontDeskRow> HighBalances);
