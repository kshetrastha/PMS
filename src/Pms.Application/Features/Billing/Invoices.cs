using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using D = Pms.Domain.Billing;

namespace Pms.Application.Features.Billing;

/// <summary>Which entries of a window go on its next invoice (Phase 5 plan, section 4).</summary>
internal sealed class InvoiceSelection(IPmsDbContext db, FolioService folios)
{
    public sealed record Result(List<D.FolioEntry> Charges, List<D.FolioEntry> Settlements, decimal Balance);

    /// <summary>
    /// The window's entries not on a live invoice, minus pairs that cancel each other out before invoicing (a charge and its void, a line and
    /// the transfer that moved it away). Charges are charge, tax, allowance and adjustment lines; settlements are payments, refunds, deposits
    /// and balance transfers.
    /// </summary>
    public async Task<Result> ForWindowAsync(Guid windowId, CancellationToken ct)
    {
        var all = await db.FolioEntries.AsNoTracking().Where(e => e.WindowId == windowId).OrderBy(e => e.Sequence).ToListAsync(ct);
        var invoiced = await folios.InvoicedAsync(all.Select(e => e.Id).ToList(), ct);
        var open = all.Where(e => !invoiced.Contains(e.Id)).ToList();
        var ids = open.Select(e => e.Id).ToHashSet();
        var cancelled = new HashSet<Guid>();
        foreach (var e in open)
        {
            var target = e.Kind == D.EntryKind.Void ? e.VoidOfEntryId
                : e.Kind == D.EntryKind.Transfer && e.TransferOfEntryId is { } t && e.Amount < 0m ? t : null;
            if (target is { } o && ids.Contains(o)) { cancelled.Add(o); cancelled.Add(e.Id); }
        }
        var remaining = open.Where(e => !cancelled.Contains(e.Id)).ToList();
        bool IsSettlement(D.FolioEntry e) => e.Category is D.TransactionCategory.Payment or D.TransactionCategory.Refund or D.TransactionCategory.Deposit
                                             || (e.Kind == D.EntryKind.Transfer && e.TransferOfEntryId is null);
        return new Result(remaining.Where(e => !IsSettlement(e)).ToList(), remaining.Where(IsSettlement).ToList(), all.Sum(e => e.Net));
    }
}

internal sealed class InvoiceParties(IPmsDbContext db)
{
    public async Task<D.PartySnapshot> SellerAsync(Guid propertyId, CancellationToken ct)
    {
        var p = await db.Properties.AsNoTracking().SingleAsync(x => x.Id == propertyId, ct);
        return new D.PartySnapshot(p.LegalName ?? p.Name, Address(p.AddressLine1, p.AddressLine2, p.Postcode, p.City, p.State, p.CountryCode),
            p.CompanyRegistrationNo, p.SstRegistrationNo, p.TourismTaxRegistrationNo, p.Email);
    }

    public async Task<D.PartySnapshot> PayeeAsync(D.FolioWindow w, CancellationToken ct)
    {
        if (w.PayeeType == D.PayeeType.Company)
        {
            var c = await db.CompanyProfiles.AsNoTracking().SingleAsync(x => x.Id == w.PayeeCompanyId, ct);
            return new D.PartySnapshot(c.Name, Address(c.AddressLine1, c.AddressLine2, c.Postcode, c.City, c.State, c.CountryCode), c.RegistrationNo,
                c.SstRegistrationNo, null, c.ContactEmail);
        }
        var g = await db.Guests.AsNoTracking().SingleAsync(x => x.Id == w.PayeeGuestId, ct);
        return new D.PartySnapshot(g.FullName, Address(g.AddressLine1, g.AddressLine2, g.Postcode, g.City, g.State, g.CountryCode), null, null, null, g.Email);
    }

    public async Task<D.StayInfo?> StayAsync(D.Folio folio, CancellationToken ct)
    {
        if (folio.Kind == D.FolioKind.GroupMaster && folio.GroupId is { } gid)
        {
            var g = await db.Groups.AsNoTracking().SingleAsync(x => x.Id == gid, ct);
            return new D.StayInfo(null, g.Code, g.Name, null, g.Arrival, g.Departure);
        }
        if (folio.ReservationId is not { } rid) return null;
        var r = await db.Reservations.AsNoTracking().SingleAsync(x => x.Id == rid, ct);
        var room = folio.ReservationRoomId is { } rrid ? await db.ReservationRooms.AsNoTracking().SingleOrDefaultAsync(x => x.Id == rrid, ct) : null;
        var guestId = room is null ? r.BookerGuestId
            : await db.ReservationRoomGuests.Where(x => x.ReservationRoomId == room.Id && x.IsPrimary).Select(x => (Guid?)x.GuestId).FirstOrDefaultAsync(ct) ?? r.BookerGuestId;
        var guest = await db.Guests.AsNoTracking().Where(x => x.Id == guestId).Select(x => x.FirstName + " " + x.LastName).FirstOrDefaultAsync(ct);
        var number = room?.AssignedRoomId is { } a ? await db.Rooms.AsNoTracking().Where(x => x.Id == a).Select(x => x.RoomNumber).FirstOrDefaultAsync(ct) : null;
        return new D.StayInfo(r.Id, r.ConfirmationNumber, guest, number, r.Arrival, r.Departure);
    }

    private static string? Address(params string?[] parts)
    {
        var list = parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).ToList();
        return list.Count == 0 ? null : string.Join(", ", list);
    }
}

// ---------- Preview / issue ----------

public sealed record PreviewInvoiceQuery(Guid FolioId, int WindowNumber) : IRequest<InvoicePreview>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRead;
}

internal sealed class PreviewInvoiceQueryHandler(IPmsDbContext db, FolioService folios, InvoiceSelection selection, InvoiceParties parties, ICurrentUser user)
    : IRequestHandler<PreviewInvoiceQuery, InvoicePreview>
{
    public async Task<InvoicePreview> Handle(PreviewInvoiceQuery request, CancellationToken cancellationToken)
    {
        var folio = await db.Folios.AsNoTracking().Include(f => f.Windows).SingleOrDefaultAsync(f => f.Id == request.FolioId, cancellationToken)
                    ?? throw new NotFoundException("Folio", request.FolioId);
        var w = folio.Window(request.WindowNumber);
        var sel = await selection.ForWindowAsync(w.Id, cancellationToken);
        var payee = await parties.PayeeAsync(w, cancellationToken);
        if (sel.Charges.Count == 0) return new InvoicePreview(payee.Name, [], [], 0m, 0m, 0m, 0m, sel.Balance);
        var ctx = await folios.ContextAsync(cancellationToken);
        var inv = D.Invoice.Issue("PREVIEW", 0, folio, w, sel.Charges, sel.Settlements, sel.Balance,
            await parties.SellerAsync(user.RequireProperty(), cancellationToken), payee, null, ctx);
        return new InvoicePreview(payee.Name, inv.Lines.OrderBy(l => l.LineNumber).Select(InvoiceMapping.Line).ToList(),
            inv.TaxLines.Select(t => new InvoiceTaxLineDto(t.TaxCode, t.Name, t.Amount)).ToList(), inv.Subtotal, inv.TaxTotal, inv.Total, inv.Settled, inv.BalanceDue);
    }
}

public sealed record IssueInvoiceCommand(Guid FolioId, int WindowNumber) : IRequest<IssueInvoiceResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.InvoicesIssue;
}

internal sealed class IssueInvoiceCommandHandler(IPmsDbContext db, FolioService folios, InvoiceSelection selection, InvoiceParties parties,
    IDocumentNumbers numbers, ITransactionRunner tx) : IRequestHandler<IssueInvoiceCommand, IssueInvoiceResponse>
{
    public Task<IssueInvoiceResponse> Handle(IssueInvoiceCommand request, CancellationToken cancellationToken) =>
        tx.RunAsync(async ct =>
        {
            var folio = await folios.LoadFolioAsync(request.FolioId, ct);
            var w = folio.Window(request.WindowNumber);
            await folios.Locks.LockWindowsAsync([w.Id], ct);
            var sel = await selection.ForWindowAsync(w.Id, ct);
            if (sel.Charges.Count == 0) throw new DomainException("There is nothing new to invoice in this window.", BillingErrorCodes.NothingToInvoice);
            var ctx = await folios.ContextAsync(ct);
            var code = await db.Properties.Where(p => p.Id == ctx.PropertyId).Select(p => p.Code).SingleAsync(ct);
            var number = await numbers.NextAsync(ctx.PropertyId, D.DocumentSequence.Invoice, ctx.BusinessDate.Year, ct);
            var invoice = D.Invoice.Issue(code, number, folio, w, sel.Charges, sel.Settlements, sel.Balance,
                await parties.SellerAsync(ctx.PropertyId, ct), await parties.PayeeAsync(w, ct), await parties.StayAsync(folio, ct), ctx);
            db.Invoices.Add(invoice);
            await db.SaveChangesAsync(ct);
            return new IssueInvoiceResponse(invoice.Id, invoice.Number);
        }, cancellationToken);
}

public sealed record IssueCreditNoteCommand(Guid InvoiceId, string Reason) : IRequest<IssueInvoiceResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.InvoicesCredit;
}

internal sealed class IssueCreditNoteCommandValidator : AbstractValidator<IssueCreditNoteCommand>
{
    public IssueCreditNoteCommandValidator() => RuleFor(x => x.Reason).Reason();
}

internal sealed class IssueCreditNoteCommandHandler(IPmsDbContext db, FolioService folios, IDocumentNumbers numbers, ITransactionRunner tx,
    IPermissionService permissions) : IRequestHandler<IssueCreditNoteCommand, IssueInvoiceResponse>
{
    public async Task<IssueInvoiceResponse> Handle(IssueCreditNoteCommand request, CancellationToken cancellationToken)
    {
        if (!await permissions.HasPermissionAsync(Permissions.Billing.InvoicesIssue, cancellationToken))
            throw new ForbiddenAccessException(Permissions.Billing.InvoicesIssue);
        return await tx.RunAsync(async ct =>
        {
            var original = await db.Invoices.AsNoTracking().Include(i => i.Lines).Include(i => i.TaxLines).SingleOrDefaultAsync(i => i.Id == request.InvoiceId, ct)
                           ?? throw new NotFoundException("Invoice", request.InvoiceId);
            var folio = await folios.LoadFolioAsync(original.FolioId, ct);
            var w = folio.Windows.Single(x => x.Id == original.WindowId);
            await folios.Locks.LockWindowsAsync([w.Id], ct);
            if (await db.Invoices.AnyAsync(i => i.CreditedInvoiceId == original.Id, ct))
                throw new DomainException($"Invoice {original.Number} has already been credited.");
            var ctx = await folios.ContextAsync(ct);
            var code = await db.Properties.Where(p => p.Id == ctx.PropertyId).Select(p => p.Code).SingleAsync(ct);
            var number = await numbers.NextAsync(ctx.PropertyId, D.DocumentSequence.CreditNote, ctx.BusinessDate.Year, ct);
            var cn = D.Invoice.CreditNoteFor(original, code, number, folio, w, request.Reason, ctx);
            db.Invoices.Add(cn);
            await db.SaveChangesAsync(ct);
            return new IssueInvoiceResponse(cn.Id, cn.Number);
        }, cancellationToken);
    }
}

// ---------- Read ----------

internal static class InvoiceMapping
{
    public static InvoiceLineDto Line(D.InvoiceLine l) =>
        new(l.LineNumber, l.Date, l.Code, l.Description, l.Quantity, l.UnitPrice, l.Amount, l.Kind.Map<InvoiceLineKind>(), l.TaxCode);
}

public sealed record GetInvoicesQuery : PagedQuery, IRequest<PagedResponse<InvoiceListItem>>, IRequirePermission
{
    public InvoiceType? Type { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public Guid? FolioId { get; init; }
    public Guid? ReservationId { get; init; }
    public string RequiredPermission => Permissions.Billing.FolioRead;

    public static readonly SortMap<D.Invoice> Sorts = new("issued",
        SortMap<D.Invoice>.Key("issued", i => i.PostedAtUtc),
        SortMap<D.Invoice>.Key("number", i => i.Number),
        SortMap<D.Invoice>.Key("payee", i => i.PayeeName).Then(i => i.Number),
        SortMap<D.Invoice>.Key("total", i => i.Total).Then(i => i.Number));
}

internal sealed class GetInvoicesQueryHandler(IPmsDbContext db, ICurrentUser user) : IRequestHandler<GetInvoicesQuery, PagedResponse<InvoiceListItem>>
{
    public async Task<PagedResponse<InvoiceListItem>> Handle(GetInvoicesQuery request, CancellationToken cancellationToken)
    {
        user.RequireProperty();
        var q = db.Invoices.AsNoTracking();
        if (request.Type is { } t) q = q.Where(i => i.Type == t.Map<D.InvoiceType>());
        if (request.From is { } f) q = q.Where(i => i.IssueDate >= f);
        if (request.To is { } to) q = q.Where(i => i.IssueDate <= to);
        if (request.FolioId is { } fid) q = q.Where(i => i.FolioId == fid);
        if (request.ReservationId is { } rid) q = q.Where(i => i.ReservationId == rid);
        if (request.Term is { } term)
        {
            var lower = term.ToLower();
            q = q.Where(i => i.Number.ToLower().Contains(lower) || i.PayeeName.ToLower().Contains(lower) || i.FolioNumber.ToLower().Contains(lower)
                             || (i.ConfirmationNumber != null && i.ConfirmationNumber.ToLower().Contains(lower)));
        }
        if (string.IsNullOrWhiteSpace(request.SortDir) && string.IsNullOrWhiteSpace(request.SortBy)) request = request with { SortDir = "desc" };
        var page = await GetInvoicesQuery.Sorts.Apply(q, request)
            .Select(i => new InvoiceListItem(i.Id, i.Number, i.Type == D.InvoiceType.CreditNote ? InvoiceType.CreditNote : InvoiceType.Invoice, i.IssueDate, i.PayeeName, i.FolioNumber, i.WindowNumber,
                i.ConfirmationNumber, i.Total, i.TaxTotal, i.BalanceDue, i.CurrencyCode,
                db.Invoices.Any(cn => cn.CreditedInvoiceId == i.Id),
                db.Invoices.Where(cn => cn.CreditedInvoiceId == i.Id).Select(cn => cn.Number).FirstOrDefault()))
            .ToPagedResultAsync(request, cancellationToken);
        return page;
    }
}

public sealed record GetInvoiceQuery(Guid Id) : IRequest<InvoiceDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRead;
}

internal sealed class GetInvoiceQueryHandler(IPmsDbContext db) : IRequestHandler<GetInvoiceQuery, InvoiceDetail>
{
    public async Task<InvoiceDetail> Handle(GetInvoiceQuery request, CancellationToken cancellationToken)
    {
        var i = await db.Invoices.AsNoTracking().Include(x => x.Lines).Include(x => x.TaxLines).SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Invoice", request.Id);
        var credited = i.CreditedInvoiceId is { } cid ? await db.Invoices.Where(x => x.Id == cid).Select(x => x.Number).FirstOrDefaultAsync(cancellationToken) : null;
        var cn = await db.Invoices.Where(x => x.CreditedInvoiceId == i.Id).Select(x => new { x.Id, x.Number }).FirstOrDefaultAsync(cancellationToken);
        var by = i.IssuedBy is { } u ? await db.Users.Where(x => x.Id == u).Select(x => x.UserName).FirstOrDefaultAsync(cancellationToken) : null;
        return new InvoiceDetail(i.Id, i.Number, i.Type.Map<InvoiceType>(), i.IssueDate, i.PostedAtUtc, by, i.CurrencyCode, i.FolioId, i.FolioNumber,
            i.WindowNumber, i.ReservationId, i.ConfirmationNumber, i.GuestName, i.RoomNumber, i.Arrival, i.Departure,
            i.PayeeType.Map<PayeeType>(), i.PayeeName, i.PayeeAddress, i.PayeeRegistrationNo, i.PayeeSstRegistrationNo,
            i.SellerName, i.SellerAddress, i.SellerRegistrationNo, i.SellerSstRegistrationNo, i.SellerTourismTaxRegistrationNo,
            i.Subtotal, i.TaxTotal, i.Total, i.Settled, i.BalanceDue, i.CreditedInvoiceId, credited, cn?.Id, cn?.Number, i.Reason,
            i.Lines.OrderBy(l => l.LineNumber).Select(InvoiceMapping.Line).ToList(),
            i.TaxLines.OrderBy(t => t.TaxCode, StringComparer.Ordinal).Select(t => new InvoiceTaxLineDto(t.TaxCode, t.Name, t.Amount)).ToList());
    }
}

public sealed record PdfFile(byte[] Content, string FileName);

public sealed record GetInvoicePdfQuery(Guid Id) : IRequest<PdfFile>, IRequirePermission
{
    public string RequiredPermission => Permissions.Billing.FolioRead;
}

internal sealed class GetInvoicePdfQueryHandler(ISender sender, IBillingPdfRenderer renderer) : IRequestHandler<GetInvoicePdfQuery, PdfFile>
{
    public async Task<PdfFile> Handle(GetInvoicePdfQuery request, CancellationToken cancellationToken)
    {
        var invoice = await sender.Send(new GetInvoiceQuery(request.Id), cancellationToken);
        return new PdfFile(renderer.RenderInvoice(invoice), $"{invoice.Number}.pdf");
    }
}
