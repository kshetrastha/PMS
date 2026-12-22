using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pms.Application.Security;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Reservations;
using Pms.Contracts.Rooms;
using Pms.Contracts.StayView;
using Pms.Domain.Common;
using Pms.Domain.Rates;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using DomainStatus = Pms.Domain.Reservations.ReservationStatus;

namespace Pms.IntegrationTests;

/// <summary>Stay View against PostgreSQL. Each test has a hotel of its own (STD 101–103 at MYR 200, ONE 201 at MYR 300, no taxes, no ID rule).</summary>
[Collection(PmsCollection.Name)]
public sealed class StayViewApiTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Api = "/api/v1/stay-view";
    private const string Desk = "/api/v1/front-desk/reservations";

    private Task<HttpClient> Admin(ReservationHotel h) => app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, h.PropertyId);

    private async Task<HttpClient> As(string role, ReservationHotel h) =>
        await app.SignedInAsync((await app.CreateUserAsync(role, [h.PropertyId])).UserName, PmsAppFixture.DefaultPassword, h.PropertyId);

    private static async Task<T> OkAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static async Task DoneAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync(Ct));

    private static async Task ErrorAsync(HttpResponseMessage response, int status, string? code = null)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        ((int)response.StatusCode).ShouldBe(status, body);
        if (code is not null) JsonDocument.Parse(body).RootElement.GetProperty("errorCode").GetString().ShouldBe(code);
    }

    private async Task<(ReservationHotel Hotel, HttpClient Admin)> HotelAsync()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var c = await Admin(h);
        var s = await OkAsync<FrontDeskSettings>(await c.GetAsync("/api/v1/front-desk/settings", Ct));
        await DoneAsync(await c.PutAsJsonAsync("/api/v1/front-desk/settings", new UpdateFrontDeskSettingsRequest(s.NoShowCutoffTime, s.AutoAssignTime,
            IdRequirement.None, s.RequireIdScan, true, s.IncidentalHoldPerNight, s.RegistrationTerms, s.BalanceAlertThreshold), Ct));
        return (h, c);
    }

    private Task<Guid> RoomAsync(ReservationHotel h, string number) =>
        h.WithDbAsync(app, db => db.Rooms.Where(r => r.RoomNumber == number).Select(r => r.Id).SingleAsync(Ct));

    private Task<Guid> AddCompPlanAsync(ReservationHotel h) => h.WithDbAsync(app, async db =>
    {
        var plan = new RatePlan(h.PropertyId, "COMP", "Complimentary", RatePlanType.Bar, "MYR");
        plan.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.FrontDesk, false, false, null, null, 90);
        plan.SetPrices([(h.Std, new Money(0, "MYR"), new Money(0, "MYR"), new Money(0, "MYR"))]);
        plan.SetRoomUse(RoomUse.Complimentary);
        db.RatePlans.Add(plan);
        await db.SaveChangesAsync(Ct);
        return plan.Id;
    });

    private static StayBookingRequest Request(ReservationHotel h, int arriveIn, int nights, params Guid?[] rooms) => new()
    {
        GuestId = h.Booker, Arrival = h.Today.AddDays(arriveIn), Departure = h.Today.AddDays(arriveIn + nights), RatePlanId = h.Bar,
        Guarantee = GuaranteeType.CardOnFile, Rooms = rooms.Select(r => new StayRoomRequest(h.Std, r, 2)).ToList(),
    };

    private static async Task<Guid> BookAsync(HttpClient c, StayBookingRequest r) =>
        (await OkAsync<StayBookingResponse>(await c.PostAsJsonAsync($"{Api}/bookings", r, Ct), HttpStatusCode.Created)).Reservations[0].Id;

    private static Task<StayDetailResponse> DetailAsync(HttpClient c, Guid id) => GetAsync<StayDetailResponse>(c, $"{Api}/bookings/{id}");

    private static async Task<T> GetAsync<T>(HttpClient c, string url) => await OkAsync<T>(await c.GetAsync(url, Ct));

    private static async Task<StayChangeRequest> ChangeOf(HttpClient c, Guid id, int moveArrival = 0, int moveDeparture = 0, Guid? room = null)
    {
        var r = (await DetailAsync(c, id)).Reservation;
        return new StayChangeRequest(r.Rooms.Single().Id, r.Arrival.AddDays(moveArrival), r.Departure.AddDays(moveDeparture), room, r.Version);
    }

    private static Task<HttpResponseMessage> ChangeAsync(HttpClient c, Guid id, StayChangeRequest r) => c.PostAsJsonAsync($"{Api}/bookings/{id}/change", r, Ct);
    private static Task<HttpResponseMessage> CheckInAsync(HttpClient c, Guid id, CheckInRequest? r = null) => c.PostAsJsonAsync($"{Desk}/{id}/check-in", r ?? new CheckInRequest(), Ct);
    private static Task<HttpResponseMessage> CheckOutAsync(HttpClient c, Guid id, CheckOutRequest r) => c.PostAsJsonAsync($"{Desk}/{id}/check-out", r, Ct);

    private static async Task<StayRoomRow> RowAsync(HttpClient c, string room, string query = "") =>
        (await GetAsync<StayViewResponse>(c, $"{Api}?days=30{query}")).RoomTypes.SelectMany(t => t.Rooms).Single(r => r.RoomNumber == room);

    private static Task<HttpResponseMessage> BlockAsync(HttpClient c, Guid room, DateOnly from, DateOnly to) =>
        c.PostAsJsonAsync($"/api/v1/rooms/{room}/status-periods", new SetRoomStatusRequest(RoomOperationalStatus.OutOfOrder, from, to, "Leak"), Ct);

    // ---------- One room, one guest a night ----------

    [Fact]
    public async Task A_departure_and_an_arrival_share_a_day_in_one_room_but_nights_never_overlap()
    {
        var (h, c) = await HotelAsync();
        var room = await RoomAsync(h, "101");
        var first = await BookAsync(c, Request(h, 1, 2, room));
        var second = await BookAsync(c, Request(h, 3, 2, room));
        await ErrorAsync(await c.PostAsJsonAsync($"{Api}/bookings", Request(h, 2, 2, room), Ct), 409, "room_unavailable");
        (await h.WithDbAsync(app, db => db.Reservations.CountAsync(Ct))).ShouldBe(2); // nothing of the refused booking stayed behind

        var bars = (await RowAsync(c, "101")).Bars;
        bars.Select(b => b.Id).ShouldBe([first, second]);
        bars[0].To.ShouldBe(bars[1].From);
    }

    [Fact]
    public async Task Two_bookings_for_one_room_at_the_same_moment_give_it_to_only_one()
    {
        var (h, c) = await HotelAsync();
        var room = await RoomAsync(h, "102");
        var others = new List<HttpClient>();
        for (var i = 0; i < 3; i++) others.Add(await Admin(h));
        var results = await Task.WhenAll(others.Append(c).Select(x => x.PostAsJsonAsync($"{Api}/bookings", Request(h, 5, 3, room), Ct)));
        results.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        foreach (var refused in results.Where(r => r.StatusCode != HttpStatusCode.Created)) await ErrorAsync(refused, 409);
        (await h.WithDbAsync(app, db => db.ReservationRooms.CountAsync(l => l.AssignedRoomId == room, Ct))).ShouldBe(1);
    }

    [Fact]
    public async Task A_block_and_a_booking_at_the_same_moment_do_not_both_get_the_room()
    {
        var (h, c) = await HotelAsync();
        var c2 = await Admin(h);
        var room = await RoomAsync(h, "103");
        var results = await Task.WhenAll(c.PostAsJsonAsync($"{Api}/bookings", Request(h, 5, 3, room), Ct), BlockAsync(c2, room, h.Today.AddDays(6), h.Today.AddDays(6)));
        results.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
    }

    [Fact]
    public async Task The_database_itself_refuses_a_double_booking_that_skips_the_application()
    {
        var (h, c) = await HotelAsync();
        var room = await RoomAsync(h, "101");
        await BookAsync(c, Request(h, 1, 3, room));
        var other = await BookAsync(c, Request(h, 2, 3, (Guid?)null));
        var error = await Should.ThrowAsync<Exception>(() => h.WithDbAsync(app, async db =>
        {
            var res = await db.Reservations.Include(r => r.Rooms).SingleAsync(r => r.Id == other, Ct);
            res.AssignRoom(res.ActiveRooms.Single().Id, room);
            return await db.SaveChangesAsync(Ct);
        }));
        (error as PostgresException ?? error.GetBaseException() as PostgresException)!.ConstraintName.ShouldBe("ex_room_occupancies_overlap");
        // The same for a block over the booking.
        await Should.ThrowAsync<Exception>(() => h.WithDbAsync(app, async db =>
        {
            db.RoomStatusPeriods.Add(new Pms.Domain.Rooms.RoomStatusPeriod(h.PropertyId, room, Pms.Domain.Rooms.RoomOperationalStatus.OutOfOrder,
                h.Today.AddDays(3), h.Today.AddDays(3), "Leak", h.Today));
            return await db.SaveChangesAsync(Ct);
        }));
    }

    [Fact]
    public async Task Two_bookings_can_swap_rooms_in_one_transaction()
    {
        var (h, c) = await HotelAsync();
        var (r1, r2) = (await RoomAsync(h, "101"), await RoomAsync(h, "102"));
        var a = await BookAsync(c, Request(h, 1, 3, r1));
        var b = await BookAsync(c, Request(h, 1, 3, r2));
        await h.WithDbAsync(app, async db =>
        {
            foreach (var (id, room) in new[] { (a, r2), (b, r1) })
            {
                var res = await db.Reservations.Include(r => r.Rooms).SingleAsync(r => r.Id == id, Ct);
                res.AssignRoom(res.ActiveRooms.Single().Id, room);
            }
            return await db.SaveChangesAsync(Ct);
        });
        (await DetailAsync(c, a)).Reservation.Rooms.Single().AssignedRoomNumber.ShouldBe("102");
    }

    [Fact]
    public async Task New_dates_are_refused_when_the_assigned_room_is_taken_or_blocked_on_them()
    {
        var (h, c) = await HotelAsync();
        var (r101, r102) = (await RoomAsync(h, "101"), await RoomAsync(h, "102"));
        var a = await BookAsync(c, Request(h, 1, 2, r101));
        await BookAsync(c, Request(h, 3, 2, r101));
        // Another STD room is free, so availability alone would allow it.
        await ErrorAsync(await ChangeAsync(c, a, await ChangeOf(c, a, moveDeparture: 1)), 409, "room_unavailable");

        var b = await BookAsync(c, Request(h, 1, 2, r102));
        await DoneAsync(await BlockAsync(c, r102, h.Today.AddDays(4), h.Today.AddDays(5)));
        await ErrorAsync(await ChangeAsync(c, b, await ChangeOf(c, b, moveDeparture: 2)), 409, "room_unavailable");
        await DoneAsync(await ChangeAsync(c, b, await ChangeOf(c, b, moveDeparture: 1))); // up to the day the block starts
        await ErrorAsync(await BlockAsync(c, r102, h.Today.AddDays(2), h.Today.AddDays(3)), 409);
    }

    [Fact]
    public async Task An_in_house_stay_cannot_be_extended_into_the_next_guests_nights()
    {
        var (h, c) = await HotelAsync();
        var room = await RoomAsync(h, "101");
        var a = await BookAsync(c, Request(h, 0, 1, room));
        await DoneAsync(await CheckInAsync(c, a));
        await BookAsync(c, Request(h, 2, 1, room));
        await DoneAsync(await ChangeAsync(c, a, await ChangeOf(c, a, moveDeparture: 1)));
        await ErrorAsync(await ChangeAsync(c, a, await ChangeOf(c, a, moveDeparture: 1)), 409, "room_unavailable");
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("no-show")]
    public async Task Cancelled_and_no_show_bookings_free_the_room_and_come_back_without_it_when_it_is_gone(string how)
    {
        var (h, c) = await HotelAsync();
        var room = await RoomAsync(h, "101");
        var a = await BookAsync(c, Request(h, 0, 2, room));
        await DoneAsync(await c.PostAsJsonAsync($"/api/v1/reservations/{a}/{how}", new ReasonRequest("Test"), Ct));
        (await RowAsync(c, "101")).Bars.ShouldBeEmpty();
        await BookAsync(c, Request(h, 0, 2, room));

        var back = how == "cancel" ? $"/api/v1/reservations/{a}/reinstate" : $"/api/v1/front-desk/no-shows/{a}/undo";
        await DoneAsync(await c.PostAsJsonAsync(back, new ReasonRequest("Came after all"), Ct));
        var res = (await DetailAsync(c, a)).Reservation;
        res.Status.ShouldBe(ReservationStatus.Confirmed);
        res.Rooms.Single().AssignedRoomId.ShouldBeNull();
        (await GetAsync<StayViewResponse>(c, Api)).UnassignedCount.ShouldBe(1);
    }

    // ---------- Check-in and check-out ----------

    [Fact]
    public async Task Check_in_needs_an_assigned_clean_room_and_only_a_manager_can_overrule_a_dirty_one()
    {
        var (h, c) = await HotelAsync();
        var agent = await As(SystemRoles.FrontOffice, h);
        var room = await RoomAsync(h, "101");
        var none = await BookAsync(agent, Request(h, 0, 1, (Guid?)null));
        await ErrorAsync(await CheckInAsync(agent, none), 422, "room_not_assigned");

        var id = await BookAsync(agent, Request(h, 0, 1, room));
        await DoneAsync(await c.PostAsJsonAsync($"/api/v1/rooms/{room}/housekeeping-state", new SetHousekeepingStateRequest(HousekeepingState.Dirty), Ct));
        await ErrorAsync(await CheckInAsync(agent, id), 422, "room_not_ready");
        var force = new CheckInRequest { Force = true, ForceReason = "Guest insists" };
        await ErrorAsync(await CheckInAsync(agent, id, force), 403);
        var manager = await As(SystemRoles.Manager, h);
        await DoneAsync(await CheckInAsync(manager, id, force));
    }

    [Fact]
    public async Task Check_out_with_a_balance_needs_a_manager_and_a_reason_and_the_folio_stays_open_to_pay()
    {
        var (h, c) = await HotelAsync();
        var agent = await As(SystemRoles.FrontOffice, h);
        var room = await RoomAsync(h, "101");
        var id = await BookAsync(agent, Request(h, 0, 1, room));
        await DoneAsync(await CheckInAsync(agent, id));
        await AddServiceAsync(agent, id, 40m);

        var leave = new CheckOutRequest { EarlyDepartureReason = "Flight" };
        await ErrorAsync(await CheckOutAsync(agent, id, leave), 409, "balance_due");
        await ErrorAsync(await CheckOutAsync(c, id, leave), 409, "balance_due"); // a manager without a reason
        var overridden = leave with { BalanceOverrideReason = "Company will pay by transfer" };
        await ErrorAsync(await CheckOutAsync(agent, id, overridden), 403);
        await DoneAsync(await CheckOutAsync(c, id, overridden));

        var detail = await DetailAsync(c, id);
        detail.Reservation.Status.ShouldBe(ReservationStatus.CheckedOut);
        detail.Money.Balance.ShouldBe(40m);
        var record = await h.WithDbAsync(app, db => db.CheckOutRecords.SingleAsync(r => r.ReservationId == id, Ct));
        record.OverriddenBalance.ShouldBe(40m);
        record.BalanceOverrideReason.ShouldBe("Company will pay by transfer");
        (await RowAsync(c, "101")).Cleaning.ShouldBe(RoomCleaning.Dirty);

        await DoneAsync(await c.PostAsJsonAsync($"{Api}/bookings/{id}/payments", new AddPaymentRequest(PaymentMethod.BankTransfer, 40m, "TRX-1"), Ct));
        (await DetailAsync(c, id)).Money.Balance.ShouldBe(0m);
    }

    private static async Task AddServiceAsync(HttpClient c, Guid id, decimal price, decimal quantity = 1)
    {
        var codes = await GetAsync<PagedResponse<TransactionCodeDto>>(c, "/api/v1/transaction-codes?pageSize=100&manualOnly=true");
        var code = codes.Items.First(x => x.Category == TransactionCategory.Misc && x.Side == EntrySide.Debit);
        await DoneAsync(await c.PostAsJsonAsync($"{Api}/bookings/{id}/services", new AddServiceRequest(code.Id, quantity, price, "Laundry"), Ct));
    }

    [Fact]
    public async Task A_walk_in_is_created_assigned_checked_in_charged_paid_and_checked_out()
    {
        var (h, _) = await HotelAsync();
        var c = await As(SystemRoles.FrontOffice, h);
        var room = await RoomAsync(h, "101");
        var rates = await OkAsync<List<StayRateOption>>(await c.PostAsJsonAsync($"{Api}/rates",
            new StayRatesRequest(h.Today, h.Today.AddDays(1), [new StayRoomRequest(h.Std, room, 2)]), Ct));
        rates.Single(r => r.Code == "BAR").Total.ShouldBe(200m);

        var created = await OkAsync<StayBookingResponse>(await c.PostAsJsonAsync($"{Api}/bookings", Request(h, 0, 1, room) with
        {
            GuestId = null, NewGuest = new WalkInGuest("Wendy", "Walker", null, "+60 12-345 6789", "MY"), Guarantee = GuaranteeType.CardOnFile, ExpectedTotal = 200m,
        }, Ct), HttpStatusCode.Created);
        var id = created.Reservations.Single().Id;
        (await DetailAsync(c, id)).Money.ShouldBe(new StayMoney("MYR", 200m, 0m, 0m, 200m, false));

        await DoneAsync(await c.PostAsJsonAsync($"{Api}/bookings/{id}/payments", new AddPaymentRequest(PaymentMethod.Cash, 50m), Ct)); // a deposit
        (await DetailAsync(c, id)).Money.Balance.ShouldBe(150m);
        await DoneAsync(await CheckInAsync(c, id));
        await AddServiceAsync(c, id, 15m, 2);
        await DoneAsync(await (await Admin(h)).PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(null), Ct));
        var due = await DetailAsync(c, id);
        due.Money.ShouldBe(new StayMoney("MYR", 200m, 30m, 50m, 180m, false));
        due.Services.Single().Amount.ShouldBe(30m);
        (await RowAsync(c, "101")).Bars.Single().Balance.ShouldBe(180m); // the grid and the panel agree
        await DoneAsync(await c.PostAsJsonAsync($"{Api}/bookings/{id}/payments", new AddPaymentRequest(PaymentMethod.Cash, 180m), Ct));
        await DoneAsync(await CheckOutAsync(c, id, new CheckOutRequest { EarlyDepartureReason = "Leaving tonight" }));

        var done = await DetailAsync(c, id);
        done.Reservation.Status.ShouldBe(ReservationStatus.CheckedOut);
        done.Money.ShouldBe(new StayMoney("MYR", 200m, 30m, 230m, 0m, false));
        var row = await RowAsync(c, "101");
        row.Cleaning.ShouldBe(RoomCleaning.Dirty);
        row.Occupied.ShouldBeFalse();

        // Every step is in the activity log.
        var actions = await h.WithDbAsync(app, db => db.AuditLogs.Where(a => a.PropertyId == h.PropertyId).Select(a => a.EntityName).Distinct().ToListAsync(Ct));
        foreach (var entity in new[] { "Reservation", "ReservationRoom", "FolioEntry", "AdvanceDepositEntry", "CheckOutRecord" }) actions.ShouldContain(entity);
    }

    [Fact]
    public async Task A_complimentary_room_costs_nothing_but_services_are_charged_and_only_a_manager_can_give_it()
    {
        var (h, c) = await HotelAsync();
        var room = await RoomAsync(h, "101");
        var request = Request(h, 0, 2, room) with { Kind = StayBookingKind.Complimentary, RatePlanId = null };
        await ErrorAsync(await c.PostAsJsonAsync($"{Api}/bookings", request, Ct), 422, StayViewErrorCodes.NoComplimentaryPlan);
        await AddCompPlanAsync(h);
        await ErrorAsync(await (await As(SystemRoles.FrontOffice, h)).PostAsJsonAsync($"{Api}/bookings", request, Ct), 403);

        var id = await BookAsync(c, request); // the room type's minimum rate does not apply
        await DoneAsync(await CheckInAsync(c, id));
        await DoneAsync(await c.PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(null), Ct));
        await AddServiceAsync(c, id, 25m);
        (await DetailAsync(c, id)).Money.ShouldBe(new StayMoney("MYR", 0m, 25m, 0m, 25m, false));
        (await RowAsync(c, "101")).Bars.Single().Complimentary.ShouldBeTrue();
    }

    // ---------- Changing dates and rooms ----------

    [Fact]
    public async Task A_preview_shows_the_price_change_and_saves_nothing_then_the_change_does_exactly_that()
    {
        var (h, c) = await HotelAsync();
        var (r101, r102) = (await RoomAsync(h, "101"), await RoomAsync(h, "102"));
        var id = await BookAsync(c, Request(h, 1, 2, r101));
        var change = await ChangeOf(c, id, moveArrival: 1, moveDeparture: 2, room: r102);

        var preview = await OkAsync<StayChangeResult>(await c.PostAsJsonAsync($"{Api}/bookings/{id}/change/preview", change, Ct));
        (preview.OldTotal, preview.NewTotal, preview.Difference).ShouldBe((400m, 600m, 200m));
        (preview.OldRoom, preview.NewRoom).ShouldBe(("101", "102"));
        var still = (await DetailAsync(c, id)).Reservation;
        (still.Arrival, still.Total, still.Version).ShouldBe((h.Today.AddDays(1), 400m, change.Version));

        await ErrorAsync(await ChangeAsync(c, id, change with { ExpectedTotal = 599m }), 409, "price_changed");
        await OkAsync<StayChangeResult>(await ChangeAsync(c, id, change with { ExpectedTotal = 600m }));
        var after = (await DetailAsync(c, id)).Reservation;
        (after.Arrival, after.Departure, after.Total).ShouldBe((h.Today.AddDays(2), h.Today.AddDays(5), 600m));
        after.Rooms.Single().AssignedRoomNumber.ShouldBe("102");

        // Someone working from an old screen is told so.
        await ErrorAsync(await ChangeAsync(c, id, change), 409);
    }

    [Theory]
    [InlineData(MoveRateOption.Reprice, 600)]
    [InlineData(MoveRateOption.Keep, 400)]
    public async Task Another_room_type_is_repriced_or_keeps_its_price_as_chosen(MoveRateOption rate, int total)
    {
        var (h, c) = await HotelAsync();
        var id = await BookAsync(c, Request(h, 1, 2, await RoomAsync(h, "101")));
        var change = await ChangeOf(c, id, room: await RoomAsync(h, "201")) with { Rate = rate };
        var result = await OkAsync<StayChangeResult>(await ChangeAsync(c, id, change));
        result.NewTotal.ShouldBe(total);
        result.NewRoomType.ShouldBe("ONE");
        (await DetailAsync(c, id)).Reservation.Rooms.Single().AssignedRoomNumber.ShouldBe("201");
    }

    [Fact]
    public async Task In_house_a_stay_moves_extends_and_shortens_and_the_grid_keeps_its_earlier_room()
    {
        var (h, c) = await HotelAsync();
        var (r101, r102) = (await RoomAsync(h, "101"), await RoomAsync(h, "102"));
        var id = await BookAsync(c, Request(h, 0, 3, r101));
        await DoneAsync(await CheckInAsync(c, id));
        await ErrorAsync(await ChangeAsync(c, id, await ChangeOf(c, id, moveArrival: 1)), 422);

        var shorter = await OkAsync<StayChangeResult>(await ChangeAsync(c, id, await ChangeOf(c, id, moveDeparture: -2)));
        (shorter.NewTotal, shorter.Difference).ShouldBe((200m, -400m));
        (await ReservationHotel.DayAsync(c, h.Std, h.Today.AddDays(1))).Available.ShouldBe(3); // the dropped nights are on sale again
        var moved = await OkAsync<StayChangeResult>(await ChangeAsync(c, id, await ChangeOf(c, id, moveDeparture: 1, room: r102)));
        (moved.NewRoom, moved.NewTotal).ShouldBe(("102", 400m));
        (await RowAsync(c, "102")).Occupied.ShouldBeTrue();
        (await RowAsync(c, "101")).Cleaning.ShouldBe(RoomCleaning.Dirty);
        await BookAsync(c, Request(h, 0, 2, r101)); // the old room can be sold from today

        // Posted nights cannot be cut off.
        await DoneAsync(await c.PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(null), Ct));
        await ErrorAsync(await ChangeAsync(c, id, await ChangeOf(c, id, moveDeparture: -2)), 400);
    }

    // ---------- Groups, finding, filters ----------

    [Fact]
    public async Task A_group_booking_makes_one_booking_per_room_or_none()
    {
        var (h, c) = await HotelAsync();
        var (r101, r102, r103) = (await RoomAsync(h, "101"), await RoomAsync(h, "102"), await RoomAsync(h, "103"));
        var request = Request(h, 1, 2, r101, r102) with { Kind = StayBookingKind.Group, GroupName = "Rotary Club" };
        var made = await OkAsync<StayBookingResponse>(await c.PostAsJsonAsync($"{Api}/bookings", request, Ct), HttpStatusCode.Created);
        made.Reservations.Count.ShouldBe(2);
        made.Total.ShouldBe(800m);
        (await RowAsync(c, "101")).Bars.Single().GroupCode.ShouldNotBeNull();

        await ErrorAsync(await c.PostAsJsonAsync($"{Api}/bookings", request with { Rooms = [new StayRoomRequest(h.Std, r103), new StayRoomRequest(h.Std, r101)] }, Ct), 409);
        (await h.WithDbAsync(app, db => db.Groups.CountAsync(Ct))).ShouldBe(1);
        (await RowAsync(c, "103")).Bars.ShouldBeEmpty();
        await ErrorAsync(await c.PostAsJsonAsync($"{Api}/bookings", request with { GroupName = " " }, Ct), 400);
    }

    [Fact]
    public async Task Bookings_are_found_by_name_phone_and_reference_and_unassigned_ones_are_listed()
    {
        var (h, c) = await HotelAsync();
        var id = await BookAsync(c, Request(h, 1, 2, (Guid?)null) with { GuestId = null, NewGuest = new WalkInGuest("Zelda", "Fitz-Moore", null, "+60 19 876 5432", null) });
        var number = (await DetailAsync(c, id)).Reservation.ConfirmationNumber;
        foreach (var term in new[] { "zelda", "Fitz-Moore Zelda", "8765432", number.ToLowerInvariant() })
            (await GetAsync<List<StaySearchResult>>(c, $"{Api}/search?term={Uri.EscapeDataString(term)}")).Select(r => r.ReservationId).ShouldBe([id], term);
        (await GetAsync<List<StaySearchResult>>(c, $"{Api}/search?term=nobody")).ShouldBeEmpty();
        await ErrorAsync(await c.GetAsync($"{Api}/search?term=a", Ct), 400);

        var list = await GetAsync<UnassignedStaysResponse>(c, $"{Api}/unassigned?from={h.Today:yyyy-MM-dd}&to={h.Today.AddDays(7):yyyy-MM-dd}");
        list.Items.Single().ReservationId.ShouldBe(id);
        // Dragging it onto a room is an ordinary change.
        var assigned = await OkAsync<StayChangeResult>(await ChangeAsync(c, id, await ChangeOf(c, id, room: await RoomAsync(h, "103"))));
        (assigned.OldRoom, assigned.NewRoom, assigned.Difference).ShouldBe((null, "103", 0m));
        (await GetAsync<StayViewResponse>(c, Api)).UnassignedCount.ShouldBe(0);
    }

    [Fact]
    public async Task Filters_narrow_the_rooms_and_mark_bars_that_do_not_match()
    {
        var (h, c) = await HotelAsync();
        await BookAsync(c, Request(h, 1, 2, await RoomAsync(h, "101")));
        var grid = await GetAsync<StayViewResponse>(c, $"{Api}?floor=2&days=7&from={h.Today:yyyy-MM-dd}");
        grid.RoomTypes.Single().Rooms.Single().RoomNumber.ShouldBe("201");
        (await RowAsync(c, "101", "&status=CheckedIn")).Bars.Single().Matches.ShouldBeFalse();
        (await RowAsync(c, "101", "&status=Confirmed")).Bars.Single().Matches.ShouldBeTrue();
        await ErrorAsync(await c.GetAsync($"{Api}?days=9", Ct), 400);

        var all = await GetAsync<StayViewResponse>(c, $"{Api}?days=7&from={h.Today:yyyy-MM-dd}");
        all.RoomTypes.Single(t => t.Code == "STD").Available.ShouldBe([3, 2, 2, 3, 3, 3, 3]);
    }

    // ---------- Permissions ----------

    [Fact]
    public async Task Housekeeping_sees_the_grid_without_money_and_can_only_change_the_room_status()
    {
        var (h, c) = await HotelAsync();
        var room = await RoomAsync(h, "101");
        var id = await BookAsync(c, Request(h, 1, 2, room));
        var change = await ChangeOf(c, id, moveDeparture: 1);
        var hk = await As(SystemRoles.Housekeeping, h);

        var grid = await GetAsync<StayViewResponse>(hk, $"{Api}?days=7");
        grid.ShowsMoney.ShouldBeFalse();
        var bar = grid.RoomTypes.SelectMany(t => t.Rooms).SelectMany(r => r.Bars).Single();
        (bar.Balance, bar.ConfirmationNumber, bar.Source, bar.Version).ShouldBe((null, null, null, null));
        await DoneAsync(await hk.PostAsJsonAsync($"/api/v1/rooms/{room}/housekeeping-state", new SetHousekeepingStateRequest(HousekeepingState.Dirty), Ct));

        await ErrorAsync(await hk.GetAsync($"{Api}/bookings/{id}", Ct), 403);
        await ErrorAsync(await hk.GetAsync($"{Api}/search?term=booker", Ct), 403);
        await ErrorAsync(await hk.GetAsync($"{Api}/unassigned?from=2026-01-01&to=2026-01-02", Ct), 403);
        await ErrorAsync(await hk.PostAsJsonAsync($"{Api}/bookings", Request(h, 1, 1, room), Ct), 403);
        await ErrorAsync(await ChangeAsync(hk, id, change), 403);
        await ErrorAsync(await hk.PostAsJsonAsync($"{Api}/bookings/{id}/change/preview", change, Ct), 403);
        await ErrorAsync(await hk.PostAsJsonAsync($"{Api}/bookings/{id}/payments", new AddPaymentRequest(PaymentMethod.Cash, 1m), Ct), 403);
        await ErrorAsync(await hk.PostAsJsonAsync($"{Api}/bookings/{id}/services", new AddServiceRequest(Guid.NewGuid(), 1, 1m), Ct), 403);
        await ErrorAsync(await (await As(SystemRoles.Accounting, h)).GetAsync(Api, Ct), 403);
    }

    [Fact]
    public async Task Another_propertys_bookings_cannot_be_reached()
    {
        var (h, c) = await HotelAsync();
        var (other, _) = await HotelAsync();
        var id = await BookAsync(c, Request(h, 1, 2, await RoomAsync(h, "101")));
        var change = await ChangeOf(c, id, moveDeparture: 1);
        var stranger = await As(SystemRoles.Manager, other);
        await ErrorAsync(await stranger.GetAsync($"{Api}/bookings/{id}", Ct), 404);
        await ErrorAsync(await ChangeAsync(stranger, id, change), 404);
        await ErrorAsync(await stranger.PostAsJsonAsync($"{Api}/bookings", Request(other, 1, 1, await RoomAsync(h, "102")), Ct), 400);
    }
}
