using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Guests;
using Pms.Domain.Common;
using D = Pms.Domain.Integrations;

namespace Pms.Application.Features.Integrations;

/// <summary>JSON used on the wire with outside systems and for stored payloads.</summary>
public static class IntegrationJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>
/// The security helpers every interface shares: HMAC request signatures, the card-number guard and redaction for logs and stored payloads.
/// </summary>
public static partial class IntegrationSecurity
{
    public const string SignatureVersion = "v1";
    public static readonly TimeSpan SignatureTolerance = TimeSpan.FromMinutes(5);

    public static string NewSecret() => "whsec_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static string Sha256Hex(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary><c>v1=</c> + hex HMAC-SHA256(secret, timestamp + "." + body).</summary>
    public static string Sign(string secret, long timestamp, string body)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp.ToString(CultureInfo.InvariantCulture)}.{body}"));
        return $"{SignatureVersion}={Convert.ToHexStringLower(mac)}";
    }

    /// <summary>
    /// Checks a signature against any of the given secrets (current and, during a rotation, the previous one), in constant time,
    /// and that the timestamp is within <see cref="SignatureTolerance"/> of now.
    /// </summary>
    public static bool Verify(IEnumerable<string> secrets, string? timestampHeader, string? signatureHeader, string body, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(timestampHeader) || string.IsNullOrWhiteSpace(signatureHeader)) return false;
        if (!long.TryParse(timestampHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ts)) return false;
        var sent = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(ts, 0, 253402300799)).UtcDateTime;
        if ((nowUtc - sent).Duration() > SignatureTolerance) return false;

        // Several signatures may be sent (comma-separated) during a vendor's own rotation.
        var offered = signatureHeader.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var secret in secrets)
        {
            var expected = Encoding.ASCII.GetBytes(Sign(secret, ts, body));
            foreach (var o in offered)
                if (CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(o))) return true;
        }
        return false;
    }

    /// <summary>
    /// True when the text holds something that looks like a payment card number: 13–19 digits (spaces or dashes allowed between them)
    /// that pass the Luhn check. Interfaces refuse such payloads (card_data_not_accepted); only gateway tokens are accepted.
    /// </summary>
    public static bool ContainsCardNumber(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (Match m in CardCandidate().Matches(text))
            if (IsCardNumber(m.Value)) return true;
        return false;
    }

    public static bool IsCardNumber(string candidate)
    {
        var digits = candidate.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
        if (digits.Length is < 13 or > 19) return false;
        if (digits.All(d => d == digits[0])) return false; // 0000…, 1111…: not a card
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i];
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }
            sum += d;
        }
        return sum % 10 == 0;
    }

    private static readonly HashSet<string> SecretFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "secret", "clientSecret", "apiKey", "api_key", "token", "accessToken", "refreshToken", "authorization",
        "cvv", "cvc", "cvv2", "securityCode", "cardNumber", "pan", "number", "paymentToken", "credentials", "credentialsJson", "signature",
    };

    /// <summary>
    /// Makes a body safe to log or store: secret-looking fields become "***", card-number-looking digit runs become "[card]",
    /// email addresses and phone numbers are masked. Non-JSON text gets the pattern rules only.
    /// </summary>
    public static string Redact(string? body)
    {
        if (string.IsNullOrEmpty(body)) return body ?? "";
        string text;
        try
        {
            var node = JsonNode.Parse(body);
            RedactNode(node);
            text = node?.ToJsonString() ?? body;
        }
        catch (JsonException)
        {
            text = body;
        }
        text = CardCandidate().Replace(text, m => IsCardNumber(m.Value) ? "[card]" : m.Value);
        text = Email().Replace(text, m => m.Groups[1].Value[..1] + "***@" + m.Groups[2].Value);
        return text;
    }

    private static void RedactNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    if (SecretFields.Contains(key) && obj[key] is not null and not JsonObject and not JsonArray) obj[key] = "***";
                    else if (key.Contains("phone", StringComparison.OrdinalIgnoreCase) && obj[key] is JsonValue v && v.TryGetValue<string>(out var phone))
                        obj[key] = phone.Length <= 4 ? "***" : new string('*', phone.Length - 4) + phone[^4..];
                    else RedactNode(obj[key]);
                }
                break;
            case JsonArray arr:
                foreach (var item in arr) RedactNode(item);
                break;
        }
    }

    [GeneratedRegex(@"(?<!\d)\d(?:[ -]?\d){12,18}(?!\d)")]
    private static partial Regex CardCandidate();

    [GeneratedRegex(@"\b([A-Za-z0-9._%+-]+)@([A-Za-z0-9.-]+\.[A-Za-z]{2,})\b")]
    private static partial Regex Email();
}

/// <summary>Encrypts integration secrets with the field protector; the owning row's id is the associated data.</summary>
public sealed class IntegrationSecrets(ISensitiveDataProtector protector)
{
    public string Encrypt(string plaintext, Guid ownerId) => Convert.ToBase64String(protector.Encrypt(plaintext, ownerId));
    public string Decrypt(string ciphertext, Guid ownerId) => protector.Decrypt(Convert.FromBase64String(ciphertext), ownerId);
}

// ---------- Adapters ----------

/// <summary>Everything an adapter needs for one call: the config's settings and its decrypted credentials and webhook secret.</summary>
public sealed record AdapterContext(Guid PropertyId, Guid ConfigId, D.IntegrationKind Kind, string Adapter, JsonElement Settings,
    IReadOnlyDictionary<string, string> Credentials, string? WebhookSecret)
{
    public string? Setting(string name) =>
        Settings.ValueKind == JsonValueKind.Object && Settings.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public int? IntSetting(string name) =>
        Settings.ValueKind == JsonValueKind.Object && Settings.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : null;
}

/// <summary>The outcome of one call to an outside system, with what to log (bodies are redacted before they are stored).</summary>
public sealed record AdapterCall(bool Success, int? StatusCode, string? Path, string? RequestBody, string? ResponseBody, string? Error,
    bool Permanent = false, TimeSpan? RetryAfter = null, string? ExternalReference = null)
{
    public static AdapterCall Ok(string? externalReference = null, string? path = null) => new(true, 200, path, null, null, null, ExternalReference: externalReference);
    public static AdapterCall Fail(string error, bool permanent) => new(false, null, null, null, null, error, permanent);
}

/// <summary>An adapter for one kind of interface and one vendor (or the vendor-neutral format). Resolved by kind and key.</summary>
public interface IIntegrationAdapter
{
    D.IntegrationKind Kind { get; }
    string Key { get; }
    string Name { get; }
    string Description { get; }
    bool VendorNeutral { get; }
    Task<AdapterCall> PingAsync(AdapterContext context, CancellationToken cancellationToken);
}

public sealed record OutboxEnvelope(Guid MessageId, string MessageType, string PayloadJson);

/// <summary>An adapter that sends outbox messages (ARI, journals...). The message id is the idempotency key the vendor sees.</summary>
public interface IOutboundAdapter : IIntegrationAdapter
{
    Task<AdapterCall> SendAsync(AdapterContext context, OutboxEnvelope message, CancellationToken cancellationToken);
}

/// <summary>Writes call logs in their own unit of work, so a log survives when the business transaction rolls back.</summary>
public interface IIntegrationLogSink
{
    Task WriteAsync(D.IntegrationLog log, CancellationToken cancellationToken);
}

public sealed class IntegrationAdapters(IEnumerable<IIntegrationAdapter> adapters)
{
    public IReadOnlyList<IIntegrationAdapter> All { get; } = adapters.ToList();

    public IIntegrationAdapter? Find(D.IntegrationKind kind, string key) =>
        All.FirstOrDefault(a => a.Kind == kind && string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));

    public T Require<T>(D.IntegrationConfig config) where T : class, IIntegrationAdapter =>
        Find(config.Kind, config.Adapter) as T
        ?? throw new DomainException($"The adapter '{config.Adapter}' is not available for {config.Kind}.", "adapter_not_found");
}

/// <summary>Loads the selected property's active config of a kind and builds the adapter context (decrypting its secrets).</summary>
public sealed class IntegrationConfigs(IPmsDbContext db, IntegrationSecrets secrets)
{
    public Task<D.IntegrationConfig?> ActiveAsync(D.IntegrationKind kind, CancellationToken ct) =>
        db.IntegrationConfigs.FirstOrDefaultAsync(c => c.Kind == kind && c.IsActive, ct);

    public AdapterContext Context(D.IntegrationConfig config)
    {
        JsonElement settings;
        try
        {
            settings = JsonDocument.Parse(string.IsNullOrWhiteSpace(config.SettingsJson) ? "{}" : config.SettingsJson).RootElement.Clone();
        }
        catch (JsonException)
        {
            settings = JsonDocument.Parse("{}").RootElement.Clone();
        }
        var credentials = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (config.EncryptedCredentials is { } enc)
        {
            using var doc = JsonDocument.Parse(secrets.Decrypt(enc, config.Id));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var p in doc.RootElement.EnumerateObject())
                    credentials[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.GetRawText();
        }
        var webhookSecret = config.EncryptedWebhookSecret is { } ws ? secrets.Decrypt(ws, config.Id) : null;
        return new AdapterContext(config.PropertyId, config.Id, config.Kind, config.Adapter, settings, credentials, webhookSecret);
    }
}

/// <summary>Adds a message to the outbox in the caller's unit of work (the caller saves, in the same transaction as the change).</summary>
public static class IntegrationOutbox
{
    public static D.OutboxMessage Enqueue(IPmsDbContext db, D.IntegrationConfig config, string messageType, string orderingKey, object payload,
        DateTime nowUtc, string? correlationId = null)
    {
        var message = new D.OutboxMessage(config.PropertyId, config.Id, config.Kind, messageType, orderingKey, IntegrationJson.Serialize(payload),
            correlationId, nowUtc);
        db.OutboxMessages.Add(message);
        return message;
    }
}

public static class IntegrationAlerts
{
    public static void Raise(IPmsDbContext db, Guid propertyId, D.IntegrationKind kind, D.AlertSeverity severity, string code, string message,
        string? reference = null, Guid? reservationId = null) =>
        db.IntegrationAlerts.Add(new D.IntegrationAlert(propertyId, kind, severity, code, message, reference, reservationId));
}

public static class IntegrationErrorCodes
{
    public const string CardDataNotAccepted = "card_data_not_accepted";
    public const string MessageIdReused = "message_id_reused";
    public const string InvalidSignature = "invalid_signature";
    public const string NotConfigured = "interface_not_configured";
    public const string MappingMissing = "mapping_missing";
}

/// <summary>Refuses a request that carries what looks like a card number (in any field).</summary>
public static class CardDataGuard
{
    public static void EnsureNone(params string?[] values)
    {
        if (values.Any(IntegrationSecurity.ContainsCardNumber))
            throw new DomainException("Card numbers are not accepted. Send the payment gateway's token instead.", IntegrationErrorCodes.CardDataNotAccepted);
    }

    public static void EnsureNone(object request) => EnsureNone(IntegrationJson.Serialize(request));
}
