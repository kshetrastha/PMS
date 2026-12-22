using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Contracts.StayView;
using B = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.StayView;

/// <summary>
/// What a stay costs and still owes: the folio balance, plus nights booked but not posted yet, less deposits still held. The folio alone would
/// say nothing is due until the first night audit.
/// </summary>
internal sealed class StayMoneyReader(IPmsDbContext db)
{
    private const string NightKey = "night:";
    private static readonly B.EntryKind[] PaymentKinds = [B.EntryKind.Payment, B.EntryKind.Refund, B.EntryKind.DepositApplied];
    private static bool StillToPost(R.ReservationStatus s) => R.ReservationStatusRules.InventoryStatuses.Contains(s);

    /// <summary>Balance per reservation, in a fixed number of queries whatever the number of bookings.</summary>
    public async Task<Dictionary<Guid, decimal>> BalancesAsync(IReadOnlyCollection<Guid> reservationIds, CancellationToken ct)
    {
        var folio = await (from e in db.FolioEntries
                           join f in db.Folios on e.FolioId equals f.Id
                           where f.ReservationId != null && reservationIds.Contains(f.ReservationId.Value)
                           group e by f.ReservationId!.Value into g
                           select new { g.Key, Net = g.Sum(e => e.Debit - e.Credit) }).ToDictionaryAsync(x => x.Key, x => x.Net, ct);
        var held = await db.AdvanceDepositEntries.Where(e => reservationIds.Contains(e.ReservationId)).GroupBy(e => e.ReservationId)
            .Select(g => new { g.Key, Sum = g.Sum(e => e.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Sum, ct);
        var live = R.ReservationStatusRules.InventoryStatuses.ToArray();
        var nights = await (from n in db.ReservationNights
                            join l in db.ReservationRooms on n.ReservationRoomId equals l.Id
                            join r in db.Reservations on l.ReservationId equals r.Id
                            where reservationIds.Contains(r.Id) && !l.IsCancelled && live.Contains(r.Status)
                                  && !db.Groups.Any(g => g.Id == r.GroupId && g.MasterBilling)
                                  && !db.FolioEntries.Any(e => e.ReservationRoomId == n.ReservationRoomId && e.ServiceDate == n.Date
                                                               && e.PostingKey != null && e.PostingKey.StartsWith(NightKey))
                            group n by r.Id into g
                            select new { g.Key, Sum = g.Sum(n => n.Total.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Sum, ct);
        return reservationIds.Distinct().ToDictionary(id => id,
            id => folio.GetValueOrDefault(id) + nights.GetValueOrDefault(id) - held.GetValueOrDefault(id));
    }

    public async Task<(StayMoney Money, List<StayLedgerLine> Services, List<StayLedgerLine> Payments, List<Guid> OpenFolios)> DetailAsync(
        R.Reservation res, CancellationToken ct)
    {
        var onMaster = res.GroupId is { } g && await db.Groups.AnyAsync(x => x.Id == g && x.MasterBilling, ct);
        var folios = await db.Folios.AsNoTracking().Where(f => f.ReservationId == res.Id).OrderBy(f => f.Number).Select(f => new { f.Id, f.Status }).ToListAsync(ct);
        var ids = folios.Select(f => f.Id).ToList();
        // The stay's own folios, plus its nights wherever they were routed (a group's master folio).
        var entries = await db.FolioEntries.AsNoTracking().Where(e => ids.Contains(e.FolioId) || e.ReservationId == res.Id).OrderBy(e => e.Sequence).ToListAsync(ct);
        var byId = entries.ToDictionary(e => e.Id);
        bool IsNight(B.FolioEntry e)
        {
            for (var x = e; ;)
            {
                if (x.PostingKey?.StartsWith(NightKey, StringComparison.Ordinal) == true) return true;
                if ((x.ParentEntryId ?? x.VoidOfEntryId ?? x.AdjustmentOfEntryId ?? x.TransferOfEntryId) is not { } up || !byId.TryGetValue(up, out var parent)) return false;
                x = parent;
            }
        }
        bool IsPayment(B.FolioEntry e)
        {
            for (var x = e; ;)
            {
                if (PaymentKinds.Contains(x.Kind)) return true;
                if ((x.VoidOfEntryId ?? x.AdjustmentOfEntryId) is not { } up || !byId.TryGetValue(up, out var parent)) return false;
                x = parent;
            }
        }

        var posted = entries.Where(e => e.PostingKey?.StartsWith(NightKey, StringComparison.Ordinal) == true).Select(e => (e.ReservationRoomId, e.ServiceDate)).ToHashSet();
        var toPost = StillToPost(res.Status)
            ? res.ActiveRooms.SelectMany(l => l.Nights.Where(n => !posted.Contains((l.Id, n.Date)))).Sum(n => n.Total.Amount) : 0m;
        var room = entries.Where(IsNight).Sum(e => e.Net) + toPost;
        var own = entries.Where(e => ids.Contains(e.FolioId)).ToList();
        var pay = own.Where(IsPayment).ToList();
        var services = own.Where(e => !IsNight(e) && !IsPayment(e)).ToList();

        var deposits = await db.AdvanceDepositEntries.AsNoTracking().Where(e => e.ReservationId == res.Id && e.Kind != B.DepositEntryKind.AppliedToFolio)
            .OrderBy(e => e.PostedAtUtc).ToListAsync(ct);
        // Applying a deposit moves it from the holding ledger to the folio: count the money once, where it was received.
        var folioPayments = pay.Where(e => e.Kind != B.EntryKind.DepositApplied).ToList();
        var paid = deposits.Sum(e => e.Amount) - folioPayments.Sum(e => e.Net);
        var held = await db.AdvanceDepositEntries.Where(e => e.ReservationId == res.Id).SumAsync(e => (decimal?)e.Amount, ct) ?? 0m;
        var balance = own.Sum(e => e.Net) + (onMaster ? 0m : toPost) - held;

        // A base charge and its taxes read as one line.
        var serviceLines = services.Where(e => e.ParentEntryId is null).Select(e => new StayLedgerLine(e.Id, e.ServiceDate,
            e.Quantity != 1m ? $"{e.Description} × {e.Quantity:0.###}" : e.Description,
            e.Net + services.Where(c => c.ParentEntryId == e.Id).Sum(c => c.Net), e.Reference)).ToList();
        var paymentLines = deposits.Select(e => new StayLedgerLine(e.Id, e.BusinessDate, Label("Deposit", e.Method, e.Kind != B.DepositEntryKind.Received), e.Amount, e.Reference))
            .Concat(folioPayments.Select(e => new StayLedgerLine(e.Id, e.BusinessDate, e.Description, -e.Net, e.Reference))).OrderBy(l => l.Date).ToList();
        return (new StayMoney(res.CurrencyCode, room, services.Sum(e => e.Net), paid, balance, onMaster), serviceLines, paymentLines,
            folios.Where(f => f.Status == B.FolioStatus.Open).Select(f => f.Id).ToList());
    }

    private static string Label(string what, B.PaymentMethod? method, bool reversed) =>
        what + (method is { } m ? $" ({m})" : "") + (reversed ? ", reversed" : "");
}
