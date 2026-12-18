using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Pms.Contracts.Reservations;
using Pms.Domain.Common;
using Pms.Domain.Properties;
using Pms.Domain.Rates;
using Pms.Domain.Rooms;
using Pms.Infrastructure.Persistence;
using Pms.Infrastructure.Reservations;
using Pms.Infrastructure.Web;
using Shouldly;

namespace Pms.IntegrationTests.Infrastructure;

/// <summary>
/// A small hotel of its own for reservation tests, so availability numbers are exact: STD (3 rooms), ONE (1 room), each test class
/// gets a fresh property. BAR sells both at MYR 200 / 300 a night (no taxes), flexible cancellation (free until 24 h before, then
/// the first night) and no deposit; NONREF is non-refundable.
/// </summary>
public sealed class ReservationHotel
{
    public required Guid PropertyId { get; init; }
    public required Guid Std { get; init; }
    public required Guid One { get; init; }
    public required Guid Bar { get; init; }
    public required Guid NonRef { get; init; }
    public required Guid Booker { get; init; }
    public required Guid OtaChannel { get; init; }
    public required DateOnly Today { get; init; }

    public static async Task<ReservationHotel> CreateAsync(PmsAppFixture app)
    {
        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var property = new Property($"R{tag}", $"Reservation test {tag}", "Asia/Kuala_Lumpur", "MYR");
        // Stay fees depend on the wall clock; tests about fees turn them on and pass fixed times.
        property.SetHousekeepingSettings(Property.DefaultHousekeepingTaskTime, false, Property.DefaultTurndownTime, 0, false, 30,
            Property.DefaultLateCheckOutFullNightAfter, 50m, false, 60, Property.DefaultEarlyCheckInFullNightBefore, 50m, lateFeeEnabled: false);
        db.Properties.Add(property);
        await db.SaveChangesAsync();

        var pid = property.Id;
        scope.ServiceProvider.GetRequiredService<PropertyContext>().PropertyId = pid;
        Money M(decimal v) => new(v, "MYR");
        var std = new RoomType(pid, "STD", "Standard", new RoomCapacity(2, 1, 3, 2), M(200), M(50));
        var one = new RoomType(pid, "ONE", "The only suite", new RoomCapacity(2, 1, 3, 2), M(300), M(50));
        db.RoomTypes.AddRange(std, one);
        for (var i = 1; i <= 3; i++) db.Rooms.Add(new Room(pid, $"10{i}", 1, std.Id));
        db.Rooms.Add(new Room(pid, "201", 2, one.Id));

        var flex = new CancellationPolicy(pid, "FLEX24", "Free until 24 h before");
        flex.SetRule(24, PenaltyType.FirstNight, 0, PenaltyType.FirstNight, 0);
        var nonRef = new CancellationPolicy(pid, "NONREF", "Non-refundable");
        nonRef.SetRule(24 * 365, PenaltyType.PercentOfStay, 100m, PenaltyType.PercentOfStay, 100m);
        db.CancellationPolicies.AddRange(flex, nonRef);

        var bar = new RatePlan(pid, "BAR", "Best available rate", RatePlanType.Bar, "MYR");
        bar.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.FrontDesk | SalesChannels.Website | SalesChannels.Ota, false, false, flex.Id, null, 10);
        bar.SetPrices([(std.Id, M(200), M(50), M(25)), (one.Id, M(300), M(50), M(25))]);
        var nr = new RatePlan(pid, "NONREF", "Non-refundable", RatePlanType.Bar, "MYR");
        nr.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.FrontDesk, false, false, nonRef.Id, null, 20);
        nr.SetPrices([(std.Id, M(180), M(50), M(25)), (one.Id, M(270), M(50), M(25))]);
        db.RatePlans.AddRange(bar, nr);

        var ota = new Channel(pid, "OTA", "Test OTA", Pms.Domain.Rates.ChannelType.Ota);
        db.Channels.Add(ota);

        var guest = new Pms.Domain.Guests.Guest(pid, "Booker", $"Test{tag}");
        guest.SetContact($"booker.{tag.ToLowerInvariant()}@example.com", [], false);
        db.Guests.Add(guest);
        await db.SaveChangesAsync();

        var today = await scope.ServiceProvider.GetRequiredService<Pms.Application.Common.Interfaces.IBusinessDateProvider>().GetBusinessDateAsync(pid);
        return new ReservationHotel
        {
            PropertyId = pid, Std = std.Id, One = one.Id, Bar = bar.Id, NonRef = nr.Id, Booker = guest.Id, OtaChannel = ota.Id, Today = today,
        };
    }

    public CreateReservationRequest Booking(DateOnly arrival, int nights, Guid? roomType = null, Guid? ratePlan = null, int rooms = 1) => new()
    {
        BookerGuestId = Booker,
        Arrival = arrival,
        Departure = arrival.AddDays(nights),
        Rooms = Enumerable.Range(0, rooms).Select(_ => new ReservationRoomRequest(null, roomType ?? Std, ratePlan ?? Bar, 2, 0)).ToList(),
        Guarantee = GuaranteeType.CardOnFile,
    };

    /// <summary>Runs one job for this property through the real runner (scope, System actor, advisory lock).</summary>
    public async Task<int> RunJobAsync(PmsAppFixture app, string name)
    {
        var job = ReservationJob.All.Single(j => j.Name == name);
        return await ReservationJobRunner.RunAsync(app.Api.Services.GetRequiredService<IServiceScopeFactory>(), job, PropertyId,
            NullLogger.Instance, TestContext.Current.CancellationToken);
    }

    /// <summary>Runs work against the database as the System actor with this property selected.</summary>
    public async Task<T> WithDbAsync<T>(PmsAppFixture app, Func<PmsDbContext, Task<T>> work)
    {
        await using var scope = app.Api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<PropertyContext>().PropertyId = PropertyId;
        return await work(scope.ServiceProvider.GetRequiredService<PmsDbContext>());
    }

    public static async Task<AvailabilityDayDto> DayAsync(HttpClient client, Guid roomType, DateOnly date, Guid? channel = null, Guid? group = null)
    {
        var url = $"/api/v1/availability?from={date:yyyy-MM-dd}&to={date:yyyy-MM-dd}&roomTypeId={roomType}"
                  + (channel is null ? "" : $"&channelId={channel}") + (group is null ? "" : $"&groupId={group}");
        var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var body = (await response.Content.ReadFromJsonAsync<AvailabilityResponse>(TestContext.Current.CancellationToken))!;
        return body.RoomTypes.Single().Days.Single();
    }
}
