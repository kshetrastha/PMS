using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Integrations;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using B = Pms.Domain.Billing;
using D = Pms.Domain.Integrations;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Integrations;

// Point of sale (doc 9(a)). The POS calls with its interface API key (bound to one property). Charges are idempotent by the POS's
// Idempotency-Key (inbox) and, underneath, by a posting key per category; voids reference the originals (global rule 1).

internal static class PosRules
{
    public const int MaxItems = 100;

    public static string Source(D.Outlet outlet) => ("POS:" + outlet.Code) is { Length: > 32 } s ? s[..32] : "POS:" + outlet.Code;

    /// <summary>First name and last-name initial only: enough for the waiter to check, no more (privacy).</summary>
    public static string ShortName(string first, string last) =>
        string.IsNullOrWhiteSpace(last) ? first : $"{first} {char.ToUpperInvariant(last.Trim()[0])}.";

    /// <summary>The in-house stays in a room: (reservation, room line) pairs.</summary>
    public static async Task<List<(R.Reservation Res, R.ReservationRoom Line, string RoomNumber)>> InHouseAsync(IPmsDbContext db, string? roomNumber,
        Guid? reservationId, CancellationToken ct)
    {
        var q = from room in db.Rooms
                join rr in db.ReservationRooms on room.Id equals rr.AssignedRoomId
                join r in db.Reservations on rr.ReservationId equals r.Id
                where r.Status == R.ReservationStatus.CheckedIn && !rr.IsCancelled
                select new { ReservationId = r.Id, LineId = rr.Id, room.RoomNumber };
        if (reservationId is { } id) q = q.Where(x => x.ReservationId == id);
        if (!string.IsNullOrWhiteSpace(roomNumber)) { var n = roomNumber.Trim(); q = q.Where(x => x.RoomNumber == n); }
        var hits = await q.Take(10).ToListAsync(ct);
        var result = new List<(R.Reservation, R.ReservationRoom, string)>();
        foreach (var hit in hits)
        {
            var res = await db.Reservations.Include(r => r.Rooms).ThenInclude(r => r.Guests).SingleAsync(r => r.Id == hit.ReservationId, ct);
            result.Add((res, res.Rooms.Single(r => r.Id == hit.LineId), hit.RoomNumber));
        }
        return result;
    }
}

// ---------- Lookup ----------

public sealed record PosLookupQuery(PosLookupRequest Data) : IRequest<PosLookupResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Pos;
}

internal sealed class PosLookupQueryValidator : AbstractValidator<PosLookupQuery>
{
    public PosLookupQueryValidator()
    {
        RuleFor(x => x.Data.RoomNumber).NotEmpty().MaximumLength(16).OverridePropertyName(nameof(PosLookupRequest.RoomNumber));
        RuleFor(x => x.Data.LastName).MaximumLength(100).OverridePropertyName(nameof(PosLookupRequest.LastName));
    }
}

internal sealed class PosLookupQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<PosLookupQuery, PosLookupResponse>
{
    public async Task<PosLookupResponse> Handle(PosLookupQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var stays = await PosRules.InHouseAsync(db, request.Data.RoomNumber, null, cancellationToken);
        var guestIds = stays.SelectMany(s => s.Line.Guests.Select(g => g.GuestId).Append(s.Res.BookerGuestId)).Distinct().ToList();
        var guests = await db.Guests.AsNoTracking().Where(g => guestIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => (g.FirstName, g.LastName), cancellationToken);
        var last = request.Data.LastName?.Trim();
        var list = new List<PosGuestDto>();
        foreach (var (res, line, number) in stays)
        {
            var primaryId = line.Guests.FirstOrDefault(g => g.IsPrimary)?.GuestId ?? res.BookerGuestId;
            var (first, lastName) = guests.GetValueOrDefault(primaryId, ("Guest", ""));
            if (!string.IsNullOrEmpty(last) && !line.Guests.Select(g => g.GuestId).Append(res.BookerGuestId)
                    .Any(id => guests.TryGetValue(id, out var n) && n.LastName.StartsWith(last, StringComparison.OrdinalIgnoreCase)))
                continue;
            list.Add(new PosGuestDto(res.Id, number, PosRules.ShortName(first, lastName), res.Departure, true, null));
        }
        return new PosLookupResponse(list);
    }
}

// ---------- Charges ----------

public sealed record PostPosChargeCommand(PosChargeRequest Data, string IdempotencyKey) : IRequest<PosChargeResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Pos;
}

internal sealed class PostPosChargeCommandValidator : AbstractValidator<PostPosChargeCommand>
{
    public PostPosChargeCommandValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty().WithMessage("Send an Idempotency-Key header.").MaximumLength(100);
        RuleFor(x => x.Data.OutletCode).NotEmpty().MaximumLength(16).OverridePropertyName(nameof(PosChargeRequest.OutletCode));
        RuleFor(x => x.Data.CheckNumber).NotEmpty().MaximumLength(B.FolioEntry.MaxReferenceLength).OverridePropertyName(nameof(PosChargeRequest.CheckNumber));
        RuleFor(x => x.Data).Must(d => d.ReservationId is not null || !string.IsNullOrWhiteSpace(d.RoomNumber))
            .WithMessage("Give a room number or a reservation id.").OverridePropertyName(nameof(PosChargeRequest.RoomNumber));
        RuleFor(x => x.Data.Items).NotEmpty().WithMessage("Add at least one item.")
            .Must(i => i is null || i.Count <= PosRules.MaxItems).WithMessage($"At most {PosRules.MaxItems} items.")
            .OverridePropertyName(nameof(PosChargeRequest.Items));
        RuleForEach(x => x.Data.Items).ChildRules(i =>
        {
            i.RuleFor(x => x.Category).IsInEnum();
            i.RuleFor(x => x.Quantity).GreaterThan(0m).LessThanOrEqualTo(10_000m).PrecisionScale(10, 3, true);
            i.RuleFor(x => x.UnitPrice).GreaterThanOrEqualTo(0m).LessThanOrEqualTo(1_000_000m).PrecisionScale(18, 2, true);
            i.RuleFor(x => x.Description).MaximumLength(100);
        }).OverridePropertyName(nameof(PosChargeRequest.Items));
        RuleFor(x => x.Data.Covers).InclusiveBetween(0, 1000).When(x => x.Data.Covers is not null).OverridePropertyName(nameof(PosChargeRequest.Covers));
    }
}

internal sealed class PostPosChargeCommandHandler(IPmsDbContext db, ICurrentUser user, InboxGate inbox, FolioService folios)
    : IRequestHandler<PostPosChargeCommand, PosChargeResponse>
{
    public Task<PosChargeResponse> Handle(PostPosChargeCommand request, CancellationToken cancellationToken)
    {
        CardDataGuard.EnsureNone(request.Data);
        var client = user.ActorId ?? Guid.Empty;
        var message = new InboundMessage(D.IntegrationKind.Pos, $"client:{client:N}", null, client, request.IdempotencyKey.Trim(), "pos.charge", request.Data);
        return inbox.RunAsync(message, (_, ct) => PostAsync(request.Data, request.IdempotencyKey.Trim(), client, ct), cancellationToken);
    }

    private async Task<PosChargeResponse> PostAsync(PosChargeRequest d, string key, Guid client, CancellationToken ct)
    {
        var code = d.OutletCode.Trim().ToUpperInvariant();
        var outlet = await db.Outlets.Include(o => o.Mappings).SingleOrDefaultAsync(o => o.Code == code && o.IsActive, ct)
                     ?? throw new DomainException($"Outlet {code} is not set up.", IntegrationErrorCodes.MappingMissing);
        var stays = await PosRules.InHouseAsync(db, d.RoomNumber, d.ReservationId, ct);
        if (stays.Count == 0) throw new DomainException("No in-house guest matches; the guest may have checked out.", "guest_not_in_house");
        if (stays.Count > 1) throw new DomainException("More than one stay matches; send the reservation id.", "ambiguous_stay");
        var (res, line, _) = stays[0];
        var folio = await folios.RoomFolioAsync(res, line, ct);
        if (folio.Status == B.FolioStatus.Closed) throw new DomainException("The guest's folio is closed.", Pms.Contracts.Billing.BillingErrorCodes.WindowClosed);
        await folios.Codes.EnsureChartAsync(folio.PropertyId, ct);
        var ctx = await folios.ContextAsync(ct);

        var entries = new List<B.FolioEntry>();
        foreach (var group in d.Items.GroupBy(i => i.Category).OrderBy(g => g.Key))
        {
            var codeId = outlet.CodeFor(group.Key.Map<D.OutletItemCategory>());
            var tc = await db.TransactionCodes.SingleOrDefaultAsync(c => c.Id == codeId && c.IsActive, ct)
                     ?? throw new DomainException($"Outlet {outlet.Code} has no active transaction code for {group.Key}.", IntegrationErrorCodes.MappingMissing);
            if (!tc.IsCharge) throw new DomainException($"{tc.Code} is not a charge code.", IntegrationErrorCodes.MappingMissing);
            var amount = group.Sum(i => B.FolioEntry.Round(i.Quantity * i.UnitPrice));
            if (amount == 0m) continue;
            var description = $"{outlet.Name} – {group.Key}" + (group.Count() == 1 && !string.IsNullOrWhiteSpace(group.First().Description) ? $": {group.First().Description!.Trim()}" : "");
            var posted = await folios.PostChargeAsync(folio, null, tc, 1m, amount, description.Length > B.FolioEntry.MaxDescriptionLength
                    ? description[..B.FolioEntry.MaxDescriptionLength] : description, d.CheckNumber.Trim(), PosRules.Source(outlet), null,
                $"pos:{client:N}:{key}:{group.Key}", B.EntryKind.Charge, ctx, ct);
            entries.AddRange(posted);
        }
        if (entries.Count == 0) throw new DomainException("The check has no amount to post.");
        await db.SaveChangesAsync(ct);
        var balance = await db.FolioEntries.Where(e => e.FolioId == folio.Id).SumAsync(e => e.Debit - e.Credit, ct);
        return new PosChargeResponse(folio.Id, res.Id, d.CheckNumber.Trim(), entries.Select(e => e.Id).ToList(), entries.Sum(e => e.Net),
            res.CurrencyCode, balance, false);
    }
}

// ---------- Voids ----------

public sealed record VoidPosChargeCommand(string CheckNumber, PosVoidRequest Data, string IdempotencyKey) : IRequest<PosChargeResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Interfaces.Pos;
}

internal sealed class VoidPosChargeCommandValidator : AbstractValidator<VoidPosChargeCommand>
{
    public VoidPosChargeCommandValidator()
    {
        RuleFor(x => x.IdempotencyKey).NotEmpty().WithMessage("Send an Idempotency-Key header.").MaximumLength(100);
        RuleFor(x => x.CheckNumber).NotEmpty().MaximumLength(B.FolioEntry.MaxReferenceLength);
        RuleFor(x => x.Data.OutletCode).NotEmpty().MaximumLength(16).OverridePropertyName(nameof(PosVoidRequest.OutletCode));
        RuleFor(x => x.Data.Reason).NotEmpty().MaximumLength(B.FolioEntry.MaxReasonLength).OverridePropertyName(nameof(PosVoidRequest.Reason));
    }
}

/// <summary>Voids a check's postings (same business date only; after the night audit the hotel posts an adjustment instead).</summary>
internal sealed class VoidPosChargeCommandHandler(IPmsDbContext db, ICurrentUser user, InboxGate inbox, FolioService folios)
    : IRequestHandler<VoidPosChargeCommand, PosChargeResponse>
{
    public Task<PosChargeResponse> Handle(VoidPosChargeCommand request, CancellationToken cancellationToken)
    {
        var client = user.ActorId ?? Guid.Empty;
        var message = new InboundMessage(D.IntegrationKind.Pos, $"client:{client:N}", null, client, request.IdempotencyKey.Trim(), "pos.void",
            new { request.CheckNumber, request.Data });
        return inbox.RunAsync(message, (_, ct) => VoidAsync(request, ct), cancellationToken);
    }

    private async Task<PosChargeResponse> VoidAsync(VoidPosChargeCommand request, CancellationToken ct)
    {
        var code = request.Data.OutletCode.Trim().ToUpperInvariant();
        var outlet = await db.Outlets.SingleOrDefaultAsync(o => o.Code == code, ct)
                     ?? throw new DomainException($"Outlet {code} is not set up.", IntegrationErrorCodes.MappingMissing);
        var source = PosRules.Source(outlet);
        var check = request.CheckNumber.Trim();
        var originals = await db.FolioEntries.AsNoTracking()
            .Where(e => e.SourceSystem == source && e.Reference == check && e.Kind == B.EntryKind.Charge && e.ParentEntryId == null)
            .ToListAsync(ct);
        if (originals.Count == 0) throw new NotFoundException("POS check", check);
        var ids = originals.Select(o => o.Id).ToList();
        if (await db.FolioEntries.AnyAsync(e => e.VoidOfEntryId != null && ids.Contains(e.VoidOfEntryId.Value), ct))
            throw new DomainException("This check is already voided.", "already_voided");

        var ctx = await folios.ContextAsync(ct);
        var voids = new List<B.FolioEntry>();
        Guid folioId = originals[0].FolioId, reservationId = originals[0].ReservationId ?? Guid.Empty;
        foreach (var original in originals)
        {
            var folio = await folios.LoadFolioAsync(original.FolioId, ct);
            var w = folio.Windows.Single(x => x.Id == original.WindowId);
            await folios.Locks.LockWindowsAsync([w.Id], ct);
            w.EnsureOpen();
            var children = await db.FolioEntries.AsNoTracking().Where(e => e.ParentEntryId == original.Id).ToListAsync(ct);
            var invoiced = (await folios.InvoicedAsync(children.Select(c => c.Id).Append(original.Id).ToList(), ct)).Count > 0;
            var transferred = await db.FolioEntries.AnyAsync(e => e.TransferOfEntryId == original.Id, ct);
            B.LedgerRules.EnsureVoidable(original, ctx.BusinessDate, false, transferred, invoiced);
            var reason = $"POS void: {request.Data.Reason.Trim()}";
            var parent = B.FolioEntry.VoidOf(original, ctx, reason, null);
            voids.Add(parent);
            voids.AddRange(children.Where(c => c.Kind == B.EntryKind.Child).Select(c => B.FolioEntry.VoidOf(c, ctx, reason, parent.Id)));
        }
        db.FolioEntries.AddRange(voids);
        await db.SaveChangesAsync(ct);
        var balance = await db.FolioEntries.Where(e => e.FolioId == folioId).SumAsync(e => e.Debit - e.Credit, ct);
        var currency = originals[0].CurrencyCode;
        return new PosChargeResponse(folioId, reservationId, check, voids.Select(v => v.Id).ToList(), voids.Sum(v => v.Net), currency, balance, false);
    }
}

// ---------- Outlets (setup) ----------

public sealed record GetOutletsQuery : IRequest<IReadOnlyList<OutletDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.Setup;
}

internal sealed class GetOutletsQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetOutletsQuery, IReadOnlyList<OutletDto>>
{
    public async Task<IReadOnlyList<OutletDto>> Handle(GetOutletsQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var outlets = await db.Outlets.AsNoTracking().Include(o => o.Mappings).OrderByDescending(o => o.IsActive).ThenBy(o => o.Code).ToListAsync(cancellationToken);
        var codes = await db.TransactionCodes.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Code, cancellationToken);
        return outlets.Select(o => OutletMapping.Dto(o, codes)).ToList();
    }
}

internal static class OutletMapping
{
    public static OutletDto Dto(D.Outlet o, IReadOnlyDictionary<Guid, string> codes) =>
        new(o.Id, o.Code, o.Name, o.DefaultTransactionCodeId, codes.GetValueOrDefault(o.DefaultTransactionCodeId, "?"), o.AmountsIncludeTax,
            o.Mappings.ToDictionary(m => m.Category.Map<OutletItemCategory>(), m => m.TransactionCodeId), o.IsActive, o.Version);
}

public sealed record SaveOutletCommand(Guid? Id, OutletRequest Data) : IRequest<OutletDto>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.Setup;
}

internal sealed class SaveOutletCommandValidator : AbstractValidator<SaveOutletCommand>
{
    public SaveOutletCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Code).NotEmpty().MaximumLength(16).Matches("^[A-Za-z0-9_-]+$").WithMessage("Use letters, digits, - or _.")
            .OverridePropertyName(nameof(OutletRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(100).OverridePropertyName(nameof(OutletRequest.Name));
        RuleFor(x => x.Data.DefaultTransactionCodeId).NotEmpty().OverridePropertyName(nameof(OutletRequest.DefaultTransactionCodeId));
        RuleFor(x => x).CustomAsync(async (x, ctx, ct) =>
        {
            var ids = (x.Data.Mappings?.Values ?? []).Append(x.Data.DefaultTransactionCodeId).Distinct().ToList();
            var codes = await db.TransactionCodes.Where(c => ids.Contains(c.Id) && c.IsActive).ToListAsync(ct);
            foreach (var id in ids)
            {
                var c = codes.FirstOrDefault(y => y.Id == id);
                if (c is null) ctx.AddFailure(nameof(OutletRequest.Mappings), "A transaction code was not found or is inactive.");
                else if (!c.IsCharge) ctx.AddFailure(nameof(OutletRequest.Mappings), $"{c.Code} is not a charge code.");
                else if (c.PriceIncludesTax != x.Data.AmountsIncludeTax)
                    ctx.AddFailure(nameof(OutletRequest.Mappings),
                        $"{c.Code} is {(c.PriceIncludesTax ? "tax-inclusive" : "tax-exclusive")}, but the outlet says the POS sends {(x.Data.AmountsIncludeTax ? "tax-inclusive" : "tax-exclusive")} amounts.");
            }
            var code = x.Data.Code.Trim().ToUpperInvariant();
            if (await db.Outlets.AnyAsync(o => o.Code == code && o.Id != x.Id, ct)) ctx.AddFailure(nameof(OutletRequest.Code), "This code is already used.");
        });
    }
}

internal sealed class SaveOutletCommandHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<SaveOutletCommand, OutletDto>
{
    public async Task<OutletDto> Handle(SaveOutletCommand request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var d = request.Data;
        D.Outlet outlet;
        if (request.Id is { } id)
        {
            outlet = await db.Outlets.Include(o => o.Mappings).SingleOrDefaultAsync(o => o.Id == id, cancellationToken) ?? throw new NotFoundException("Outlet", id);
            if (d.Version is { } v && v != outlet.Version) throw new ConflictException("This outlet was changed by someone else. Reload and try again.");
            outlet.Update(d.Code, d.Name, d.DefaultTransactionCodeId, d.AmountsIncludeTax);
        }
        else
        {
            outlet = new D.Outlet(propertyId, d.Code, d.Name, d.DefaultTransactionCodeId, d.AmountsIncludeTax);
            db.Outlets.Add(outlet);
        }
        outlet.SetActive(d.IsActive);
        var removed = outlet.SetMappings((d.Mappings ?? new Dictionary<OutletItemCategory, Guid>())
            .ToDictionary(m => m.Key.Map<D.OutletItemCategory>(), m => m.Value));
        foreach (var r in removed) db.OutletItemMappings.Remove(r);
        await db.SaveChangesAsync(cancellationToken);
        var codes = await db.TransactionCodes.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Code, cancellationToken);
        return OutletMapping.Dto(outlet, codes);
    }
}
