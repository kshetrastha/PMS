using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Reservations;
using Pms.Domain.Common;
using Pms.Domain.FrontDesk;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.FrontDesk;

public interface IFrontDeskDemoSeeder
{
    /// <summary>Demo front desk day (approved default 15). Runs once: does nothing when the property already has a check-in record.</summary>
    Task<int> SeedAsync(Guid propertyId, CancellationToken ct);
}

/// <summary>
/// Today's arrivals with and without rooms, a guest due out today with a balance, and a guaranteed booking from yesterday that the no-show job
/// marks at its next run. The in-house stays come from the Phase 5 billing seed.
/// </summary>
internal sealed class FrontDeskDemoSeeder(
    IPmsDbContext db, IBusinessDateProvider businessDates, IConfirmationNumberGenerator numbers, IDateTimeProvider clock, ITransactionRunner tx,
    FolioService folios, IRoomChargePoster roomCharges, DeskRooms deskRooms) : IFrontDeskDemoSeeder
{
    public async Task<int> SeedAsync(Guid propertyId, CancellationToken ct)
    {
        if (await db.CheckInRecords.AnyAsync(ct)) return 0;
        var today = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var now = clock.UtcNow;
        var plan = await db.RatePlans.Where(p => p.IsActive).OrderBy(p => p.SortOrder).ThenBy(p => p.Code).FirstOrDefaultAsync(ct);
        var type = await db.RoomTypes.Where(t => t.IsActive).OrderBy(t => t.SortOrder).ThenBy(t => t.Code).FirstOrDefaultAsync(ct);
        if (plan is null || type is null) return 0;
        var busy = await db.Reservations.Where(r => r.Status == R.ReservationStatus.CheckedIn || r.Arrival == today).Select(r => r.BookerGuestId).ToListAsync(ct);
        var guests = await db.Guests.Where(g => g.IsActive && !busy.Contains(g.Id)).OrderBy(g => g.LastName).Take(2).Select(g => g.Id).ToListAsync(ct);
        if (guests.Count < 2) return 0;

        return await tx.RunAsync(async c =>
        {
            var changed = 0;

            // 1. Rooms for the first two of today's arrivals; the rest stay unassigned for the desk.
            var arrivals = await db.Reservations.Include(r => r.Rooms).Where(r => r.Status == R.ReservationStatus.Confirmed && r.Arrival == today)
                .OrderBy(r => r.ConfirmationNumber).ToListAsync(c);
            var taken = (await deskRooms.TakenAsync(today, today.AddDays(1), null, c)).ToHashSet();
            var rooms = (await deskRooms.LoadAsync(today, today, c)).Where(d => d.Ready && !d.OutOfService && !taken.Contains(d.Room.Id)).ToList();
            foreach (var res in arrivals.Where(r => r.ActiveRooms.All(l => l.AssignedRoomId is null)).Take(2))
                foreach (var line in res.ActiveRooms)
                {
                    var room = rooms.FirstOrDefault(d => d.Room.RoomTypeId == line.RoomTypeId && !taken.Contains(d.Room.Id));
                    if (room is null) continue;
                    taken.Add(room.Room.Id);
                    res.AssignRoom(line.Id, room.Room.Id);
                    changed++;
                }
            await db.SaveChangesAsync(c);

            // 2. A two-night stay that ends today, with both nights posted and nothing paid.
            var free = rooms.FirstOrDefault(d => d.Room.RoomTypeId == type.Id && !taken.Contains(d.Room.Id));
            if (free is not null)
            {
                var departing = Stay(propertyId, await numbers.NextAsync(propertyId, c), guests[0], today.AddDays(-2), today, type.Id, plan.Id, plan.CurrencyCode,
                    R.GuaranteeType.CardOnFile, now);
                var line = departing.ActiveRooms.Single();
                departing.AssignRoom(line.Id, free.Room.Id);
                departing.CheckIn(departing.Arrival);
                db.Reservations.Add(departing);
                db.CheckInRecords.Add(new CheckInRecord(propertyId, departing.Id, now.AddDays(-2), null, "[]", null, false, false));
                await db.SaveChangesAsync(c);
                await folios.OpenReservationFoliosAsync(departing, null, c);
                await db.SaveChangesAsync(c);
                await roomCharges.PostMissingNightsAsync(departing.Id, today, c);
                changed++;
            }

            // 3. Yesterday's guaranteed arrival that never came: the no-show job marks it and posts the charge.
            var missed = Stay(propertyId, await numbers.NextAsync(propertyId, c), guests[1], today.AddDays(-1), today.AddDays(1), type.Id, plan.Id,
                plan.CurrencyCode, R.GuaranteeType.CardOnFile, now);
            db.Reservations.Add(missed);
            InventoryChanges.Record(db, propertyId, type.Id, missed.Arrival, missed.Departure, "Demo reservation", now);
            await db.SaveChangesAsync(c);
            return changed + 1;
        }, ct);
    }

    private static R.Reservation Stay(Guid propertyId, string number, Guid guest, DateOnly arrival, DateOnly departure, Guid typeId, Guid planId,
        string currency, R.GuaranteeType guarantee, DateTime now)
    {
        const decimal price = 220m;
        var res = new R.Reservation(propertyId, number, guest, arrival, departure, currency, arrival.AddDays(-7), R.ReservationStatus.Confirmed, null, now,
            "Demo booking");
        res.SetDetails(guest, null, null, null, null, null, null, "Demo front desk data", guarantee, null);
        var line = res.AddRoom(typeId, planId, 2, 0);
        var nights = new List<R.ReservationNight>();
        for (var d = arrival; d < departure; d = d.AddDays(1))
            nights.Add(new R.ReservationNight(propertyId, d, new Money(price, currency), new Money(price, currency), Money.Zero(currency), new Money(price, currency), "{}"));
        line.SetNights(nights, _ => false);
        line.SetTerms(null, null, null, "Demo", now, price, price);
        line.SetGuests([guest]);
        return res;
    }
}
