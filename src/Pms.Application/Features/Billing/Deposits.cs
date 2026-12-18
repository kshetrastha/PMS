using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Billing;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using D = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Billing;

// The advance deposit ledger (doc 4(c)): money taken against a reservation before any folio exists.

public sealed record GetDepositsQuery(Guid ReservationId) : IRequest<DepositSummary>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRead;
}

internal sealed class GetDepositsQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDates)
    : IRequestHandler<GetDepositsQuery, DepositSummary>
{
    public async Task<DepositSummary> Handle(GetDepositsQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var res = await db.Reservations.AsNoTracking().Include(r => r.Rooms).SingleOrDefaultAsync(r => r.Id == request.ReservationId, cancellationToken)
                  ?? throw new NotFoundException("Reservation", request.ReservationId);
        var entries = await db.AdvanceDepositEntries.AsNoTracking().Where(e => e.ReservationId == res.Id).OrderBy(e => e.PostedAtUtc).ToListAsync(cancellationToken);
        var userIds = entries.Where(e => e.PostedBy != null).Select(e => e.PostedBy!.Value).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UserName, cancellationToken);
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        var hasFolio = await db.Folios.AnyAsync(f => f.ReservationId == res.Id, cancellationToken);
        var (required, due) = res.DepositDue;
        return new DepositSummary(res.Id, res.ConfirmationNumber, res.CurrencyCode, required.Amount, due, entries.Sum(e => e.Amount),
            -entries.Where(e => e.Kind == D.DepositEntryKind.AppliedToFolio).Sum(e => e.Amount), hasFolio,
            entries.Select(e => new DepositEntryDto(e.Id, e.Kind.Map<DepositEntryKind>(), e.Amount, e.Method?.Map<PaymentMethod>(), e.BusinessDate,
                e.PostedAtUtc, e.PostedBy is { } u ? users.GetValueOrDefault(u) : null, e.Reference, e.Reason, e.RelatedEntryId, e.CardBrand, e.CardLast4,
                DepositRules.Refundable(e, entries), e.Kind == D.DepositEntryKind.Received && e.BusinessDate == businessDate
                    && entries.All(x => x.RelatedEntryId != e.Id))).ToList());
    }
}

internal static class DepositRules
{
    /// <summary>What can still be refunded of a receipt: its amount less refunds and voids, and never more than is still held.</summary>
    public static decimal Refundable(D.AdvanceDepositEntry receipt, IReadOnlyList<D.AdvanceDepositEntry> all)
    {
        if (receipt.Kind != D.DepositEntryKind.Received) return 0m;
        var left = receipt.Amount + all.Where(e => e.RelatedEntryId == receipt.Id).Sum(e => e.Amount);
        return Math.Max(0m, Math.Min(left, all.Sum(e => e.Amount)));
    }
}

public sealed record TakeDepositCommand(Guid ReservationId, TakeDepositRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.PaymentsPost;
}

internal sealed class TakeDepositCommandValidator : AbstractValidator<TakeDepositCommand>
{
    public TakeDepositCommandValidator()
    {
        RuleFor(x => x.Data.Method).IsInEnum().NotEqual(PaymentMethod.CityLedger).WithMessage("A deposit cannot be taken on city ledger.")
            .OverridePropertyName(nameof(TakeDepositRequest.Method));
        RuleFor(x => x.Data.Amount).Money().OverridePropertyName(nameof(TakeDepositRequest.Amount));
        RuleFor(x => x.Data.Reference).MaximumLength(D.FolioEntry.MaxReferenceLength).OverridePropertyName(nameof(TakeDepositRequest.Reference));
        RuleFor(x => x.Data.CardToken).NotEmpty().MaximumLength(128).When(x => x.Data.Method is PaymentMethod.Card or PaymentMethod.OtaVirtualCard && x.Data.StoredCardId is null)
            .WithMessage("Card payments need a card token from the payment terminal, or a card on file.").OverridePropertyName(nameof(TakeDepositRequest.CardToken));
    }
}

internal sealed class TakeDepositCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx, IPaymentGateway gateway,
    Integrations.StoredCardTokens cards)
    : IRequestHandler<TakeDepositCommand, Guid>
{
    public Task<Guid> Handle(TakeDepositCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            await folios.Locks.LockReservationAsync(request.ReservationId, ct);
            var res = await db.Reservations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == request.ReservationId, ct)
                      ?? throw new NotFoundException("Reservation", request.ReservationId);
            if (res.Status is not (R.ReservationStatus.Tentative or R.ReservationStatus.OnHold or R.ReservationStatus.Confirmed))
                throw new DomainException($"A deposit cannot be taken on a {res.Status} reservation; post a payment to its folio instead.");
            var d = request.Data;
            var method = d.Method.Map<D.PaymentMethod>();
            var token = await cards.ResolveAsync(d.CardToken, d.StoredCardId, res.Id, ct);
            var details = await BillingPayments.ChargeAsync(gateway, method, d.Amount, res.CurrencyCode, token, d.Reference ?? res.ConfirmationNumber, ct);
            var entry = D.AdvanceDepositEntry.Received(res.Id, d.Amount, res.CurrencyCode, details, d.Reference, await folios.ContextAsync(ct));
            db.AdvanceDepositEntries.Add(entry);
            await db.SaveChangesAsync(ct);
            return entry.Id;
        }, cancellationToken);
}

public sealed record RefundDepositCommand(Guid DepositEntryId, RefundRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRefund;
}

internal sealed class RefundDepositCommandValidator : AbstractValidator<RefundDepositCommand>
{
    public RefundDepositCommandValidator()
    {
        RuleFor(x => x.Data.Amount).Money().OverridePropertyName(nameof(RefundRequest.Amount));
        RuleFor(x => x.Data.Reason).Reason().OverridePropertyName(nameof(RefundRequest.Reason));
    }
}

internal sealed class RefundDepositCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx, IPaymentGateway gateway)
    : IRequestHandler<RefundDepositCommand, Guid>
{
    public Task<Guid> Handle(RefundDepositCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var receipt = await db.AdvanceDepositEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == request.DepositEntryId, ct)
                          ?? throw new NotFoundException("Deposit", request.DepositEntryId);
            await folios.Locks.LockReservationAsync(receipt.ReservationId, ct);
            var all = await db.AdvanceDepositEntries.AsNoTracking().Where(e => e.ReservationId == receipt.ReservationId).ToListAsync(ct);
            var refundable = DepositRules.Refundable(receipt, all);
            var amount = D.FolioEntry.Round(request.Data.Amount);
            if (amount > refundable)
                throw new DomainException($"At most {refundable:0.00} of this deposit can still be refunded.", BillingErrorCodes.RefundExceedsPayment);
            var reference = await BillingPayments.RefundAsync(gateway, receipt.Method, receipt.GatewayReference, amount, receipt.CurrencyCode, ct);
            var entry = D.AdvanceDepositEntry.RefundOf(receipt, amount, refundable, request.Data.Reason, reference, await folios.ContextAsync(ct));
            db.AdvanceDepositEntries.Add(entry);
            await db.SaveChangesAsync(ct);
            return entry.Id;
        }, cancellationToken);
}

public sealed record VoidDepositCommand(Guid DepositEntryId, string Reason) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioVoid;
}

internal sealed class VoidDepositCommandValidator : AbstractValidator<VoidDepositCommand>
{
    public VoidDepositCommandValidator() => RuleFor(x => x.Reason).Reason();
}

internal sealed class VoidDepositCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx, IPaymentGateway gateway)
    : IRequestHandler<VoidDepositCommand, Guid>
{
    public Task<Guid> Handle(VoidDepositCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var receipt = await db.AdvanceDepositEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == request.DepositEntryId, ct)
                          ?? throw new NotFoundException("Deposit", request.DepositEntryId);
            await folios.Locks.LockReservationAsync(receipt.ReservationId, ct);
            var all = await db.AdvanceDepositEntries.AsNoTracking().Where(e => e.ReservationId == receipt.ReservationId).ToListAsync(ct);
            if (all.Any(e => e.RelatedEntryId == receipt.Id))
                throw new DomainException("This deposit was already refunded or voided.", BillingErrorCodes.AlreadyVoided);
            if (all.Sum(e => e.Amount) < receipt.Amount) throw new DomainException("This deposit was already applied to the folio; it cannot be voided.");
            var ctx = await folios.ContextAsync(ct);
            var entry = D.AdvanceDepositEntry.VoidOf(receipt, request.Reason, ctx);
            if (receipt.Method is D.PaymentMethod.Card or D.PaymentMethod.OtaVirtualCard)
            {
                var result = await gateway.VoidAsync(receipt.GatewayReference ?? "", ct);
                if (!result.Approved) throw new PaymentDeclinedException(result.DeclineReason ?? "The gateway refused the void.");
            }
            db.AdvanceDepositEntries.Add(entry);
            await db.SaveChangesAsync(ct);
            return entry.Id;
        }, cancellationToken);
}

/// <summary>Moves the held deposit to the folio (check-in will call this in Phase 6; the reservation page offers it now).</summary>
public sealed record ApplyDepositsCommand(Guid ReservationId) : IRequest<decimal>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.PaymentsPost;
}

internal sealed class ApplyDepositsCommandHandler(IPmsDbContext db, IReservationBilling billing, ITransactionRunner tx)
    : IRequestHandler<ApplyDepositsCommand, decimal>
{
    public Task<decimal> Handle(ApplyDepositsCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var res = await db.Reservations.Include(r => r.Rooms).ThenInclude(r => r.Guests).SingleOrDefaultAsync(r => r.Id == request.ReservationId, ct)
                      ?? throw new NotFoundException("Reservation", request.ReservationId);
            if (res.Status is not (R.ReservationStatus.Confirmed or R.ReservationStatus.CheckedIn))
                throw new DomainException($"Deposits are applied to the folio of a confirmed or in-house booking, not a {res.Status} one.");
            var applied = await billing.ApplyDepositsAsync(res, ct);
            if (applied == 0m) throw new DomainException("No deposit is held for this reservation.");
            await db.SaveChangesAsync(ct);
            return applied;
        }, cancellationToken);
}

/// <summary>Penalties on cancel and no-show, deposits to the folio (see <see cref="IReservationBilling"/>).</summary>
internal sealed class ReservationBilling(IPmsDbContext db, FolioService folios) : IReservationBilling
{
    public async Task PostPenaltiesAsync(R.Reservation reservation, IReadOnlyDictionary<Guid, decimal> penaltyByRoom, bool noShow, CancellationToken ct)
    {
        var rooms = penaltyByRoom.Where(p => p.Value > 0m).ToList();
        if (rooms.Count == 0) return;
        var ctx = await folios.ContextAsync(ct);
        var code = await folios.Codes.SystemAsync(noShow ? D.SystemCodeKeys.NoShowPenalty : D.SystemCodeKeys.CancellationPenalty, ct);
        var list = await folios.OpenReservationFoliosAsync(reservation, null, ct);
        foreach (var (roomId, penalty) in rooms)
        {
            var folio = list.Single(f => f.ReservationRoomId == roomId);
            await folios.PostChargeAsync(folio, folio.Window(1), code, 1m, penalty, noShow ? "No-show charge" : "Cancellation fee", reservation.ConfirmationNumber,
                null, reservation.Arrival < ctx.BusinessDate ? reservation.Arrival : ctx.BusinessDate, null, D.EntryKind.Charge, ctx, ct);
        }
        await ApplyDepositsAsync(reservation, ct);
    }

    public async Task<decimal> ApplyDepositsAsync(R.Reservation reservation, CancellationToken ct)
    {
        await folios.Locks.LockReservationAsync(reservation.Id, ct);
        var held = await db.AdvanceDepositEntries.Where(e => e.ReservationId == reservation.Id).SumAsync(e => (decimal?)e.Amount, ct) ?? 0m;
        if (held <= 0m) return 0m;
        var list = await folios.OpenReservationFoliosAsync(reservation, null, ct);
        var first = reservation.Rooms.OrderBy(r => r.LineNumber).First(r => list.Any(f => f.ReservationRoomId == r.Id));
        var folio = list.Single(f => f.ReservationRoomId == first.Id);
        var w = folio.Window(1);
        await folios.Locks.LockWindowsAsync([w.Id], ct);
        var ctx = await folios.ContextAsync(ct);
        var code = await folios.Codes.SystemAsync(D.SystemCodeKeys.DepositApplied, ct);
        var entry = D.FolioEntry.Create(new D.EntrySpec
        {
            Folio = folio, Window = w, Code = code, Kind = D.EntryKind.DepositApplied, Amount = held, Reference = reservation.ConfirmationNumber,
            Description = "Advance deposit applied",
        }, ctx);
        var deposit = D.AdvanceDepositEntry.AppliedToFolio(reservation.Id, held, reservation.CurrencyCode, entry.Id, ctx);
        db.FolioEntries.Add(entry);
        db.AdvanceDepositEntries.Add(deposit);
        return held;
    }
}

/// <summary>A guest merge moves folio windows paid by the merged guest to the survivor (issued invoices keep their copy).</summary>
internal sealed class BillingMergeParticipant(IPmsDbContext db) : Guests.IGuestMergeParticipant
{
    public string Name => "Folios";

    public async Task<int> MoveAsync(Guid fromGuestId, Guid toGuestId, CancellationToken cancellationToken)
    {
        var windows = await db.FolioWindows.Where(w => w.PayeeGuestId == fromGuestId).ToListAsync(cancellationToken);
        foreach (var w in windows) w.SetPayee(D.PayeeType.Guest, toGuestId);
        return windows.Count;
    }
}
