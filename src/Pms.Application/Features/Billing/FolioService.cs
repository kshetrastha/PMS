using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Domain.Common;
using Pms.Domain.Taxes;
using D = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Billing;

/// <summary>
/// The posting engine shared by every billing command, the nightly room-charge run and the reservation hooks. It only adds to the change
/// tracker; callers run it inside <see cref="Reservations.ITransactionRunner"/> and save.
/// </summary>
public sealed class FolioService(
    IPmsDbContext db, ICurrentUser user, IDateTimeProvider clock, IBusinessDateProvider businessDates, TransactionCodeCatalog codes,
    IFolioLock locks, IDocumentNumbers numbers)
{
    private List<TaxDefinition>? _taxes;

    public TransactionCodeCatalog Codes => codes;
    public IFolioLock Locks => locks;

    public async Task<D.PostingContext> ContextAsync(CancellationToken ct)
    {
        var propertyId = user.RequireProperty();
        return new D.PostingContext(propertyId, await businessDates.GetBusinessDateAsync(propertyId, ct), clock.UtcNow, user.ActorId, user.ActorType);
    }

    public async Task<IReadOnlyList<TaxDefinition>> TaxesAsync(CancellationToken ct) =>
        _taxes ??= await db.TaxDefinitions.Where(t => t.IsActive).ToListAsync(ct);

    // ---------------------------------------------------------------- Folios

    public async Task<D.Folio> LoadFolioAsync(Guid id, CancellationToken ct) =>
        await db.Folios.Include(f => f.Windows).SingleOrDefaultAsync(f => f.Id == id, ct) ?? throw new NotFoundException("Folio", id);

    /// <summary>
    /// Opens a folio for every active room of the reservation that has none (or only <paramref name="onlyRoomId"/>), with the default payees
    /// and routing (approved default 6). Returns the reservation's folios, new and existing.
    /// </summary>
    public async Task<List<D.Folio>> OpenReservationFoliosAsync(R.Reservation res, Guid? onlyRoomId, CancellationToken ct)
    {
        var folios = await db.Folios.Include(f => f.Windows).Where(f => f.ReservationId == res.Id).ToListAsync(ct);
        folios.AddRange(db.Folios.Local.Where(f => f.ReservationId == res.Id && !folios.Contains(f)));
        var rooms = res.Rooms.Where(r => !r.IsCancelled || res.Status is R.ReservationStatus.Cancelled or R.ReservationStatus.NoShow)
            .Where(r => onlyRoomId is null || r.Id == onlyRoomId).OrderBy(r => r.LineNumber).ToList();
        if (onlyRoomId is { } only && rooms.Count == 0) throw new NotFoundException("Reservation room", only);

        var companyPays = res.CompanyId is not null && res.Guarantee is R.GuaranteeType.Company or R.GuaranteeType.TravelAgent;
        foreach (var room in rooms.Where(r => folios.All(f => f.ReservationRoomId != r.Id)))
        {
            var guestId = room.Guests.FirstOrDefault(g => g.IsPrimary)?.GuestId ?? res.BookerGuestId;
            var number = await NextFolioNumberAsync(res.PropertyId, ct);
            var folio = companyPays
                ? D.Folio.ForReservationRoom(res.PropertyId, number, res.CurrencyCode, res.Id, room.Id, D.PayeeType.Company, res.CompanyId!.Value)
                : D.Folio.ForReservationRoom(res.PropertyId, number, res.CurrencyCode, res.Id, room.Id, D.PayeeType.Guest, guestId);
            db.Folios.Add(folio);
            if (companyPays)
            {
                folio.AddWindow(D.PayeeType.Guest, guestId);
                db.RoutingRules.Add(new D.RoutingRule(res.PropertyId, res.Id, room.Id, null, "Incidentals to the guest",
                    [D.TransactionCategory.FoodAndBeverage, D.TransactionCategory.Minibar, D.TransactionCategory.Merchandise, D.TransactionCategory.Misc],
                    [], null, null, folio.Id, 2));
            }
            folios.Add(folio);
        }

        if (res.GroupId is { } groupId) await EnsureGroupRoutingAsync(groupId, ct);
        return folios;
    }

    /// <summary>For a group with master billing: its master folio and the rule sending room, tax and service charge there.</summary>
    public async Task<D.Folio?> EnsureGroupRoutingAsync(Guid groupId, CancellationToken ct)
    {
        var group = await db.Groups.SingleOrDefaultAsync(g => g.Id == groupId, ct) ?? throw new NotFoundException("Group", groupId);
        if (!group.MasterBilling) return null;
        var master = await GroupMasterFolioAsync(group, ct);
        if (!await db.RoutingRules.AnyAsync(r => r.GroupId == groupId && r.ReservationId == null && r.IsActive, ct)
            && !db.RoutingRules.Local.Any(r => r.GroupId == groupId && r.ReservationId == null))
        {
            db.RoutingRules.Add(new D.RoutingRule(group.PropertyId, null, null, groupId, "Room and taxes to the group master",
                [D.TransactionCategory.Room, D.TransactionCategory.Tax, D.TransactionCategory.ServiceCharge], [], null, null, master.Id, 1));
        }
        return master;
    }

    public async Task<D.Folio> GroupMasterFolioAsync(R.Group group, CancellationToken ct)
    {
        var master = await db.Folios.Include(f => f.Windows).SingleOrDefaultAsync(f => f.GroupId == group.Id && f.Kind == D.FolioKind.GroupMaster, ct)
                     ?? db.Folios.Local.SingleOrDefault(f => f.GroupId == group.Id && f.Kind == D.FolioKind.GroupMaster);
        if (master is not null) return master;

        D.PayeeType type;
        Guid payee;
        if (group.CompanyId is { } company) (type, payee) = (D.PayeeType.Company, company);
        else
        {
            var booker = await db.Reservations.Where(r => r.GroupId == group.Id).OrderBy(r => r.CreatedAtUtc).Select(r => (Guid?)r.BookerGuestId)
                .FirstOrDefaultAsync(ct) ?? throw new DomainException("Add a company to the group, or book a room in it, before opening its master folio.");
            (type, payee) = (D.PayeeType.Guest, booker);
        }
        var currency = await db.Properties.Where(p => p.Id == group.PropertyId).Select(p => p.CurrencyCode).SingleAsync(ct);
        master = D.Folio.ForGroup(group.PropertyId, await NextFolioNumberAsync(group.PropertyId, ct), currency, group.Id, type, payee);
        db.Folios.Add(master);
        return master;
    }

    public async Task<D.Folio> RoomFolioAsync(R.Reservation res, R.ReservationRoom room, CancellationToken ct) =>
        (await OpenReservationFoliosAsync(res, room.Id, ct)).Single(f => f.ReservationRoomId == room.Id);

    private async Task<string> NextFolioNumberAsync(Guid propertyId, CancellationToken ct)
    {
        var code = await db.Properties.Where(p => p.Id == propertyId).Select(p => p.Code).SingleAsync(ct);
        var n = await numbers.NextAsync(propertyId, D.DocumentSequence.Folio, 0, ct);
        return $"{code}-F{n:000000}";
    }

    // ---------------------------------------------------------------- Routing

    /// <summary>
    /// Where a charge on <paramref name="code"/> for <paramref name="folio"/> goes: the most specific matching routing rule's target, or
    /// window 1 of the folio itself. A closed target falls back to the folio's own window 1.
    /// </summary>
    public async Task<(D.Folio Folio, D.FolioWindow Window)> ResolveTargetAsync(D.Folio folio, D.TransactionCode code, DateOnly serviceDate, CancellationToken ct)
    {
        if (folio.Kind == D.FolioKind.Reservation && folio.ReservationId is { } resId)
        {
            var groupId = await db.Reservations.Where(r => r.Id == resId).Select(r => r.GroupId).SingleOrDefaultAsync(ct);
            var rules = await db.RoutingRules.Where(r => r.IsActive && (r.ReservationId == resId || (groupId != null && r.GroupId == groupId && r.ReservationId == null)))
                .ToListAsync(ct);
            rules.AddRange(db.RoutingRules.Local.Where(r => r.IsActive && !rules.Contains(r)
                && (r.ReservationId == resId || (groupId != null && r.GroupId == groupId && r.ReservationId == null))));
            var rule = rules.Where(r => r.Matches(code, serviceDate, resId, folio.ReservationRoomId, groupId))
                .OrderByDescending(r => r.Specificity).ThenBy(r => r.CreatedAtUtc).FirstOrDefault();
            if (rule is not null)
            {
                var target = rule.TargetFolioId == folio.Id ? folio
                    : db.Folios.Local.FirstOrDefault(f => f.Id == rule.TargetFolioId) ?? await LoadFolioAsync(rule.TargetFolioId, ct);
                var first = target.Window(1);
                var window = target.Status == D.FolioStatus.Open
                    ? target.EnsureWindow(rule.TargetWindow, first.PayeeType, first.PayeeGuestId ?? first.PayeeCompanyId!.Value)
                    : null;
                if (window is { IsOpen: true }) return (target, window);
            }
        }
        return (folio, folio.Window(1));
    }

    // ---------------------------------------------------------------- Charges

    /// <summary>
    /// Posts a charge with its tax lines. Without an explicit window the routing rules choose the target. The window is locked before posting.
    /// Returns the charge first, then its children.
    /// </summary>
    public async Task<List<D.FolioEntry>> PostChargeAsync(D.Folio folio, D.FolioWindow? window, D.TransactionCode code, decimal quantity,
        decimal unitPrice, string? description, string? reference, string? sourceSystem, DateOnly? serviceDate, string? postingKey,
        D.EntryKind kind, D.PostingContext ctx, CancellationToken ct)
    {
        if (!code.IsCharge) throw new DomainException($"{code.Code} is not a charge code.");
        var date = serviceDate ?? ctx.BusinessDate;
        var (target, w) = window is null ? await ResolveTargetAsync(folio, code, date, ct) : (folio, window);
        await locks.LockWindowsAsync([w.Id], ct);
        w.EnsureOpen();

        var amount = D.FolioEntry.Round(quantity * unitPrice);
        var taxes = D.ChargeTaxCalculator.Calculate(amount, code.TaxCategory, code.PriceIncludesTax, await TaxesAsync(ct), date,
            await NationalityAsync(folio, ct));
        var parent = D.FolioEntry.Create(new D.EntrySpec
        {
            Folio = target, Window = w, Code = code, Kind = kind, Amount = taxes.Net, Quantity = quantity, UnitPrice = unitPrice,
            ServiceDate = date, Description = description, Reference = reference, SourceSystem = sourceSystem, PostingKey = postingKey,
            ReservationId = folio.ReservationId, ReservationRoomId = folio.ReservationRoomId,
            RoutedFromFolioId = target.Id != folio.Id ? folio.Id : null,
        }, ctx);
        var entries = new List<D.FolioEntry> { parent };
        foreach (var t in taxes.Taxes)
        {
            var taxCode = await codes.ForTaxAsync(t.TaxCode, t.Name, t.RevenueAccountCode, ct);
            entries.Add(D.FolioEntry.Create(new D.EntrySpec
            {
                Folio = target, Window = w, Code = taxCode, Kind = D.EntryKind.Child, Amount = t.Amount, ServiceDate = date, Description = t.Name,
                Parent = parent, TaxCode = t.TaxCode, Reference = reference, SourceSystem = sourceSystem,
                ReservationId = folio.ReservationId, ReservationRoomId = folio.ReservationRoomId,
                RoutedFromFolioId = parent.RoutedFromFolioId,
            }, ctx));
        }
        db.FolioEntries.AddRange(entries);
        return entries;
    }

    /// <summary>Nationality for tax exemptions: the room's primary guest, else the booker (unknown: the tax is charged).</summary>
    public async Task<string?> NationalityAsync(D.Folio folio, CancellationToken ct)
    {
        if (folio.ReservationRoomId is not { } roomId || folio.ReservationId is not { } resId) return null;
        var primary = await db.ReservationRoomGuests.Where(g => g.ReservationRoomId == roomId && g.IsPrimary)
            .Join(db.Guests, g => g.GuestId, x => x.Id, (_, x) => x.NationalityCode).FirstOrDefaultAsync(ct);
        return primary ?? await db.Reservations.Where(r => r.Id == resId)
            .Join(db.Guests, r => r.BookerGuestId, g => g.Id, (_, g) => g.NationalityCode).FirstOrDefaultAsync(ct);
    }

    // ---------------------------------------------------------------- Balances and status

    public Task<decimal> WindowBalanceAsync(Guid windowId, CancellationToken ct) =>
        db.FolioEntries.Where(e => e.WindowId == windowId).SumAsync(e => e.Debit - e.Credit, ct);

    /// <summary>Entries currently on an issued invoice that has not been credited.</summary>
    public async Task<HashSet<Guid>> InvoicedAsync(IReadOnlyCollection<Guid> entryIds, CancellationToken ct)
    {
        if (entryIds.Count == 0) return [];
        var ids = await (
            from l in db.InvoiceLines
            join i in db.Invoices on l.InvoiceId equals i.Id
            where entryIds.Contains(l.FolioEntryId) && i.Type == D.InvoiceType.Invoice && !db.Invoices.Any(cn => cn.CreditedInvoiceId == i.Id)
            select l.FolioEntryId).ToListAsync(ct);
        return ids.ToHashSet();
    }
}
