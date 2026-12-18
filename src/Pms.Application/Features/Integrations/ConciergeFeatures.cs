using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Billing;
using Pms.Application.Features.FrontDesk;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Common;
using Pms.Contracts.Integrations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using B = Pms.Domain.Billing;
using D = Pms.Domain.Integrations;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Integrations;

// Concierge (doc 9(f), approved scope): guest service requests booked with outside vendors (transport, tours, restaurants, spa),
// tracked Requested → Confirmed → Completed (or Cancelled). On completion the price can be posted to the guest's room folio.
// An external concierge system can create and update requests through the interface API.

/// <summary>Voids a posted charge and its tax children (same business date only, as at the desk).</summary>
internal static class EntryVoids
{
    public static async Task<List<B.FolioEntry>> VoidAsync(IPmsDbContext db, FolioService folios, B.FolioEntry original, string reason, B.PostingContext ctx,
        CancellationToken ct)
    {
        var folio = await folios.LoadFolioAsync(original.FolioId, ct);
        var w = folio.Windows.Single(x => x.Id == original.WindowId);
        await folios.Locks.LockWindowsAsync([w.Id], ct);
        w.EnsureOpen();
        if (await db.FolioEntries.AnyAsync(e => e.VoidOfEntryId == original.Id, ct)) throw new DomainException("This charge is already voided.", "already_voided");
        var children = await db.FolioEntries.AsNoTracking().Where(e => e.ParentEntryId == original.Id).ToListAsync(ct);
        var invoiced = (await folios.InvoicedAsync(children.Select(c => c.Id).Append(original.Id).ToList(), ct)).Count > 0;
        var transferred = await db.FolioEntries.AnyAsync(e => e.TransferOfEntryId == original.Id, ct);
        B.LedgerRules.EnsureVoidable(original, ctx.BusinessDate, false, transferred, invoiced);
        var parent = B.FolioEntry.VoidOf(original, ctx, reason, null);
        var voids = new List<B.FolioEntry> { parent };
        voids.AddRange(children.Where(c => c.Kind == B.EntryKind.Child).Select(c => B.FolioEntry.VoidOf(c, ctx, reason, parent.Id)));
        db.FolioEntries.AddRange(voids);
        return voids;
    }
}

internal static class ConciergeMapping
{
    public static ConciergeVendorDto Dto(D.ConciergeVendor v) =>
        new(v.Id, v.Name, v.Type.Map<ConciergeServiceType>(), v.Contact, v.TransactionCodeId, v.Notes, v.IsActive, v.Version);

    public static async Task<List<ConciergeRequestDto>> DtosAsync(IPmsDbContext db, IReadOnlyList<D.ConciergeRequest> rows, CancellationToken ct)
    {
        var resIds = rows.Select(r => r.ReservationId).Distinct().ToList();
        var res = await db.Reservations.AsNoTracking().Where(r => resIds.Contains(r.Id))
            .Select(r => new { r.Id, r.ConfirmationNumber, r.BookerGuestId }).ToDictionaryAsync(r => r.Id, ct);
        var guestIds = rows.Select(r => r.GuestId).OfType<Guid>().Concat(res.Values.Select(r => r.BookerGuestId)).Distinct().ToList();
        var guests = await db.Guests.AsNoTracking().Where(g => guestIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.FirstName + " " + g.LastName, ct);
        var rooms = await (from rr in db.ReservationRooms
                           join room in db.Rooms on rr.AssignedRoomId equals room.Id
                           where resIds.Contains(rr.ReservationId) && !rr.IsCancelled
                           select new { rr.ReservationId, room.RoomNumber }).ToListAsync(ct);
        var vendorIds = rows.Select(r => r.VendorId).OfType<Guid>().Distinct().ToList();
        var vendors = await db.ConciergeVendors.AsNoTracking().Where(v => vendorIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Name, ct);
        var property = await db.Properties.AsNoTracking().FirstAsync(ct);
        var zone = PropertyClock.Zone(property);
        return rows.Select(r =>
        {
            var reservation = res.GetValueOrDefault(r.ReservationId);
            var guest = guests.GetValueOrDefault(r.GuestId ?? reservation?.BookerGuestId ?? Guid.Empty, "?");
            return new ConciergeRequestDto(r.Id, r.ReservationId, reservation?.ConfirmationNumber ?? "?", guest,
                rooms.FirstOrDefault(x => x.ReservationId == r.ReservationId)?.RoomNumber, r.Type.Map<ConciergeServiceType>(), r.VendorId,
                r.VendorId is { } v ? vendors.GetValueOrDefault(v) : null, r.ServiceAtUtc,
                TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(r.ServiceAtUtc, DateTimeKind.Utc), zone), r.Persons, r.Details, r.Price, r.CurrencyCode,
                r.PostToFolio, r.Status.Map<ConciergeRequestStatus>(), r.VendorConfirmation, r.FolioEntryId, r.CancelReason, r.ExternalReference, r.Version);
        }).ToList();
    }
}

// ---------- Vendors ----------

public sealed record GetConciergeVendorsQuery(bool IncludeInactive) : IRequest<IReadOnlyList<ConciergeVendorDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Concierge.Read;
}

internal sealed class GetConciergeVendorsQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetConciergeVendorsQuery, IReadOnlyList<ConciergeVendorDto>>
{
    public async Task<IReadOnlyList<ConciergeVendorDto>> Handle(GetConciergeVendorsQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var q = db.ConciergeVendors.AsNoTracking();
        if (!request.IncludeInactive) q = q.Where(v => v.IsActive);
        return (await q.OrderBy(v => v.Type).ThenBy(v => v.Name).ToListAsync(cancellationToken)).Select(ConciergeMapping.Dto).ToList();
    }
}

public sealed record SaveConciergeVendorCommand(Guid? Id, ConciergeVendorRequest Data) : IRequest<ConciergeVendorDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Concierge.Manage;
}

internal sealed class SaveConciergeVendorCommandValidator : AbstractValidator<SaveConciergeVendorCommand>
{
    public SaveConciergeVendorCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(100).OverridePropertyName(nameof(ConciergeVendorRequest.Name));
        RuleFor(x => x.Data.Type).IsInEnum().OverridePropertyName(nameof(ConciergeVendorRequest.Type));
        RuleFor(x => x.Data.Contact).MaximumLength(200).OverridePropertyName(nameof(ConciergeVendorRequest.Contact));
        RuleFor(x => x.Data.Notes).MaximumLength(1000).OverridePropertyName(nameof(ConciergeVendorRequest.Notes));
        RuleFor(x => x.Data.TransactionCodeId).MustAsync(async (id, ct) => id is null
                || (await db.TransactionCodes.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.IsActive, ct))?.IsCharge == true)
            .WithMessage("Choose an active charge code.").OverridePropertyName(nameof(ConciergeVendorRequest.TransactionCodeId));
    }
}

internal sealed class SaveConciergeVendorCommandHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<SaveConciergeVendorCommand, ConciergeVendorDto>
{
    public async Task<ConciergeVendorDto> Handle(SaveConciergeVendorCommand request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var d = request.Data;
        D.ConciergeVendor vendor;
        if (request.Id is { } id)
        {
            vendor = await db.ConciergeVendors.SingleOrDefaultAsync(v => v.Id == id, cancellationToken) ?? throw new NotFoundException("Vendor", id);
            if (d.Version is { } v && v != vendor.Version) throw new ConflictException("This vendor was changed by someone else. Reload and try again.");
            vendor.Update(d.Name, d.Type.Map<D.ConciergeServiceType>(), d.Contact, d.TransactionCodeId, d.Notes);
        }
        else
        {
            vendor = new D.ConciergeVendor(p, d.Name, d.Type.Map<D.ConciergeServiceType>(), d.Contact, d.TransactionCodeId, d.Notes);
            db.ConciergeVendors.Add(vendor);
        }
        vendor.SetActive(d.IsActive);
        await db.SaveChangesAsync(cancellationToken);
        return ConciergeMapping.Dto(vendor);
    }
}

// ---------- Requests ----------

public sealed record GetConciergeRequestsQuery : PagedQuery, IRequest<PagedResponse<ConciergeRequestDto>>, IRequirePermission
{
    public ConciergeRequestStatus? Status { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public Guid? ReservationId { get; init; }
    public string RequiredPermission => Permissions.Concierge.Read;

    internal static readonly SortMap<D.ConciergeRequest> Sort = new("serviceAt",
        SortMap<D.ConciergeRequest>.Key("serviceAt", r => r.ServiceAtUtc).Then(r => r.Id),
        SortMap<D.ConciergeRequest>.Key("status", r => r.Status),
        SortMap<D.ConciergeRequest>.Key("type", r => r.Type),
        SortMap<D.ConciergeRequest>.Key("created", r => r.CreatedAtUtc));
}

internal sealed class GetConciergeRequestsQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetConciergeRequestsQuery, PagedResponse<ConciergeRequestDto>>
{
    public async Task<PagedResponse<ConciergeRequestDto>> Handle(GetConciergeRequestsQuery request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var q = db.ConciergeRequests.AsNoTracking();
        if (request.Status is { } s) { var st = s.Map<D.ConciergeRequestStatus>(); q = q.Where(r => r.Status == st); }
        if (request.ReservationId is { } rid) q = q.Where(r => r.ReservationId == rid);
        if (request.From is { } f || request.To is not null)
        {
            var property = await db.Properties.AsNoTracking().SingleAsync(x => x.Id == p, cancellationToken);
            var zone = PropertyClock.Zone(property);
            if (request.From is { } from) { var u = Pms.Domain.Common.LocalTime.StartOfDayUtc(from, zone); q = q.Where(r => r.ServiceAtUtc >= u); }
            if (request.To is { } to) { var u = Pms.Domain.Common.LocalTime.StartOfDayUtc(to.AddDays(1), zone); q = q.Where(r => r.ServiceAtUtc < u); }
        }
        if (request.Term is { } t)
            q = q.Where(r => r.Details.Contains(t) || (r.VendorConfirmation != null && r.VendorConfirmation.Contains(t))
                             || db.Reservations.Any(x => x.Id == r.ReservationId && x.ConfirmationNumber.Contains(t)));
        var page = await GetConciergeRequestsQuery.Sort.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        var dtos = await ConciergeMapping.DtosAsync(db, page.Items, cancellationToken);
        return new PagedResponse<ConciergeRequestDto>(dtos, page.TotalCount, page.Page, page.PageSize, page.TotalPages);
    }
}

public sealed record GetConciergeRequestQuery(Guid Id) : IRequest<ConciergeRequestDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Concierge.Read;
}

internal sealed class GetConciergeRequestQueryHandler(IPmsDbContext db) : IRequestHandler<GetConciergeRequestQuery, ConciergeRequestDto>
{
    public async Task<ConciergeRequestDto> Handle(GetConciergeRequestQuery request, CancellationToken cancellationToken)
    {
        var row = await db.ConciergeRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
                  ?? throw new NotFoundException("Concierge request", request.Id);
        return (await ConciergeMapping.DtosAsync(db, [row], cancellationToken))[0];
    }
}

public sealed record SaveConciergeRequestCommand(Guid? Id, ConciergeRequestRequest Data) : IRequest<ConciergeRequestDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Concierge.Manage;
}

internal sealed class SaveConciergeRequestCommandValidator : AbstractValidator<SaveConciergeRequestCommand>
{
    public SaveConciergeRequestCommandValidator()
    {
        RuleFor(x => x.Data.ReservationId).NotEmpty().OverridePropertyName(nameof(ConciergeRequestRequest.ReservationId));
        RuleFor(x => x.Data.Type).IsInEnum().OverridePropertyName(nameof(ConciergeRequestRequest.Type));
        RuleFor(x => x.Data.Persons).InclusiveBetween(1, 100).OverridePropertyName(nameof(ConciergeRequestRequest.Persons));
        RuleFor(x => x.Data.Details).NotEmpty().MaximumLength(1000).OverridePropertyName(nameof(ConciergeRequestRequest.Details));
        RuleFor(x => x.Data.Price).GreaterThanOrEqualTo(0m).LessThanOrEqualTo(1_000_000m).PrecisionScale(18, 2, true).When(x => x.Data.Price is not null)
            .OverridePropertyName(nameof(ConciergeRequestRequest.Price));
        RuleFor(x => x.Data.Price).NotNull().GreaterThan(0m).When(x => x.Data.PostToFolio).WithMessage("Give a price to post it to the folio.")
            .OverridePropertyName(nameof(ConciergeRequestRequest.Price));
    }
}

internal sealed class SaveConciergeRequestCommandHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<SaveConciergeRequestCommand, ConciergeRequestDto>
{
    public async Task<ConciergeRequestDto> Handle(SaveConciergeRequestCommand request, CancellationToken cancellationToken)
    {
        var p = user.RequireProperty();
        var d = request.Data;
        var res = await db.Reservations.AsNoTracking().SingleOrDefaultAsync(r => r.Id == d.ReservationId, cancellationToken)
                  ?? throw new NotFoundException("Reservation", d.ReservationId);
        if (res.Status is R.ReservationStatus.Cancelled or R.ReservationStatus.NoShow or R.ReservationStatus.CheckedOut)
            throw new DomainException($"Concierge requests cannot be added to a {res.Status} reservation.");
        if (d.VendorId is { } vid && !await db.ConciergeVendors.AnyAsync(v => v.Id == vid && v.IsActive, cancellationToken))
            throw new NotFoundException("Vendor", vid);
        var property = await db.Properties.AsNoTracking().SingleAsync(x => x.Id == p, cancellationToken);
        var serviceAtUtc = Pms.Domain.Common.LocalTime.ToUtc(d.ServiceAtLocal, PropertyClock.Zone(property));
        D.ConciergeRequest row;
        if (request.Id is { } id)
        {
            row = await db.ConciergeRequests.SingleOrDefaultAsync(r => r.Id == id, cancellationToken) ?? throw new NotFoundException("Concierge request", id);
            if (d.Version is { } v && v != row.Version) throw new ConflictException("This request was changed by someone else. Reload and try again.");
            if (row.ReservationId != d.ReservationId) throw new DomainException("A request cannot move to another reservation.");
            row.Update(d.Type.Map<D.ConciergeServiceType>(), d.VendorId, serviceAtUtc, d.Persons, d.Details.Trim(), d.Price, d.PostToFolio);
        }
        else
        {
            row = new D.ConciergeRequest(p, res.Id, res.BookerGuestId, d.Type.Map<D.ConciergeServiceType>(), d.VendorId, serviceAtUtc, d.Persons, d.Details.Trim(),
                d.Price, res.CurrencyCode, d.PostToFolio, null);
            db.ConciergeRequests.Add(row);
        }
        await db.SaveChangesAsync(cancellationToken);
        return (await ConciergeMapping.DtosAsync(db, [row], cancellationToken))[0];
    }
}

public sealed record ConfirmConciergeRequestCommand(Guid Id, ConciergeConfirmRequest Data) : IRequest<ConciergeRequestDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Concierge.Manage;
}

public sealed record CompleteConciergeRequestCommand(Guid Id) : IRequest<ConciergeRequestDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Concierge.Manage;
}

public sealed record CancelConciergeRequestCommand(Guid Id, ConciergeCancelRequest Data) : IRequest<ConciergeRequestDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Concierge.Manage;
}

internal sealed class ConfirmConciergeRequestValidator : AbstractValidator<ConfirmConciergeRequestCommand>
{
    public ConfirmConciergeRequestValidator() =>
        RuleFor(x => x.Data.VendorConfirmation).MaximumLength(100).OverridePropertyName(nameof(ConciergeConfirmRequest.VendorConfirmation));
}

internal sealed class CancelConciergeRequestValidator : AbstractValidator<CancelConciergeRequestCommand>
{
    public CancelConciergeRequestValidator() =>
        RuleFor(x => x.Data.Reason).NotEmpty().MaximumLength(500).OverridePropertyName(nameof(ConciergeCancelRequest.Reason));
}

/// <summary>Status changes shared by the staff screens and the external concierge API.</summary>
internal sealed class ConciergeWorkflow(IPmsDbContext db, FolioService folios)
{
    public void Confirm(D.ConciergeRequest row, string? vendorConfirmation) =>
        row.Confirm(string.IsNullOrWhiteSpace(vendorConfirmation) ? null : vendorConfirmation.Trim());

    /// <summary>Completes the request and, when asked, posts its price to the guest's room folio (idempotent by request id).</summary>
    public async Task CompleteAsync(D.ConciergeRequest row, CancellationToken ct)
    {
        row.Complete();
        if (!row.PostToFolio || row.Price is not > 0m || row.FolioEntryId is not null) return;
        var res = await ReservationLoader.LoadAsync(db, row.ReservationId, ct);
        if (res.Status != R.ReservationStatus.CheckedIn)
            throw new DomainException("The price can be posted only while the guest is in house; untick 'post to folio' to complete it.", "guest_not_in_house");
        var vendor = row.VendorId is { } v ? await db.ConciergeVendors.AsNoTracking().SingleOrDefaultAsync(x => x.Id == v, ct) : null;
        var codeId = vendor?.TransactionCodeId
                     ?? throw new DomainException("Choose a vendor with a transaction code to post the price.", IntegrationErrorCodes.MappingMissing);
        var code = await db.TransactionCodes.SingleAsync(c => c.Id == codeId, ct);
        var line = res.ActiveRooms.OrderBy(r => r.LineNumber).First();
        var folio = await folios.RoomFolioAsync(res, line, ct);
        await folios.Codes.EnsureChartAsync(folio.PropertyId, ct);
        var entries = await folios.PostChargeAsync(folio, null, code, 1m, row.Price.Value, $"Concierge: {vendor!.Name}", row.VendorConfirmation,
            "CONCIERGE", null, $"concierge:{row.Id:N}", B.EntryKind.Charge, await folios.ContextAsync(ct), ct);
        row.Posted(entries[0].Id);
    }

    /// <summary>Cancels; a posted price is voided the same business date (afterwards staff post an adjustment).</summary>
    public async Task CancelAsync(D.ConciergeRequest row, string reason, CancellationToken ct)
    {
        row.Cancel(reason);
        if (row.FolioEntryId is { } entryId)
        {
            var original = await db.FolioEntries.AsNoTracking().SingleAsync(e => e.Id == entryId, ct);
            await EntryVoids.VoidAsync(db, folios, original, $"Concierge cancelled: {reason.Trim()}", await folios.ContextAsync(ct), ct);
        }
    }
}

internal sealed class ConciergeStatusHandlers(IPmsDbContext db, ITransactionRunner tx, ConciergeWorkflow workflow)
    : IRequestHandler<ConfirmConciergeRequestCommand, ConciergeRequestDto>, IRequestHandler<CompleteConciergeRequestCommand, ConciergeRequestDto>,
      IRequestHandler<CancelConciergeRequestCommand, ConciergeRequestDto>
{
    public Task<ConciergeRequestDto> Handle(ConfirmConciergeRequestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request.Id, (row, _) => { workflow.Confirm(row, request.Data.VendorConfirmation); return Task.CompletedTask; }, cancellationToken);

    public Task<ConciergeRequestDto> Handle(CompleteConciergeRequestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request.Id, workflow.CompleteAsync, cancellationToken);

    public Task<ConciergeRequestDto> Handle(CancelConciergeRequestCommand request, CancellationToken cancellationToken) =>
        RunAsync(request.Id, (row, ct) => workflow.CancelAsync(row, request.Data.Reason, ct), cancellationToken);

    private async Task<ConciergeRequestDto> RunAsync(Guid id, Func<D.ConciergeRequest, CancellationToken, Task> change, CancellationToken cancellationToken)
    {
        var row = await tx.RunAsync(async ct =>
        {
            var row = await db.ConciergeRequests.SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException("Concierge request", id);
            await change(row, ct);
            await db.SaveChangesAsync(ct);
            return row;
        }, cancellationToken);
        return (await ConciergeMapping.DtosAsync(db, [row], cancellationToken))[0];
    }
}

// ---------- External concierge system ----------

public sealed record ExternalConciergeCreateCommand(ExternalConciergeRequest Data) : IRequest<ExternalConciergeResult>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Concierge;
}

internal sealed class ExternalConciergeCreateCommandValidator : AbstractValidator<ExternalConciergeCreateCommand>
{
    public ExternalConciergeCreateCommandValidator()
    {
        RuleFor(x => x.Data.ExternalReference).NotEmpty().MaximumLength(64).OverridePropertyName(nameof(ExternalConciergeRequest.ExternalReference));
        RuleFor(x => x.Data).Must(d => !string.IsNullOrWhiteSpace(d.ConfirmationNumber) || !string.IsNullOrWhiteSpace(d.RoomNumber))
            .WithMessage("Give a confirmation number or an in-house room number.").OverridePropertyName(nameof(ExternalConciergeRequest.ConfirmationNumber));
        RuleFor(x => x.Data.Type).IsInEnum().OverridePropertyName(nameof(ExternalConciergeRequest.Type));
        RuleFor(x => x.Data.Persons).InclusiveBetween(1, 100).OverridePropertyName(nameof(ExternalConciergeRequest.Persons));
        RuleFor(x => x.Data.Details).NotEmpty().MaximumLength(1000).OverridePropertyName(nameof(ExternalConciergeRequest.Details));
        RuleFor(x => x.Data.Price).GreaterThanOrEqualTo(0m).LessThanOrEqualTo(1_000_000m).PrecisionScale(18, 2, true).When(x => x.Data.Price is not null)
            .OverridePropertyName(nameof(ExternalConciergeRequest.Price));
        RuleFor(x => x.Data.ServiceAtUtc).Must(d => d.Kind != DateTimeKind.Local).OverridePropertyName(nameof(ExternalConciergeRequest.ServiceAtUtc));
    }
}

internal sealed class ExternalConciergeCreateCommandHandler(IPmsDbContext db, ICurrentUser user, InboxGate inbox)
    : IRequestHandler<ExternalConciergeCreateCommand, ExternalConciergeResult>
{
    public Task<ExternalConciergeResult> Handle(ExternalConciergeCreateCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        CardDataGuard.EnsureNone(d);
        var p = user.RequireProperty();
        var message = new InboundMessage(D.IntegrationKind.Concierge, $"client:{user.ActorId:N}", null, user.ActorId, d.ExternalReference.Trim(),
            "concierge.request", d);
        return inbox.RunAsync(message, async (_, ct) =>
        {
            Guid reservationId;
            if (!string.IsNullOrWhiteSpace(d.ConfirmationNumber))
            {
                var number = d.ConfirmationNumber.Trim();
                reservationId = await db.Reservations.Where(r => r.ConfirmationNumber == number).Select(r => (Guid?)r.Id).SingleOrDefaultAsync(ct)
                                ?? throw new NotFoundException("Reservation", number);
            }
            else
            {
                var stays = await PosRules.InHouseAsync(db, d.RoomNumber, null, ct);
                if (stays.Count != 1) throw new DomainException(stays.Count == 0 ? "No guest is in house in that room." : "More than one stay matches.", "guest_not_in_house");
                reservationId = stays[0].Res.Id;
            }
            var res = await db.Reservations.AsNoTracking().SingleAsync(r => r.Id == reservationId, ct);
            var row = new D.ConciergeRequest(p, res.Id, res.BookerGuestId, d.Type.Map<D.ConciergeServiceType>(), null,
                DateTime.SpecifyKind(d.ServiceAtUtc, DateTimeKind.Utc), d.Persons, d.Details.Trim(), d.Price, res.CurrencyCode, d.PostToFolio && d.Price > 0m,
                d.ExternalReference.Trim());
            db.ConciergeRequests.Add(row);
            await db.SaveChangesAsync(ct);
            return new ExternalConciergeResult(row.Id, d.ExternalReference.Trim(), ConciergeRequestStatus.Requested, null);
        }, cancellationToken);
    }
}

public sealed record ExternalConciergeStatusCommand(string ExternalReference, ExternalConciergeStatusRequest Data, string IdempotencyKey)
    : IRequest<ExternalConciergeResult>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Concierge;
}

internal sealed class ExternalConciergeStatusCommandValidator : AbstractValidator<ExternalConciergeStatusCommand>
{
    public ExternalConciergeStatusCommandValidator()
    {
        RuleFor(x => x.ExternalReference).NotEmpty().MaximumLength(64);
        RuleFor(x => x.IdempotencyKey).NotEmpty().WithMessage("Send an Idempotency-Key header.").MaximumLength(100);
        RuleFor(x => x.Data.Status).IsInEnum().NotEqual(ConciergeRequestStatus.Requested).OverridePropertyName(nameof(ExternalConciergeStatusRequest.Status));
        RuleFor(x => x.Data.Reason).NotEmpty().MaximumLength(500).When(x => x.Data.Status == ConciergeRequestStatus.Cancelled)
            .OverridePropertyName(nameof(ExternalConciergeStatusRequest.Reason));
        RuleFor(x => x.Data.VendorConfirmation).MaximumLength(100).OverridePropertyName(nameof(ExternalConciergeStatusRequest.VendorConfirmation));
    }
}

internal sealed class ExternalConciergeStatusCommandHandler(IPmsDbContext db, ICurrentUser user, InboxGate inbox, ConciergeWorkflow workflow)
    : IRequestHandler<ExternalConciergeStatusCommand, ExternalConciergeResult>
{
    public Task<ExternalConciergeResult> Handle(ExternalConciergeStatusCommand request, CancellationToken cancellationToken)
    {
        var reference = request.ExternalReference.Trim();
        var message = new InboundMessage(D.IntegrationKind.Concierge, $"client:{user.ActorId:N}", null, user.ActorId, request.IdempotencyKey.Trim(),
            "concierge.status", new { reference, request.Data });
        return inbox.RunAsync(message, async (_, ct) =>
        {
            var row = await db.ConciergeRequests.SingleOrDefaultAsync(r => r.ExternalReference == reference, ct) ?? throw new NotFoundException("Concierge request", reference);
            switch (request.Data.Status)
            {
                case ConciergeRequestStatus.Confirmed: workflow.Confirm(row, request.Data.VendorConfirmation); break;
                case ConciergeRequestStatus.Completed: await workflow.CompleteAsync(row, ct); break;
                case ConciergeRequestStatus.Cancelled: await workflow.CancelAsync(row, request.Data.Reason!, ct); break;
            }
            await db.SaveChangesAsync(ct);
            return new ExternalConciergeResult(row.Id, reference, row.Status.Map<ConciergeRequestStatus>(), row.FolioEntryId);
        }, cancellationToken);
    }
}
