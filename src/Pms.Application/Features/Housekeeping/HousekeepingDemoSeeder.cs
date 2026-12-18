using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Billing;
using Pms.Application.Features.FrontDesk;
using Pms.Application.Features.Properties;
using Pms.Application.Features.Reservations;
using Pms.Application.Features.Rooms;
using Pms.Application.Security;
using Pms.Contracts.Housekeeping;
using Pms.Domain.Identity;
using H = Pms.Domain.Housekeeping;
using R = Pms.Domain.Reservations;
using DomainHk = Pms.Domain.Rooms.HousekeepingState;

namespace Pms.Application.Features.Housekeeping;

public interface IHousekeepingDemoSeeder
{
    /// <summary>Demo housekeeping day (approved default 15). Runs once: does nothing when the property already has a housekeeping task.</summary>
    Task<int> SeedAsync(Guid propertyId, CancellationToken ct);
}

/// <summary>
/// Two attendants (hk.anna, hk.ben, random passwords that are never shown: an admin resets them to sign in), today's generated tasks shared
/// between them, two rooms cleaned and waiting for inspection, an out-of-order ticket and a split-rate in-house stay.
/// </summary>
internal sealed class HousekeepingDemoSeeder(
    IPmsDbContext db, IPasswordHasher hasher, IBusinessDateProvider businessDates, IDateTimeProvider clock, ITransactionRunner tx,
    TaskGenerator generator, RoomStates states, RoomBlocks blocks, IDocumentNumbers numbers, DeskRooms deskRooms, MidStayService midStay)
    : IHousekeepingDemoSeeder
{
    public async Task<int> SeedAsync(Guid propertyId, CancellationToken ct)
    {
        if (await db.HousekeepingTasks.AnyAsync(ct)) return 0;
        var today = await businessDates.GetBusinessDateAsync(propertyId, ct);
        var changed = await tx.RunAsync(async c =>
        {
            var n = 0;
            var role = await db.Roles.SingleOrDefaultAsync(r => r.Name == SystemRoles.Housekeeping, c);
            var attendants = new List<User>();
            foreach (var (userName, name) in new[] { ("hk.anna", "Anna Lim"), ("hk.ben", "Ben Tan") })
            {
                var user = await db.Users.Include(u => u.PropertyAccess).SingleOrDefaultAsync(u => u.NormalizedUserName == userName.ToUpperInvariant(), c);
                if (user is null)
                {
                    user = new User(userName, $"{userName}@demo.invalid", name);
                    user.SetPasswordHash(hasher.Hash(Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))));
                    if (role is not null) user.SetRoles([role.Id]);
                    user.SetPropertyAccess([propertyId]);
                    db.Users.Add(user);
                    n++;
                }
                attendants.Add(user);
            }
            await db.SaveChangesAsync(c);

            // Today's tasks, shared out in turn.
            var generated = await generator.GenerateAsync(propertyId, c);
            n += generated.Created;
            var open = await db.HousekeepingTasks.Where(t => t.BusinessDate == today && t.Status == H.HousekeepingTaskStatus.Pending)
                .OrderByDescending(t => t.Priority).ThenBy(t => t.CreatedAtUtc).ToListAsync(c);
            for (var i = 0; i < open.Count; i++) open[i].Assign(attendants[i % 2].Id, i / 2);

            // Two vacant rooms cleaned by Anna, waiting for a supervisor.
            var busy = (await deskRooms.TakenAsync(today, today.AddDays(3), null, c)).ToHashSet();
            var desk = await deskRooms.LoadAsync(today, today.AddDays(2), c);
            var vacant = desk.Where(d => !d.Occupied && !d.OutOfOrder && !d.OutOfService && !busy.Contains(d.Room.Id) && d.Room.IsActive)
                .Where(d => open.All(t => t.RoomId != d.Room.Id)).Select(d => d.Room).ToList();
            foreach (var room in vacant.Take(2))
            {
                var t = new H.HousekeepingTask(propertyId, room.Id, today, H.HousekeepingTaskType.Departure, H.TaskPriority.Normal, null);
                t.Assign(attendants[0].Id, open.Count);
                db.HousekeepingTasks.Add(t);
                await states.SetAsync(room, DomainHk.Dirty, "Demo departure", t.Id, c);
                var now = clock.UtcNow;
                t.Start(attendants[0].Id, now.AddMinutes(-40));
                t.Finish(attendants[0].Id, now.AddMinutes(-10), null);
                await states.SetAsync(room, DomainHk.Clean, "Departure clean finished", t.Id, c);
                n++;
            }

            // An out-of-order room for two nights.
            if (vacant.Skip(2).FirstOrDefault() is { } broken)
            {
                var number = await numbers.NextAsync(propertyId, Domain.Billing.DocumentSequence.MaintenanceTicket, 0, c);
                var ticket = new H.MaintenanceTicket(propertyId, $"MT-{number:000000}", broken.Id, null, H.MaintenanceCategory.AirConditioning,
                    H.TaskPriority.High, "Air conditioning leaking water onto the carpet.", null, clock.UtcNow);
                db.MaintenanceTickets.Add(ticket);
                db.MaintenanceTicketEvents.Add(new H.MaintenanceTicketEvent(propertyId, ticket.Id, "Created", null, null, clock.UtcNow));
                var period = await blocks.BlockAsync(broken.Id, Domain.Rooms.RoomOperationalStatus.OutOfOrder, today, today.AddDays(2),
                    $"Maintenance {ticket.Number}: air conditioning leak", c);
                ticket.Block(period.Id, Domain.Rooms.RoomOperationalStatus.OutOfOrder);
                n++;
            }
            await db.SaveChangesAsync(c);
            return n;
        }, ct);

        // A split-rate stay: the last night of an in-house stay on another plan. Optional: skipped when no other plan sells the room type.
        try
        {
            changed += await tx.RunAsync(async c =>
            {
                var res = await db.Reservations.Where(r => r.Status == R.ReservationStatus.CheckedIn && r.Departure > today.AddDays(1))
                    .OrderBy(r => r.ConfirmationNumber).Select(r => r.Id).FirstOrDefaultAsync(c);
                if (res == Guid.Empty) return 0;
                var reservation = await ReservationLoader.LoadAsync(db, res, c);
                var line = reservation.ActiveRooms.OrderBy(l => l.LineNumber).First();
                var plans = await db.RatePlans.Where(p => p.IsActive && p.Id != line.RatePlanId && p.CurrencyCode == reservation.CurrencyCode)
                    .OrderBy(p => p.SortOrder).Select(p => p.Id).ToListAsync(c);
                foreach (var plan in plans)
                {
                    try
                    {
                        await midStay.ChangeRatesAsync(reservation, line.Id,
                            new ChangeNightRatesRequest(reservation.Departure.AddDays(-1), reservation.Departure, plan, "Demo: last night on another rate"), c);
                        await db.SaveChangesAsync(c);
                        return 1;
                    }
                    catch (Domain.Common.DomainException)
                    {
                        // This plan does not sell the room type on that night; try the next.
                    }
                }
                return 0;
            }, ct);
        }
        catch (Exception ex) when (ex is Domain.Common.DomainException or Common.Exceptions.ConflictException)
        {
            // Demo data only.
        }
        return changed;
    }
}
