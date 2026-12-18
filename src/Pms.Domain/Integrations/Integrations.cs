using Pms.Domain.Common;
using Pms.Domain.Reservations;

namespace Pms.Domain.Integrations;

// Phase 9 (doc 9(a)–(f)): interfaces to outside systems. Configuration and mappings are audited business data; the outbox, inbox and
// call log are technical records (high volume, no business data of their own, not audited row by row).

public enum IntegrationKind { Pos = 1, Accounting = 2, ChannelManager = 3, Ibe = 4, PaymentGateway = 5, Concierge = 6 }

/// <summary>
/// One outside system connected to a property: which adapter talks to it, its non-secret settings (JSON) and its credentials, which are
/// encrypted (AES-GCM, this row's id as associated data) and never returned. At most one active config per property and kind.
/// </summary>
public class IntegrationConfig : BaseEntity, IPropertyScoped
{
    public const int MaxSettingsLength = 8000;

    private IntegrationConfig() { }

    public IntegrationConfig(Guid propertyId, IntegrationKind kind, string adapter, string name, string settingsJson)
    {
        PropertyId = propertyId;
        Kind = kind;
        Update(adapter, name, settingsJson);
    }

    public Guid PropertyId { get; private set; }
    public IntegrationKind Kind { get; private set; }
    public string Adapter { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public string SettingsJson { get; private set; } = "{}";
    [AuditIgnore] public string? EncryptedCredentials { get; private set; }
    public DateTime? CredentialsChangedAtUtc { get; private set; }
    /// <summary>Secret used to verify the vendor's webhook signatures and to sign what the PMS sends (encrypted).</summary>
    [AuditIgnore] public string? EncryptedWebhookSecret { get; private set; }
    public bool IsActive { get; private set; } = true;
    public DateTime? LastTestedAtUtc { get; private set; }
    public bool? LastTestOk { get; private set; }
    public string? LastTestMessage { get; private set; }

    public void Update(string adapter, string name, string settingsJson)
    {
        Adapter = adapter.Trim().ToLowerInvariant();
        Name = name.Trim();
        SettingsJson = string.IsNullOrWhiteSpace(settingsJson) ? "{}" : settingsJson.Trim();
        if (SettingsJson.Length > MaxSettingsLength) throw new DomainException("The settings are too long.");
    }

    public void SetCredentials(string? encrypted, DateTime nowUtc)
    {
        EncryptedCredentials = encrypted;
        CredentialsChangedAtUtc = nowUtc;
    }

    public void SetWebhookSecret(string encrypted) => EncryptedWebhookSecret = encrypted;
    public void SetActive(bool active) => IsActive = active;

    public void RecordTest(bool ok, string? message, DateTime nowUtc)
    {
        LastTestOk = ok;
        LastTestMessage = message is { Length: > 300 } ? message[..300] : message;
        LastTestedAtUtc = nowUtc;
    }
}

public enum OutboxStatus { Pending = 0, Sending = 1, Sent = 2, Failed = 3, DeadLetter = 4, Discarded = 5 }

/// <summary>
/// A message to send to an outside system, written in the same transaction as the change it reports. The dispatcher sends due messages
/// in order per <see cref="OrderingKey"/>, retrying with backoff; after <see cref="MaxAttempts"/> it becomes a dead letter.
/// </summary>
public class OutboxMessage : ITechnicalRecord
{
    public const int MaxAttempts = 10;
    public const int MaxErrorLength = 1000;

    private OutboxMessage() { }

    public OutboxMessage(Guid propertyId, Guid configId, IntegrationKind kind, string messageType, string orderingKey, string payloadJson,
        string? correlationId, DateTime nowUtc)
    {
        Id = Guid.CreateVersion7();
        PropertyId = propertyId;
        ConfigId = configId;
        Kind = kind;
        MessageType = messageType;
        OrderingKey = orderingKey;
        PayloadJson = payloadJson;
        CorrelationId = correlationId;
        Status = OutboxStatus.Pending;
        CreatedAtUtc = nowUtc;
        NextAttemptAtUtc = nowUtc;
    }

    public Guid Id { get; private set; }
    public Guid PropertyId { get; private set; }
    public Guid ConfigId { get; private set; }
    public IntegrationKind Kind { get; private set; }
    public string MessageType { get; private set; } = default!;
    public string OrderingKey { get; private set; } = default!;
    public string PayloadJson { get; private set; } = default!;
    public string? CorrelationId { get; private set; }
    public OutboxStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public DateTime? LastAttemptAtUtc { get; private set; }
    public string? LastError { get; private set; }
    public string? ExternalReference { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? SentAtUtc { get; private set; }
    /// <summary>Who retried or discarded it by hand, and why.</summary>
    public Guid? HandledBy { get; private set; }
    public string? HandledReason { get; private set; }

    public bool IsOpen => Status is OutboxStatus.Pending or OutboxStatus.Sending or OutboxStatus.Failed;

    /// <summary>Retry delays: 30 s, 1, 2, 4, 8, 16, 32 minutes, then hourly (about 4 hours over 10 attempts).</summary>
    public static TimeSpan Backoff(int attempts) =>
        attempts <= 0 ? TimeSpan.Zero : attempts >= 8 ? TimeSpan.FromHours(1) : TimeSpan.FromSeconds(30 * Math.Pow(2, attempts - 1));

    /// <summary>A newer snapshot replaces the payload of a message not yet tried (coalescing: one message per key, latest data).</summary>
    public bool TryReplacePayload(string payloadJson)
    {
        if (Status != OutboxStatus.Pending || Attempts > 0) return false;
        PayloadJson = payloadJson;
        return true;
    }

    public void MarkSending(DateTime nowUtc)
    {
        Status = OutboxStatus.Sending;
        Attempts++;
        LastAttemptAtUtc = nowUtc;
    }

    public void MarkSent(string? externalReference, DateTime nowUtc)
    {
        Status = OutboxStatus.Sent;
        ExternalReference = externalReference is { Length: > 200 } ? externalReference[..200] : externalReference;
        LastError = null;
        SentAtUtc = nowUtc;
    }

    /// <summary>A failed attempt: permanent errors (and the last attempt) go to the dead-letter list, others wait for the next try.</summary>
    public void MarkFailed(string error, bool permanent, TimeSpan? retryAfter, DateTime nowUtc)
    {
        LastError = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;
        if (permanent || Attempts >= MaxAttempts)
        {
            Status = OutboxStatus.DeadLetter;
            return;
        }
        Status = OutboxStatus.Failed;
        var wait = Backoff(Attempts);
        if (retryAfter is { } r && r > wait) wait = r;
        NextAttemptAtUtc = nowUtc + wait;
    }

    /// <summary>A message left in Sending (the worker stopped mid-call) goes back to the queue; the vendor sees the same id again.</summary>
    public void RecoverStuck(DateTime nowUtc)
    {
        if (Status != OutboxStatus.Sending) return;
        Status = OutboxStatus.Failed;
        LastError = "The sender stopped before the result was known; sending again with the same message id.";
        NextAttemptAtUtc = nowUtc;
    }

    public void Retry(Guid by, string reason, DateTime nowUtc)
    {
        if (Status is not (OutboxStatus.DeadLetter or OutboxStatus.Failed))
            throw new DomainException("Only failed or dead-letter messages can be retried.", "message_not_retryable");
        Status = OutboxStatus.Pending;
        Attempts = 0;
        NextAttemptAtUtc = nowUtc;
        HandledBy = by;
        HandledReason = reason.Trim();
    }

    public void Discard(Guid by, string reason)
    {
        if (Status is OutboxStatus.Sent or OutboxStatus.Discarded or OutboxStatus.Sending)
            throw new DomainException($"A {Status} message cannot be discarded.", "message_not_discardable");
        Status = OutboxStatus.Discarded;
        HandledBy = by;
        HandledReason = reason.Trim();
    }
}

public enum InboxStatus { Received = 0, Processed = 1, Failed = 2, Ignored = 3 }

/// <summary>
/// An incoming message (webhook, POS posting, booking). Unique per config and external message id: a replay returns the stored result and
/// changes nothing; the same id with another body is refused.
/// </summary>
public class InboxMessage : ITechnicalRecord
{
    public const int MaxPayloadLength = 64_000;

    private InboxMessage() { }

    public InboxMessage(Guid propertyId, Guid? configId, Guid? apiClientId, IntegrationKind kind, string source, string externalId, string messageType,
        string bodyHash, string payloadJson, DateTime nowUtc)
    {
        Id = Guid.CreateVersion7();
        PropertyId = propertyId;
        ConfigId = configId;
        ApiClientId = apiClientId;
        Kind = kind;
        Source = source;
        ExternalId = externalId;
        MessageType = messageType;
        BodyHash = bodyHash;
        PayloadJson = payloadJson.Length > MaxPayloadLength ? payloadJson[..MaxPayloadLength] : payloadJson;
        Status = InboxStatus.Received;
        ReceivedAtUtc = nowUtc;
    }

    public Guid Id { get; private set; }
    public Guid PropertyId { get; private set; }
    public Guid? ConfigId { get; private set; }
    public Guid? ApiClientId { get; private set; }
    public IntegrationKind Kind { get; private set; }
    /// <summary>Uniqueness scope: the config id or API client id (as text).</summary>
    public string Source { get; private set; } = default!;
    public string ExternalId { get; private set; } = default!;
    public string MessageType { get; private set; } = default!;
    public string BodyHash { get; private set; } = default!;
    /// <summary>The body as received, redacted (no card data, secrets or signatures).</summary>
    public string PayloadJson { get; private set; } = default!;
    /// <summary>The full body, encrypted (this row's id as associated data), so a failed message can be processed again after a fix.</summary>
    public string? EncryptedPayload { get; private set; }
    public InboxStatus Status { get; private set; }

    public void SetEncryptedPayload(string encrypted) => EncryptedPayload = encrypted;
    public int Attempts { get; private set; }
    public int? ResultStatusCode { get; private set; }
    public string? ResultJson { get; private set; }
    public string? Error { get; private set; }
    public DateTime ReceivedAtUtc { get; private set; }
    public DateTime? ProcessedAtUtc { get; private set; }
    public Guid? HandledBy { get; private set; }

    public void MarkProcessed(int statusCode, string resultJson, DateTime nowUtc)
    {
        Status = InboxStatus.Processed;
        Attempts++;
        ResultStatusCode = statusCode;
        ResultJson = resultJson;
        Error = null;
        ProcessedAtUtc = nowUtc;
    }

    public void MarkFailed(int statusCode, string error, string? resultJson, DateTime nowUtc)
    {
        Status = InboxStatus.Failed;
        Attempts++;
        ResultStatusCode = statusCode;
        ResultJson = resultJson;
        Error = error.Length > 1000 ? error[..1000] : error;
        ProcessedAtUtc = nowUtc;
    }

    public void MarkIgnored(Guid by, string reason, DateTime nowUtc)
    {
        if (Status == InboxStatus.Processed) throw new DomainException("A processed message cannot be ignored.", "message_not_discardable");
        Status = InboxStatus.Ignored;
        Error = reason.Trim();
        HandledBy = by;
        ProcessedAtUtc = nowUtc;
    }

    public void Reprocessing(Guid by)
    {
        if (Status != InboxStatus.Failed) throw new DomainException("Only failed messages can be processed again.", "message_not_retryable");
        HandledBy = by;
    }
}

public enum IntegrationDirection { Inbound = 1, Outbound = 2 }

/// <summary>One call to or from an outside system. Bodies are redacted and cut to 8 KB. Purged after 90 days (approved default 13).</summary>
public class IntegrationLog : ITechnicalRecord
{
    public const int MaxBodyLength = 8192;
    public const int RetentionDays = 90;

    private IntegrationLog() { }

    public IntegrationLog(Guid propertyId, Guid? configId, IntegrationKind kind, IntegrationDirection direction, string operation, string? path,
        int? statusCode, bool success, long durationMs, int attempt, string? requestBody, string? responseBody, string? error,
        Guid? outboxId, Guid? inboxId, string? correlationId, DateTime nowUtc)
    {
        PropertyId = propertyId;
        ConfigId = configId;
        Kind = kind;
        Direction = direction;
        Operation = Clip(operation, 100)!;
        Path = Clip(path, 300);
        StatusCode = statusCode;
        Success = success;
        DurationMs = durationMs;
        Attempt = attempt;
        RequestBody = Clip(requestBody, MaxBodyLength);
        ResponseBody = Clip(responseBody, MaxBodyLength);
        Error = Clip(error, 1000);
        OutboxId = outboxId;
        InboxId = inboxId;
        CorrelationId = Clip(correlationId, 64);
        CreatedAtUtc = nowUtc;
    }

    public long Id { get; private set; }
    public Guid PropertyId { get; private set; }
    public Guid? ConfigId { get; private set; }
    public IntegrationKind Kind { get; private set; }
    public IntegrationDirection Direction { get; private set; }
    public string Operation { get; private set; } = default!;
    public string? Path { get; private set; }
    public int? StatusCode { get; private set; }
    public bool Success { get; private set; }
    public long DurationMs { get; private set; }
    public int Attempt { get; private set; }
    public string? RequestBody { get; private set; }
    public string? ResponseBody { get; private set; }
    public string? Error { get; private set; }
    public Guid? OutboxId { get; private set; }
    public Guid? InboxId { get; private set; }
    public string? CorrelationId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    private static string? Clip(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}

public enum AlertSeverity { Info = 1, Warning = 2, Critical = 3 }

/// <summary>Something a person should look at: a channel overbooking, a payment dispute, a failed refund, a dead letter.</summary>
public class IntegrationAlert : BaseEntity, IPropertyScoped
{
    private IntegrationAlert() { }

    public IntegrationAlert(Guid propertyId, IntegrationKind kind, AlertSeverity severity, string code, string message, string? reference,
        Guid? reservationId)
    {
        PropertyId = propertyId;
        Kind = kind;
        Severity = severity;
        Code = code;
        Message = message.Length > 500 ? message[..500] : message;
        Reference = reference is { Length: > 100 } ? reference[..100] : reference;
        ReservationId = reservationId;
    }

    public Guid PropertyId { get; private set; }
    public IntegrationKind Kind { get; private set; }
    public AlertSeverity Severity { get; private set; }
    public string Code { get; private set; } = default!;
    public string Message { get; private set; } = default!;
    public string? Reference { get; private set; }
    public Guid? ReservationId { get; private set; }
    public DateTime? AcknowledgedAtUtc { get; private set; }
    public Guid? AcknowledgedBy { get; private set; }

    public void Acknowledge(Guid by, DateTime nowUtc)
    {
        if (AcknowledgedAtUtc is not null) return;
        AcknowledgedAtUtc = nowUtc;
        AcknowledgedBy = by;
    }
}

// ---------- POS (9a) ----------

public enum OutletItemCategory { Food = 1, Beverage = 2, Minibar = 3, Merchandise = 4, Misc = 5, ServiceCharge = 6, Tip = 7 }

/// <summary>A sales outlet (restaurant, bar, minibar, shop) whose POS posts to guest folios.</summary>
public class Outlet : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private readonly List<OutletItemMapping> _mappings = [];

    private Outlet() { }

    public Outlet(Guid propertyId, string code, string name, Guid defaultTransactionCodeId, bool amountsIncludeTax)
    {
        PropertyId = propertyId;
        Update(code, name, defaultTransactionCodeId, amountsIncludeTax);
    }

    public Guid PropertyId { get; private set; }
    public string Code { get; private set; } = default!;
    public string Name { get; private set; } = default!;
    public Guid DefaultTransactionCodeId { get; private set; }
    /// <summary>The POS sends tax-inclusive amounts (default: tax-exclusive, approved default 11).</summary>
    public bool AmountsIncludeTax { get; private set; }
    public IReadOnlyList<OutletItemMapping> Mappings => _mappings;

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Update(string code, string name, Guid defaultTransactionCodeId, bool amountsIncludeTax)
    {
        Code = code.Trim().ToUpperInvariant();
        Name = name.Trim();
        DefaultTransactionCodeId = defaultTransactionCodeId;
        AmountsIncludeTax = amountsIncludeTax;
    }

    /// <summary>Replaces the category → transaction code map; returns the rows removed (link rows may be deleted).</summary>
    public IReadOnlyList<OutletItemMapping> SetMappings(IReadOnlyDictionary<OutletItemCategory, Guid> map)
    {
        var removed = _mappings.Where(m => !map.TryGetValue(m.Category, out var code) || code != m.TransactionCodeId).ToList();
        foreach (var r in removed) _mappings.Remove(r);
        foreach (var (category, code) in map)
            if (!_mappings.Any(m => m.Category == category)) _mappings.Add(new OutletItemMapping(PropertyId, Id, category, code));
        return removed;
    }

    public Guid CodeFor(OutletItemCategory category) =>
        _mappings.FirstOrDefault(m => m.Category == category)?.TransactionCodeId ?? DefaultTransactionCodeId;

    public void SetActive(bool active) => IsActive = active;
}

public class OutletItemMapping : IPropertyScoped
{
    private OutletItemMapping() { }

    internal OutletItemMapping(Guid propertyId, Guid outletId, OutletItemCategory category, Guid transactionCodeId)
    {
        Id = Guid.CreateVersion7();
        PropertyId = propertyId;
        OutletId = outletId;
        Category = category;
        TransactionCodeId = transactionCodeId;
    }

    public Guid Id { get; private set; }
    public Guid PropertyId { get; private set; }
    public Guid OutletId { get; private set; }
    public OutletItemCategory Category { get; private set; }
    public Guid TransactionCodeId { get; private set; }
}

// ---------- Channel manager (9c) ----------

public enum ChannelMappingKind { RoomType = 1, RatePlan = 2, Channel = 3 }

/// <summary>
/// A PMS room type, rate plan (for one room type) or channel and its code at the channel manager. Link rows: replaced, not versioned.
/// </summary>
public class ChannelMapping : IPropertyScoped
{
    private ChannelMapping() { }

    public ChannelMapping(Guid propertyId, Guid configId, ChannelMappingKind kind, Guid localId, Guid? roomTypeId, string externalCode)
    {
        Id = Guid.CreateVersion7();
        PropertyId = propertyId;
        ConfigId = configId;
        Kind = kind;
        LocalId = localId;
        RoomTypeId = kind == ChannelMappingKind.RatePlan ? roomTypeId ?? throw new DomainException("A rate mapping needs its room type.") : null;
        ExternalCode = externalCode.Trim();
        if (ExternalCode.Length is 0 or > 64) throw new DomainException("The external code must be 1 to 64 characters.");
    }

    public Guid Id { get; private set; }
    public Guid PropertyId { get; private set; }
    public Guid ConfigId { get; private set; }
    public ChannelMappingKind Kind { get; private set; }
    /// <summary>The room type, rate plan or channel id.</summary>
    public Guid LocalId { get; private set; }
    /// <summary>For rate mappings: the room type the rate code is sold with.</summary>
    public Guid? RoomTypeId { get; private set; }
    public string ExternalCode { get; private set; } = default!;
}

// ---------- Accounting (9b). Insert-only ----------

public enum AccountingExportStatus { Created = 1, Delivered = 2 }

/// <summary>A daily journal built from a closed day's summaries. Never changed: exporting again creates the next version.</summary>
public class AccountingExport : BaseEntity, IPropertyScoped, IImmutableFinancialEntity
{
    private AccountingExport() { }

    public AccountingExport(Guid propertyId, DateOnly businessDate, int version, string adapter, decimal totalDebit, decimal totalCredit,
        int lines, int unmappedLines, string? warnings, Guid documentId, string fileName, string currencyCode, DateTime nowUtc)
    {
        if (totalDebit != totalCredit) throw new DomainException("A journal must balance: debits and credits differ.", "journal_not_balanced");
        PropertyId = propertyId;
        BusinessDate = businessDate;
        ExportVersion = version;
        Adapter = adapter;
        TotalDebit = totalDebit;
        TotalCredit = totalCredit;
        Lines = lines;
        UnmappedLines = unmappedLines;
        Warnings = warnings is { Length: > 2000 } ? warnings[..2000] : warnings;
        DocumentId = documentId;
        FileName = fileName;
        CurrencyCode = currencyCode;
        PostedAtUtc = nowUtc;
    }

    public Guid PropertyId { get; private set; }
    public DateOnly BusinessDate { get; private set; }
    public int ExportVersion { get; private set; }
    public string Adapter { get; private set; } = default!;
    public decimal TotalDebit { get; private set; }
    public decimal TotalCredit { get; private set; }
    public int Lines { get; private set; }
    public int UnmappedLines { get; private set; }
    public string? Warnings { get; private set; }
    /// <summary>The CSV in the document store.</summary>
    public Guid DocumentId { get; private set; }
    public string FileName { get; private set; } = default!;
    public string CurrencyCode { get; private set; } = default!;
    public DateTime PostedAtUtc { get; private set; }
}

// ---------- Payment gateway (9e) ----------

public enum StoredCardStatus { Active = 1, Removed = 2 }

/// <summary>
/// A card kept at the payment gateway. The PMS holds only the gateway's token (encrypted), the brand, the last 4 digits and the expiry:
/// never the card number or security code.
/// </summary>
public class StoredCard : BaseEntity, IPropertyScoped
{
    private StoredCard() { }

    public StoredCard(Guid propertyId, Guid? guestId, Guid? reservationId, string adapter, string encryptedToken, string? brand, string? last4,
        int? expMonth, int? expYear, string? holderName)
    {
        if (guestId is null && reservationId is null) throw new DomainException("A card belongs to a guest or a reservation.");
        if (last4 is not null && (last4.Length != 4 || !last4.All(char.IsAsciiDigit))) throw new DomainException("Last 4 must be four digits.");
        if (expMonth is < 1 or > 12) throw new DomainException("The expiry month must be 1 to 12.");
        PropertyId = propertyId;
        GuestId = guestId;
        ReservationId = reservationId;
        Adapter = adapter;
        EncryptedToken = encryptedToken;
        Brand = brand is { Length: > 20 } ? brand[..20] : brand;
        Last4 = last4;
        ExpMonth = expMonth;
        ExpYear = expYear;
        HolderName = holderName is { Length: > 100 } ? holderName[..100] : holderName?.Trim();
        Status = StoredCardStatus.Active;
    }

    public Guid PropertyId { get; private set; }
    public Guid? GuestId { get; private set; }
    public Guid? ReservationId { get; private set; }
    public string Adapter { get; private set; } = default!;
    [AuditIgnore] public string EncryptedToken { get; private set; } = default!;
    public string? Brand { get; private set; }
    public string? Last4 { get; private set; }
    public int? ExpMonth { get; private set; }
    public int? ExpYear { get; private set; }
    public string? HolderName { get; private set; }
    public StoredCardStatus Status { get; private set; }
    public DateTime? RemovedAtUtc { get; private set; }

    public bool IsExpired(DateOnly today) => ExpYear is { } y && ExpMonth is { } m && new DateOnly(y, m, 1).AddMonths(1) <= today;

    public void Remove(DateTime nowUtc)
    {
        Status = StoredCardStatus.Removed;
        RemovedAtUtc = nowUtc;
    }
}

public enum DisputeStatus { Open = 1, Won = 2, Lost = 3 }

/// <summary>A chargeback reported by the gateway. Recorded and raised as an alert; nothing is posted to a folio by itself (default 9).</summary>
public class PaymentDispute : BaseEntity, IPropertyScoped
{
    private PaymentDispute() { }

    public PaymentDispute(Guid propertyId, string gatewayReference, string? disputeReference, decimal amount, string currencyCode, string? reason,
        Guid? folioEntryId)
    {
        PropertyId = propertyId;
        GatewayReference = gatewayReference;
        DisputeReference = disputeReference;
        Amount = amount;
        CurrencyCode = currencyCode;
        Reason = reason is { Length: > 200 } ? reason[..200] : reason;
        FolioEntryId = folioEntryId;
        Status = DisputeStatus.Open;
    }

    public Guid PropertyId { get; private set; }
    public string GatewayReference { get; private set; } = default!;
    public string? DisputeReference { get; private set; }
    public decimal Amount { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public string? Reason { get; private set; }
    public Guid? FolioEntryId { get; private set; }
    public DisputeStatus Status { get; private set; }

    public void Close(DisputeStatus status) => Status = status;
}

// ---------- Concierge (9f) ----------

public enum ConciergeServiceType { Transport = 1, Tour = 2, Restaurant = 3, Spa = 4, Other = 5 }
public enum ConciergeRequestStatus { Requested = 1, Confirmed = 2, Completed = 3, Cancelled = 4 }

public class ConciergeVendor : BaseEntity, IPropertyScoped, ISoftDeletable
{
    private ConciergeVendor() { }

    public ConciergeVendor(Guid propertyId, string name, ConciergeServiceType type, string? contact, Guid? transactionCodeId, string? notes)
    {
        PropertyId = propertyId;
        Update(name, type, contact, transactionCodeId, notes);
    }

    public Guid PropertyId { get; private set; }
    public string Name { get; private set; } = default!;
    public ConciergeServiceType Type { get; private set; }
    public string? Contact { get; private set; }
    /// <summary>The charge code used when a request is posted to the folio.</summary>
    public Guid? TransactionCodeId { get; private set; }
    public string? Notes { get; private set; }

    public bool IsActive { get; private set; } = true;
    public DateTime? DeactivatedAtUtc { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    public void Update(string name, ConciergeServiceType type, string? contact, Guid? transactionCodeId, string? notes)
    {
        Name = name.Trim();
        Type = type;
        Contact = string.IsNullOrWhiteSpace(contact) ? null : contact.Trim();
        TransactionCodeId = transactionCodeId;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
    }

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>A guest service request (transport, tour, restaurant booking...). The charge, if any, posts once when it is completed.</summary>
public class ConciergeRequest : BaseEntity, IPropertyScoped
{
    private ConciergeRequest() { }

    public ConciergeRequest(Guid propertyId, Guid reservationId, Guid? guestId, ConciergeServiceType type, Guid? vendorId, DateTime serviceAtUtc,
        int persons, string details, decimal? price, string currencyCode, bool postToFolio, string? externalReference)
    {
        PropertyId = propertyId;
        ReservationId = reservationId;
        GuestId = guestId;
        Status = ConciergeRequestStatus.Requested;
        CurrencyCode = currencyCode;
        ExternalReference = externalReference;
        Update(type, vendorId, serviceAtUtc, persons, details, price, postToFolio);
    }

    public Guid PropertyId { get; private set; }
    public Guid ReservationId { get; private set; }
    public Guid? GuestId { get; private set; }
    public ConciergeServiceType Type { get; private set; }
    public Guid? VendorId { get; private set; }
    public DateTime ServiceAtUtc { get; private set; }
    public int Persons { get; private set; }
    public string Details { get; private set; } = default!;
    public decimal? Price { get; private set; }
    public string CurrencyCode { get; private set; } = default!;
    public bool PostToFolio { get; private set; }
    public ConciergeRequestStatus Status { get; private set; }
    public string? VendorConfirmation { get; private set; }
    public string? ExternalReference { get; private set; }
    public Guid? FolioEntryId { get; private set; }
    public string? CancelReason { get; private set; }

    public bool IsOpen => Status is ConciergeRequestStatus.Requested or ConciergeRequestStatus.Confirmed;

    public void Update(ConciergeServiceType type, Guid? vendorId, DateTime serviceAtUtc, int persons, string details, decimal? price, bool postToFolio)
    {
        if (!IsOpen) throw new DomainException($"A {Status} request cannot be changed.", "concierge_closed");
        if (persons is < 1 or > 100) throw new DomainException("Persons must be 1 to 100.");
        if (price is < 0m) throw new DomainException("The price cannot be negative.");
        if (postToFolio && price is null or 0m) throw new DomainException("Give a price to post it to the folio.");
        Type = type;
        VendorId = vendorId;
        ServiceAtUtc = serviceAtUtc;
        Persons = persons;
        Details = details.Trim();
        Price = price;
        PostToFolio = postToFolio;
    }

    public void Confirm(string? vendorConfirmation)
    {
        if (Status != ConciergeRequestStatus.Requested) throw new DomainException($"A {Status} request cannot be confirmed.", "concierge_closed");
        Status = ConciergeRequestStatus.Confirmed;
        VendorConfirmation = string.IsNullOrWhiteSpace(vendorConfirmation) ? null : vendorConfirmation.Trim();
    }

    public void Complete()
    {
        if (!IsOpen) throw new DomainException($"A {Status} request cannot be completed.", "concierge_closed");
        Status = ConciergeRequestStatus.Completed;
    }

    public void Cancel(string reason)
    {
        if (Status == ConciergeRequestStatus.Cancelled) throw new DomainException("The request is already cancelled.", "concierge_closed");
        Status = ConciergeRequestStatus.Cancelled;
        CancelReason = reason.Trim();
    }

    public void Posted(Guid folioEntryId) => FolioEntryId = folioEntryId;
}
