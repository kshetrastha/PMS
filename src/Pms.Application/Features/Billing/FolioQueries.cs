using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.Security;
using D = Pms.Domain.Billing;

namespace Pms.Application.Features.Billing;

// ---------- List ----------

public sealed record GetFoliosQuery : PagedQuery, IRequest<PagedResponse<FolioListItem>>, IRequirePermission
{
    public FolioStatus? Status { get; init; }
    public bool? WithBalance { get; init; }
    public Guid? ReservationId { get; init; }
    public Guid? GroupId { get; init; }
    public string RequiredPermission => Permissions.Billing.FolioRead;

    public static readonly SortMap<FolioRow> Sorts = new("number",
        SortMap<FolioRow>.Key("number", f => f.Number),
        SortMap<FolioRow>.Key("created", f => f.CreatedAtUtc),
        SortMap<FolioRow>.Key("arrival", f => f.Arrival).Then(f => f.Number),
        SortMap<FolioRow>.Key("balance", f => f.Balance).Then(f => f.Number));
}

/// <summary>Projection the folio list filters and sorts in the database.</summary>
public sealed class FolioRow
{
    public Guid Id { get; init; }
    public string Number { get; init; } = "";
    public D.FolioKind Kind { get; init; }
    public D.FolioStatus Status { get; init; }
    public Guid? ReservationId { get; init; }
    public string? ConfirmationNumber { get; init; }
    public Guid? GroupId { get; init; }
    public string? GroupCode { get; init; }
    public string? GuestName { get; init; }
    public string? RoomNumber { get; init; }
    public DateOnly? Arrival { get; init; }
    public DateOnly? Departure { get; init; }
    public decimal Balance { get; init; }
    public string CurrencyCode { get; init; } = "";
    public DateTime CreatedAtUtc { get; init; }
}

internal sealed class GetFoliosQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetFoliosQuery, PagedResponse<FolioListItem>>
{
    public async Task<PagedResponse<FolioListItem>> Handle(GetFoliosQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var rows =
            from f in db.Folios.AsNoTracking()
            let r = db.Reservations.FirstOrDefault(x => x.Id == f.ReservationId)
            let rr = db.ReservationRooms.FirstOrDefault(x => x.Id == f.ReservationRoomId)
            let g = db.Groups.FirstOrDefault(x => x.Id == (f.GroupId ?? (r == null ? null : r.GroupId)))
            let guestId = rr == null ? (r == null ? (Guid?)null : r.BookerGuestId)
                : db.ReservationRoomGuests.Where(x => x.ReservationRoomId == rr.Id && x.IsPrimary).Select(x => (Guid?)x.GuestId).FirstOrDefault()
                  ?? r!.BookerGuestId
            select new FolioRow
            {
                Id = f.Id, Number = f.Number, Kind = f.Kind, Status = f.Status, ReservationId = f.ReservationId,
                ConfirmationNumber = r == null ? null : r.ConfirmationNumber,
                GroupId = g == null ? null : g.Id, GroupCode = g == null ? null : g.Code,
                GuestName = f.Kind == D.FolioKind.GroupMaster ? (g == null ? null : g.Name)
                    : db.Guests.Where(x => x.Id == guestId).Select(x => x.LastName + ", " + x.FirstName).FirstOrDefault(),
                RoomNumber = rr == null || rr.AssignedRoomId == null ? null : db.Rooms.Where(x => x.Id == rr.AssignedRoomId).Select(x => x.RoomNumber).FirstOrDefault(),
                Arrival = r != null ? r.Arrival : g != null ? g.Arrival : null,
                Departure = r != null ? r.Departure : g != null ? g.Departure : null,
                Balance = db.FolioEntries.Where(e => e.FolioId == f.Id).Sum(e => e.Debit - e.Credit),
                CurrencyCode = f.CurrencyCode, CreatedAtUtc = f.CreatedAtUtc,
            };
        if (request.Status is { } s) rows = rows.Where(x => x.Status == s.Map<D.FolioStatus>());
        if (request.WithBalance == true) rows = rows.Where(x => x.Balance != 0m);
        if (request.ReservationId is { } rid) rows = rows.Where(x => x.ReservationId == rid);
        if (request.GroupId is { } gid) rows = rows.Where(x => x.GroupId == gid);
        if (request.Term is { } term)
        {
            var lower = term.ToLower();
            rows = rows.Where(x => x.Number.ToLower().Contains(lower) || (x.ConfirmationNumber != null && x.ConfirmationNumber.ToLower().Contains(lower))
                                   || (x.GuestName != null && x.GuestName.ToLower().Contains(lower)) || (x.RoomNumber != null && x.RoomNumber.ToLower() == lower)
                                   || (x.GroupCode != null && x.GroupCode.ToLower().Contains(lower)));
        }
        var page = await GetFoliosQuery.Sorts.Apply(rows, request).ToPagedResultAsync(request, cancellationToken);
        return page.Map(x => new FolioListItem(x.Id, x.Number, x.Kind.Map<FolioKind>(), x.Status.Map<FolioStatus>(), x.ReservationId, x.ConfirmationNumber,
            x.GroupId, x.GroupCode, x.GuestName, x.RoomNumber, x.Arrival, x.Departure, x.Balance, x.CurrencyCode, x.CreatedAtUtc));
    }
}

// ---------- Detail ----------

public sealed record GetFolioQuery(Guid Id) : IRequest<FolioDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRead;
}

internal sealed class GetFolioQueryHandler(IPmsDbContext db, ICurrentUser user, IBusinessDateProvider businessDates, FolioService folios)
    : IRequestHandler<GetFolioQuery, FolioDetail>
{
    public async Task<FolioDetail> Handle(GetFolioQuery request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var f = await db.Folios.AsNoTracking().Include(x => x.Windows).SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Folio", request.Id);
        var sums = await db.FolioEntries.Where(e => e.FolioId == f.Id).GroupBy(e => e.WindowId)
            .Select(g => new { g.Key, Debits = g.Sum(e => e.Debit), Credits = g.Sum(e => e.Credit) }).ToDictionaryAsync(x => x.Key, cancellationToken);
        var r = f.ReservationId is { } rid ? await db.Reservations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == rid, cancellationToken) : null;
        var rr = f.ReservationRoomId is { } rrid ? await db.ReservationRooms.AsNoTracking().SingleOrDefaultAsync(x => x.Id == rrid, cancellationToken) : null;
        var group = (f.GroupId ?? r?.GroupId) is { } gid ? await db.Groups.AsNoTracking().SingleOrDefaultAsync(x => x.Id == gid, cancellationToken) : null;
        var stay = await new InvoiceParties(db).StayAsync(f, cancellationToken);
        var company = r?.CompanyId is { } cid ? await db.CompanyProfiles.Where(c => c.Id == cid).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken) : null;
        var roomType = rr is null ? null : await db.RoomTypes.Where(t => t.Id == rr.RoomTypeId).Select(t => t.Code).FirstOrDefaultAsync(cancellationToken);

        var guestIds = f.Windows.Where(w => w.PayeeGuestId != null).Select(w => w.PayeeGuestId!.Value).ToList();
        var companyIds = f.Windows.Where(w => w.PayeeCompanyId != null).Select(w => w.PayeeCompanyId!.Value).ToList();
        var guestNames = await db.Guests.Where(g => guestIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.FirstName + " " + g.LastName, cancellationToken);
        var companyNames = await db.CompanyProfiles.Where(c => companyIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        var windowIds = f.Windows.Select(w => w.Id).ToList();
        var entryIds = await db.FolioEntries.Where(e => windowIds.Contains(e.WindowId)).Select(e => new { e.Id, e.WindowId }).ToListAsync(cancellationToken);
        var invoiced = await folios.InvoicedAsync(entryIds.Select(e => e.Id).ToList(), cancellationToken);
        var settled = await new InvoiceSelection(db, folios).ForWindowsChargeCountAsync(windowIds, cancellationToken);

        var windows = f.Windows.OrderBy(w => w.Number).Select(w =>
        {
            var s = sums.GetValueOrDefault(w.Id);
            var payeeId = w.PayeeGuestId ?? w.PayeeCompanyId!.Value;
            var payee = w.PayeeType == D.PayeeType.Guest ? guestNames.GetValueOrDefault(payeeId, "?") : companyNames.GetValueOrDefault(payeeId, "?");
            return new FolioWindowDto(w.Id, w.Number, w.PayeeType.Map<PayeeType>(), payeeId, payee, w.Status.Map<FolioStatus>(), s?.Debits ?? 0m,
                s?.Credits ?? 0m, (s?.Debits ?? 0m) - (s?.Credits ?? 0m), settled.GetValueOrDefault(w.Id));
        }).ToList();

        return new FolioDetail(f.Id, f.Number, f.Kind.Map<FolioKind>(), f.Status.Map<FolioStatus>(), f.CurrencyCode, f.ReservationId, f.ReservationRoomId,
            r?.ConfirmationNumber, r?.Status.ToString(), group?.Id, group?.Code, stay?.GuestName, company, stay?.RoomNumber, roomType,
            stay?.Arrival, stay?.Departure, windows.Sum(w => w.Balance), await businessDates.GetBusinessDateAsync(propertyId, cancellationToken), windows);
    }
}

internal static class InvoiceSelectionExtensions
{
    /// <summary>Number of charge lines per window that the next invoice would carry.</summary>
    public static async Task<Dictionary<Guid, int>> ForWindowsChargeCountAsync(this InvoiceSelection selection, IEnumerable<Guid> windowIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, int>();
        foreach (var id in windowIds) result[id] = (await selection.ForWindowAsync(id, ct)).Charges.Count;
        return result;
    }
}

// ---------- Entries (ledger with running balance) ----------

public sealed record GetFolioEntriesQuery(Guid FolioId, int? WindowNumber) : IRequest<IReadOnlyList<FolioEntryDto>>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRead;
}

internal sealed class GetFolioEntriesQueryHandler(IPmsDbContext db, ICurrentUser user, IBusinessDateProvider businessDates)
    : IRequestHandler<GetFolioEntriesQuery, IReadOnlyList<FolioEntryDto>>
{
    public async Task<IReadOnlyList<FolioEntryDto>> Handle(GetFolioEntriesQuery request, CancellationToken cancellationToken)
    {
        var propertyId = user.RequireProperty();
        var folio = await db.Folios.AsNoTracking().Include(f => f.Windows).SingleOrDefaultAsync(f => f.Id == request.FolioId, cancellationToken)
                    ?? throw new NotFoundException("Folio", request.FolioId);
        var windows = request.WindowNumber is { } n ? [folio.Window(n)] : folio.Windows.ToList();
        var windowIds = windows.Select(w => w.Id).ToList();
        var entries = await db.FolioEntries.AsNoTracking().Where(e => windowIds.Contains(e.WindowId)).OrderBy(e => e.Sequence).ToListAsync(cancellationToken);
        var ids = entries.Select(e => e.Id).ToList();

        // Corrections pointing at these entries can live in other windows or folios (transfers), so look them up by id.
        var related = await db.FolioEntries.AsNoTracking()
            .Where(e => (e.VoidOfEntryId != null && ids.Contains(e.VoidOfEntryId.Value)) || (e.TransferOfEntryId != null && ids.Contains(e.TransferOfEntryId.Value))
                        || (e.RefundOfEntryId != null && ids.Contains(e.RefundOfEntryId.Value)))
            .ToListAsync(cancellationToken);
        var relatedIds = related.Select(r => r.Id).ToList();
        var refundVoids = await db.FolioEntries.AsNoTracking().Where(e => e.VoidOfEntryId != null && relatedIds.Contains(e.VoidOfEntryId.Value)).ToListAsync(cancellationToken);
        var invoiceNumbers = await (
            from l in db.InvoiceLines
            join i in db.Invoices on l.InvoiceId equals i.Id
            where ids.Contains(l.FolioEntryId) && i.Type == D.InvoiceType.Invoice && !db.Invoices.Any(cn => cn.CreditedInvoiceId == i.Id)
            select new { l.FolioEntryId, i.Number }).ToListAsync(cancellationToken);
        var invoiced = invoiceNumbers.GroupBy(x => x.FolioEntryId).ToDictionary(g => g.Key, g => g.First().Number);
        var userIds = entries.Where(e => e.PostedBy != null).Select(e => e.PostedBy!.Value).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UserName, cancellationToken);
        var businessDate = await businessDates.GetBusinessDateAsync(propertyId, cancellationToken);
        var openWindows = windows.Where(w => w.IsOpen).Select(w => w.Id).ToHashSet();

        var result = new List<FolioEntryDto>();
        foreach (var w in windows.OrderBy(w => w.Number))
        {
            var running = 0m;
            foreach (var e in entries.Where(x => x.WindowId == w.Id))
            {
                running += e.Net;
                var voided = related.Any(r => r.Kind == D.EntryKind.Void && r.VoidOfEntryId == e.Id);
                var transferred = related.Any(r => r.Kind == D.EntryKind.Transfer && r.TransferOfEntryId == e.Id && r.WindowId == e.WindowId);
                var inv = invoiced.GetValueOrDefault(e.Id);
                var open = openWindows.Contains(e.WindowId);
                var refundable = e.Kind == D.EntryKind.Payment ? D.LedgerRules.Refundable(e, related.Concat(refundVoids)) : 0m;
                var incoming = e.Kind == D.EntryKind.Transfer && e.TransferOfEntryId is not null && e.ParentEntryId is null && e.Amount > 0m;
                var clean = !voided && !transferred && inv is null;
                result.Add(new FolioEntryDto(e.Id, e.WindowNumber, e.BusinessDate, e.ServiceDate, e.PostedAtUtc,
                    e.PostedBy is { } u ? users.GetValueOrDefault(u) : e.ActorType.ToString(), e.TransactionCodeId, e.Code, e.Description,
                    e.Category.Map<TransactionCategory>(), e.Kind.Map<EntryKind>(), e.Debit, e.Credit, e.Quantity, e.UnitPrice, e.Reference, e.SourceSystem,
                    e.Reason, e.ParentEntryId, e.TaxCode, e.VoidOfEntryId, e.AdjustmentOfEntryId, e.TransferOfEntryId, e.RefundOfEntryId, e.TransferId,
                    e.PaymentMethod?.Map<PaymentMethod>(), e.CardBrand, e.CardLast4, voided, transferred, inv, refundable, running,
                    CanVoid: open && clean && e.BusinessDate == businessDate && e.Kind is D.EntryKind.Charge or D.EntryKind.Payment or D.EntryKind.Allowance
                             or D.EntryKind.Refund && !(e.Kind == D.EntryKind.Payment && related.Any(r => r.RefundOfEntryId == e.Id))
                             && !(e.Kind == D.EntryKind.Refund && e.PaymentMethod is D.PaymentMethod.Card or D.PaymentMethod.OtaVirtualCard),
                    CanAdjust: open && clean && e.Kind == D.EntryKind.Charge,
                    CanTransfer: open && clean && (e.Kind is D.EntryKind.Charge or D.EntryKind.Allowance || incoming),
                    CanRefund: open && refundable > 0m));
            }
        }
        return result;
    }
}

public sealed record GetFolioPrintQuery(Guid FolioId, int WindowNumber) : IRequest<PdfFile>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRead;
}

internal sealed class GetFolioPrintQueryHandler(ISender sender, IBillingPdfRenderer renderer) : IRequestHandler<GetFolioPrintQuery, PdfFile>
{
    public async Task<PdfFile> Handle(GetFolioPrintQuery request, CancellationToken cancellationToken)
    {
        var folio = await sender.Send(new GetFolioQuery(request.FolioId), cancellationToken);
        var entries = await sender.Send(new GetFolioEntriesQuery(request.FolioId, request.WindowNumber), cancellationToken);
        return new PdfFile(renderer.RenderFolio(folio, request.WindowNumber, entries), $"{folio.Number}-W{request.WindowNumber}.pdf");
    }
}
