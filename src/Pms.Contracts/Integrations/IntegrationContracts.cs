using System.Text.Json.Serialization;
using Pms.Contracts.Common;

namespace Pms.Contracts.Integrations;

// Phase 9 (doc 9(a)–(f)): wire DTOs for interfaces. Card data never appears here: only gateway tokens, brand, last 4 and expiry.

[JsonConverter(typeof(JsonStringEnumConverter<IntegrationKind>))]
public enum IntegrationKind { Pos = 1, Accounting = 2, ChannelManager = 3, Ibe = 4, PaymentGateway = 5, Concierge = 6 }

[JsonConverter(typeof(JsonStringEnumConverter<OutboxStatus>))]
public enum OutboxStatus { Pending, Sending, Sent, Failed, DeadLetter, Discarded }

[JsonConverter(typeof(JsonStringEnumConverter<InboxStatus>))]
public enum InboxStatus { Received, Processed, Failed, Ignored }

[JsonConverter(typeof(JsonStringEnumConverter<AlertSeverity>))]
public enum AlertSeverity { Info = 1, Warning = 2, Critical = 3 }

[JsonConverter(typeof(JsonStringEnumConverter<OutletItemCategory>))]
public enum OutletItemCategory { Food = 1, Beverage = 2, Minibar = 3, Merchandise = 4, Misc = 5, ServiceCharge = 6, Tip = 7 }

[JsonConverter(typeof(JsonStringEnumConverter<ChannelMappingKind>))]
public enum ChannelMappingKind { RoomType = 1, RatePlan = 2, Channel = 3 }

[JsonConverter(typeof(JsonStringEnumConverter<ChannelMessageType>))]
public enum ChannelMessageType { New, Modify, Cancel }

[JsonConverter(typeof(JsonStringEnumConverter<ChannelGuaranteeType>))]
public enum ChannelGuaranteeType { None, VirtualCard, CardOnFile, Prepaid }

[JsonConverter(typeof(JsonStringEnumConverter<ConciergeServiceType>))]
public enum ConciergeServiceType { Transport = 1, Tour = 2, Restaurant = 3, Spa = 4, Other = 5 }

[JsonConverter(typeof(JsonStringEnumConverter<ConciergeRequestStatus>))]
public enum ConciergeRequestStatus { Requested = 1, Confirmed = 2, Completed = 3, Cancelled = 4 }

/// <summary>Headers used by interface calls (in addition to X-Api-Key).</summary>
public static class InterfaceHeaders
{
    /// <summary>Unix seconds; must be within 5 minutes of the server clock.</summary>
    public const string Timestamp = "X-Pms-Timestamp";
    /// <summary><c>v1=</c> + hex HMAC-SHA256(secret, timestamp + "." + raw body).</summary>
    public const string Signature = "X-Pms-Signature";
    /// <summary>The caller's key for this message: a resend with the same key returns the stored result.</summary>
    public const string IdempotencyKey = "Idempotency-Key";
}

// ---------- Configuration ----------

public sealed record IntegrationAdapterInfo(IntegrationKind Kind, string Key, string Name, string Description, bool VendorNeutral);

/// <param name="CredentialsSet">Credentials are write-only: only whether they are set is returned.</param>
/// <param name="WebhookPath">Where the vendor sends webhooks (when the adapter receives any).</param>
public sealed record IntegrationConfigDto(Guid Id, IntegrationKind Kind, string Adapter, string Name, string SettingsJson, bool IsActive,
    bool CredentialsSet, DateTime? CredentialsChangedAtUtc, bool WebhookSecretSet, string WebhookPath, DateTime? LastTestedAtUtc, bool? LastTestOk,
    string? LastTestMessage, uint Version);

public sealed record IntegrationConfigRequest(IntegrationKind Kind, string Adapter, string Name, string? SettingsJson, bool IsActive, uint? Version);

/// <summary>A JSON object of the adapter's secrets (API keys, passwords). Empty or null clears them.</summary>
public sealed record IntegrationCredentialsRequest(string? CredentialsJson);

/// <summary>Shown once.</summary>
public sealed record SecretResponse(string Secret);

public sealed record IntegrationTestResponse(bool Ok, string? Message);

public sealed record InterfaceClientDto(Guid Id, string Name, IntegrationKind Kind, string KeyPrefix, bool RequireSignature, bool SigningSecretSet,
    DateTime? SecretRotatedAtUtc, DateTime? PreviousSecretValidUntilUtc, bool IsActive, DateTime CreatedAtUtc);

public sealed record CreateInterfaceClientRequest(string Name, IntegrationKind Kind, bool RequireSignature);

/// <summary>The API key and signing secret are shown once and never again.</summary>
public sealed record InterfaceClientCreated(Guid Id, string ApiKey, string? SigningSecret);

public sealed record SetSignatureRequirementRequest(bool RequireSignature);

// ---------- Monitor ----------

public sealed class OutboxListQuery : ListQuery
{
    public OutboxStatus? Status { get; set; }
    public IntegrationKind? Kind { get; set; }
}

public sealed record OutboxMessageRow(Guid Id, IntegrationKind Kind, string MessageType, string OrderingKey, OutboxStatus Status, int Attempts,
    DateTime CreatedAtUtc, DateTime NextAttemptAtUtc, DateTime? SentAtUtc, string? LastError, string? ExternalReference);

public sealed record OutboxMessageDetail(OutboxMessageRow Message, string PayloadJson, string? HandledReason, IReadOnlyList<IntegrationLogRow> Calls);

public sealed class InboxListQuery : ListQuery
{
    public InboxStatus? Status { get; set; }
    public IntegrationKind? Kind { get; set; }
}

public sealed record InboxMessageRow(Guid Id, IntegrationKind Kind, string MessageType, string ExternalId, InboxStatus Status, int Attempts,
    int? ResultStatusCode, DateTime ReceivedAtUtc, DateTime? ProcessedAtUtc, string? Error);

public sealed record InboxMessageDetail(InboxMessageRow Message, string PayloadJson, string? ResultJson, IReadOnlyList<IntegrationLogRow> Calls);

public sealed class IntegrationLogQuery : ListQuery
{
    public IntegrationKind? Kind { get; set; }
    public bool? Success { get; set; }
}

public sealed record IntegrationLogRow(long Id, IntegrationKind Kind, string Direction, string Operation, string? Path, int? StatusCode, bool Success,
    long DurationMs, int Attempt, DateTime CreatedAtUtc, string? Error);

public sealed record IntegrationLogDetail(IntegrationLogRow Log, string? RequestBody, string? ResponseBody, string? CorrelationId);

public sealed record MessageActionRequest(string Reason);

public sealed record IntegrationAlertRow(Guid Id, IntegrationKind Kind, AlertSeverity Severity, string Code, string Message, string? Reference,
    Guid? ReservationId, DateTime CreatedAtUtc, DateTime? AcknowledgedAtUtc);

public sealed record IntegrationSummary(int OutboxPending, int OutboxFailed, int DeadLetters, int InboxFailed, int OpenAlerts,
    IReadOnlyList<IntegrationConfigDto> Configs);

// ---------- POS (9a) ----------

public sealed record PosLookupRequest(string RoomNumber, string? LastName);

/// <param name="GuestName">First name and last-name initial only.</param>
public sealed record PosGuestDto(Guid ReservationId, string RoomNumber, string GuestName, DateOnly Departure, bool PostingAllowed, string? Reason);

public sealed record PosLookupResponse(IReadOnlyList<PosGuestDto> Guests);

public sealed record PosItem(OutletItemCategory Category, string? Description, decimal Quantity, decimal UnitPrice);

/// <summary>A POS check charged to a room. Send <c>Idempotency-Key</c>; a resend returns the first result.</summary>
public sealed record PosChargeRequest(string OutletCode, string? RoomNumber, Guid? ReservationId, string CheckNumber, IReadOnlyList<PosItem> Items,
    int? Covers);

public sealed record PosChargeResponse(Guid FolioId, Guid ReservationId, string CheckNumber, IReadOnlyList<Guid> EntryIds, decimal Total,
    string CurrencyCode, decimal FolioBalance, bool AlreadyPosted);

public sealed record PosVoidRequest(string OutletCode, string Reason);

public sealed record OutletDto(Guid Id, string Code, string Name, Guid DefaultTransactionCodeId, string DefaultTransactionCode, bool AmountsIncludeTax,
    IReadOnlyDictionary<OutletItemCategory, Guid> Mappings, bool IsActive, uint Version);

public sealed record OutletRequest(string Code, string Name, Guid DefaultTransactionCodeId, bool AmountsIncludeTax,
    IReadOnlyDictionary<OutletItemCategory, Guid>? Mappings, bool IsActive, uint? Version);

// ---------- Accounting (9b) ----------

public sealed class AccountingExportQuery : ListQuery
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

public sealed record AccountingExportRow(Guid Id, DateOnly BusinessDate, int ExportVersion, string Adapter, decimal TotalDebit, decimal TotalCredit,
    int Lines, int UnmappedLines, string? Warnings, string FileName, string CurrencyCode, DateTime PostedAtUtc, OutboxStatus? DeliveryStatus,
    string? ExternalReference);

public sealed record RunAccountingExportRequest(DateOnly BusinessDate);

public sealed record RunAccountingExportResponse(Guid ExportId, int ExportVersion, int Lines, int UnmappedLines);

public sealed record GlMappingIssue(string Kind, Guid Id, string Code, string Name);

// ---------- Channel manager (9c) ----------

public sealed record ChannelMappingDto(Guid Id, ChannelMappingKind Kind, Guid LocalId, string LocalCode, string LocalName, Guid? RoomTypeId,
    string? RoomTypeCode, string ExternalCode);

public sealed record ChannelMappingItem(ChannelMappingKind Kind, Guid LocalId, Guid? RoomTypeId, string ExternalCode);

public sealed record SaveChannelMappingsRequest(IReadOnlyList<ChannelMappingItem> Mappings);

public sealed record ChannelMappingsResponse(Guid ConfigId, IReadOnlyList<ChannelMappingDto> Mappings);

public sealed record ChannelSyncResponse(int Messages, DateOnly From, DateOnly To);

public sealed record ChannelNightPrice(DateOnly Date, decimal Price);

public sealed record ChannelRoom(string RoomCode, string RateCode, int Adults, int Children, IReadOnlyList<ChannelNightPrice> NightlyPrices);

public sealed record ChannelGuest(string FirstName, string LastName, string? Email, string? Phone, string? CountryCode);

/// <param name="PaymentToken">A virtual-card or card token from the payment gateway vault; never a card number.</param>
public sealed record ChannelGuarantee(ChannelGuaranteeType Type, string? PaymentToken, string? CardBrand, string? CardLast4, int? ExpMonth, int? ExpYear);

/// <summary>
/// A booking, modification or cancellation from the channel manager (vendor-neutral format). <see cref="MessageId"/> makes it idempotent:
/// the same id posts once. The booking is found again by channel and <see cref="ChannelBookingId"/>.
/// </summary>
public sealed record ChannelBookingMessage(string MessageId, ChannelMessageType Type, string ChannelCode, string ChannelBookingId,
    DateOnly Arrival, DateOnly Departure, ChannelGuest? Guest, IReadOnlyList<ChannelRoom>? Rooms, decimal? Total, string? CurrencyCode,
    ChannelGuarantee? Guarantee, string? Remarks);

public sealed record ChannelBookingResult(string Status, Guid ReservationId, string ConfirmationNumber, bool OverbookedByChannel, decimal Total);

// ---------- Internet booking engine (9d) ----------

public sealed record IbeAvailabilityRequest(DateOnly Arrival, DateOnly Departure, int Adults = 2, int Children = 0);

public sealed record IbeRateOption(Guid RatePlanId, string Code, string Name, decimal Total, decimal AveragePerNight, decimal DepositDue,
    string? CancellationPolicy, DateTime? FreeCancellationUntilUtc);

public sealed record IbeRoomTypeOption(Guid RoomTypeId, string Code, string Name, string? Description, int MaxOccupancy, int Available,
    IReadOnlyList<IbeRateOption> Rates);

public sealed record IbeAvailabilityResponse(string PropertyName, string CurrencyCode, DateOnly Arrival, DateOnly Departure, int Nights,
    IReadOnlyList<IbeRoomTypeOption> RoomTypes);

public sealed record IbeQuoteRequest(DateOnly Arrival, DateOnly Departure, Guid RoomTypeId, Guid RatePlanId, int Adults = 2, int Children = 0);

public sealed record IbeNight(DateOnly Date, decimal Price);

/// <param name="QuoteId">Signed; valid until <paramref name="ExpiresAtUtc"/>. Book with it to keep this price.</param>
public sealed record IbeQuoteResponse(string QuoteId, DateTime ExpiresAtUtc, string CurrencyCode, IReadOnlyList<IbeNight> Nights, decimal Total,
    decimal TaxesIncluded, decimal DepositDue, string? CancellationPolicy, DateTime? FreeCancellationUntilUtc);

public sealed record IbeGuest(string FirstName, string LastName, string Email, string? Phone, string? CountryCode);

/// <param name="PaymentToken">From the payment gateway's hosted fields; needed when a deposit is due.</param>
public sealed record IbeBookingRequest(string QuoteId, IbeGuest Guest, string? SpecialRequests, string? PaymentToken);

/// <param name="ManageToken">Shown once: with the confirmation number it lets the guest look up or cancel the booking.</param>
public sealed record IbeBookingResponse(string ConfirmationNumber, string ManageToken, string Status, decimal Total, string CurrencyCode,
    decimal DepositPaid);

public sealed record IbeManageRequest(string ConfirmationNumber, string ManageToken);

public sealed record IbeBookingSummary(string ConfirmationNumber, string Status, DateOnly Arrival, DateOnly Departure, string RoomType, string RatePlan,
    string GuestName, decimal Total, string CurrencyCode, string? CancellationPolicy, DateTime? FreeCancellationUntilUtc);

public sealed record IbeCancelResponse(string ConfirmationNumber, string Status, decimal Penalty, string CurrencyCode);

// ---------- Payment gateway (9e) ----------

/// <param name="Mode">"hosted-fields" for a vendor's browser fields, "test-picker" for the development fake gateway.</param>
public sealed record CardSessionResponse(string Adapter, string Mode, string? ClientKey, IReadOnlyList<string> TestScenarios);

public sealed record FakeTokenRequest(string Scenario);

/// <summary>What the gateway returns after capturing a card in the browser: never the card number.</summary>
public sealed record TokenizedCard(string Token, string? Brand, string? Last4, int? ExpMonth, int? ExpYear);

public sealed record AddStoredCardRequest(Guid? GuestId, Guid? ReservationId, string Token, string? Brand, string? Last4, int? ExpMonth, int? ExpYear,
    string? HolderName, bool UseAsGuarantee = false);

public sealed record StoredCardDto(Guid Id, Guid? GuestId, Guid? ReservationId, string? Brand, string? Last4, int? ExpMonth, int? ExpYear,
    string? HolderName, bool IsActive, bool Expired, bool IsGuarantee, DateTime CreatedAtUtc);

public sealed record PaymentDisputeRow(Guid Id, string GatewayReference, string? DisputeReference, decimal Amount, string CurrencyCode, string? Reason,
    string Status, DateTime CreatedAtUtc);

/// <summary>The vendor-neutral webhook event (fake gateway and generic adapters). Vendor adapters translate their own events to this.</summary>
public sealed record GatewayWebhookEvent(string EventId, string Type, string? GatewayReference, decimal? Amount, string? CurrencyCode,
    string? DisputeReference, string? Reason);

public sealed record WebhookAck(bool Accepted, string? Message);

// ---------- Concierge (9f) ----------

public sealed record ConciergeVendorDto(Guid Id, string Name, ConciergeServiceType Type, string? Contact, Guid? TransactionCodeId, string? Notes,
    bool IsActive, uint Version);

public sealed record ConciergeVendorRequest(string Name, ConciergeServiceType Type, string? Contact, Guid? TransactionCodeId, string? Notes,
    bool IsActive, uint? Version);

public sealed class ConciergeListQuery : ListQuery
{
    public ConciergeRequestStatus? Status { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public Guid? ReservationId { get; set; }
}

public sealed record ConciergeRequestDto(Guid Id, Guid ReservationId, string ConfirmationNumber, string GuestName, string? RoomNumber,
    ConciergeServiceType Type, Guid? VendorId, string? VendorName, DateTime ServiceAtUtc, DateTime ServiceAtLocal, int Persons, string Details,
    decimal? Price, string CurrencyCode, bool PostToFolio, ConciergeRequestStatus Status, string? VendorConfirmation, Guid? FolioEntryId,
    string? CancelReason, string? ExternalReference, uint Version);

/// <param name="ServiceAtLocal">Property local time.</param>
public sealed record ConciergeRequestRequest(Guid ReservationId, ConciergeServiceType Type, Guid? VendorId, DateTime ServiceAtLocal, int Persons,
    string Details, decimal? Price, bool PostToFolio, uint? Version);

public sealed record ConciergeConfirmRequest(string? VendorConfirmation);

public sealed record ConciergeCancelRequest(string Reason);

/// <summary>From an external concierge system: finds the stay by confirmation number or in-house room. Idempotent by ExternalReference.</summary>
public sealed record ExternalConciergeRequest(string ExternalReference, string? ConfirmationNumber, string? RoomNumber, ConciergeServiceType Type,
    DateTime ServiceAtUtc, int Persons, string Details, decimal? Price, bool PostToFolio);

public sealed record ExternalConciergeStatusRequest(ConciergeRequestStatus Status, string? VendorConfirmation, string? Reason);

public sealed record ExternalConciergeResult(Guid Id, string ExternalReference, ConciergeRequestStatus Status, Guid? FolioEntryId);
