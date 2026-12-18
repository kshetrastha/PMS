using System.Globalization;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.Reservations;

namespace Pms.Web.ApiClients;

// Billing and folios (doc 4(a)–(g), 8(g)). Every posting, balance and number is decided by the API; this client only calls it.

public sealed class BillingApiClient(HttpClient http) : ApiClientBase(http)
{
    private static string? Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string List(string path, ListQuery q, params (string, object?)[] extra) =>
        WithQuery(path, [("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search), .. extra]);

    // Transaction codes
    public Task<ApiResult<PagedResponse<TransactionCodeDto>>> CodesAsync(TransactionCodeListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<TransactionCodeDto>>(List("api/v1/transaction-codes", q, ("category", q.Category), ("manualOnly", q.ManualOnly),
            ("includeInactive", q.IncludeInactive ? true : null)), ct);
    public Task<ApiResult<TransactionCodeDto>> CodeAsync(Guid id, CancellationToken ct) => GetAsync<TransactionCodeDto>($"api/v1/transaction-codes/{id}", ct);
    public Task<ApiResult<Guid>> CreateCodeAsync(TransactionCodeRequest r, CancellationToken ct) => PostAsync<Guid>("api/v1/transaction-codes", r, ct);
    public Task<ApiResult<NoContent>> UpdateCodeAsync(Guid id, TransactionCodeRequest r, CancellationToken ct) =>
        PutAsync<NoContent>($"api/v1/transaction-codes/{id}", r, ct);
    public Task<ApiResult<NoContent>> SetCodeActiveAsync(Guid id, bool active, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/transaction-codes/{id}/{(active ? "activate" : "deactivate")}", null, ct);

    // Folios
    public Task<ApiResult<PagedResponse<FolioListItem>>> FoliosAsync(FolioListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<FolioListItem>>(List("api/v1/folios", q, ("status", q.Status), ("withBalance", q.WithBalance),
            ("reservationId", q.ReservationId), ("groupId", q.GroupId)), ct);
    public Task<ApiResult<FolioDetail>> FolioAsync(Guid id, CancellationToken ct) => GetAsync<FolioDetail>($"api/v1/folios/{id}", ct);
    public Task<ApiResult<List<FolioEntryDto>>> EntriesAsync(Guid id, CancellationToken ct) => GetAsync<List<FolioEntryDto>>($"api/v1/folios/{id}/entries", ct);
    public Task<ApiResult<ApiFile>> PrintAsync(Guid id, int window, CancellationToken ct) => GetFileAsync($"api/v1/folios/{id}/windows/{window}/print", ct);
    public Task<ApiResult<OpenFoliosResponse>> OpenForReservationAsync(Guid reservationId, CancellationToken ct) =>
        PostAsync<OpenFoliosResponse>($"api/v1/folios/reservation/{reservationId}", null, ct);
    public Task<ApiResult<int>> AddWindowAsync(Guid id, WindowRequest r, CancellationToken ct) => PostAsync<int>($"api/v1/folios/{id}/windows", r, ct);
    public Task<ApiResult<NoContent>> SetPayeeAsync(Guid id, int window, WindowRequest r, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/folios/{id}/windows/{window}/payee", r, ct);
    public Task<ApiResult<NoContent>> CloseWindowAsync(Guid id, int window, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/folios/{id}/windows/{window}/close", null, ct);
    public Task<ApiResult<NoContent>> ReopenWindowAsync(Guid id, int window, string reason, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/folios/{id}/windows/{window}/reopen", new ReasonRequest(reason), ct);
    public Task<ApiResult<PostingResponse>> PostChargeAsync(Guid id, PostChargeRequest r, CancellationToken ct) =>
        PostAsync<PostingResponse>($"api/v1/folios/{id}/charges", r, ct);
    public Task<ApiResult<PostingResponse>> PostPaymentAsync(Guid id, PaymentRequest r, CancellationToken ct) =>
        PostAsync<PostingResponse>($"api/v1/folios/{id}/payments", r, ct);
    public Task<ApiResult<PostingResponse>> PostAllowanceAsync(Guid id, AllowanceRequest r, CancellationToken ct) =>
        PostAsync<PostingResponse>($"api/v1/folios/{id}/allowances", r, ct);
    public Task<ApiResult<PostingResponse>> TransferBalanceAsync(Guid id, BalanceTransferRequest r, CancellationToken ct) =>
        PostAsync<PostingResponse>($"api/v1/folios/{id}/balance-transfers", r, ct);
    public Task<ApiResult<List<RoutingRuleDto>>> RoutingRulesAsync(Guid id, CancellationToken ct) => GetAsync<List<RoutingRuleDto>>($"api/v1/folios/{id}/routing-rules", ct);
    public Task<ApiResult<Guid>> AddRoutingRuleAsync(Guid id, RoutingRuleRequest r, CancellationToken ct) => PostAsync<Guid>($"api/v1/folios/{id}/routing-rules", r, ct);
    public Task<ApiResult<NoContent>> DeactivateRoutingRuleAsync(Guid ruleId, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/folios/routing-rules/{ruleId}/deactivate", null, ct);
    public Task<ApiResult<InvoicePreview>> PreviewInvoiceAsync(Guid id, int window, CancellationToken ct) =>
        GetAsync<InvoicePreview>($"api/v1/folios/{id}/windows/{window}/invoice-preview", ct);
    public Task<ApiResult<IssueInvoiceResponse>> IssueInvoiceAsync(Guid id, int window, CancellationToken ct) =>
        PostAsync<IssueInvoiceResponse>($"api/v1/folios/{id}/windows/{window}/invoices", null, ct);

    // Entries
    public Task<ApiResult<PostingResponse>> VoidAsync(Guid entryId, string reason, CancellationToken ct) =>
        PostAsync<PostingResponse>($"api/v1/folio-entries/{entryId}/void", new ReasonRequest(reason), ct);
    public Task<ApiResult<PostingResponse>> AdjustAsync(Guid entryId, AdjustRequest r, CancellationToken ct) =>
        PostAsync<PostingResponse>($"api/v1/folio-entries/{entryId}/adjust", r, ct);
    public Task<ApiResult<PostingResponse>> TransferAsync(Guid entryId, TransferRequest r, CancellationToken ct) =>
        PostAsync<PostingResponse>($"api/v1/folio-entries/{entryId}/transfer", r, ct);
    public Task<ApiResult<PostingResponse>> RefundAsync(Guid entryId, RefundRequest r, CancellationToken ct) =>
        PostAsync<PostingResponse>($"api/v1/folio-entries/{entryId}/refund", r, ct);

    // Room charges
    public Task<ApiResult<RoomChargeRunResponse>> RunRoomChargesAsync(DateOnly? date, CancellationToken ct) =>
        PostAsync<RoomChargeRunResponse>("api/v1/billing/room-charges", new RoomChargeRunRequest(date), ct);

    // Deposits
    public Task<ApiResult<DepositSummary>> DepositsAsync(Guid reservationId, CancellationToken ct) =>
        GetAsync<DepositSummary>($"api/v1/reservations/{reservationId}/deposits", ct);
    public Task<ApiResult<Guid>> TakeDepositAsync(Guid reservationId, TakeDepositRequest r, CancellationToken ct) =>
        PostAsync<Guid>($"api/v1/reservations/{reservationId}/deposits", r, ct);
    public Task<ApiResult<decimal>> ApplyDepositsAsync(Guid reservationId, CancellationToken ct) =>
        PostAsync<decimal>($"api/v1/reservations/{reservationId}/deposits/apply", null, ct);
    public Task<ApiResult<Guid>> RefundDepositAsync(Guid reservationId, Guid entryId, RefundRequest r, CancellationToken ct) =>
        PostAsync<Guid>($"api/v1/reservations/{reservationId}/deposits/{entryId}/refund", r, ct);
    public Task<ApiResult<Guid>> VoidDepositAsync(Guid reservationId, Guid entryId, string reason, CancellationToken ct) =>
        PostAsync<Guid>($"api/v1/reservations/{reservationId}/deposits/{entryId}/void", new ReasonRequest(reason), ct);

    // Invoices
    public Task<ApiResult<PagedResponse<InvoiceListItem>>> InvoicesAsync(InvoiceListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<InvoiceListItem>>(List("api/v1/invoices", q, ("type", q.Type), ("from", Iso(q.From)), ("to", Iso(q.To)),
            ("folioId", q.FolioId), ("reservationId", q.ReservationId)), ct);
    public Task<ApiResult<InvoiceDetail>> InvoiceAsync(Guid id, CancellationToken ct) => GetAsync<InvoiceDetail>($"api/v1/invoices/{id}", ct);
    public Task<ApiResult<ApiFile>> InvoicePdfAsync(Guid id, CancellationToken ct) => GetFileAsync($"api/v1/invoices/{id}/pdf", ct);
    public Task<ApiResult<IssueInvoiceResponse>> CreditNoteAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<IssueInvoiceResponse>($"api/v1/invoices/{id}/credit-note", new ReasonRequest(reason), ct);
}
