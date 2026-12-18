using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Integrations;
using Pms.Contracts.Integrations;
using Pms.Infrastructure.Persistence;
using D = Pms.Domain.Integrations;

namespace Pms.Infrastructure.Integrations;

/// <summary>Writes call logs in a fresh scope and transaction: a log survives when the business transaction rolls back.</summary>
internal sealed class IntegrationLogSink(IServiceScopeFactory scopes) : IIntegrationLogSink
{
    public async Task WriteAsync(D.IntegrationLog log, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        db.IntegrationLogs.Add(log);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---------- Vendor-neutral adapters ----------

/// <summary>
/// Inbound-only interfaces (POS, booking engine, external concierge): the vendor calls the PMS API with its interface key,
/// so there is nothing to send. Settings: allowedOrigins (booking engine CORS), notes.
/// </summary>
internal sealed class InboundApiAdapter(D.IntegrationKind kind, string name, string description) : IIntegrationAdapter
{
    public D.IntegrationKind Kind => kind;
    public string Key => "pms-api";
    public string Name => name;
    public string Description => description;
    public bool VendorNeutral => true;
    public Task<AdapterCall> PingAsync(AdapterContext context, CancellationToken cancellationToken) => Task.FromResult(AdapterCall.Ok());
}

/// <summary>
/// The vendor-neutral outbound format: each outbox message is POSTed as JSON to settings.url, signed like inbound calls
/// (X-Pms-Timestamp, X-Pms-Signature = v1=HMAC-SHA256(webhook secret, timestamp + "." + body)), with Idempotency-Key = message id.
/// 2xx = sent; 408, 429 and 5xx = retry (Retry-After honoured); other 4xx = permanent.
/// </summary>
internal sealed class GenericJsonAdapter(D.IntegrationKind kind, IHttpClientFactory http, IDateTimeProvider clock) : IOutboundAdapter
{
    public const string HttpClientName = "integrations";

    public D.IntegrationKind Kind => kind;
    public string Key => "generic-json";
    public string Name => "Generic JSON webhook";
    public string Description => "POSTs each message as signed JSON to the URL in the settings (\"url\"). For middleware or vendors that accept webhooks.";
    public bool VendorNeutral => true;

    public Task<AdapterCall> PingAsync(AdapterContext context, CancellationToken cancellationToken) =>
        PostAsync(context, "ping", Guid.CreateVersion7(), "{\"type\":\"ping\"}", cancellationToken);

    public Task<AdapterCall> SendAsync(AdapterContext context, OutboxEnvelope message, CancellationToken cancellationToken) =>
        PostAsync(context, message.MessageType, message.MessageId, message.PayloadJson, cancellationToken);

    private async Task<AdapterCall> PostAsync(AdapterContext context, string type, Guid id, string body, CancellationToken ct)
    {
        var url = context.Setting("url");
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            return AdapterCall.Fail("Set \"url\" in the interface settings.", permanent: false);
        if (uri.Scheme == "http" && !uri.IsLoopback)
            return AdapterCall.Fail("Use an https URL.", permanent: true);
        var envelope = $"{{\"id\":\"{id}\",\"type\":\"{type}\",\"propertyId\":\"{context.PropertyId}\",\"data\":{body}}}";
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(envelope, Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation(InterfaceHeaders.IdempotencyKey, id.ToString());
        if (context.WebhookSecret is { } secret)
        {
            var ts = new DateTimeOffset(DateTime.SpecifyKind(clock.UtcNow, DateTimeKind.Utc)).ToUnixTimeSeconds();
            request.Headers.TryAddWithoutValidation(InterfaceHeaders.Timestamp, ts.ToString(CultureInfo.InvariantCulture));
            request.Headers.TryAddWithoutValidation(InterfaceHeaders.Signature, IntegrationSecurity.Sign(secret, ts, envelope));
        }
        if (context.Credentials.TryGetValue("bearerToken", out var bearer)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (context.Credentials.TryGetValue("apiKey", out var apiKey)) request.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);

        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            var code = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
                return new AdapterCall(true, code, uri.AbsolutePath, envelope, text, null, ExternalReference: Reference(text));
            var retryable = code is 408 or 429 || code >= 500;
            var retryAfter = response.Headers.RetryAfter?.Delta;
            return new AdapterCall(false, code, uri.AbsolutePath, envelope, text, $"HTTP {code} {response.ReasonPhrase}", !retryable, retryAfter);
        }
        catch (HttpRequestException ex)
        {
            return new AdapterCall(false, null, uri.AbsolutePath, envelope, null, ex.HttpRequestError.ToString(), false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new AdapterCall(false, (int)HttpStatusCode.RequestTimeout, uri.AbsolutePath, envelope, null, "Timed out.", false);
        }
    }

    /// <summary>The vendor's id for the message, when the response is JSON with "id" or "reference".</summary>
    private static string? Reference(string text)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            foreach (var name in new[] { "reference", "id" })
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v)
                    && v.ValueKind == System.Text.Json.JsonValueKind.String)
                    return v.GetString() is { Length: <= 100 } s ? s : null;
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }
}

/// <summary>The default accounting adapter: the daily journal is a CSV kept with the export; the accountant downloads or imports it.</summary>
internal sealed class CsvAccountingAdapter : IOutboundAdapter
{
    public D.IntegrationKind Kind => D.IntegrationKind.Accounting;
    public string Key => "csv";
    public string Name => "CSV journal file";
    public string Description => "One balanced journal per business date as CSV (date, GL account, description, debit, credit). Download it under Billing › Accounting exports.";
    public bool VendorNeutral => true;
    public Task<AdapterCall> PingAsync(AdapterContext context, CancellationToken cancellationToken) => Task.FromResult(AdapterCall.Ok());

    public Task<AdapterCall> SendAsync(AdapterContext context, OutboxEnvelope message, CancellationToken cancellationToken) =>
        Task.FromResult(AdapterCall.Ok("file", "csv"));
}

/// <summary>
/// The development payment gateway (approved default: used when no payment interface is active). Its test picker issues tokens for
/// named scenarios, so nobody types a card number anywhere. Tokens starting with "decline" are declined.
/// </summary>
internal sealed class FakePaymentGatewayAdapter : IPaymentGatewayAdapter
{
    private static readonly Billing.FakePaymentGateway Fake = new();
    private static readonly string[] Scenarios = ["visa-approve", "mastercard-approve", "decline", "expired"];

    public D.IntegrationKind Kind => D.IntegrationKind.PaymentGateway;
    public string Key => PaymentAdapters.Default;
    public string Name => "Test gateway (no real payments)";
    public string Description => "Approves or declines test tokens; never moves money. For development, training and tests.";
    public bool VendorNeutral => true;
    public Task<AdapterCall> PingAsync(AdapterContext context, CancellationToken cancellationToken) => Task.FromResult(AdapterCall.Ok());

    public Task<GatewayResult> ChargeAsync(AdapterContext context, GatewayChargeRequest request, CancellationToken ct) => Fake.ChargeAsync(request, ct);
    public Task<GatewayResult> RefundAsync(AdapterContext context, string reference, decimal amount, string currencyCode, CancellationToken ct) =>
        Fake.RefundAsync(reference, amount, currencyCode, ct);
    public Task<GatewayResult> VoidAsync(AdapterContext context, string reference, CancellationToken ct) => Fake.VoidAsync(reference, ct);
    public Task<GatewayResult> AuthorizeAsync(AdapterContext context, GatewayChargeRequest request, CancellationToken ct) => Fake.AuthorizeAsync(request, ct);
    public Task<GatewayResult> CaptureAsync(AdapterContext context, string reference, decimal amount, string currencyCode, CancellationToken ct) =>
        Fake.CaptureAsync(reference, amount, currencyCode, ct);
    public Task<GatewayResult> ReleaseAsync(AdapterContext context, string reference, CancellationToken ct) => Fake.ReleaseAsync(reference, ct);

    public CardSessionResponse CardSession(AdapterContext context) => new(Key, "test-picker", null, Scenarios);

    public TokenizedCard? TestToken(string scenario)
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var year = DateTime.UtcNow.Year;
        return scenario.Trim().ToLowerInvariant() switch
        {
            "visa-approve" => new TokenizedCard($"tok_visa_4242_{suffix}", "Visa", "4242", 12, year + 3),
            "mastercard-approve" => new TokenizedCard($"mc_tok_4444_{suffix}", "Mastercard", "4444", 12, year + 3),
            "decline" => new TokenizedCard($"decline_tok_0002_{suffix}", "Visa", "0002", 12, year + 3),
            "expired" => new TokenizedCard($"tok_visa_0069_{suffix}", "Visa", "0069", 1, year - 1),
            _ => throw new Domain.Common.DomainException($"Unknown test scenario. Use one of: {string.Join(", ", Scenarios)}."),
        };
    }
}

public static class IntegrationServiceCollection
{
    public static IServiceCollection AddIntegrations(this IServiceCollection services)
    {
        services.AddHttpClient(GenericJsonAdapter.HttpClientName, c =>
        {
            c.Timeout = TimeSpan.FromSeconds(20);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("PMS-Integrations/1.0");
        }).ConfigurePrimaryHttpMessageHandler(sp =>
        {
            var config = sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
            var allowPrivate = config.GetValue<bool?>("Integrations:AllowPrivateTargets")
                               ?? sp.GetRequiredService<Microsoft.Extensions.Hosting.IHostEnvironment>().EnvironmentName == "Development";
            return allowPrivate ? new SocketsHttpHandler { AllowAutoRedirect = false } : OutboundAddressGuard.CreateHandler();
        });
        services.AddSingleton<IIntegrationLogSink, IntegrationLogSink>();
        services.AddSingleton<IIntegrationAdapter>(new InboundApiAdapter(D.IntegrationKind.Pos, "PMS POS API",
            "The POS calls /api/v1/interfaces/pos with an interface key: guest lookup, charges by outlet, voids."));
        services.AddSingleton<IIntegrationAdapter>(new InboundApiAdapter(D.IntegrationKind.Ibe, "PMS booking engine API",
            "The website calls /api/v1/public/ibe with a publishable key. Settings: {\"allowedOrigins\": [\"https://www.example-hotel.com\"]}."));
        services.AddSingleton<IIntegrationAdapter>(new InboundApiAdapter(D.IntegrationKind.Concierge, "PMS concierge API",
            "An external concierge system creates and updates requests through /api/v1/interfaces/concierge."));
        foreach (var kind in new[] { D.IntegrationKind.ChannelManager, D.IntegrationKind.Accounting, D.IntegrationKind.Concierge })
            services.AddSingleton<IIntegrationAdapter>(sp => new GenericJsonAdapter(kind, sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<IDateTimeProvider>()));
        services.AddSingleton<IIntegrationAdapter, CsvAccountingAdapter>();
        services.AddSingleton<IIntegrationAdapter, FakePaymentGatewayAdapter>();
        return services;
    }
}
