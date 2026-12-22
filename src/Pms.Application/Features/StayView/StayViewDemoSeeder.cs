using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.FrontDesk;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Rates;
using Pms.Application.Features.Reservations;
using Pms.Application.Features.Rooms;
using Pms.Domain.FrontDesk;
using Pms.Domain.Rates;
using Pms.Domain.Rooms;
using R = Pms.Domain.Reservations;

namespace Pms.Application.Features.StayView;

public interface IStayViewDemoSeeder
{
    /// <summary>Fills the calendar around the demo reservations. The caller runs it once, right after those were created.</summary>
    Task<int> SeedAsync(Guid propertyId, CancellationToken ct);
}

/// <summary>
/// Makes the demo calendar varied: rooms for two in three upcoming bookings (the rest stay in the unassigned list), stays that have already
/// checked out, a complimentary stay and an out-of-order block.
/// </summary>
internal sealed class StayViewDemoSeeder(
    IPmsDbContext db, IBusinessDateProvider businessDates, IConfirmationNumberGenerator numbers, IDateTimeProvider clock, ITransactionRunner tx,
    IRateQuoteService quotes, DeskRooms deskRooms, RoomBlocks blocks) : IStayViewDemoSeeder
{
    public async Task<int> SeedAsync(Guid propertyId, CancellationToken ct)
    {
        var today = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var guests = await db.Guests.Where(g => g.IsActive).OrderBy(g => g.FirstName).ThenBy(g => g.LastName).Select(g => g.Id).Take(5).ToListAsync(ct);
        var bar = await db.RatePlans.Where(p => p.Code == "BAR").Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        var comp = await db.RatePlans.Where(p => p.RoomUse == RoomUse.Complimentary && p.IsActive).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        var types = await db.RoomTypes.Where(t => t.IsActive).OrderBy(t => t.SortOrder).Select(t => t.Id).ToListAsync(ct);
        if (guests.Count < 5 || bar is null || types.Count == 0) return 0;

        return await tx.RunAsync(async c =>
        {
            var changed = 0;
            var upcoming = await db.Reservations.Include(r => r.Rooms)
                .Where(r => r.Status == R.ReservationStatus.Confirmed && r.Arrival > today && r.GroupId == null)
                .OrderBy(r => r.Arrival).ThenBy(r => r.ConfirmationNumber).ToListAsync(c);
            foreach (var (res, i) in upcoming.Select((r, i) => (r, i)))
            {
                if (i % 3 == 2) continue;
                foreach (var line in res.ActiveRooms.Where(l => l.AssignedRoomId is null))
                {
                    if (await FreeRoomAsync(line.RoomTypeId, res.Arrival, res.Departure, c) is not { } room) continue;
                    res.AssignRoom(line.Id, room);
                    await db.SaveChangesAsync(c);
                    changed++;
                }
            }

            foreach (var (daysAgo, nights, guest) in new[] { (6, 3, guests[0]), (5, 4, guests[1]), (4, 2, guests[2]) })
            {
                var arrival = today.AddDays(-daysAgo);
                var stay = await BookAsync(propertyId, guest, types[changed % types.Count], bar.Value, arrival, nights, arrival.AddDays(-3), c);
                if (stay is null) continue;
                stay.CheckIn(arrival);
                stay.CheckOut(arrival.AddDays(nights));
                var left = clock.UtcNow.AddDays(nights - daysAgo);
                db.CheckInRecords.Add(new CheckInRecord(propertyId, stay.Id, clock.UtcNow.AddDays(-daysAgo), null, "[]", null, false, false));
                db.CheckOutRecords.Add(new CheckOutRecord(propertyId, stay.Id, left, null, false, null, []));
                await db.SaveChangesAsync(c);
                changed++;
            }

            if (comp is { } free && await BookAsync(propertyId, guests[3], types[^1], free, today.AddDays(2), 2, today, c) is not null) changed++;

            if (await FreeRoomAsync(types[0], today.AddDays(3), today.AddDays(6), c) is { } broken)
            {
                await blocks.BlockAsync(broken, RoomOperationalStatus.OutOfOrder, today.AddDays(3), today.AddDays(5), "Bathroom re-tiling", c);
                await db.SaveChangesAsync(c);
                changed++;
            }
            return changed;
        }, ct);
    }

    private int _next; // spreads the stays over the rooms

    private async Task<Guid?> FreeRoomAsync(Guid typeId, DateOnly arrival, DateOnly departure, CancellationToken ct)
    {
        var taken = await deskRooms.TakenAsync(arrival, departure, null, ct);
        var free = (await deskRooms.LoadAsync(arrival, departure.AddDays(-1), ct))
            .Where(d => d.Room.RoomTypeId == typeId && !d.OutOfOrder && !d.OutOfService && !taken.Contains(d.Room.Id))
            .OrderBy(d => d.Room.RoomNumber, RoomNumberComparer.Instance).Select(d => d.Room.Id).ToList();
        return free.Count == 0 ? null : free[_next++ % free.Count];
    }

    /// <summary>A confirmed booking with a room, priced by the quote service. Null when the type is full on those dates.</summary>
    private async Task<R.Reservation?> BookAsync(Guid propertyId, Guid guest, Guid typeId, Guid planId, DateOnly arrival, int nights, DateOnly bookedOn,
        CancellationToken ct)
    {
        var departure = arrival.AddDays(nights);
        if (await FreeRoomAsync(typeId, arrival, departure, ct) is not { } room) return null;
        var quote = await quotes.QuoteAsync(propertyId, typeId, planId, arrival, departure, 2, 0, null, ct);
        var res = new R.Reservation(propertyId, await numbers.NextAsync(propertyId, ct), guest, arrival, departure, quote.CurrencyCode, bookedOn,
            R.ReservationStatus.Confirmed, null, clock.UtcNow, "Demo data");
        res.SetDetails(guest, null, null, null, null, null, null, "Demo calendar data", R.GuaranteeType.None, null);
        var line = res.AddRoom(typeId, planId, 2, 0);
        line.SetNights(BookingService.NightsFrom(propertyId, quote, null, new HashSet<DateOnly>()), _ => false);
        line.SetGuests([guest]);
        res.AssignRoom(line.Id, room);
        db.Reservations.Add(res);
        InventoryChanges.Record(db, propertyId, typeId, arrival, departure, "Demo reservation", clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return res;
    }
}
