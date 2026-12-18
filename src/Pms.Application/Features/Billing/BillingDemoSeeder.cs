using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Reservations;
using D = Pms.Domain.Billing;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.Billing;

/// <summary>
/// Development demo data for Phase 5 (approved default 14): two of today's arrivals are given rooms and checked in, one with an advance deposit;
/// both get tonight's room charge, F&amp;B and minibar; the second pays cash and is invoiced. The caller sets the property context first.
/// Runs only when the property has no folios.
/// </summary>
public interface IBillingDemoSeeder
{
    Task<int> SeedAsync(Guid propertyId, CancellationToken ct);
}

internal sealed class BillingDemoSeeder(IPmsDbContext db, FolioService folios, IRoomChargePoster roomCharges, IReservationBilling billing,
    IDocumentNumbers numbers, ITransactionRunner tx, IBusinessDateProvider businessDates, InvoiceSelection selection, InvoiceParties parties)
    : IBillingDemoSeeder
{

    public async Task<int> SeedAsync(Guid propertyId, CancellationToken ct)
    {
        await folios.Codes.EnsureChartAsync(propertyId, ct);
        if (await db.Folios.AnyAsync(ct)) return 0;
        var today = await businessDates.GetBusinessDateAsync(propertyId, ct);

        var candidates = await db.Reservations.Include(r => r.Rooms).ThenInclude(r => r.Guests)
            .Where(r => r.Status == R.ReservationStatus.Confirmed && r.Arrival == today && r.GroupId == null && r.Rooms.Count(x => !x.IsCancelled) == 1)
            .OrderBy(r => r.ConfirmationNumber).Take(2).ToListAsync(ct);
        if (candidates.Count == 0) return 0;

        var taken = await db.ReservationRooms.Where(r => r.AssignedRoomId != null && !r.IsCancelled).Select(r => r.AssignedRoomId!.Value).ToListAsync(ct);
        var fb = await db.TransactionCodes.Where(c => c.Category == D.TransactionCategory.FoodAndBeverage && c.IsActive && c.SystemKey == null)
            .OrderBy(c => c.Code).FirstOrDefaultAsync(ct);
        var minibar = await db.TransactionCodes.Where(c => c.Category == D.TransactionCategory.Minibar && c.IsActive && c.SystemKey == null)
            .OrderBy(c => c.Code).FirstOrDefaultAsync(ct);

        var done = 0;
        foreach (var res in candidates)
        {
            var line = res.ActiveRooms.Single();
            var room = await db.Rooms.Where(x => x.IsActive && x.RoomTypeId == line.RoomTypeId && !taken.Contains(x.Id))
                .OrderBy(x => x.RoomNumber).FirstOrDefaultAsync(ct);
            if (room is null) continue;
            taken.Add(room.Id);
            var first = done == 0;

            await tx.RunAsync(async c =>
            {
                var ctx = await folios.ContextAsync(c);
                if (first)
                    db.AdvanceDepositEntries.Add(D.AdvanceDepositEntry.Received(res.Id, 200m, res.CurrencyCode,
                        new D.PaymentDetails(D.PaymentMethod.BankTransfer), "Demo bank transfer", ctx));
                res.AssignRoom(line.Id, room.Id);
                res.CheckIn(today);
                await db.SaveChangesAsync(c);
                await folios.OpenReservationFoliosAsync(res, null, c);
                await db.SaveChangesAsync(c);
                if (first) await billing.ApplyDepositsAsync(res, c);
                await db.SaveChangesAsync(c);
                return 0;
            }, ct);
            done++;
        }
        if (done == 0) return 0;

        await roomCharges.PostRoomChargesAsync(propertyId, today, ct);

        var demoFolios = await db.Folios.Include(f => f.Windows).Where(f => candidates.Select(r => r.Id).Contains(f.ReservationId!.Value))
            .OrderBy(f => f.Number).ToListAsync(ct);
        foreach (var (folio, i) in demoFolios.Select((f, i) => (f, i)))
        {
            await tx.RunAsync(async c =>
            {
                var ctx = await folios.ContextAsync(c);
                if (fb is not null)
                    await folios.PostChargeAsync(folio, null, fb, 1, i == 0 ? 68.50m : 42.00m, "Dinner, Lobby Restaurant", "CHK-" + (1001 + i), null, null, null,
                        D.EntryKind.Charge, ctx, c);
                if (minibar is not null)
                    await folios.PostChargeAsync(folio, null, minibar, 2, 9.00m, "Soft drinks", null, null, null, null, D.EntryKind.Charge, ctx, c);
                await db.SaveChangesAsync(c);
                return 0;
            }, ct);
        }

        // The second stay pays cash and gets an invoice.
        if (demoFolios.Count > 1)
        {
            var folio = demoFolios[^1];
            await tx.RunAsync(async c =>
            {
                var w = folio.Window(1);
                await folios.Locks.LockWindowsAsync([w.Id], c);
                var ctx = await folios.ContextAsync(c);
                var cash = await folios.Codes.SystemAsync(D.SystemCodeKeys.Payment(D.PaymentMethod.Cash), c);
                db.FolioEntries.Add(D.FolioEntry.Create(new D.EntrySpec
                {
                    Folio = folio, Window = w, Code = cash, Kind = D.EntryKind.Payment, Amount = 150m, Reference = "Demo cash",
                    Payment = new D.PaymentDetails(D.PaymentMethod.Cash),
                }, ctx));
                await db.SaveChangesAsync(c);

                var sel = await selection.ForWindowAsync(w.Id, c);
                if (sel.Charges.Count == 0) return 0;
                var code = await db.Properties.Where(p => p.Id == propertyId).Select(p => p.Code).SingleAsync(c);
                var number = await numbers.NextAsync(propertyId, D.DocumentSequence.Invoice, ctx.BusinessDate.Year, c);
                db.Invoices.Add(D.Invoice.Issue(code, number, folio, w, sel.Charges, sel.Settlements, sel.Balance,
                    await parties.SellerAsync(propertyId, c), await parties.PayeeAsync(w, c), await parties.StayAsync(folio, c), ctx));
                await db.SaveChangesAsync(c);
                return 0;
            }, ct);
        }
        return done;
    }
}
