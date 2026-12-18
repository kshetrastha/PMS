using System.Diagnostics;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Properties;
using Pms.Contracts.Integrations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using D = Pms.Domain.Integrations;

namespace Pms.Application.Features.Integrations;

// Payment gateway (doc 9(e)). The PMS keeps only the gateway's token (encrypted), the brand, the last 4 digits and the expiry.
// Card numbers are captured by the gateway's own browser fields (or the development test picker) and never reach the PMS.

/// <summary>A payment gateway vendor. Same operations as <see cref="IPaymentGateway"/>, with the property's settings and credentials.</summary>
public interface IPaymentGatewayAdapter : IIntegrationAdapter
{
    Task<GatewayResult> ChargeAsync(AdapterContext context, GatewayChargeRequest request, CancellationToken ct);
    Task<GatewayResult> RefundAsync(AdapterContext context, string reference, decimal amount, string currencyCode, CancellationToken ct);
    Task<GatewayResult> VoidAsync(AdapterContext context, string reference, CancellationToken ct);
    Task<GatewayResult> AuthorizeAsync(AdapterContext context, GatewayChargeRequest request, CancellationToken ct);
    Task<GatewayResult> CaptureAsync(AdapterContext context, string reference, decimal amount, string currencyCode, CancellationToken ct);
    Task<GatewayResult> ReleaseAsync(AdapterContext context, string reference, CancellationToken ct);

    /// <summary>What the browser needs to capture a card (a publishable key for hosted fields, or the test picker).</summary>
    CardSessionResponse CardSession(AdapterContext context);

    /// <summary>Test gateways only: a token for a named scenario. Real gateways return null.</summary>
    TokenizedCard? TestToken(string scenario);
}

public static class PaymentAdapters
{
    /// <summary>Used when no payment gateway interface is active (approved default: the fake gateway outside production).</summary>
    public const string Default = "fake";
}

/// <summary>
/// The <see cref="IPaymentGateway"/> the billing features use: routes each call to the active payment interface's adapter and logs it.
/// A gateway that does not answer in time is reported as declined with an alert, so staff check the gateway before trying again.
/// </summary>
internal sealed class RoutingPaymentGateway(IPmsDbContext db, IntegrationConfigs configs, IntegrationAdapters adapters, IIntegrationLogSink logs,
    IDateTimeProvider clock, ICurrentUser user) : IPaymentGateway
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public Task<GatewayResult> ChargeAsync(GatewayChargeRequest request, CancellationToken ct) => RunAsync("charge", (a, c, t) => a.ChargeAsync(c, request, t), ct);
    public Task<GatewayResult> RefundAsync(string reference, decimal amount, string currencyCode, CancellationToken ct) =>
        RunAsync("refund", (a, c, t) => a.RefundAsync(c, reference, amount, currencyCode, t), ct);
    public Task<GatewayResult> VoidAsync(string reference, CancellationToken ct) => RunAsync("void", (a, c, t) => a.VoidAsync(c, reference, t), ct);
    public Task<GatewayResult> AuthorizeAsync(GatewayChargeRequest request, CancellationToken ct) =>
        RunAsync("authorize", (a, c, t) => a.AuthorizeAsync(c, request, t), ct);
    public Task<GatewayResult> CaptureAsync(string reference, decimal amount, string currencyCode, CancellationToken ct) =>
        RunAsync("capture", (a, c, t) => a.CaptureAsync(c, reference, amount, currencyCode, t), ct);
    public Task<GatewayResult> ReleaseAsync(string reference, CancellationToken ct) => RunAsync("release", (a, c, t) => a.ReleaseAsync(c, reference, t), ct);

    public async Task<(IPaymentGatewayAdapter Adapter, AdapterContext Context, D.IntegrationConfig? Config)> ResolveAsync(CancellationToken ct)
    {
        var config = user.PropertyId is null ? null : await configs.ActiveAsync(D.IntegrationKind.PaymentGateway, ct);
        if (config is not null) return (adapters.Require<IPaymentGatewayAdapter>(config), configs.Context(config), config);
        var fallback = adapters.Find(D.IntegrationKind.PaymentGateway, PaymentAdapters.Default) as IPaymentGatewayAdapter
                       ?? throw new DomainException("No payment gateway is set up.", IntegrationErrorCodes.NotConfigured);
        var empty = System.Text.Json.JsonDocument.Parse("{}").RootElement;
        return (fallback, new AdapterContext(user.PropertyId ?? Guid.Empty, Guid.Empty, D.IntegrationKind.PaymentGateway, fallback.Key, empty,
            new Dictionary<string, string>(), null), null);
    }

    private async Task<GatewayResult> RunAsync(string operation, Func<IPaymentGatewayAdapter, AdapterContext, CancellationToken, Task<GatewayResult>> call,
        CancellationToken ct)
    {
        var (adapter, context, config) = await ResolveAsync(ct);
        var watch = Stopwatch.StartNew();
        GatewayResult result;
        string? error = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            result = await call(adapter, context, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            error = "The payment gateway did not answer in time.";
            result = GatewayResult.Declined(error + " Check the transaction in the gateway before trying again.");
            if (config is not null)
            {
                IntegrationAlerts.Raise(db, config.PropertyId, D.IntegrationKind.PaymentGateway, D.AlertSeverity.Critical, "gateway_timeout",
                    $"A card {operation} timed out; check the gateway for its outcome before taking the payment again.");
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
        if (config is not null)
        {
            // Only references and outcomes are logged: never tokens or card data.
            var response = IntegrationJson.Serialize(new { result.Approved, result.Reference, result.CardBrand, result.CardLast4, result.DeclineReason });
            await logs.WriteAsync(new D.IntegrationLog(config.PropertyId, config.Id, config.Kind, D.IntegrationDirection.Outbound, $"payment.{operation}", null,
                null, result.Approved, watch.ElapsedMilliseconds, 1, null, response, error ?? (result.Approved ? null : result.DeclineReason), null, null,
                user.CorrelationId, clock.UtcNow), CancellationToken.None);
        }
        return result;
    }
}

/// <summary>Turns a card-on-file id into the gateway token (checked: active, not expired, belongs to the stay or its booker).</summary>
public sealed class StoredCardTokens(IPmsDbContext db, IntegrationSecrets secrets, IBusinessDateProvider businessDates, ICurrentUser user)
{
    public async Task<string?> ResolveAsync(string? token, Guid? storedCardId, Guid? reservationId, CancellationToken ct)
    {
        if (storedCardId is not { } id) return token;
        if (!string.IsNullOrWhiteSpace(token)) throw new DomainException("Send a card token or a card on file, not both.");
        var card = await db.StoredCards.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.Status == D.StoredCardStatus.Active, ct)
                   ?? throw new NotFoundException("Card on file", id);
        if (card.IsExpired(await businessDates.GetBusinessDateAsync(user.RequireProperty(), ct)))
            throw new DomainException("This card has expired.", "card_expired");
        if (reservationId is { } r && card.ReservationId != r)
        {
            var booker = await db.Reservations.Where(x => x.Id == r).Select(x => (Guid?)x.BookerGuestId).SingleOrDefaultAsync(ct);
            if (card.GuestId is null || card.GuestId != booker) throw new DomainException("This card belongs to another guest.", "card_not_owned");
        }
        return secrets.Decrypt(card.EncryptedToken, card.PropertyId);
    }
}

internal static class StoredCardMapping
{
    public static StoredCardDto Dto(D.StoredCard c, DateOnly today, Guid? guaranteeId) =>
        new(c.Id, c.GuestId, c.ReservationId, c.Brand, c.Last4, c.ExpMonth, c.ExpYear, c.HolderName, c.Status == D.StoredCardStatus.Active,
            c.IsExpired(today), guaranteeId == c.Id, c.CreatedAtUtc);
}

// ---------- Card capture ----------

public sealed record GetCardSessionQuery : IRequest<CardSessionResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.PaymentsPost;
}

internal sealed class GetCardSessionQueryHandler(RoutingPaymentGateway gateway) : IRequestHandler<GetCardSessionQuery, CardSessionResponse>
{
    public async Task<CardSessionResponse> Handle(GetCardSessionQuery request, CancellationToken cancellationToken)
    {
        var (adapter, context, _) = await gateway.ResolveAsync(cancellationToken);
        return adapter.CardSession(context);
    }
}

/// <summary>Development and tests only: the fake gateway's token for a scenario (no card number is ever typed).</summary>
public sealed record CreateTestCardTokenCommand(FakeTokenRequest Data) : IRequest<TokenizedCard>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.PaymentsPost;
}

internal sealed class CreateTestCardTokenCommandHandler(RoutingPaymentGateway gateway) : IRequestHandler<CreateTestCardTokenCommand, TokenizedCard>
{
    public async Task<TokenizedCard> Handle(CreateTestCardTokenCommand request, CancellationToken cancellationToken)
    {
        var (adapter, _, _) = await gateway.ResolveAsync(cancellationToken);
        return adapter.TestToken(request.Data.Scenario ?? "")
               ?? throw new DomainException("The active payment gateway has no test cards; use its card fields.", "not_a_test_gateway");
    }
}

// ---------- Cards on file ----------

public sealed record GetStoredCardsQuery(Guid? GuestId, Guid? ReservationId) : IRequest<IReadOnlyList<StoredCardDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRead;
}

internal sealed class GetStoredCardsQueryHandler(IPmsDbContext db, ICurrentUser user, IBusinessDateProvider businessDates)
    : IRequestHandler<GetStoredCardsQuery, IReadOnlyList<StoredCardDto>>
{
    public async Task<IReadOnlyList<StoredCardDto>> Handle(GetStoredCardsQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        if (request.GuestId is null && request.ReservationId is null) throw new DomainException("Give a guest or a reservation.");
        Guid? booker = null, guarantee = null;
        if (request.ReservationId is { } r)
        {
            var res = await db.Reservations.AsNoTracking().Where(x => x.Id == r).Select(x => new { x.BookerGuestId, x.GuaranteeCardId })
                          .SingleOrDefaultAsync(cancellationToken) ?? throw new NotFoundException("Reservation", r);
            booker = res.BookerGuestId;
            guarantee = res.GuaranteeCardId;
        }
        var guestId = request.GuestId ?? booker;
        var cards = await db.StoredCards.AsNoTracking()
            .Where(c => c.Status == D.StoredCardStatus.Active && (c.ReservationId == request.ReservationId || (guestId != null && c.GuestId == guestId)))
            .OrderByDescending(c => c.CreatedAtUtc).ToListAsync(cancellationToken);
        var today = await businessDates.GetBusinessDateAsync(p, cancellationToken);
        return cards.Select(c => StoredCardMapping.Dto(c, today, guarantee)).ToList();
    }
}

public sealed record AddStoredCardCommand(AddStoredCardRequest Data) : IRequest<StoredCardDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.PaymentsPost;
}

internal sealed class AddStoredCardCommandValidator : AbstractValidator<AddStoredCardCommand>
{
    public AddStoredCardCommandValidator()
    {
        RuleFor(x => x.Data).Must(d => d.GuestId is not null || d.ReservationId is not null).WithMessage("Give a guest or a reservation.");
        RuleFor(x => x.Data.Token).NotEmpty().MaximumLength(256)
            .Must(t => !IntegrationSecurity.ContainsCardNumber(t)).WithMessage("That looks like a card number. Send the gateway's token instead.")
            .OverridePropertyName(nameof(AddStoredCardRequest.Token));
        RuleFor(x => x.Data.Last4).Matches("^[0-9]{4}$").When(x => x.Data.Last4 is not null).OverridePropertyName(nameof(AddStoredCardRequest.Last4));
        RuleFor(x => x.Data.Brand).MaximumLength(20).OverridePropertyName(nameof(AddStoredCardRequest.Brand));
        RuleFor(x => x.Data.ExpMonth).InclusiveBetween(1, 12).When(x => x.Data.ExpMonth is not null).OverridePropertyName(nameof(AddStoredCardRequest.ExpMonth));
        RuleFor(x => x.Data.ExpYear).InclusiveBetween(2000, 2100).When(x => x.Data.ExpYear is not null).OverridePropertyName(nameof(AddStoredCardRequest.ExpYear));
        RuleFor(x => x.Data.HolderName).MaximumLength(100).Must(n => !IntegrationSecurity.ContainsCardNumber(n))
            .OverridePropertyName(nameof(AddStoredCardRequest.HolderName));
    }
}

internal sealed class AddStoredCardCommandHandler(IPmsDbContext db, ICurrentUser user, IntegrationSecrets secrets, RoutingPaymentGateway gateway,
    IBusinessDateProvider businessDates) : IRequestHandler<AddStoredCardCommand, StoredCardDto>
{
    public async Task<StoredCardDto> Handle(AddStoredCardCommand request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var d = request.Data;
        var today = await businessDates.GetBusinessDateAsync(p, cancellationToken);
        Domain.Reservations.Reservation? res = null;
        if (d.ReservationId is { } r)
            res = await db.Reservations.SingleOrDefaultAsync(x => x.Id == r, cancellationToken) ?? throw new NotFoundException("Reservation", r);
        var guestId = d.GuestId ?? res?.BookerGuestId;
        if (d.GuestId is { } g && !await db.Guests.AnyAsync(x => x.Id == g && x.IsActive, cancellationToken)) throw new NotFoundException("Guest", g);
        var (adapter, _, _) = await gateway.ResolveAsync(cancellationToken);
        var card = new D.StoredCard(p, guestId, d.ReservationId, adapter.Key, secrets.Encrypt(d.Token.Trim(), p), d.Brand?.Trim(), d.Last4, d.ExpMonth,
            d.ExpYear, string.IsNullOrWhiteSpace(d.HolderName) ? null : d.HolderName.Trim());
        if (card.IsExpired(today)) throw new DomainException("This card has expired.", "card_expired");
        db.StoredCards.Add(card);
        if (d.UseAsGuarantee)
        {
            if (res is null) throw new DomainException("A guarantee card belongs to a reservation.");
            res.SetGuaranteeCard(card.Id);
        }
        await db.SaveChangesAsync(cancellationToken);
        return StoredCardMapping.Dto(card, today, res?.GuaranteeCardId);
    }
}

public sealed record RemoveStoredCardCommand(Guid Id) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.PaymentsPost;
}

internal sealed class RemoveStoredCardCommandHandler(IPmsDbContext db, IDateTimeProvider clock) : IRequestHandler<RemoveStoredCardCommand, Unit>
{
    public async Task<Unit> Handle(RemoveStoredCardCommand request, CancellationToken cancellationToken)
    {
        var card = await db.StoredCards.SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Card on file", request.Id);
        card.Remove(clock.UtcNow);
        foreach (var res in await db.Reservations.Where(r => r.GuaranteeCardId == card.Id).ToListAsync(cancellationToken)) res.SetGuaranteeCard(null);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------- Disputes ----------

public sealed record GetPaymentDisputesQuery(bool OpenOnly) : IRequest<IReadOnlyList<PaymentDisputeRow>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Monitor;
}

internal sealed class GetPaymentDisputesQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetPaymentDisputesQuery, IReadOnlyList<PaymentDisputeRow>>
{
    public async Task<IReadOnlyList<PaymentDisputeRow>> Handle(GetPaymentDisputesQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var q = db.PaymentDisputes.AsNoTracking();
        if (request.OpenOnly) q = q.Where(d => d.Status == D.DisputeStatus.Open);
        var list = await q.OrderByDescending(d => d.CreatedAtUtc).Take(200).ToListAsync(cancellationToken);
        return list.Select(d => new PaymentDisputeRow(d.Id, d.GatewayReference, d.DisputeReference, d.Amount, d.CurrencyCode, d.Reason, d.Status.ToString(),
            d.CreatedAtUtc)).ToList();
    }
}

// ---------- Webhooks (signed by the vendor with the interface's webhook secret) ----------

/// <summary>
/// A webhook to /api/v1/webhooks/{configId}. The signature was checked by the API (WebhookSignature scheme); the caller is the interface itself.
/// Payment gateways send <see cref="GatewayWebhookEvent"/>; channel managers send <see cref="ChannelBookingMessage"/>.
/// </summary>
public sealed record ReceiveWebhookCommand(Guid ConfigId, string Body) : IRequest<WebhookAck>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Webhook;
}

internal sealed class ReceiveWebhookCommandHandler(IPmsDbContext db, ICurrentUser user, InboxGate inbox, ISender sender)
    : IRequestHandler<ReceiveWebhookCommand, WebhookAck>
{
    public async Task<WebhookAck> Handle(ReceiveWebhookCommand request, CancellationToken cancellationToken)
    {
        if (user.ActorId != request.ConfigId) throw ForbiddenAccessException.Because("This webhook belongs to another interface.");
        var config = await db.IntegrationConfigs.AsNoTracking().SingleOrDefaultAsync(c => c.Id == request.ConfigId && c.IsActive, cancellationToken)
                     ?? throw new NotFoundException("Interface", request.ConfigId);
        CardDataGuard.EnsureNone(request.Body);
        switch (config.Kind)
        {
            case D.IntegrationKind.PaymentGateway:
                var evt = Parse<GatewayWebhookEvent>(request.Body);
                if (string.IsNullOrWhiteSpace(evt.EventId) || string.IsNullOrWhiteSpace(evt.Type))
                    throw new DomainException("An event needs an eventId and a type.");
                var message = new InboundMessage(config.Kind, $"webhook:{config.Id:N}", config.Id, null, evt.EventId.Trim(), $"payment.{evt.Type.Trim()}", evt);
                return await inbox.RunAsync(message, (row, ct) => PaymentEventAsync(config, row, evt, ct), cancellationToken);
            case D.IntegrationKind.ChannelManager:
                var booking = Parse<ChannelBookingMessage>(request.Body);
                var result = await sender.Send(new ReceiveChannelBookingCommand(booking), cancellationToken);
                return new WebhookAck(true, $"{result.Status} {result.ConfirmationNumber}");
            default:
                throw new DomainException($"{config.Kind} interfaces do not receive webhooks.");
        }
    }

    private async Task<WebhookAck> PaymentEventAsync(D.IntegrationConfig config, D.InboxMessage row, GatewayWebhookEvent evt, CancellationToken ct)
    {
        var type = evt.Type.Trim().ToLowerInvariant();
        var reference = evt.GatewayReference?.Trim();
        switch (type)
        {
            case "dispute.opened" or "chargeback.opened":
                if (string.IsNullOrEmpty(reference)) throw new DomainException("A dispute needs the gateway reference of the payment.");
                var entry = await db.FolioEntries.AsNoTracking().Where(e => e.GatewayReference == reference).Select(e => new { e.Id, e.CurrencyCode, e.Credit })
                    .FirstOrDefaultAsync(ct);
                var deposit = entry is null
                    ? await db.AdvanceDepositEntries.AsNoTracking().Where(e => e.GatewayReference == reference).Select(e => new { e.CurrencyCode, e.Amount })
                        .FirstOrDefaultAsync(ct)
                    : null;
                var currency = evt.CurrencyCode ?? entry?.CurrencyCode ?? deposit?.CurrencyCode ?? "";
                var amount = evt.Amount ?? entry?.Credit ?? deposit?.Amount ?? 0m;
                db.PaymentDisputes.Add(new D.PaymentDispute(config.PropertyId, reference, evt.DisputeReference, amount, currency, evt.Reason, entry?.Id));
                IntegrationAlerts.Raise(db, config.PropertyId, D.IntegrationKind.PaymentGateway, D.AlertSeverity.Critical, "payment_dispute",
                    $"A guest disputed card payment {reference} ({amount:0.00} {currency}). Gather the folio and signed documents for the gateway.", reference);
                await db.SaveChangesAsync(ct);
                return new WebhookAck(true, "Dispute recorded.");
            case "dispute.won" or "dispute.lost":
                var dispute = await db.PaymentDisputes.Where(d => d.GatewayReference == reference && d.Status == D.DisputeStatus.Open)
                    .OrderByDescending(d => d.CreatedAtUtc).FirstOrDefaultAsync(ct);
                if (dispute is null) return new WebhookAck(true, "No open dispute for this payment.");
                dispute.Close(type == "dispute.won" ? D.DisputeStatus.Won : D.DisputeStatus.Lost);
                if (type == "dispute.lost")
                    IntegrationAlerts.Raise(db, config.PropertyId, D.IntegrationKind.PaymentGateway, D.AlertSeverity.Warning, "dispute_lost",
                        $"The dispute on {reference} was lost; post the reversal on the folio or city ledger.", reference);
                await db.SaveChangesAsync(ct);
                return new WebhookAck(true, "Dispute updated.");
            default:
                // Captures, refunds and the like are already known from the synchronous calls: acknowledged and kept for the log.
                return new WebhookAck(true, "Acknowledged.");
        }
    }

    private static T Parse<T>(string body)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<T>(body, IntegrationJson.Options) ?? throw new DomainException("The body is empty.");
        }
        catch (System.Text.Json.JsonException)
        {
            throw new DomainException("The body is not valid JSON for this interface.", "invalid_body");
        }
    }
}
