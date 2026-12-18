using System.Globalization;
using Pms.Contracts.Common;
using Pms.Contracts.Integrations;

namespace Pms.Web.ApiClients;

// Interfaces (doc 9): configuration, monitor and dead letters, channel mapping, POS outlets, the accounting export, cards on file and
// concierge. The API decides everything; secrets it returns (API keys, signing secrets) are shown once and never stored here.

public sealed class InterfacesApiClient(HttpClient http) : ApiClientBase(http)
{
    private static string? Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string List(string path, ListQuery q, params (string, object?)[] extra) =>
        WithQuery(path, [("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search), .. extra]);

    // Configuration
    public Task<ApiResult<IntegrationSummary>> SummaryAsync(CancellationToken ct) => GetAsync<IntegrationSummary>("api/v1/integrations/summary", ct);
    public Task<ApiResult<List<IntegrationAdapterInfo>>> AdaptersAsync(CancellationToken ct) =>
        GetAsync<List<IntegrationAdapterInfo>>("api/v1/integrations/adapters", ct);
    public Task<ApiResult<IntegrationConfigDto>> ConfigAsync(Guid id, CancellationToken ct) => GetAsync<IntegrationConfigDto>($"api/v1/integrations/configs/{id}", ct);
    public Task<ApiResult<IntegrationConfigDto>> CreateConfigAsync(IntegrationConfigRequest r, CancellationToken ct) =>
        PostAsync<IntegrationConfigDto>("api/v1/integrations/configs", r, ct);
    public Task<ApiResult<IntegrationConfigDto>> UpdateConfigAsync(Guid id, IntegrationConfigRequest r, CancellationToken ct) =>
        PutAsync<IntegrationConfigDto>($"api/v1/integrations/configs/{id}", r, ct);
    public Task<ApiResult<IntegrationConfigDto>> SetCredentialsAsync(Guid id, IntegrationCredentialsRequest r, CancellationToken ct) =>
        PutAsync<IntegrationConfigDto>($"api/v1/integrations/configs/{id}/credentials", r, ct);
    public Task<ApiResult<SecretResponse>> RotateWebhookSecretAsync(Guid id, CancellationToken ct) =>
        PostAsync<SecretResponse>($"api/v1/integrations/configs/{id}/webhook-secret", null, ct);
    public Task<ApiResult<IntegrationTestResponse>> TestAsync(Guid id, CancellationToken ct) =>
        PostAsync<IntegrationTestResponse>($"api/v1/integrations/configs/{id}/test", null, ct);

    // Interface API keys
    public Task<ApiResult<List<InterfaceClientDto>>> ClientsAsync(CancellationToken ct) => GetAsync<List<InterfaceClientDto>>("api/v1/integrations/clients", ct);
    public Task<ApiResult<InterfaceClientCreated>> CreateClientAsync(CreateInterfaceClientRequest r, CancellationToken ct) =>
        PostAsync<InterfaceClientCreated>("api/v1/integrations/clients", r, ct);
    public Task<ApiResult<SecretResponse>> RotateClientSecretAsync(Guid id, CancellationToken ct) =>
        PostAsync<SecretResponse>($"api/v1/integrations/clients/{id}/rotate-secret", null, ct);
    public Task<ApiResult<InterfaceClientDto>> SetSignatureAsync(Guid id, bool required, CancellationToken ct) =>
        PutAsync<InterfaceClientDto>($"api/v1/integrations/clients/{id}/signature", new SetSignatureRequirementRequest(required), ct);
    public Task<ApiResult<NoContent>> DeactivateClientAsync(Guid id, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/integrations/clients/{id}/deactivate", null, ct);

    // Monitor
    public Task<ApiResult<PagedResponse<OutboxMessageRow>>> OutboxAsync(OutboxListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<OutboxMessageRow>>(List("api/v1/integrations/outbox", q, ("status", q.Status), ("kind", q.Kind)), ct);
    public Task<ApiResult<OutboxMessageDetail>> OutboxMessageAsync(Guid id, CancellationToken ct) =>
        GetAsync<OutboxMessageDetail>($"api/v1/integrations/outbox/{id}", ct);
    public Task<ApiResult<OutboxMessageRow>> RetryAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<OutboxMessageRow>($"api/v1/integrations/outbox/{id}/retry", new MessageActionRequest(reason), ct);
    public Task<ApiResult<OutboxMessageRow>> DiscardAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<OutboxMessageRow>($"api/v1/integrations/outbox/{id}/discard", new MessageActionRequest(reason), ct);
    public Task<ApiResult<PagedResponse<InboxMessageRow>>> InboxAsync(InboxListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<InboxMessageRow>>(List("api/v1/integrations/inbox", q, ("status", q.Status), ("kind", q.Kind)), ct);
    public Task<ApiResult<InboxMessageDetail>> InboxMessageAsync(Guid id, CancellationToken ct) =>
        GetAsync<InboxMessageDetail>($"api/v1/integrations/inbox/{id}", ct);
    public Task<ApiResult<InboxMessageRow>> ReprocessAsync(Guid id, CancellationToken ct) =>
        PostAsync<InboxMessageRow>($"api/v1/integrations/inbox/{id}/reprocess", null, ct);
    public Task<ApiResult<InboxMessageRow>> IgnoreAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<InboxMessageRow>($"api/v1/integrations/inbox/{id}/ignore", new MessageActionRequest(reason), ct);
    public Task<ApiResult<PagedResponse<IntegrationLogRow>>> LogsAsync(IntegrationLogQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<IntegrationLogRow>>(List("api/v1/integrations/logs", q, ("kind", q.Kind), ("success", q.Success)), ct);
    public Task<ApiResult<IntegrationLogDetail>> LogAsync(long id, CancellationToken ct) => GetAsync<IntegrationLogDetail>($"api/v1/integrations/logs/{id}", ct);
    public Task<ApiResult<List<IntegrationAlertRow>>> AlertsAsync(bool includeAcknowledged, CancellationToken ct) =>
        GetAsync<List<IntegrationAlertRow>>(WithQuery("api/v1/integrations/alerts", ("includeAcknowledged", includeAcknowledged ? true : null)), ct);
    public Task<ApiResult<NoContent>> AcknowledgeAsync(Guid id, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/integrations/alerts/{id}/acknowledge", null, ct);
    public Task<ApiResult<List<PaymentDisputeRow>>> DisputesAsync(bool openOnly, CancellationToken ct) =>
        GetAsync<List<PaymentDisputeRow>>(WithQuery("api/v1/integrations/payments/disputes", ("openOnly", openOnly ? true : null)), ct);

    // Channel manager
    public Task<ApiResult<ChannelMappingsResponse>> ChannelMappingsAsync(CancellationToken ct) =>
        GetAsync<ChannelMappingsResponse>("api/v1/integrations/channel/mappings", ct);
    public Task<ApiResult<ChannelMappingsResponse>> SaveChannelMappingsAsync(SaveChannelMappingsRequest r, CancellationToken ct) =>
        PutAsync<ChannelMappingsResponse>("api/v1/integrations/channel/mappings", r, ct);
    public Task<ApiResult<ChannelSyncResponse>> ChannelSyncAsync(CancellationToken ct) => PostAsync<ChannelSyncResponse>("api/v1/integrations/channel/sync", null, ct);

    // POS outlets
    public Task<ApiResult<List<OutletDto>>> OutletsAsync(CancellationToken ct) => GetAsync<List<OutletDto>>("api/v1/outlets", ct);
    public Task<ApiResult<OutletDto>> CreateOutletAsync(OutletRequest r, CancellationToken ct) => PostAsync<OutletDto>("api/v1/outlets", r, ct);
    public Task<ApiResult<OutletDto>> UpdateOutletAsync(Guid id, OutletRequest r, CancellationToken ct) => PutAsync<OutletDto>($"api/v1/outlets/{id}", r, ct);

    // Accounting export
    public Task<ApiResult<PagedResponse<AccountingExportRow>>> ExportsAsync(AccountingExportQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<AccountingExportRow>>(List("api/v1/accounting/exports", q, ("from", Iso(q.From)), ("to", Iso(q.To))), ct);
    public Task<ApiResult<ApiFile>> ExportFileAsync(Guid id, CancellationToken ct) => GetFileAsync($"api/v1/accounting/exports/{id}/file", ct);
    public Task<ApiResult<RunAccountingExportResponse>> RunExportAsync(DateOnly date, CancellationToken ct) =>
        PostAsync<RunAccountingExportResponse>("api/v1/accounting/exports", new RunAccountingExportRequest(date), ct);
    public Task<ApiResult<List<GlMappingIssue>>> GlCheckAsync(CancellationToken ct) => GetAsync<List<GlMappingIssue>>("api/v1/accounting/exports/gl-check", ct);

    // Cards on file (tokens only)
    public Task<ApiResult<CardSessionResponse>> CardSessionAsync(CancellationToken ct) => GetAsync<CardSessionResponse>("api/v1/payments/card-session", ct);
    public Task<ApiResult<TokenizedCard>> TestTokenAsync(string scenario, CancellationToken ct) =>
        PostAsync<TokenizedCard>("api/v1/payments/test-tokens", new FakeTokenRequest(scenario), ct);
    public Task<ApiResult<List<StoredCardDto>>> CardsAsync(Guid? guestId, Guid? reservationId, CancellationToken ct) =>
        GetAsync<List<StoredCardDto>>(WithQuery("api/v1/payments/cards", ("guestId", guestId), ("reservationId", reservationId)), ct);
    public Task<ApiResult<StoredCardDto>> AddCardAsync(AddStoredCardRequest r, CancellationToken ct) => PostAsync<StoredCardDto>("api/v1/payments/cards", r, ct);
    public Task<ApiResult<NoContent>> RemoveCardAsync(Guid id, CancellationToken ct) => PostAsync<NoContent>($"api/v1/payments/cards/{id}/remove", null, ct);

    // Concierge
    public Task<ApiResult<List<ConciergeVendorDto>>> VendorsAsync(bool includeInactive, CancellationToken ct) =>
        GetAsync<List<ConciergeVendorDto>>(WithQuery("api/v1/concierge/vendors", ("includeInactive", includeInactive ? true : null)), ct);
    public Task<ApiResult<ConciergeVendorDto>> CreateVendorAsync(ConciergeVendorRequest r, CancellationToken ct) =>
        PostAsync<ConciergeVendorDto>("api/v1/concierge/vendors", r, ct);
    public Task<ApiResult<ConciergeVendorDto>> UpdateVendorAsync(Guid id, ConciergeVendorRequest r, CancellationToken ct) =>
        PutAsync<ConciergeVendorDto>($"api/v1/concierge/vendors/{id}", r, ct);
    public Task<ApiResult<PagedResponse<ConciergeRequestDto>>> RequestsAsync(ConciergeListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<ConciergeRequestDto>>(List("api/v1/concierge/requests", q, ("status", q.Status), ("from", Iso(q.From)), ("to", Iso(q.To)),
            ("reservationId", q.ReservationId)), ct);
    public Task<ApiResult<ConciergeRequestDto>> RequestAsync(Guid id, CancellationToken ct) => GetAsync<ConciergeRequestDto>($"api/v1/concierge/requests/{id}", ct);
    public Task<ApiResult<ConciergeRequestDto>> CreateRequestAsync(ConciergeRequestRequest r, CancellationToken ct) =>
        PostAsync<ConciergeRequestDto>("api/v1/concierge/requests", r, ct);
    public Task<ApiResult<ConciergeRequestDto>> UpdateRequestAsync(Guid id, ConciergeRequestRequest r, CancellationToken ct) =>
        PutAsync<ConciergeRequestDto>($"api/v1/concierge/requests/{id}", r, ct);
    public Task<ApiResult<ConciergeRequestDto>> ConfirmRequestAsync(Guid id, string? confirmation, CancellationToken ct) =>
        PostAsync<ConciergeRequestDto>($"api/v1/concierge/requests/{id}/confirm", new ConciergeConfirmRequest(confirmation), ct);
    public Task<ApiResult<ConciergeRequestDto>> CompleteRequestAsync(Guid id, CancellationToken ct) =>
        PostAsync<ConciergeRequestDto>($"api/v1/concierge/requests/{id}/complete", null, ct);
    public Task<ApiResult<ConciergeRequestDto>> CancelRequestAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<ConciergeRequestDto>($"api/v1/concierge/requests/{id}/cancel", new ConciergeCancelRequest(reason), ct);
}
