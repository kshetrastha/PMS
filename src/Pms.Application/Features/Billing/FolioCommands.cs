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

internal static class BillingValidation
{
    public const int MaxReason = D.FolioEntry.MaxReasonLength;
    public const decimal MaxAmount = 10_000_000m;

    public static IRuleBuilderOptions<T, string> Reason<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().WithMessage("A reason is required.").MaximumLength(MaxReason);

    public static IRuleBuilderOptions<T, decimal> Money<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.GreaterThan(0m).LessThanOrEqualTo(MaxAmount).PrecisionScale(18, 2, true).WithMessage("Use an amount above zero with at most 2 decimals.");

    public static PostingResponse Response(IReadOnlyList<D.FolioEntry> entries, bool already = false) =>
        new(entries[0].FolioId, entries[0].WindowNumber, entries.Select(e => e.Id).ToList(), entries.Sum(e => e.Net), already);

    public static async Task EnsurePayeeAsync(IPmsDbContext db, PayeeType type, Guid id, CancellationToken ct)
    {
        var ok = type == PayeeType.Guest
            ? await db.Guests.AnyAsync(g => g.Id == id && g.IsActive, ct)
            : await db.CompanyProfiles.AnyAsync(c => c.Id == id && c.IsActive, ct);
        if (!ok) throw new DomainException(type == PayeeType.Guest ? "The payee guest was not found." : "The payee company or agent was not found.");
    }

    /// <summary>Writes a free-text reason for a non-ledger change (reopening a folio) into the audit log.</summary>
    public static void Note(IPmsDbContext db, ICurrentUser user, DateTime now, string entity, Guid id, object values) =>
        db.AuditLogs.Add(new Domain.Auditing.AuditLog(entity, id.ToString(), AuditAction.Update, null, System.Text.Json.JsonSerializer.Serialize(values),
            user.ActorId, user.ActorType, user.PropertyId, now, user.CorrelationId, user.IpAddress));
}

// ---------- Opening folios and windows ----------

public sealed record OpenReservationFoliosCommand(Guid ReservationId, Guid? ReservationRoomId) : IRequest<OpenFoliosResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioPost;
}

internal sealed class OpenReservationFoliosCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx)
    : IRequestHandler<OpenReservationFoliosCommand, OpenFoliosResponse>
{
    public Task<OpenFoliosResponse> Handle(OpenReservationFoliosCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var res = await db.Reservations.Include(r => r.Rooms).ThenInclude(r => r.Guests).SingleOrDefaultAsync(r => r.Id == request.ReservationId, ct)
                      ?? throw new NotFoundException("Reservation", request.ReservationId);
            if (res.Status is not (R.ReservationStatus.Confirmed or R.ReservationStatus.CheckedIn or R.ReservationStatus.CheckedOut))
                throw new DomainException($"A {res.Status} reservation has no folio. Folios open for confirmed and in-house bookings.");
            var list = await folios.OpenReservationFoliosAsync(res, request.ReservationRoomId, ct);
            await db.SaveChangesAsync(ct);
            return new OpenFoliosResponse(list.Select(f => f.Id).ToList());
        }, cancellationToken);
}

public sealed record OpenGroupMasterFolioCommand(Guid GroupId) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioPost;
}

internal sealed class OpenGroupMasterFolioCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx)
    : IRequestHandler<OpenGroupMasterFolioCommand, Guid>
{
    public Task<Guid> Handle(OpenGroupMasterFolioCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var group = await db.Groups.SingleOrDefaultAsync(g => g.Id == request.GroupId, ct) ?? throw new NotFoundException("Group", request.GroupId);
            if (!group.MasterBilling) throw new DomainException("Turn on master billing for the group first.");
            var master = await folios.EnsureGroupRoutingAsync(group.Id, ct);
            await db.SaveChangesAsync(ct);
            return master!.Id;
        }, cancellationToken);
}

public sealed record AddFolioWindowCommand(Guid FolioId, WindowRequest Data) : IRequest<int>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioSplit;
}

internal sealed class AddFolioWindowCommandHandler(IPmsDbContext db, FolioService folios) : IRequestHandler<AddFolioWindowCommand, int>
{
    public async Task<int> Handle(AddFolioWindowCommand request, CancellationToken cancellationToken)
    {
        await BillingValidation.EnsurePayeeAsync(db, request.Data.PayeeType, request.Data.PayeeId, cancellationToken);
        var folio = await folios.LoadFolioAsync(request.FolioId, cancellationToken);
        var w = folio.AddWindow(request.Data.PayeeType.Map<D.PayeeType>(), request.Data.PayeeId);
        await db.SaveChangesAsync(cancellationToken);
        return w.Number;
    }
}

public sealed record SetWindowPayeeCommand(Guid FolioId, int WindowNumber, WindowRequest Data) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioSplit;
}

internal sealed class SetWindowPayeeCommandHandler(IPmsDbContext db, FolioService folios) : IRequestHandler<SetWindowPayeeCommand, Unit>
{
    public async Task<Unit> Handle(SetWindowPayeeCommand request, CancellationToken cancellationToken)
    {
        await BillingValidation.EnsurePayeeAsync(db, request.Data.PayeeType, request.Data.PayeeId, cancellationToken);
        var folio = await folios.LoadFolioAsync(request.FolioId, cancellationToken);
        var w = folio.Window(request.WindowNumber);
        w.EnsureOpen();
        w.SetPayee(request.Data.PayeeType.Map<D.PayeeType>(), request.Data.PayeeId);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

public sealed record CloseFolioWindowCommand(Guid FolioId, int WindowNumber) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioPost;
}

internal sealed class CloseFolioWindowCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx, IDateTimeProvider clock)
    : IRequestHandler<CloseFolioWindowCommand, Unit>
{
    public Task<Unit> Handle(CloseFolioWindowCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var folio = await folios.LoadFolioAsync(request.FolioId, ct);
            var w = folio.Window(request.WindowNumber);
            await folios.Locks.LockWindowsAsync([w.Id], ct);
            w.Close(await folios.WindowBalanceAsync(w.Id, ct), clock.UtcNow);
            folio.CloseIfAllWindowsClosed(clock.UtcNow);
            await db.SaveChangesAsync(ct);
            return Unit.Value;
        }, cancellationToken);
}

public sealed record ReopenFolioWindowCommand(Guid FolioId, int WindowNumber, string Reason) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioAdjust;
}

internal sealed class ReopenFolioWindowCommandValidator : AbstractValidator<ReopenFolioWindowCommand>
{
    public ReopenFolioWindowCommandValidator() => RuleFor(x => x.Reason).Reason();
}

internal sealed class ReopenFolioWindowCommandHandler(IPmsDbContext db, FolioService folios, ICurrentUser user, IDateTimeProvider clock)
    : IRequestHandler<ReopenFolioWindowCommand, Unit>
{
    public async Task<Unit> Handle(ReopenFolioWindowCommand request, CancellationToken cancellationToken)
    {
        var folio = await folios.LoadFolioAsync(request.FolioId, cancellationToken);
        folio.Reopen(request.WindowNumber);
        BillingValidation.Note(db, user, clock.UtcNow, nameof(D.Folio), folio.Id, new { ReopenedWindow = request.WindowNumber, Reason = request.Reason.Trim() });
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------- Charges ----------

public sealed record PostChargeCommand(Guid FolioId, PostChargeRequest Data) : IRequest<PostingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioPost;
}

internal sealed class PostChargeCommandValidator : AbstractValidator<PostChargeCommand>
{
    public PostChargeCommandValidator()
    {
        RuleFor(x => x.Data.TransactionCodeId).NotEmpty().OverridePropertyName(nameof(PostChargeRequest.TransactionCodeId));
        RuleFor(x => x.Data.Quantity).GreaterThan(0m).LessThanOrEqualTo(10_000m).PrecisionScale(10, 3, true).OverridePropertyName(nameof(PostChargeRequest.Quantity));
        RuleFor(x => x.Data.UnitPrice).GreaterThanOrEqualTo(0m).LessThanOrEqualTo(BillingValidation.MaxAmount).PrecisionScale(18, 2, true)
            .OverridePropertyName(nameof(PostChargeRequest.UnitPrice));
        RuleFor(x => x.Data.WindowNumber).InclusiveBetween(1, D.Folio.MaxWindows).When(x => x.Data.WindowNumber is not null)
            .OverridePropertyName(nameof(PostChargeRequest.WindowNumber));
        RuleFor(x => x.Data.Description).MaximumLength(D.FolioEntry.MaxDescriptionLength).OverridePropertyName(nameof(PostChargeRequest.Description));
        RuleFor(x => x.Data.Reference).MaximumLength(D.FolioEntry.MaxReferenceLength).OverridePropertyName(nameof(PostChargeRequest.Reference));
    }
}

internal sealed class PostChargeCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx) : IRequestHandler<PostChargeCommand, PostingResponse>
{
    public Task<PostingResponse> Handle(PostChargeCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var d = request.Data;
            var folio = await folios.LoadFolioAsync(request.FolioId, ct);
            if (folio.Status == D.FolioStatus.Closed) throw new DomainException("The folio is closed.", BillingErrorCodes.WindowClosed);
            var code = await db.TransactionCodes.SingleOrDefaultAsync(c => c.Id == d.TransactionCodeId, ct)
                       ?? throw new NotFoundException("Transaction code", d.TransactionCodeId);
            if (!code.ManualPosting || !code.IsCharge) throw new DomainException($"{code.Code} cannot be posted by hand.");
            var ctx = await folios.ContextAsync(ct);
            if (d.ServiceDate is { } sd && sd > ctx.BusinessDate) throw new DomainException("The service date cannot be after the business date.");
            var entries = await folios.PostChargeAsync(folio, d.WindowNumber is { } n ? folio.Window(n) : null, code, d.Quantity, d.UnitPrice,
                d.Description, d.Reference, null, d.ServiceDate, null, D.EntryKind.Charge, ctx, ct);
            await db.SaveChangesAsync(ct);
            return BillingValidation.Response(entries);
        }, cancellationToken);
}

/// <summary>A POS posting (Phase 5: user token; Phase 9: API key). Idempotent by source system and key.</summary>
public sealed record PostExternalChargeCommand(ExternalPostingRequest Data) : IRequest<PostingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioPost;
}

internal sealed class PostExternalChargeCommandValidator : AbstractValidator<PostExternalChargeCommand>
{
    public PostExternalChargeCommandValidator()
    {
        RuleFor(x => x.Data).Must(d => d.FolioId is not null || !string.IsNullOrWhiteSpace(d.RoomNumber))
            .WithMessage("Give a folio id or a room number.").OverridePropertyName(nameof(ExternalPostingRequest.FolioId));
        RuleFor(x => x.Data.TransactionCode).NotEmpty().MaximumLength(16).OverridePropertyName(nameof(ExternalPostingRequest.TransactionCode));
        RuleFor(x => x.Data.SourceSystem).NotEmpty().MaximumLength(32).OverridePropertyName(nameof(ExternalPostingRequest.SourceSystem));
        RuleFor(x => x.Data.IdempotencyKey).NotEmpty().MaximumLength(64).OverridePropertyName(nameof(ExternalPostingRequest.IdempotencyKey));
        RuleFor(x => x.Data.Quantity).GreaterThan(0m).LessThanOrEqualTo(10_000m).OverridePropertyName(nameof(ExternalPostingRequest.Quantity));
        RuleFor(x => x.Data.UnitPrice).GreaterThanOrEqualTo(0m).LessThanOrEqualTo(BillingValidation.MaxAmount).PrecisionScale(18, 2, true)
            .OverridePropertyName(nameof(ExternalPostingRequest.UnitPrice));
        RuleFor(x => x.Data.Reference).MaximumLength(D.FolioEntry.MaxReferenceLength).OverridePropertyName(nameof(ExternalPostingRequest.Reference));
        RuleFor(x => x.Data.Description).MaximumLength(D.FolioEntry.MaxDescriptionLength).OverridePropertyName(nameof(ExternalPostingRequest.Description));
    }
}

internal sealed class PostExternalChargeCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx)
    : IRequestHandler<PostExternalChargeCommand, PostingResponse>
{
    public async Task<PostingResponse> Handle(PostExternalChargeCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var key = $"ext:{d.SourceSystem.Trim()}:{d.IdempotencyKey.Trim()}";
        if (await ExistingAsync(key, cancellationToken) is { } done) return done;
        try
        {
            return await tx.RunAsync(async ct =>
            {
                var folio = d.FolioId is { } id ? await folios.LoadFolioAsync(id, ct) : await ByRoomAsync(d.RoomNumber!.Trim(), ct);
                await folios.Codes.EnsureChartAsync(folio.PropertyId, ct);
                var codeText = d.TransactionCode.Trim().ToUpperInvariant();
                var code = await db.TransactionCodes.SingleOrDefaultAsync(c => c.Code == codeText && c.IsActive, ct)
                           ?? throw new DomainException($"Transaction code {codeText} was not found.");
                if (!code.ManualPosting || !code.IsCharge) throw new DomainException($"{code.Code} cannot be posted from another system.");
                var entries = await folios.PostChargeAsync(folio, null, code, d.Quantity, d.UnitPrice, d.Description, d.Reference, d.SourceSystem.Trim(),
                    null, key, D.EntryKind.Charge, await folios.ContextAsync(ct), ct);
                await db.SaveChangesAsync(ct);
                return BillingValidation.Response(entries);
            }, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A parallel resend won the unique key: answer with its entries.
            return await ExistingAsync(key, cancellationToken) ?? throw new ConflictException("The posting could not be saved; try again.");
        }
    }

    private async Task<PostingResponse?> ExistingAsync(string key, CancellationToken ct)
    {
        var parent = await db.FolioEntries.AsNoTracking().FirstOrDefaultAsync(e => e.PostingKey == key, ct);
        if (parent is null) return null;
        var group = await db.FolioEntries.AsNoTracking().Where(e => e.Id == parent.Id || e.ParentEntryId == parent.Id)
            .OrderBy(e => e.ParentEntryId == null ? 0 : 1).ToListAsync(ct);
        return BillingValidation.Response(group, already: true);
    }

    private async Task<D.Folio> ByRoomAsync(string roomNumber, CancellationToken ct)
    {
        var resRoom = await (
            from room in db.Rooms
            join rr in db.ReservationRooms on room.Id equals rr.AssignedRoomId
            join r in db.Reservations on rr.ReservationId equals r.Id
            where room.RoomNumber == roomNumber && r.Status == R.ReservationStatus.CheckedIn && !rr.IsCancelled
            select new { r.Id, RoomId = rr.Id }).FirstOrDefaultAsync(ct)
            ?? throw new DomainException($"No in-house guest is in room {roomNumber}.");
        var res = await db.Reservations.Include(r => r.Rooms).ThenInclude(r => r.Guests).SingleAsync(r => r.Id == resRoom.Id, ct);
        return await folios.RoomFolioAsync(res, res.Rooms.Single(r => r.Id == resRoom.RoomId), ct);
    }
}

// ---------- Payments ----------

public sealed record PostPaymentCommand(Guid FolioId, PaymentRequest Data) : IRequest<PostingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.PaymentsPost;
}

internal sealed class PostPaymentCommandValidator : AbstractValidator<PostPaymentCommand>
{
    public PostPaymentCommandValidator()
    {
        RuleFor(x => x.Data.Method).IsInEnum().OverridePropertyName(nameof(PaymentRequest.Method));
        RuleFor(x => x.Data.Amount).Money().OverridePropertyName(nameof(PaymentRequest.Amount));
        RuleFor(x => x.Data.WindowNumber).InclusiveBetween(1, D.Folio.MaxWindows).When(x => x.Data.WindowNumber is not null)
            .OverridePropertyName(nameof(PaymentRequest.WindowNumber));
        RuleFor(x => x.Data.Reference).MaximumLength(D.FolioEntry.MaxReferenceLength).OverridePropertyName(nameof(PaymentRequest.Reference));
        RuleFor(x => x.Data.CardToken).NotEmpty().MaximumLength(128).When(x => x.Data.Method is PaymentMethod.Card or PaymentMethod.OtaVirtualCard && x.Data.StoredCardId is null)
            .WithMessage("Card payments need a card token from the payment terminal, or a card on file.").OverridePropertyName(nameof(PaymentRequest.CardToken));
    }
}

internal sealed class PostPaymentCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx, IPaymentGateway gateway,
    Integrations.StoredCardTokens cards)
    : IRequestHandler<PostPaymentCommand, PostingResponse>
{
    public Task<PostingResponse> Handle(PostPaymentCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var d = request.Data;
            var folio = await folios.LoadFolioAsync(request.FolioId, ct);
            var w = folio.Window(d.WindowNumber ?? 1);
            await folios.Locks.LockWindowsAsync([w.Id], ct);
            w.EnsureOpen();
            var method = d.Method.Map<D.PaymentMethod>();
            if (method == D.PaymentMethod.CityLedger && w.PayeeType != D.PayeeType.Company)
                throw new DomainException("City ledger needs a window whose payee is a company or travel agent.");
            var token = await cards.ResolveAsync(d.CardToken, d.StoredCardId, folio.ReservationId, ct);
            var details = await BillingPayments.ChargeAsync(gateway, method, d.Amount, folio.CurrencyCode, token, d.Reference ?? folio.Number, ct);
            var code = await folios.Codes.SystemAsync(D.SystemCodeKeys.Payment(method), ct);
            var entry = D.FolioEntry.Create(new D.EntrySpec
            {
                Folio = folio, Window = w, Code = code, Kind = D.EntryKind.Payment, Amount = d.Amount, Reference = d.Reference, Payment = details,
            }, await folios.ContextAsync(ct));
            db.FolioEntries.Add(entry);
            await db.SaveChangesAsync(ct);
            return BillingValidation.Response([entry]);
        }, cancellationToken);
}

internal static class BillingPayments
{
    /// <summary>Card and virtual card go through the gateway; other methods are recorded as given.</summary>
    public static async Task<D.PaymentDetails> ChargeAsync(IPaymentGateway gateway, D.PaymentMethod method, decimal amount, string currency,
        string? token, string? reference, CancellationToken ct)
    {
        if (method is not (D.PaymentMethod.Card or D.PaymentMethod.OtaVirtualCard)) return new D.PaymentDetails(method);
        var result = await gateway.ChargeAsync(new GatewayChargeRequest(token ?? "", amount, currency, reference), ct);
        if (!result.Approved) throw new PaymentDeclinedException(result.DeclineReason ?? "The card was declined.");
        return new D.PaymentDetails(method, result.Reference, result.AuthorizationCode, result.CardBrand, result.CardLast4);
    }

    public static async Task<string?> RefundAsync(IPaymentGateway gateway, D.PaymentMethod? method, string? gatewayReference, decimal amount,
        string currency, CancellationToken ct)
    {
        if (method is not (D.PaymentMethod.Card or D.PaymentMethod.OtaVirtualCard)) return null;
        if (gatewayReference is null) throw new DomainException("The original card transaction has no gateway reference.");
        var result = await gateway.RefundAsync(gatewayReference, amount, currency, ct);
        if (!result.Approved) throw new PaymentDeclinedException(result.DeclineReason ?? "The refund was declined.");
        return result.Reference;
    }
}

// ---------- Void ----------

public sealed record VoidFolioEntryCommand(Guid EntryId, string Reason) : IRequest<PostingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioVoid;
}

internal sealed class VoidFolioEntryCommandValidator : AbstractValidator<VoidFolioEntryCommand>
{
    public VoidFolioEntryCommandValidator() => RuleFor(x => x.Reason).Reason();
}

internal sealed class VoidFolioEntryCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx, IPaymentGateway gateway)
    : IRequestHandler<VoidFolioEntryCommand, PostingResponse>
{
    public Task<PostingResponse> Handle(VoidFolioEntryCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var original = await db.FolioEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == request.EntryId, ct)
                           ?? throw new NotFoundException("Folio entry", request.EntryId);
            var folio = await folios.LoadFolioAsync(original.FolioId, ct);
            var w = folio.Windows.Single(x => x.Id == original.WindowId);
            await folios.Locks.LockWindowsAsync([w.Id], ct);
            w.EnsureOpen();

            var children = await db.FolioEntries.AsNoTracking().Where(e => e.ParentEntryId == original.Id).ToListAsync(ct);
            var ids = children.Select(c => c.Id).Append(original.Id).ToList();
            var voided = await db.FolioEntries.AnyAsync(e => e.VoidOfEntryId == original.Id, ct);
            var transferred = await db.FolioEntries.AnyAsync(e => e.TransferOfEntryId == original.Id, ct);
            var invoiced = (await folios.InvoicedAsync(ids, ct)).Count > 0;
            var ctx = await folios.ContextAsync(ct);
            D.LedgerRules.EnsureVoidable(original, ctx.BusinessDate, voided, transferred, invoiced);

            switch (original.Kind)
            {
                case D.EntryKind.DepositApplied:
                    throw new DomainException("A deposit application cannot be voided; refund the guest from the folio instead.");
                case D.EntryKind.Payment:
                    if (await db.FolioEntries.AnyAsync(e => e.RefundOfEntryId == original.Id, ct))
                        throw new DomainException("This payment has refunds; it cannot be voided.");
                    if (original.PaymentMethod is D.PaymentMethod.Card or D.PaymentMethod.OtaVirtualCard)
                    {
                        var result = await gateway.VoidAsync(original.GatewayReference ?? "", ct);
                        if (!result.Approved) throw new PaymentDeclinedException(result.DeclineReason ?? "The gateway refused the void.");
                    }
                    break;
                case D.EntryKind.Refund when original.PaymentMethod is D.PaymentMethod.Card or D.PaymentMethod.OtaVirtualCard:
                    throw new DomainException("A card refund cannot be voided.");
            }

            var parentVoid = D.FolioEntry.VoidOf(original, ctx, request.Reason, null);
            var entries = new List<D.FolioEntry> { parentVoid };
            entries.AddRange(children.Where(c => c.Kind == D.EntryKind.Child).Select(c => D.FolioEntry.VoidOf(c, ctx, request.Reason, parentVoid.Id)));
            db.FolioEntries.AddRange(entries);
            await db.SaveChangesAsync(ct);
            return BillingValidation.Response(entries);
        }, cancellationToken);
}

// ---------- Adjustment and allowance ----------

public sealed record AdjustFolioEntryCommand(Guid EntryId, AdjustRequest Data) : IRequest<PostingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioAdjust;
}

internal sealed class AdjustFolioEntryCommandValidator : AbstractValidator<AdjustFolioEntryCommand>
{
    public AdjustFolioEntryCommandValidator()
    {
        RuleFor(x => x.Data.Amount).NotEqual(0m).InclusiveBetween(-BillingValidation.MaxAmount, BillingValidation.MaxAmount).PrecisionScale(18, 2, true)
            .OverridePropertyName(nameof(AdjustRequest.Amount));
        RuleFor(x => x.Data.Reason).Reason().OverridePropertyName(nameof(AdjustRequest.Reason));
    }
}

internal sealed class AdjustFolioEntryCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx)
    : IRequestHandler<AdjustFolioEntryCommand, PostingResponse>
{
    public Task<PostingResponse> Handle(AdjustFolioEntryCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var original = await db.FolioEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == request.EntryId, ct)
                           ?? throw new NotFoundException("Folio entry", request.EntryId);
            var folio = await folios.LoadFolioAsync(original.FolioId, ct);
            var w = folio.Windows.Single(x => x.Id == original.WindowId);
            await folios.Locks.LockWindowsAsync([w.Id], ct);

            var children = await db.FolioEntries.AsNoTracking().Where(e => e.ParentEntryId == original.Id && e.Kind == D.EntryKind.Child).ToListAsync(ct);
            var earlier = await db.FolioEntries.AsNoTracking().Where(e => e.AdjustmentOfEntryId == original.Id).ToListAsync(ct);
            var voided = await db.FolioEntries.AnyAsync(e => e.VoidOfEntryId == original.Id, ct);
            var transferred = await db.FolioEntries.AnyAsync(e => e.TransferOfEntryId == original.Id, ct);
            var invoiced = (await folios.InvoicedAsync(children.Select(c => c.Id).Append(original.Id).ToList(), ct)).Count > 0;
            D.LedgerRules.EnsureAdjustable(original, request.Data.Amount, earlier, voided, transferred, invoiced);

            var ctx = await folios.ContextAsync(ct);
            var parent = D.FolioEntry.AdjustmentOf(original, w, request.Data.Amount, ctx, request.Data.Reason, null);
            var entries = new List<D.FolioEntry> { parent };
            var code = await db.TransactionCodes.SingleAsync(c => c.Id == original.TransactionCodeId, ct);
            var taxes = D.ChargeTaxCalculator.Calculate(request.Data.Amount, code.TaxCategory, false, await folios.TaxesAsync(ct), original.ServiceDate,
                await folios.NationalityAsync(folio, ct));
            foreach (var t in taxes.Taxes)
                if (children.FirstOrDefault(c => c.TaxCode == t.TaxCode) is { } child)
                    entries.Add(D.FolioEntry.AdjustmentOf(child, w, t.Amount, ctx, request.Data.Reason, parent.Id));
            db.FolioEntries.AddRange(entries);
            await db.SaveChangesAsync(ct);
            return BillingValidation.Response(entries);
        }, cancellationToken);
}

public sealed record PostAllowanceCommand(Guid FolioId, AllowanceRequest Data) : IRequest<PostingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioAdjust;
}

internal sealed class PostAllowanceCommandValidator : AbstractValidator<PostAllowanceCommand>
{
    public PostAllowanceCommandValidator()
    {
        RuleFor(x => x.Data.Amount).Money().OverridePropertyName(nameof(AllowanceRequest.Amount));
        RuleFor(x => x.Data.Reason).Reason().OverridePropertyName(nameof(AllowanceRequest.Reason));
        RuleFor(x => x.Data.WindowNumber).InclusiveBetween(1, D.Folio.MaxWindows).When(x => x.Data.WindowNumber is not null)
            .OverridePropertyName(nameof(AllowanceRequest.WindowNumber));
    }
}

internal sealed class PostAllowanceCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx)
    : IRequestHandler<PostAllowanceCommand, PostingResponse>
{
    public Task<PostingResponse> Handle(PostAllowanceCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var d = request.Data;
            var folio = await folios.LoadFolioAsync(request.FolioId, ct);
            var w = folio.Window(d.WindowNumber ?? 1);
            await folios.Locks.LockWindowsAsync([w.Id], ct);
            var code = d.TransactionCodeId is { } id
                ? await db.TransactionCodes.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Transaction code", id)
                : await folios.Codes.SystemAsync(D.SystemCodeKeys.Allowance, ct);
            if (code.Category != D.TransactionCategory.Adjustment || code.Side != D.EntrySide.Credit)
                throw new DomainException("An allowance needs an adjustment code that posts as a credit.");
            var entry = D.FolioEntry.Create(new D.EntrySpec
            {
                Folio = folio, Window = w, Code = code, Kind = D.EntryKind.Allowance, Amount = d.Amount, Reason = d.Reason.Trim(),
            }, await folios.ContextAsync(ct));
            db.FolioEntries.Add(entry);
            await db.SaveChangesAsync(ct);
            return BillingValidation.Response([entry]);
        }, cancellationToken);
}

// ---------- Transfers ----------

public sealed record TransferFolioEntryCommand(Guid EntryId, TransferRequest Data) : IRequest<PostingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioSplit;
}

internal sealed class TransferFolioEntryCommandValidator : AbstractValidator<TransferFolioEntryCommand>
{
    public TransferFolioEntryCommandValidator()
    {
        RuleFor(x => x.Data.TargetFolioId).NotEmpty().OverridePropertyName(nameof(TransferRequest.TargetFolioId));
        RuleFor(x => x.Data.TargetWindowNumber).InclusiveBetween(1, D.Folio.MaxWindows).OverridePropertyName(nameof(TransferRequest.TargetWindowNumber));
        RuleFor(x => x.Data.Reason).Reason().OverridePropertyName(nameof(TransferRequest.Reason));
    }
}

internal sealed class TransferFolioEntryCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx)
    : IRequestHandler<TransferFolioEntryCommand, PostingResponse>
{
    public Task<PostingResponse> Handle(TransferFolioEntryCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var d = request.Data;
            var original = await db.FolioEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == request.EntryId, ct)
                           ?? throw new NotFoundException("Folio entry", request.EntryId);
            var incoming = original.Kind == D.EntryKind.Transfer && original.TransferOfEntryId is not null && original.ParentEntryId is null
                           && original.Amount > 0m;
            if (!(original.Kind is D.EntryKind.Charge or D.EntryKind.Allowance || incoming))
                throw new DomainException("Only a charge (with its tax lines) can be transferred. Move money with a balance transfer.");

            var source = await folios.LoadFolioAsync(original.FolioId, ct);
            var target = d.TargetFolioId == source.Id ? source : await folios.LoadFolioAsync(d.TargetFolioId, ct);
            var sw = source.Windows.Single(x => x.Id == original.WindowId);
            var tw = target.Window(d.TargetWindowNumber);
            if (sw.Id == tw.Id) throw new DomainException("The entry is already in that window.");
            await folios.Locks.LockWindowsAsync([sw.Id, tw.Id], ct);

            var children = await db.FolioEntries.AsNoTracking().Where(e => e.ParentEntryId == original.Id
                && (e.Kind == D.EntryKind.Child || e.Kind == D.EntryKind.Transfer)).ToListAsync(ct);
            if (await db.FolioEntries.AnyAsync(e => e.VoidOfEntryId == original.Id, ct)) throw new DomainException("This entry is voided.", BillingErrorCodes.AlreadyVoided);
            if (await db.FolioEntries.AnyAsync(e => e.TransferOfEntryId == original.Id && e.WindowId == original.WindowId && e.Id != original.Id, ct))
                throw new DomainException("This entry was already transferred.");
            if ((await folios.InvoicedAsync(children.Select(c => c.Id).Append(original.Id).ToList(), ct)).Count > 0)
                throw new DomainException("This entry is on an issued invoice; issue a credit note first.", BillingErrorCodes.InvoicedEntry);

            var ctx = await folios.ContextAsync(ct);
            var transferId = Guid.CreateVersion7();
            var outParent = D.FolioEntry.TransferOut(original, sw, ctx, d.Reason, transferId, null);
            var inParent = D.FolioEntry.TransferIn(original, target, tw, ctx, d.Reason, transferId, null);
            var entries = new List<D.FolioEntry> { inParent, outParent };
            foreach (var c in children)
            {
                entries.Add(D.FolioEntry.TransferIn(c, target, tw, ctx, d.Reason, transferId, inParent.Id));
                entries.Add(D.FolioEntry.TransferOut(c, sw, ctx, d.Reason, transferId, outParent.Id));
            }
            db.FolioEntries.AddRange(entries);
            await db.SaveChangesAsync(ct);
            return BillingValidation.Response(entries);
        }, cancellationToken);
}

public sealed record BalanceTransferCommand(Guid FolioId, BalanceTransferRequest Data) : IRequest<PostingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioSplit;
}

internal sealed class BalanceTransferCommandValidator : AbstractValidator<BalanceTransferCommand>
{
    public BalanceTransferCommandValidator()
    {
        RuleFor(x => x.Data.Amount).Money().OverridePropertyName(nameof(BalanceTransferRequest.Amount));
        RuleFor(x => x.Data.Reason).Reason().OverridePropertyName(nameof(BalanceTransferRequest.Reason));
        RuleFor(x => x.Data.FromWindowNumber).InclusiveBetween(1, D.Folio.MaxWindows).OverridePropertyName(nameof(BalanceTransferRequest.FromWindowNumber));
        RuleFor(x => x.Data.TargetWindowNumber).InclusiveBetween(1, D.Folio.MaxWindows).OverridePropertyName(nameof(BalanceTransferRequest.TargetWindowNumber));
    }
}

internal sealed class BalanceTransferCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx)
    : IRequestHandler<BalanceTransferCommand, PostingResponse>
{
    public Task<PostingResponse> Handle(BalanceTransferCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var d = request.Data;
            var source = await folios.LoadFolioAsync(request.FolioId, ct);
            var target = d.TargetFolioId == source.Id ? source : await folios.LoadFolioAsync(d.TargetFolioId, ct);
            if (target.CurrencyCode != source.CurrencyCode) throw new DomainException("Cannot transfer between folios in different currencies.");
            var sw = source.Window(d.FromWindowNumber);
            var tw = target.Window(d.TargetWindowNumber);
            if (sw.Id == tw.Id) throw new DomainException("Choose a different target window.");
            await folios.Locks.LockWindowsAsync([sw.Id, tw.Id], ct);
            var code = await folios.Codes.SystemAsync(D.SystemCodeKeys.BalanceTransfer, ct);
            var ctx = await folios.ContextAsync(ct);
            var transferId = Guid.CreateVersion7();
            var credit = D.FolioEntry.Create(new D.EntrySpec
            {
                Folio = source, Window = sw, Code = code, Kind = D.EntryKind.Transfer, Amount = d.Amount, Side = D.EntrySide.Credit, Reason = d.Reason.Trim(),
                TransferId = transferId, Description = $"Transfer to {target.Number} window {tw.Number}",
            }, ctx);
            var debit = D.FolioEntry.Create(new D.EntrySpec
            {
                Folio = target, Window = tw, Code = code, Kind = D.EntryKind.Transfer, Amount = d.Amount, Side = D.EntrySide.Debit, Reason = d.Reason.Trim(),
                TransferId = transferId, Description = $"Transfer from {source.Number} window {sw.Number}",
                ReservationId = target.ReservationId, ReservationRoomId = target.ReservationRoomId,
            }, ctx);
            db.FolioEntries.AddRange(credit, debit);
            await db.SaveChangesAsync(ct);
            return BillingValidation.Response([credit, debit]);
        }, cancellationToken);
}

// ---------- Refunds ----------

public sealed record RefundFolioEntryCommand(Guid EntryId, RefundRequest Data) : IRequest<PostingResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRefund;
}

internal sealed class RefundFolioEntryCommandValidator : AbstractValidator<RefundFolioEntryCommand>
{
    public RefundFolioEntryCommandValidator()
    {
        RuleFor(x => x.Data.Amount).Money().OverridePropertyName(nameof(RefundRequest.Amount));
        RuleFor(x => x.Data.Reason).Reason().OverridePropertyName(nameof(RefundRequest.Reason));
    }
}

internal sealed class RefundFolioEntryCommandHandler(IPmsDbContext db, FolioService folios, ITransactionRunner tx, IPaymentGateway gateway)
    : IRequestHandler<RefundFolioEntryCommand, PostingResponse>
{
    public Task<PostingResponse> Handle(RefundFolioEntryCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var payment = await db.FolioEntries.AsNoTracking().SingleOrDefaultAsync(e => e.Id == request.EntryId, ct)
                          ?? throw new NotFoundException("Folio entry", request.EntryId);
            if (payment.Kind != D.EntryKind.Payment) throw new DomainException("Only a payment can be refunded.");
            var folio = await folios.LoadFolioAsync(payment.FolioId, ct);
            var w = folio.Windows.Single(x => x.Id == payment.WindowId);
            await folios.Locks.LockWindowsAsync([w.Id], ct);
            w.EnsureOpen();

            var refunds = await db.FolioEntries.AsNoTracking().Where(e => e.RefundOfEntryId == payment.Id || e.VoidOfEntryId == payment.Id).ToListAsync(ct);
            var refundIds = refunds.Select(r => r.Id).ToList();
            var refundVoids = await db.FolioEntries.AsNoTracking().Where(e => e.VoidOfEntryId != null && refundIds.Contains(e.VoidOfEntryId.Value)).ToListAsync(ct);
            var refundable = D.LedgerRules.Refundable(payment, refunds.Concat(refundVoids));
            var amount = D.FolioEntry.Round(request.Data.Amount);
            if (amount > refundable)
                throw new DomainException($"At most {refundable:0.00} of this payment can still be refunded.", BillingErrorCodes.RefundExceedsPayment);

            var method = payment.PaymentMethod ?? D.PaymentMethod.Cash;
            var reference = await BillingPayments.RefundAsync(gateway, payment.PaymentMethod, payment.GatewayReference, amount, folio.CurrencyCode, ct);
            var code = await folios.Codes.SystemAsync(D.SystemCodeKeys.Refund(method), ct);
            var entry = D.FolioEntry.Create(new D.EntrySpec
            {
                Folio = folio, Window = w, Code = code, Kind = D.EntryKind.Refund, Amount = amount, Reason = request.Data.Reason.Trim(),
                RefundOfEntryId = payment.Id, Reference = payment.Reference,
                Payment = new D.PaymentDetails(method, reference, null, payment.CardBrand, payment.CardLast4),
            }, await folios.ContextAsync(ct));
            db.FolioEntries.Add(entry);
            await db.SaveChangesAsync(ct);
            return BillingValidation.Response([entry]);
        }, cancellationToken);
}

// ---------- Routing rules ----------

public sealed record GetRoutingRulesQuery(Guid FolioId) : IRequest<IReadOnlyList<RoutingRuleDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRead;
}

internal sealed class GetRoutingRulesQueryHandler(IPmsDbContext db) : IRequestHandler<GetRoutingRulesQuery, IReadOnlyList<RoutingRuleDto>>
{
    public async Task<IReadOnlyList<RoutingRuleDto>> Handle(GetRoutingRulesQuery request, CancellationToken cancellationToken)
    {
        var folio = await db.Folios.AsNoTracking().SingleOrDefaultAsync(f => f.Id == request.FolioId, cancellationToken)
                    ?? throw new NotFoundException("Folio", request.FolioId);
        var groupId = folio.GroupId ?? (folio.ReservationId is { } rid
            ? await db.Reservations.Where(r => r.Id == rid).Select(r => r.GroupId).SingleOrDefaultAsync(cancellationToken) : null);
        var rules = await db.RoutingRules.AsNoTracking()
            .Where(r => (folio.ReservationId != null && r.ReservationId == folio.ReservationId)
                        || (groupId != null && r.GroupId == groupId && r.ReservationId == null)
                        || r.TargetFolioId == folio.Id)
            .OrderBy(r => r.CreatedAtUtc).ToListAsync(cancellationToken);
        var codeIds = rules.SelectMany(r => r.TransactionCodeIds).Distinct().ToList();
        var codes = await db.TransactionCodes.AsNoTracking().Where(c => codeIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Code, cancellationToken);
        var targetIds = rules.Select(r => r.TargetFolioId).Distinct().ToList();
        var numbers = await db.Folios.AsNoTracking().Where(f => targetIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Number, cancellationToken);
        return rules.Select(r => new RoutingRuleDto(r.Id, r.ReservationId, r.ReservationRoomId, r.GroupId, r.Description,
            r.Categories.Select(c => c.Map<TransactionCategory>()).ToList(), r.TransactionCodeIds,
            r.TransactionCodeIds.Select(id => codes.GetValueOrDefault(id, "?")).ToList(), r.FromDate, r.ToDate, r.TargetFolioId,
            numbers.GetValueOrDefault(r.TargetFolioId, "?"), r.TargetWindow, r.IsActive)).ToList();
    }
}

public sealed record SaveRoutingRuleCommand(Guid FolioId, Guid? RuleId, RoutingRuleRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioSplit;
}

internal sealed class SaveRoutingRuleCommandValidator : AbstractValidator<SaveRoutingRuleCommand>
{
    public SaveRoutingRuleCommandValidator()
    {
        RuleFor(x => x.Data.Description).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(RoutingRuleRequest.Description));
        RuleFor(x => x.Data).Must(d => (d.Categories?.Count ?? 0) + (d.TransactionCodeIds?.Count ?? 0) > 0)
            .WithMessage("Choose at least one category or transaction code.").OverridePropertyName(nameof(RoutingRuleRequest.Categories));
        RuleForEach(x => x.Data.Categories).IsInEnum()
            .Must(c => c is not (TransactionCategory.Payment or TransactionCategory.Refund or TransactionCategory.Deposit))
            .WithMessage("Payments, refunds and deposits are never routed.").OverridePropertyName(nameof(RoutingRuleRequest.Categories));
        RuleFor(x => x.Data.TargetWindow).InclusiveBetween(1, D.Folio.MaxWindows).OverridePropertyName(nameof(RoutingRuleRequest.TargetWindow));
        RuleFor(x => x.Data.ToDate).GreaterThanOrEqualTo(x => x.Data.FromDate).When(x => x.Data.FromDate is not null && x.Data.ToDate is not null)
            .OverridePropertyName(nameof(RoutingRuleRequest.ToDate));
    }
}

internal sealed class SaveRoutingRuleCommandHandler(IPmsDbContext db, FolioService folios) : IRequestHandler<SaveRoutingRuleCommand, Guid>
{
    public async Task<Guid> Handle(SaveRoutingRuleCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var folio = await folios.LoadFolioAsync(request.FolioId, cancellationToken);
        var target = d.TargetFolioId == folio.Id ? folio : await folios.LoadFolioAsync(d.TargetFolioId, cancellationToken);
        if (target.Status == D.FolioStatus.Closed) throw new DomainException("The target folio is closed.", BillingErrorCodes.WindowClosed);
        var codeIds = d.TransactionCodeIds ?? [];
        if (codeIds.Count > 0 && await db.TransactionCodes.CountAsync(c => codeIds.Contains(c.Id) && c.IsActive, cancellationToken) != codeIds.Distinct().Count())
            throw new DomainException("A transaction code was not found.");
        var first = target.Window(1);
        target.EnsureWindow(d.TargetWindow, first.PayeeType, first.PayeeGuestId ?? first.PayeeCompanyId!.Value);
        var categories = (d.Categories ?? []).Select(c => c.Map<D.TransactionCategory>()).ToList();

        D.RoutingRule rule;
        if (request.RuleId is { } id)
        {
            rule = await db.RoutingRules.SingleOrDefaultAsync(r => r.Id == id, cancellationToken) ?? throw new NotFoundException("Routing rule", id);
            rule.Update(d.Description, categories, codeIds, d.FromDate, d.ToDate, target.Id, d.TargetWindow);
        }
        else if (folio.Kind == D.FolioKind.GroupMaster)
        {
            rule = new D.RoutingRule(folio.PropertyId, null, null, folio.GroupId, d.Description, categories, codeIds, d.FromDate, d.ToDate, target.Id, d.TargetWindow);
            db.RoutingRules.Add(rule);
        }
        else
        {
            rule = new D.RoutingRule(folio.PropertyId, folio.ReservationId, d.AllRooms ? null : folio.ReservationRoomId, null, d.Description, categories, codeIds,
                d.FromDate, d.ToDate, target.Id, d.TargetWindow);
            db.RoutingRules.Add(rule);
        }
        await db.SaveChangesAsync(cancellationToken);
        return rule.Id;
    }
}

public sealed record DeactivateRoutingRuleCommand(Guid RuleId) : IRequest<Unit>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioSplit;
}

internal sealed class DeactivateRoutingRuleCommandHandler(IPmsDbContext db) : IRequestHandler<DeactivateRoutingRuleCommand, Unit>
{
    public async Task<Unit> Handle(DeactivateRoutingRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await db.RoutingRules.SingleOrDefaultAsync(r => r.Id == request.RuleId, cancellationToken)
                   ?? throw new NotFoundException("Routing rule", request.RuleId);
        rule.SetActive(false);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
