namespace Pms.Application.Features.Billing;

/// <summary>
/// Row locks on folio windows. Every write to a window locks its row first (SELECT … FOR UPDATE on folio_windows), so two refunds, two voids
/// or a posting racing a close cannot both pass their checks. Entries themselves cannot be locked: FOR UPDATE needs UPDATE rights, which the
/// runtime role does not have on the insert-only tables.
/// </summary>
public interface IFolioLock
{
    /// <summary>Locks the windows in id order (no deadlocks between two callers). Needs a transaction.</summary>
    Task LockWindowsAsync(IEnumerable<Guid> windowIds, CancellationToken cancellationToken);

    /// <summary>A transaction-scoped advisory lock on a key (seeding a property's code chart once). Needs a transaction.</summary>
    Task LockKeyAsync(string key, CancellationToken cancellationToken);

    /// <summary>Locks the reservation row (deposit ledger operations). Needs a transaction.</summary>
    Task LockReservationAsync(Guid reservationId, CancellationToken cancellationToken);

    /// <summary>Locks room rows in id order (room assignment: one room, one stay). Needs a transaction.</summary>
    Task LockRoomsAsync(IEnumerable<Guid> roomIds, CancellationToken cancellationToken);
}

/// <summary>Gap-free numbers per property, document type and year (invoices, credit notes, folios).</summary>
public interface IDocumentNumbers
{
    /// <summary>
    /// Takes the next number inside the caller's transaction: the sequence row stays locked until commit, and a rollback gives the number back.
    /// </summary>
    Task<int> NextAsync(Guid propertyId, string documentType, int year, CancellationToken cancellationToken);
}

public sealed record GatewayChargeRequest(string Token, decimal Amount, string CurrencyCode, string? Reference);

/// <param name="Reference">The gateway's transaction id, used for refunds and voids.</param>
public sealed record GatewayResult(bool Approved, string? Reference, string? AuthorizationCode, string? CardBrand, string? CardLast4, string? DeclineReason)
{
    public static GatewayResult Declined(string reason) => new(false, null, null, null, null, reason);
}

/// <summary>Card and virtual-card payments. Phase 5 registers a fake; the real gateway comes in Phase 9. Never sees or returns a card number.</summary>
public interface IPaymentGateway
{
    Task<GatewayResult> ChargeAsync(GatewayChargeRequest request, CancellationToken cancellationToken);
    Task<GatewayResult> RefundAsync(string gatewayReference, decimal amount, string currencyCode, CancellationToken cancellationToken);
    Task<GatewayResult> VoidAsync(string gatewayReference, CancellationToken cancellationToken);

    /// <summary>Holds an amount on the card without taking it (Phase 6 pre-authorisation). The reference is used to capture or release it.</summary>
    Task<GatewayResult> AuthorizeAsync(GatewayChargeRequest request, CancellationToken cancellationToken);
    /// <summary>Takes up to the authorised amount; the rest of the hold lapses.</summary>
    Task<GatewayResult> CaptureAsync(string authorizationReference, decimal amount, string currencyCode, CancellationToken cancellationToken);
    Task<GatewayResult> ReleaseAsync(string authorizationReference, CancellationToken cancellationToken);
}

/// <summary>Renders stored invoices and folio print-outs as PDF.</summary>
public interface IBillingPdfRenderer
{
    byte[] RenderInvoice(Contracts.Billing.InvoiceDetail invoice);
    byte[] RenderFolio(Contracts.Billing.FolioDetail folio, int windowNumber, IReadOnlyList<Contracts.Billing.FolioEntryDto> entries);
}

/// <summary>Posts the nightly room charges for one business date (night audit, Phase 8, calls this). Idempotent.</summary>
public interface IRoomChargePoster
{
    Task<Contracts.Billing.RoomChargeRunResponse> PostRoomChargesAsync(Guid propertyId, DateOnly businessDate, CancellationToken cancellationToken);

    /// <summary>Posts the stay's nights before <paramref name="beforeDate"/> that were missed (check-out). Inside the caller's transaction.</summary>
    Task<int> PostMissingNightsAsync(Guid reservationId, DateOnly beforeDate, CancellationToken cancellationToken);
}

/// <summary>
/// What other modules call when a reservation's state affects billing: penalties on cancel and no-show, deposits at check-in.
/// Runs inside the caller's transaction and adds to the caller's change tracker; the caller saves.
/// </summary>
public interface IReservationBilling
{
    /// <summary>Opens the folios if needed, posts each room's penalty and applies the held deposits (approved default 9).</summary>
    Task PostPenaltiesAsync(Domain.Reservations.Reservation reservation, IReadOnlyDictionary<Guid, decimal> penaltyByRoom, bool noShow,
        CancellationToken cancellationToken);

    /// <summary>Opens the reservation's folios (if needed) and moves the held deposit to the first room's folio, window 1.</summary>
    Task<decimal> ApplyDepositsAsync(Domain.Reservations.Reservation reservation, CancellationToken cancellationToken);
}
