using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Rates;
using Pms.Domain.Common;
using Pms.Domain.Rates;
using Pms.Domain.Reservations;
using Pms.Infrastructure.Reservations;
using Pms.Infrastructure.Web;

namespace Pms.Infrastructure.Persistence.Seeding;

/// <summary>
/// Development demo reservations for the default property (Phase 4), relative to the business date: about 40 bookings over the next
/// 60 days (Confirmed, Tentative, OnHold and Cancelled; check-in states come with Phase 6), one group with a part-picked block,
/// two holds, three waitlist entries, some lost demand and hard allocations for the BOOKING channel.
/// Prices come from the real quote service. Runs only when the property has guests and rate plans and no reservations yet.
/// </summary>
internal static class DemoReservationsSeeder
{
    /// <returns>True when the reservations were created now; false when there was nothing to do.</returns>
    public static async Task<bool> SeedAsync(PmsDbContext db, SeedOptions options, PropertyContext propertyContext, IRateQuoteService quotes,
        IBusinessDateProvider businessDates, IDateTimeProvider clock, ILogger logger, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.DefaultPropertyCode)) return false;
        var code = options.DefaultPropertyCode.Trim().ToUpperInvariant();
        var property = await db.Properties.AsNoTracking().SingleOrDefaultAsync(p => p.Code == code, ct);
        if (property is null) return false;
        var pid = property.Id;

        var previous = propertyContext.PropertyId;
        propertyContext.PropertyId = pid; // System actor writing to this property; the EF filter now shows its rows.
        try
        {
            if (await db.Reservations.AnyAsync(ct)) return false;
            var bar = await db.RatePlans.Include(p => p.RoomTypes).SingleOrDefaultAsync(p => p.Code == "BAR", ct);
            var guests = await db.Guests.Where(g => g.IsActive).OrderBy(g => g.LastName).Select(g => g.Id).ToListAsync(ct);
            if (bar is null || guests.Count < 10) return false;
            var types = await db.RoomTypes.Where(t => t.IsActive && bar.RoomTypes.Select(r => r.RoomTypeId).Contains(t.Id))
                .OrderBy(t => t.SortOrder).ToListAsync(ct);
            var physical = await db.Rooms.Where(r => r.IsActive).GroupBy(r => r.RoomTypeId).Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
            types = types.Where(t => physical.GetValueOrDefault(t.Id) > 0).ToList();
            if (types.Count == 0) return false;

            var today = await businessDates.GetBusinessDateAsync(pid, ct);
            var now = clock.UtcNow;
            var sources = await db.SourcesOfBusiness.ToListAsync(ct);
            var segments = await db.BusinessSegments.ToListAsync(ct);
            var booking = await db.Channels.SingleOrDefaultAsync(c => c.Code == "BOOKING", ct);
            var numbers = new ConfirmationNumberGenerator(db);
            var rnd = new Random(20261216);
            var used = new Dictionary<(Guid, DateOnly), int>();

            bool Fits(Guid type, DateOnly arrival, DateOnly departure, int keepFree)
            {
                for (var d = arrival; d < departure; d = d.AddDays(1))
                    if (used.GetValueOrDefault((type, d)) + 1 + keepFree > physical[type]) return false;
                return true;
            }
            void Take(Guid type, DateOnly arrival, DateOnly departure)
            {
                for (var d = arrival; d < departure; d = d.AddDays(1)) used[(type, d)] = used.GetValueOrDefault((type, d)) + 1;
            }

            async Task<Reservation?> Book(Guid guest, Guid type, DateOnly arrival, int nights, ReservationStatus status, Guid? groupId = null, Guid? channelId = null)
            {
                var departure = arrival.AddDays(nights);
                if (!Fits(type, arrival, departure, groupId is null ? 1 : 0)) return null;
                var quote = await quotes.QuoteAsync(pid, type, bar.Id, arrival, departure, 2, 0, null, ct);
                if (!quote.Sellable) return null;
                var r = new Reservation(pid, await numbers.NextAsync(pid, ct), guest, arrival, departure, quote.CurrencyCode, today,
                    status == ReservationStatus.OnHold ? ReservationStatus.OnHold : status == ReservationStatus.Tentative ? ReservationStatus.Tentative : ReservationStatus.Confirmed,
                    status == ReservationStatus.OnHold ? now.AddHours(48) : null, now, "Demo data");
                r.SetDetails(guest, null, sources.ElementAtOrDefault(rnd.Next(Math.Max(1, sources.Count)))?.Id, channelId,
                    segments.ElementAtOrDefault(rnd.Next(Math.Max(1, segments.Count)))?.Id, null, new TimeOnly(15 + rnd.Next(6), 0),
                    rnd.Next(5) == 0 ? "High floor, quiet room please." : null, GuaranteeType.CardOnFile, channelId is null ? null : $"BK{rnd.Next(100000, 999999)}");
                r.SetGroup(groupId);
                var room = r.AddRoom(type, bar.Id, 2, 0);
                room.SetNights(quote.Nights.Select(n => new ReservationNight(pid, n.Date, new Money(n.Price, quote.CurrencyCode),
                    new Money(n.RoomRevenue, quote.CurrencyCode), new Money(n.Taxes.Sum(t => t.Amount), quote.CurrencyCode), new Money(n.Total, quote.CurrencyCode),
                    JsonSerializer.Serialize(new { n.BasePrice, n.SeasonName }))).ToList(), _ => false);
                room.SetTerms(quote.Deposit?.PolicyName, quote.Deposit?.Amount, quote.Deposit?.DueDate, quote.Cancellation?.PolicyName,
                    quote.Cancellation?.FreeUntilUtc, quote.Cancellation?.Penalty, quote.Cancellation?.NoShowPenalty);
                room.SetGuests([guest]);
                if (status == ReservationStatus.Cancelled) r.Cancel("Demo: guest changed plans", now, today);
                else Take(type, arrival, departure);
                db.Reservations.Add(r);
                return r;
            }

            // Individual bookings: busier in the first fortnight so the calendar and the high-occupancy rule show.
            var made = 0;
            for (var i = 0; i < 80 && made < 40; i++)
            {
                var arrival = today.AddDays(i < 40 ? rnd.Next(0, 14) : rnd.Next(0, 60));
                var status = (i % 10) switch { 7 => ReservationStatus.Tentative, 8 => ReservationStatus.OnHold, 9 => ReservationStatus.Cancelled, _ => ReservationStatus.Confirmed };
                var channel = booking is not null && i % 6 == 0 ? booking.Id : (Guid?)null;
                if (await Book(guests[rnd.Next(guests.Count)], types[rnd.Next(types.Count)].Id, arrival, 1 + rnd.Next(4), status, channelId: channel) is not null)
                    made++;
            }

            // One group with a block on the first two types, about five weeks out, half picked up.
            var gArrival = today.AddDays(35);
            var group = new Group(pid, "ACME27", "ACME sales conference", gArrival, gArrival.AddDays(3), gArrival.AddDays(-Group.DefaultCutOffDays), bar.Id);
            group.SetDetails(guests[0], null, sources.FirstOrDefault(s => s.Code == "CORP")?.Id, segments.FirstOrDefault()?.Id, true, "Demo group");
            db.Groups.Add(group);
            foreach (var t in types.Take(2))
                for (var d = gArrival; d < group.Departure; d = d.AddDays(1))
                {
                    var rooms = Math.Max(1, physical[t.Id] / 3);
                    if (used.GetValueOrDefault((t.Id, d)) + rooms > physical[t.Id]) rooms = Math.Max(0, physical[t.Id] - used.GetValueOrDefault((t.Id, d)) - 1);
                    if (rooms > 0) group.SetBlock(t.Id, d, rooms);
                }
            foreach (var block in group.Blocks.Where(b => b.Date == gArrival).ToList())
                for (var k = 0; k < Math.Max(1, block.Rooms / 2); k++)
                    await Book(guests[rnd.Next(guests.Count)], block.RoomTypeId, gArrival, 3, ReservationStatus.Confirmed, group.Id);
            foreach (var b in group.Blocks) used[(b.RoomTypeId, b.Date)] = used.GetValueOrDefault((b.RoomTypeId, b.Date)) + b.Rooms;

            // Holds, waitlist and lost demand.
            var holdType = types[0].Id;
            var h1 = new InventoryHold(pid, holdType, today.AddDays(20), today.AddDays(22), 1, now.AddHours(24), "Wedding party, awaiting confirmation", now, today);
            var h2 = new InventoryHold(pid, types[^1].Id, today.AddDays(45), today.AddDays(47), 2, now.AddDays(3), "Corporate RFP", now, today);
            h1.SetFor(guests[1], null, null);
            db.InventoryHolds.AddRange(h1, h2);

            var w = new[]
            {
                new WaitlistEntry(pid, today.AddDays(2), today.AddDays(4), types[0].Id, 1, 2, 0, "Daniel Ong", today),
                new WaitlistEntry(pid, today.AddDays(5), today.AddDays(7), types[^1].Id, 2, 2, 1, "Priya Nair", today),
                new WaitlistEntry(pid, today.AddDays(30), today.AddDays(33), types[0].Id, 1, 1, 0, "Tom Becker", today),
            };
            w[0].SetContact(null, "+60 12-555 0101", null, null, "Prefers a high floor");
            w[1].SetContact(null, null, "priya.nair@example.com", null, null);
            w[2].SetContact(guests[2], null, null, null, null);
            db.WaitlistEntries.AddRange(w);

            var lost1 = new LostDemand(pid, LostDemandKind.Denial, LostDemandReason.NoAvailability, today.AddDays(3), today.AddDays(5), 2, 4, today);
            lost1.SetDetails(types[0].Id, bar.Id, null, "Walk-in enquiry", null, null, "Sold out");
            var lost2 = new LostDemand(pid, LostDemandKind.Regret, LostDemandReason.Price, today.AddDays(10), today.AddDays(12), 1, 2, today);
            lost2.SetDetails(types[^1].Id, bar.Id, null, "Phone enquiry", null, 1280m, "Found a cheaper hotel");
            db.LostDemand.AddRange(lost1, lost2);

            // Hard allocations for BOOKING: one room of the first type for 30 nights after the release window, released 7 days before.
            if (booking is not null)
                for (var d = today.AddDays(ChannelAllocation.DefaultReleaseDays + 1); d < today.AddDays(ChannelAllocation.DefaultReleaseDays + 31); d = d.AddDays(1))
                    if (used.GetValueOrDefault((types[0].Id, d)) + 1 < physical[types[0].Id])
                        db.ChannelAllocations.Add(new ChannelAllocation(pid, booking.Id, types[0].Id, d, 1, AllocationMode.Hard, ChannelAllocation.DefaultReleaseDays));

            await db.SaveChangesAsync(ct);
            logger.LogInformation("Seeded {Count} demo reservations, 1 group, 2 holds and 3 waitlist entries for {Property}", made, code);
            return true;
        }
        finally
        {
            propertyContext.PropertyId = previous;
        }
    }
}
