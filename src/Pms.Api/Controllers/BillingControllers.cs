using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Billing;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.Reservations; // ReasonRequest
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

// Billing and folios (doc 4(a)–(g), 8(g), 10). Every endpoint works on the property selected with X-Property-Id.
// Posted entries, deposits and invoices are never changed or deleted: there is no PUT, PATCH or DELETE for them. A correction is a new row
// (void, adjustment, transfer, refund, credit note) that points at the original. A closed window: 422 window_closed. Declined card: 402
// payment_declined. Changing an issued record: 409 immutable_financial_record.

[ApiController]
[Route("api/v1/transaction-codes")]
public sealed class TransactionCodesController(ISender sender) : ControllerBase
{
    /// <summary>The transaction code chart. sortBy: code (default), name, category. manualOnly: codes a user may post by hand.</summary>
    [HttpGet]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<PagedResponse<TransactionCodeDto>> List([FromQuery] TransactionCodeListQuery q, CancellationToken ct) =>
        sender.Send(new GetTransactionCodesQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Category = q.Category, ManualOnly = q.ManualOnly, IncludeInactive = q.IncludeInactive,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<TransactionCodeDto> Get(Guid id, CancellationToken ct) => sender.Send(new GetTransactionCodeQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Billing.Setup)]
    [ProducesResponseType<Guid>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] TransactionCodeRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveTransactionCodeCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, id);
    }

    /// <summary>Changes a code's name, account mapping and taxes. Entries already posted keep the values they were posted with.</summary>
    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Billing.Setup)]
    public async Task<IActionResult> Update(Guid id, [FromBody] TransactionCodeRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveTransactionCodeCommand(id, r), ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/deactivate")]
    [HasPermission(Permissions.Billing.Setup)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken ct)
    {
        await sender.Send(new SetTransactionCodeActiveCommand(id, false), ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/activate")]
    [HasPermission(Permissions.Billing.Setup)]
    public async Task<IActionResult> Activate(Guid id, CancellationToken ct)
    {
        await sender.Send(new SetTransactionCodeActiveCommand(id, true), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/folios")]
public sealed class FoliosController(ISender sender) : ControllerBase
{
    /// <summary>Paged folios with their balances. search: folio number, confirmation number, group code or guest name. sortBy: number (default), created, arrival, balance.</summary>
    [HttpGet]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<PagedResponse<FolioListItem>> List([FromQuery] FolioListQuery q, CancellationToken ct) =>
        sender.Send(new GetFoliosQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Status = q.Status, WithBalance = q.WithBalance, ReservationId = q.ReservationId, GroupId = q.GroupId,
        }, ct);

    /// <summary>A folio with its windows; each window's balance is the sum of its debits minus its credits.</summary>
    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<FolioDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetFolioQuery(id), ct);

    /// <summary>The ledger in posting order with a running balance per window, and what may be done with each entry.</summary>
    [HttpGet("{id:guid}/entries")]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<IReadOnlyList<FolioEntryDto>> Entries(Guid id, [FromQuery] int? window, CancellationToken ct) =>
        sender.Send(new GetFolioEntriesQuery(id, window), ct);

    /// <summary>A folio window print-out (not a tax invoice) as PDF.</summary>
    [HttpGet("{id:guid}/windows/{window:int}/print")]
    [HasPermission(Permissions.Billing.FolioRead)]
    public async Task<IActionResult> Print(Guid id, int window, CancellationToken ct)
    {
        var file = await sender.Send(new GetFolioPrintQuery(id, window), ct);
        return File(file.Content, "application/pdf", file.FileName);
    }

    /// <summary>Opens a folio for every room of the reservation that has none (or for one room), with the default payees and routing.</summary>
    [HttpPost("reservation/{reservationId:guid}")]
    [HasPermission(Permissions.Billing.FolioPost)]
    public Task<OpenFoliosResponse> OpenForReservation(Guid reservationId, [FromQuery] Guid? reservationRoomId, CancellationToken ct) =>
        sender.Send(new OpenReservationFoliosCommand(reservationId, reservationRoomId), ct);

    /// <summary>Opens the master folio of a group with master billing, and its routing rule for room, tax and service charge.</summary>
    [HttpPost("group/{groupId:guid}")]
    [HasPermission(Permissions.Billing.FolioPost)]
    public Task<Guid> OpenForGroup(Guid groupId, CancellationToken ct) => sender.Send(new OpenGroupMasterFolioCommand(groupId), ct);

    /// <summary>Adds a window (split folio, up to 8) with its payee. Returns the new window number.</summary>
    [HttpPost("{id:guid}/windows")]
    [HasPermission(Permissions.Billing.FolioSplit)]
    public Task<int> AddWindow(Guid id, [FromBody] WindowRequest r, CancellationToken ct) => sender.Send(new AddFolioWindowCommand(id, r), ct);

    [HttpPost("{id:guid}/windows/{window:int}/payee")]
    [HasPermission(Permissions.Billing.FolioSplit)]
    public async Task<IActionResult> SetPayee(Guid id, int window, [FromBody] WindowRequest r, CancellationToken ct)
    {
        await sender.Send(new SetWindowPayeeCommand(id, window, r), ct);
        return NoContent();
    }

    /// <summary>Closes a window whose balance is zero (422 balance_not_zero otherwise). The folio closes with its last window.</summary>
    [HttpPost("{id:guid}/windows/{window:int}/close")]
    [HasPermission(Permissions.Billing.FolioPost)]
    public async Task<IActionResult> CloseWindow(Guid id, int window, CancellationToken ct)
    {
        await sender.Send(new CloseFolioWindowCommand(id, window), ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/windows/{window:int}/reopen")]
    [HasPermission(Permissions.Billing.FolioAdjust)]
    public async Task<IActionResult> ReopenWindow(Guid id, int window, [FromBody] ReasonRequest r, CancellationToken ct)
    {
        await sender.Send(new ReopenFolioWindowCommand(id, window, r.Reason), ct);
        return NoContent();
    }

    /// <summary>Posts a charge; tax and service charge lines are added as its children. Routing rules may send it to another window or folio.</summary>
    [HttpPost("{id:guid}/charges")]
    [HasPermission(Permissions.Billing.FolioPost)]
    public Task<PostingResponse> PostCharge(Guid id, [FromBody] PostChargeRequest r, CancellationToken ct) => sender.Send(new PostChargeCommand(id, r), ct);

    /// <summary>Takes a payment. Cards and OTA virtual cards go through the payment gateway with a token; no card number is accepted.</summary>
    [HttpPost("{id:guid}/payments")]
    [HasPermission(Permissions.Billing.PaymentsPost)]
    public Task<PostingResponse> PostPayment(Guid id, [FromBody] PaymentRequest r, CancellationToken ct) => sender.Send(new PostPaymentCommand(id, r), ct);

    /// <summary>A goodwill allowance (credit) with a reason.</summary>
    [HttpPost("{id:guid}/allowances")]
    [HasPermission(Permissions.Billing.FolioAdjust)]
    public Task<PostingResponse> PostAllowance(Guid id, [FromBody] AllowanceRequest r, CancellationToken ct) => sender.Send(new PostAllowanceCommand(id, r), ct);

    /// <summary>Moves a window's whole balance to another window or folio as a paired credit and debit.</summary>
    [HttpPost("{id:guid}/balance-transfers")]
    [HasPermission(Permissions.Billing.FolioSplit)]
    public Task<PostingResponse> TransferBalance(Guid id, [FromBody] BalanceTransferRequest r, CancellationToken ct) =>
        sender.Send(new BalanceTransferCommand(id, r), ct);

    [HttpGet("{id:guid}/routing-rules")]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<IReadOnlyList<RoutingRuleDto>> RoutingRules(Guid id, CancellationToken ct) => sender.Send(new GetRoutingRulesQuery(id), ct);

    /// <summary>Adds a routing rule for the folio's reservation (or group). Rules apply to postings made after they are saved.</summary>
    [HttpPost("{id:guid}/routing-rules")]
    [HasPermission(Permissions.Billing.FolioSplit)]
    public Task<Guid> AddRoutingRule(Guid id, [FromBody] RoutingRuleRequest r, CancellationToken ct) => sender.Send(new SaveRoutingRuleCommand(id, null, r), ct);

    [HttpPut("{id:guid}/routing-rules/{ruleId:guid}")]
    [HasPermission(Permissions.Billing.FolioSplit)]
    public async Task<IActionResult> UpdateRoutingRule(Guid id, Guid ruleId, [FromBody] RoutingRuleRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveRoutingRuleCommand(id, ruleId, r), ct);
        return NoContent();
    }

    [HttpPost("routing-rules/{ruleId:guid}/deactivate")]
    [HasPermission(Permissions.Billing.FolioSplit)]
    public async Task<IActionResult> DeactivateRoutingRule(Guid ruleId, CancellationToken ct)
    {
        await sender.Send(new DeactivateRoutingRuleCommand(ruleId), ct);
        return NoContent();
    }

    /// <summary>What an invoice for the window would contain now (the uninvoiced charges, taxes and settlements).</summary>
    [HttpGet("{id:guid}/windows/{window:int}/invoice-preview")]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<InvoicePreview> PreviewInvoice(Guid id, int window, CancellationToken ct) => sender.Send(new PreviewInvoiceQuery(id, window), ct);

    /// <summary>Issues the window's invoice with the next gap-free number for the property and year.</summary>
    [HttpPost("{id:guid}/windows/{window:int}/invoices")]
    [HasPermission(Permissions.Billing.InvoicesIssue)]
    public Task<IssueInvoiceResponse> IssueInvoice(Guid id, int window, CancellationToken ct) => sender.Send(new IssueInvoiceCommand(id, window), ct);
}

[ApiController]
[Route("api/v1/folio-entries")]
public sealed class FolioEntriesController(ISender sender) : ControllerBase
{
    /// <summary>Voids an entry on its own business date: a reversing entry for it and its tax lines. Later, use an adjustment.</summary>
    [HttpPost("{id:guid}/void")]
    [HasPermission(Permissions.Billing.FolioVoid)]
    public Task<PostingResponse> Void(Guid id, [FromBody] ReasonRequest r, CancellationToken ct) => sender.Send(new VoidFolioEntryCommand(id, r.Reason), ct);

    /// <summary>Corrects an entry by a signed amount (negative reduces it), with its tax lines recalculated in proportion.</summary>
    [HttpPost("{id:guid}/adjust")]
    [HasPermission(Permissions.Billing.FolioAdjust)]
    public Task<PostingResponse> Adjust(Guid id, [FromBody] AdjustRequest r, CancellationToken ct) => sender.Send(new AdjustFolioEntryCommand(id, r), ct);

    /// <summary>Moves an entry and its tax lines to another window or folio: reversed at the source, posted again at the target.</summary>
    [HttpPost("{id:guid}/transfer")]
    [HasPermission(Permissions.Billing.FolioSplit)]
    public Task<PostingResponse> Transfer(Guid id, [FromBody] TransferRequest r, CancellationToken ct) => sender.Send(new TransferFolioEntryCommand(id, r), ct);

    /// <summary>Refunds part or all of a payment, up to what is still refundable.</summary>
    [HttpPost("{id:guid}/refund")]
    [HasPermission(Permissions.Billing.FolioRefund)]
    public Task<PostingResponse> Refund(Guid id, [FromBody] RefundRequest r, CancellationToken ct) => sender.Send(new RefundFolioEntryCommand(id, r), ct);
}

[ApiController]
[Route("api/v1/billing")]
public sealed class BillingPostingsController(ISender sender) : ControllerBase
{
    /// <summary>
    /// Posting from an outlet system (POS). Finds the in-house folio by room number or reservation. idempotencyKey is required: a resend with
    /// the same source and key returns the first posting.
    /// </summary>
    [HttpPost("postings")]
    [HasPermission(Permissions.Billing.FolioPost)]
    public Task<PostingResponse> ExternalPosting([FromBody] ExternalPostingRequest r, CancellationToken ct) => sender.Send(new PostExternalChargeCommand(r), ct);

    /// <summary>Posts tonight's room charges for every in-house room (the night audit does this in Phase 8). Running it again posts nothing new.</summary>
    [HttpPost("room-charges")]
    [HasPermission(Permissions.Billing.RoomCharges)]
    public Task<RoomChargeRunResponse> RunRoomCharges([FromBody] RoomChargeRunRequest r, CancellationToken ct) =>
        sender.Send(new RunRoomChargesCommand(r.BusinessDate), ct);
}

[ApiController]
[Route("api/v1/reservations/{reservationId:guid}/deposits")]
public sealed class DepositsController(ISender sender) : ControllerBase
{
    /// <summary>The reservation's advance deposit ledger: received, refunded, voided and applied amounts, and what is still held.</summary>
    [HttpGet]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<DepositSummary> Get(Guid reservationId, CancellationToken ct) => sender.Send(new GetDepositsQuery(reservationId), ct);

    [HttpPost]
    [HasPermission(Permissions.Billing.PaymentsPost)]
    public Task<Guid> Take(Guid reservationId, [FromBody] TakeDepositRequest r, CancellationToken ct) => sender.Send(new TakeDepositCommand(reservationId, r), ct);

    /// <summary>Moves the held deposit to the first room's folio (window 1). Done at check-in; returns the amount applied.</summary>
    [HttpPost("apply")]
    [HasPermission(Permissions.Billing.PaymentsPost)]
    public Task<decimal> Apply(Guid reservationId, CancellationToken ct) => sender.Send(new ApplyDepositsCommand(reservationId), ct);

    [HttpPost("{entryId:guid}/refund")]
    [HasPermission(Permissions.Billing.FolioRefund)]
    public Task<Guid> Refund(Guid reservationId, Guid entryId, [FromBody] RefundRequest r, CancellationToken ct) =>
        sender.Send(new RefundDepositCommand(entryId, r), ct);

    /// <summary>Voids a deposit taken by mistake, on the business date it was taken.</summary>
    [HttpPost("{entryId:guid}/void")]
    [HasPermission(Permissions.Billing.FolioVoid)]
    public Task<Guid> Void(Guid reservationId, Guid entryId, [FromBody] ReasonRequest r, CancellationToken ct) =>
        sender.Send(new VoidDepositCommand(entryId, r.Reason), ct);
}

[ApiController]
[Route("api/v1/invoices")]
public sealed class InvoicesController(ISender sender) : ControllerBase
{
    /// <summary>Paged invoices and credit notes. search: number, payee or confirmation number. sortBy: issued (default, newest first), number, total.</summary>
    [HttpGet]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<PagedResponse<InvoiceListItem>> List([FromQuery] InvoiceListQuery q, CancellationToken ct) =>
        sender.Send(new GetInvoicesQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            Type = q.Type, From = q.From, To = q.To, FolioId = q.FolioId, ReservationId = q.ReservationId,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Billing.FolioRead)]
    public Task<InvoiceDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetInvoiceQuery(id), ct);

    [HttpGet("{id:guid}/pdf")]
    [HasPermission(Permissions.Billing.FolioRead)]
    public async Task<IActionResult> Pdf(Guid id, CancellationToken ct)
    {
        var file = await sender.Send(new GetInvoicePdfQuery(id), ct);
        return File(file.Content, "application/pdf", file.FileName);
    }

    /// <summary>Cancels an issued invoice with a credit note for its full amount (needs invoices.credit and invoices.issue). The charges can then be invoiced again.</summary>
    [HttpPost("{id:guid}/credit-note")]
    [HasPermission(Permissions.Billing.InvoicesCredit)]
    public Task<IssueInvoiceResponse> CreditNote(Guid id, [FromBody] ReasonRequest r, CancellationToken ct) =>
        sender.Send(new IssueCreditNoteCommand(id, r.Reason), ct);
}
