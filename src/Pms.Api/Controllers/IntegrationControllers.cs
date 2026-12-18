using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pms.Api.Auth;
using Pms.Application.Features.Integrations;
using Pms.Contracts.Common;
using Pms.Contracts.Integrations;
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

// Interfaces to outside systems (doc 9). Staff configure and monitor them under /api/v1/integrations; each vendor calls its own
// routes with an interface API key bound to one property (X-Property-Id is optional for them). Keys that require signatures also send
// X-Pms-Timestamp and X-Pms-Signature. Card numbers are refused everywhere (422 card_data_not_accepted): send gateway tokens.

[ApiController]
[Route("api/v1/integrations")]
public sealed class IntegrationsController(ISender sender) : ControllerBase
{
    [HttpGet("summary")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<IntegrationSummary> Summary(CancellationToken ct) => sender.Send(new GetIntegrationSummaryQuery(), ct);

    /// <summary>The adapters this installation offers, per kind of interface (vendor-neutral ones first).</summary>
    [HttpGet("adapters")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<IReadOnlyList<IntegrationAdapterInfo>> Adapters(CancellationToken ct) => sender.Send(new GetIntegrationAdaptersQuery(), ct);

    [HttpGet("configs")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<IReadOnlyList<IntegrationConfigDto>> Configs(CancellationToken ct) => sender.Send(new GetIntegrationConfigsQuery(), ct);

    [HttpGet("configs/{id:guid}")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<IntegrationConfigDto> Config(Guid id, CancellationToken ct) => sender.Send(new GetIntegrationConfigQuery(id), ct);

    /// <summary>One active interface per kind (409 interface_already_active). Credentials are set separately and never returned.</summary>
    [HttpPost("configs")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public async Task<IActionResult> CreateConfig([FromBody] IntegrationConfigRequest r, CancellationToken ct)
    {
        var dto = await sender.Send(new SaveIntegrationConfigCommand(null, r), ct);
        return CreatedAtAction(nameof(Config), new { id = dto.Id }, dto);
    }

    [HttpPut("configs/{id:guid}")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<IntegrationConfigDto> UpdateConfig(Guid id, [FromBody] IntegrationConfigRequest r, CancellationToken ct) =>
        sender.Send(new SaveIntegrationConfigCommand(id, r), ct);

    /// <summary>Write-only: stored encrypted; only "set" and when it changed are shown afterwards.</summary>
    [HttpPut("configs/{id:guid}/credentials")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<IntegrationConfigDto> SetCredentials(Guid id, [FromBody] IntegrationCredentialsRequest r, CancellationToken ct) =>
        sender.Send(new SetIntegrationCredentialsCommand(id, r), ct);

    /// <summary>A new secret for vendor webhooks (shown once); the old one stops working at once.</summary>
    [HttpPost("configs/{id:guid}/webhook-secret")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<SecretResponse> RotateWebhookSecret(Guid id, CancellationToken ct) => sender.Send(new RotateIntegrationWebhookSecretCommand(id), ct);

    [HttpPost("configs/{id:guid}/test")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<IntegrationTestResponse> Test(Guid id, CancellationToken ct) => sender.Send(new TestIntegrationCommand(id), ct);

    [HttpGet("clients")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<IReadOnlyList<InterfaceClientDto>> Clients(CancellationToken ct) => sender.Send(new GetInterfaceClientsQuery(), ct);

    /// <summary>Creates an interface API key for the selected property. The key and signing secret are shown once.</summary>
    [HttpPost("clients")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<InterfaceClientCreated> CreateClient([FromBody] CreateInterfaceClientRequest r, CancellationToken ct) =>
        sender.Send(new CreateInterfaceClientCommand(r), ct);

    /// <summary>A new signing secret; the previous one keeps working for 24 hours so the vendor can switch.</summary>
    [HttpPost("clients/{id:guid}/rotate-secret")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<SecretResponse> RotateClientSecret(Guid id, CancellationToken ct) => sender.Send(new RotateInterfaceClientSecretCommand(id), ct);

    [HttpPut("clients/{id:guid}/signature")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<InterfaceClientDto> SetSignature(Guid id, [FromBody] SetSignatureRequirementRequest r, CancellationToken ct) =>
        sender.Send(new SetInterfaceClientSignatureCommand(id, r.RequireSignature), ct);

    [HttpPost("clients/{id:guid}/deactivate")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public async Task<IActionResult> DeactivateClient(Guid id, CancellationToken ct)
    {
        await sender.Send(new DeactivateInterfaceClientCommand(id), ct);
        return NoContent();
    }

    /// <summary>Outgoing messages. sortBy: created (default), type, status, attempts, next.</summary>
    [HttpGet("outbox")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<PagedResponse<OutboxMessageRow>> Outbox([FromQuery] OutboxListQuery q, CancellationToken ct) =>
        sender.Send(new GetOutboxMessagesQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Status = q.Status, Kind = q.Kind }, ct);

    [HttpGet("outbox/{id:guid}")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<OutboxMessageDetail> OutboxMessage(Guid id, CancellationToken ct) => sender.Send(new GetOutboxMessageQuery(id), ct);

    /// <summary>Sends a failed or dead-lettered message again now (with a reason, recorded on the message).</summary>
    [HttpPost("outbox/{id:guid}/retry")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<OutboxMessageRow> Retry(Guid id, [FromBody] MessageActionRequest r, CancellationToken ct) =>
        sender.Send(new RetryOutboxMessageCommand(id, r.Reason), ct);

    [HttpPost("outbox/{id:guid}/discard")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<OutboxMessageRow> Discard(Guid id, [FromBody] MessageActionRequest r, CancellationToken ct) =>
        sender.Send(new DiscardOutboxMessageCommand(id, r.Reason), ct);

    /// <summary>Incoming messages (idempotency records). sortBy: received (default), type, status.</summary>
    [HttpGet("inbox")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<PagedResponse<InboxMessageRow>> Inbox([FromQuery] InboxListQuery q, CancellationToken ct) =>
        sender.Send(new GetInboxMessagesQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Status = q.Status, Kind = q.Kind }, ct);

    [HttpGet("inbox/{id:guid}")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<InboxMessageDetail> InboxMessage(Guid id, CancellationToken ct) => sender.Send(new GetInboxMessageQuery(id), ct);

    /// <summary>Processes a failed incoming message again (after fixing a mapping, say).</summary>
    [HttpPost("inbox/{id:guid}/reprocess")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<InboxMessageRow> Reprocess(Guid id, CancellationToken ct) => sender.Send(new ReprocessInboxMessageCommand(id), ct);

    [HttpPost("inbox/{id:guid}/ignore")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<InboxMessageRow> Ignore(Guid id, [FromBody] MessageActionRequest r, CancellationToken ct) =>
        sender.Send(new IgnoreInboxMessageCommand(id, r.Reason), ct);

    /// <summary>Call logs (redacted, kept 90 days). sortBy: created (default), operation, duration.</summary>
    [HttpGet("logs")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<PagedResponse<IntegrationLogRow>> Logs([FromQuery] IntegrationLogQuery q, CancellationToken ct) =>
        sender.Send(new GetIntegrationLogsQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Kind = q.Kind, Success = q.Success }, ct);

    [HttpGet("logs/{id:long}")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<IntegrationLogDetail> Log(long id, CancellationToken ct) => sender.Send(new GetIntegrationLogQuery(id), ct);

    [HttpGet("alerts")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<IReadOnlyList<IntegrationAlertRow>> Alerts([FromQuery] bool includeAcknowledged, CancellationToken ct) =>
        sender.Send(new GetIntegrationAlertsQuery(includeAcknowledged), ct);

    [HttpPost("alerts/{id:guid}/acknowledge")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public async Task<IActionResult> Acknowledge(Guid id, CancellationToken ct)
    {
        await sender.Send(new AcknowledgeIntegrationAlertCommand(id), ct);
        return NoContent();
    }

    /// <summary>Room type, rate and channel codes at the channel manager (replaced as a whole).</summary>
    [HttpGet("channel/mappings")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<ChannelMappingsResponse> ChannelMappings(CancellationToken ct) => sender.Send(new GetChannelMappingsQuery(), ct);

    [HttpPut("channel/mappings")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<ChannelMappingsResponse> SaveChannelMappings([FromBody] SaveChannelMappingsRequest r, CancellationToken ct) =>
        sender.Send(new SaveChannelMappingsCommand(r), ct);

    /// <summary>Queues availability, rates and restrictions of every mapped room type for the next 365 days.</summary>
    [HttpPost("channel/sync")]
    [HasPermission(Permissions.Interfaces.Manage)]
    public Task<ChannelSyncResponse> ChannelSync(CancellationToken ct) => sender.Send(new RunChannelSyncCommand(), ct);

    [HttpGet("payments/disputes")]
    [HasPermission(Permissions.Interfaces.Monitor)]
    public Task<IReadOnlyList<PaymentDisputeRow>> Disputes([FromQuery] bool openOnly, CancellationToken ct) =>
        sender.Send(new GetPaymentDisputesQuery(openOnly), ct);
}

/// <summary>Point of sale (doc 9(a)). Charges and voids are idempotent by the Idempotency-Key header.</summary>
[ApiController]
[Route("api/v1/interfaces/pos")]
public sealed class PosInterfaceController(ISender sender) : ControllerBase
{
    /// <summary>In-house guests in a room (first name and last-name initial only).</summary>
    [HttpPost("guests/lookup")]
    [HasPermission(Permissions.Interfaces.Pos)]
    public Task<PosLookupResponse> Lookup([FromBody] PosLookupRequest r, CancellationToken ct) => sender.Send(new PosLookupQuery(r), ct);

    /// <summary>Posts a check to the guest's room folio, one entry per category through the outlet's transaction codes.</summary>
    [HttpPost("charges")]
    [HasPermission(Permissions.Interfaces.Pos)]
    public Task<PosChargeResponse> Charge([FromBody] PosChargeRequest r, [FromHeader(Name = InterfaceHeaders.IdempotencyKey)] string? key,
        CancellationToken ct) => sender.Send(new PostPosChargeCommand(r, key ?? ""), ct);

    /// <summary>Voids a check posted today (after the night audit the hotel posts an adjustment instead).</summary>
    [HttpPost("charges/{checkNumber}/void")]
    [HasPermission(Permissions.Interfaces.Pos)]
    public Task<PosChargeResponse> Void(string checkNumber, [FromBody] PosVoidRequest r,
        [FromHeader(Name = InterfaceHeaders.IdempotencyKey)] string? key, CancellationToken ct) =>
        sender.Send(new VoidPosChargeCommand(checkNumber, r, key ?? ""), ct);
}

/// <summary>Channel manager (doc 9(c)): bookings, modifications and cancellations, idempotent by messageId.</summary>
[ApiController]
[Route("api/v1/interfaces/channel")]
public sealed class ChannelInterfaceController(ISender sender) : ControllerBase
{
    [HttpPost("bookings")]
    [HasPermission(Permissions.Interfaces.Channel)]
    public Task<ChannelBookingResult> Booking([FromBody] ChannelBookingMessage m, CancellationToken ct) =>
        sender.Send(new ReceiveChannelBookingCommand(m), ct);
}

/// <summary>External concierge system (doc 9(f)).</summary>
[ApiController]
[Route("api/v1/interfaces/concierge")]
public sealed class ConciergeInterfaceController(ISender sender) : ControllerBase
{
    /// <summary>Creates a request (idempotent by externalReference).</summary>
    [HttpPost("requests")]
    [HasPermission(Permissions.Interfaces.Concierge)]
    public Task<ExternalConciergeResult> Create([FromBody] ExternalConciergeRequest r, CancellationToken ct) =>
        sender.Send(new ExternalConciergeCreateCommand(r), ct);

    [HttpPost("requests/{externalReference}/status")]
    [HasPermission(Permissions.Interfaces.Concierge)]
    public Task<ExternalConciergeResult> Status(string externalReference, [FromBody] ExternalConciergeStatusRequest r,
        [FromHeader(Name = InterfaceHeaders.IdempotencyKey)] string? key, CancellationToken ct) =>
        sender.Send(new ExternalConciergeStatusCommand(externalReference, r, key ?? ""), ct);
}

/// <summary>
/// The internet booking engine (doc 9(d)) for the hotel's website: a publishable interface key, CORS from the interface's allowedOrigins,
/// rate limits per key and address (searches 60 a minute, bookings and cancellations 10 a minute).
/// </summary>
[ApiController]
[Route("api/v1/public/ibe")]
[EnableCors(Program.IbeCorsPolicy)]
public sealed class IbeController(ISender sender) : ControllerBase
{
    [HttpPost("availability")]
    [HasPermission(Permissions.Interfaces.Ibe)]
    [EnableRateLimiting(Program.IbeReadLimit)]
    public Task<IbeAvailabilityResponse> Availability([FromBody] IbeAvailabilityRequest r, CancellationToken ct) => sender.Send(new IbeAvailabilityQuery(r), ct);

    /// <summary>A price held for 15 minutes (the quote id is signed).</summary>
    [HttpPost("quote")]
    [HasPermission(Permissions.Interfaces.Ibe)]
    [EnableRateLimiting(Program.IbeReadLimit)]
    public Task<IbeQuoteResponse> Quote([FromBody] IbeQuoteRequest r, CancellationToken ct) => sender.Send(new IbeQuoteCommand(r), ct);

    /// <summary>Books a quote once (a repeat returns the same booking). A deposit is charged to the payment token when the rate needs one.</summary>
    [HttpPost("bookings")]
    [HasPermission(Permissions.Interfaces.Ibe)]
    [EnableRateLimiting(Program.IbeWriteLimit)]
    public Task<IbeBookingResponse> Book([FromBody] IbeBookingRequest r, CancellationToken ct) => sender.Send(new IbeBookCommand(r), ct);

    [HttpPost("bookings/lookup")]
    [HasPermission(Permissions.Interfaces.Ibe)]
    [EnableRateLimiting(Program.IbeWriteLimit)]
    public Task<IbeBookingSummary> Lookup([FromBody] IbeManageRequest r, CancellationToken ct) => sender.Send(new IbeLookupQuery(r), ct);

    [HttpPost("bookings/cancel")]
    [HasPermission(Permissions.Interfaces.Ibe)]
    [EnableRateLimiting(Program.IbeWriteLimit)]
    public Task<IbeCancelResponse> Cancel([FromBody] IbeManageRequest r, CancellationToken ct) => sender.Send(new IbeCancelCommand(r), ct);
}

/// <summary>Vendor webhooks, signed with the interface's webhook secret (X-Pms-Timestamp, X-Pms-Signature). No API key.</summary>
[ApiController]
[Route("api/v1/webhooks")]
[Authorize(AuthenticationSchemes = WebhookSignatureAuthenticationHandler.SchemeName)]
public sealed class WebhooksController(ISender sender) : ControllerBase
{
    [HttpPost("{configId:guid}")]
    [HasPermission(Permissions.Interfaces.Webhook)]
    public async Task<WebhookAck> Receive(Guid configId, CancellationToken ct)
    {
        Request.EnableBuffering();
        Request.Body.Position = 0;
        using var reader = new StreamReader(Request.Body, leaveOpen: true);
        var body = await reader.ReadToEndAsync(ct);
        return await sender.Send(new ReceiveWebhookCommand(configId, body), ct);
    }
}

/// <summary>Cards on file (doc 9(e)): only the gateway's token, brand, last 4 digits and expiry are kept.</summary>
[ApiController]
[Route("api/v1/payments")]
public sealed class PaymentsController(ISender sender) : ControllerBase
{
    /// <summary>How the browser captures a card with the active gateway (hosted fields, or the test picker in development).</summary>
    [HttpGet("card-session")]
    [HasPermission(Permissions.Billing.PaymentsPost)]
    public Task<CardSessionResponse> CardSession(CancellationToken ct) => sender.Send(new GetCardSessionQuery(), ct);

    /// <summary>Test gateway only: a token for a scenario (visa-approve, mastercard-approve, decline, expired).</summary>
    [HttpPost("test-tokens")]
    [HasPermission(Permissions.Billing.PaymentsPost)]
    public Task<TokenizedCard> TestToken([FromBody] FakeTokenRequest r, CancellationToken ct) => sender.Send(new CreateTestCardTokenCommand(r), ct);

    [HttpGet("cards")]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<IReadOnlyList<StoredCardDto>> Cards([FromQuery] Guid? guestId, [FromQuery] Guid? reservationId, CancellationToken ct) =>
        sender.Send(new GetStoredCardsQuery(guestId, reservationId), ct);

    [HttpPost("cards")]
    [HasPermission(Permissions.Billing.PaymentsPost)]
    public Task<StoredCardDto> AddCard([FromBody] AddStoredCardRequest r, CancellationToken ct) => sender.Send(new AddStoredCardCommand(r), ct);

    [HttpPost("cards/{id:guid}/remove")]
    [HasPermission(Permissions.Billing.PaymentsPost)]
    public async Task<IActionResult> RemoveCard(Guid id, CancellationToken ct)
    {
        await sender.Send(new RemoveStoredCardCommand(id), ct);
        return NoContent();
    }
}

/// <summary>POS outlets and their transaction-code mapping (doc 9(a)).</summary>
[ApiController]
[Route("api/v1/outlets")]
public sealed class OutletsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.Billing.Setup)]
    public Task<IReadOnlyList<OutletDto>> List(CancellationToken ct) => sender.Send(new GetOutletsQuery(), ct);

    [HttpPost]
    [HasPermission(Permissions.Billing.Setup)]
    public Task<OutletDto> Create([FromBody] OutletRequest r, CancellationToken ct) => sender.Send(new SaveOutletCommand(null, r), ct);

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Billing.Setup)]
    public Task<OutletDto> Update(Guid id, [FromBody] OutletRequest r, CancellationToken ct) => sender.Send(new SaveOutletCommand(id, r), ct);
}

/// <summary>The daily accounting journal (doc 9(b)).</summary>
[ApiController]
[Route("api/v1/accounting/exports")]
public sealed class AccountingExportsController(ISender sender) : ControllerBase
{
    /// <summary>sortBy: businessDate (default), posted.</summary>
    [HttpGet]
    [HasPermission(Permissions.Interfaces.AccountingExport)]
    public Task<PagedResponse<AccountingExportRow>> List([FromQuery] AccountingExportQuery q, CancellationToken ct) =>
        sender.Send(new GetAccountingExportsQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            From = q.From, To = q.To }, ct);

    [HttpGet("{id:guid}/file")]
    [HasPermission(Permissions.Interfaces.AccountingExport)]
    public async Task<IActionResult> File(Guid id, CancellationToken ct)
    {
        var file = await sender.Send(new GetAccountingExportFileQuery(id), ct);
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>Exports a closed business date again as a new version (earlier versions are kept).</summary>
    [HttpPost]
    [HasPermission(Permissions.Interfaces.AccountingExport)]
    public Task<RunAccountingExportResponse> Run([FromBody] RunAccountingExportRequest r, CancellationToken ct) =>
        sender.Send(new RunAccountingExportCommand(r.BusinessDate), ct);

    /// <summary>Active transaction codes and taxes without a GL account (their lines would go to UNMAPPED).</summary>
    [HttpGet("gl-check")]
    [HasPermission(Permissions.Interfaces.AccountingExport)]
    public Task<IReadOnlyList<GlMappingIssue>> GlCheck(CancellationToken ct) => sender.Send(new GetGlMappingIssuesQuery(), ct);
}

/// <summary>Concierge requests and vendors (doc 9(f)).</summary>
[ApiController]
[Route("api/v1/concierge")]
public sealed class ConciergeController(ISender sender) : ControllerBase
{
    [HttpGet("vendors")]
    [HasPermission(Permissions.Concierge.Read)]
    public Task<IReadOnlyList<ConciergeVendorDto>> Vendors([FromQuery] bool includeInactive, CancellationToken ct) =>
        sender.Send(new GetConciergeVendorsQuery(includeInactive), ct);

    [HttpPost("vendors")]
    [HasPermission(Permissions.Concierge.Manage)]
    public Task<ConciergeVendorDto> CreateVendor([FromBody] ConciergeVendorRequest r, CancellationToken ct) =>
        sender.Send(new SaveConciergeVendorCommand(null, r), ct);

    [HttpPut("vendors/{id:guid}")]
    [HasPermission(Permissions.Concierge.Manage)]
    public Task<ConciergeVendorDto> UpdateVendor(Guid id, [FromBody] ConciergeVendorRequest r, CancellationToken ct) =>
        sender.Send(new SaveConciergeVendorCommand(id, r), ct);

    /// <summary>sortBy: serviceAt (default), status, type, created. From/To are property-local dates of the service.</summary>
    [HttpGet("requests")]
    [HasPermission(Permissions.Concierge.Read)]
    public Task<PagedResponse<ConciergeRequestDto>> Requests([FromQuery] ConciergeListQuery q, CancellationToken ct) =>
        sender.Send(new GetConciergeRequestsQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Status = q.Status, From = q.From, To = q.To, ReservationId = q.ReservationId }, ct);

    [HttpGet("requests/{id:guid}")]
    [HasPermission(Permissions.Concierge.Read)]
    public Task<ConciergeRequestDto> GetRequest(Guid id, CancellationToken ct) => sender.Send(new GetConciergeRequestQuery(id), ct);

    [HttpPost("requests")]
    [HasPermission(Permissions.Concierge.Manage)]
    public Task<ConciergeRequestDto> CreateRequest([FromBody] ConciergeRequestRequest r, CancellationToken ct) =>
        sender.Send(new SaveConciergeRequestCommand(null, r), ct);

    [HttpPut("requests/{id:guid}")]
    [HasPermission(Permissions.Concierge.Manage)]
    public Task<ConciergeRequestDto> UpdateRequest(Guid id, [FromBody] ConciergeRequestRequest r, CancellationToken ct) =>
        sender.Send(new SaveConciergeRequestCommand(id, r), ct);

    [HttpPost("requests/{id:guid}/confirm")]
    [HasPermission(Permissions.Concierge.Manage)]
    public Task<ConciergeRequestDto> Confirm(Guid id, [FromBody] ConciergeConfirmRequest r, CancellationToken ct) =>
        sender.Send(new ConfirmConciergeRequestCommand(id, r), ct);

    /// <summary>Completes it; with "post to folio" the price is charged to the in-house guest's room folio.</summary>
    [HttpPost("requests/{id:guid}/complete")]
    [HasPermission(Permissions.Concierge.Manage)]
    public Task<ConciergeRequestDto> Complete(Guid id, CancellationToken ct) => sender.Send(new CompleteConciergeRequestCommand(id), ct);

    [HttpPost("requests/{id:guid}/cancel")]
    [HasPermission(Permissions.Concierge.Manage)]
    public Task<ConciergeRequestDto> Cancel(Guid id, [FromBody] ConciergeCancelRequest r, CancellationToken ct) =>
        sender.Send(new CancelConciergeRequestCommand(id, r), ct);
}
