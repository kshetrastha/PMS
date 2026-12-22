using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using Pms.Application.Security;
using Pms.Contracts.Billing;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reservations;
using Pms.Contracts.StayView;
using Pms.Domain.Common;
using Pms.Domain.Rates;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using static Microsoft.Playwright.Assertions;
using DomainStatus = Pms.Domain.Reservations.ReservationStatus;
using GuaranteeType = Pms.Contracts.Reservations.GuaranteeType;

namespace Pms.E2ETests;

/// <summary>What people do on Stay View, in a real browser. Each test has a hotel of its own: STD 101–103 at MYR 200 a night, ONE 201 at MYR 300.</summary>
[Collection(BrowserCollection.Name)]
public sealed class StayViewTests(BrowserFixture browser)
{
    private PmsAppFixture App => browser.App;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------- Set-up through the API ----------

    private async Task<(ReservationHotel Hotel, HttpClient Api)> HotelAsync()
    {
        var h = await ReservationHotel.CreateAsync(App);
        var c = await App.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, h.PropertyId);
        var s = (await c.GetFromJsonAsync<FrontDeskSettings>("/api/v1/front-desk/settings", Ct))!;
        (await c.PutAsJsonAsync("/api/v1/front-desk/settings", new UpdateFrontDeskSettingsRequest(s.NoShowCutoffTime, s.AutoAssignTime, IdRequirement.None, s.RequireIdScan,
            true, s.IncidentalHoldPerNight, s.RegistrationTerms, s.BalanceAlertThreshold), Ct)).EnsureSuccessStatusCode();
        return (h, c);
    }

    private Task<Guid> RoomAsync(ReservationHotel h, string number) => h.WithDbAsync(App, db => db.Rooms.Where(r => r.RoomNumber == number).Select(r => r.Id).SingleAsync(Ct));

    private async Task<Guid> BookAsync(HttpClient c, ReservationHotel h, string? room, int arriveIn, int nights, string first = "Betty", string last = "Booked")
    {
        var r = await c.PostAsJsonAsync("/api/v1/stay-view/bookings", new StayBookingRequest
        {
            NewGuest = new WalkInGuest(first, last, null, "+60 12 555 0199", null), Arrival = h.Today.AddDays(arriveIn), Departure = h.Today.AddDays(arriveIn + nights),
            RatePlanId = h.Bar, Guarantee = GuaranteeType.CardOnFile, Rooms = [new StayRoomRequest(h.Std, room is null ? null : await RoomAsync(h, room), 2)],
        }, Ct);
        r.IsSuccessStatusCode.ShouldBeTrue(await r.Content.ReadAsStringAsync(Ct));
        return (await r.Content.ReadFromJsonAsync<StayBookingResponse>(Ct))!.Reservations[0].Id;
    }

    private static async Task<ReservationResponse> GetAsync(HttpClient c, Guid id) => (await c.GetFromJsonAsync<ReservationResponse>($"/api/v1/reservations/{id}", Ct))!;

    // ---------- The page ----------

    private static ILocator Row(IPage p, string room) => p.Locator($".stay-row[data-number='{room}']");
    private static ILocator Bars(IPage p, string room) => Row(p, room).Locator(".stay-bar");
    private static ILocator Modal(IPage p) => p.Locator("#pms-modal");
    private static ILocator Panel(IPage p) => p.Locator("#stay-panel");
    private static ILocator Button(ILocator scope, string name) => scope.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    /// <summary>The middle of one day in one room. Column 0 is the day before the business date.</summary>
    private static async Task<(float X, float Y)> CellAsync(IPage p, string room, int daysFromToday, float part = 0.5f)
    {
        await Row(p, room).ScrollIntoViewIfNeededAsync();
        var box = (await Row(p, room).Locator("[data-stay-track]").BoundingBoxAsync())!;
        return (box.X + box.Width / 15 * (daysFromToday + 1 + part), box.Y + box.Height / 2);
    }

    private static async Task DragAsync(IPage p, (float X, float Y) from, (float X, float Y) to)
    {
        await p.Mouse.MoveAsync(from.X, from.Y);
        await p.Mouse.DownAsync();
        await p.Mouse.MoveAsync(to.X, to.Y, new() { Steps = 8 });
        await p.Mouse.UpAsync();
    }

    private static Task ToastAsync(IPage p, string text) => Expect(p.Locator(".swal2-toast")).ToContainTextAsync(text);

    /// <summary>The form is gone, fading included, so the calendar can be used again.</summary>
    private static async Task ClosedAsync(IPage p)
    {
        await Expect(Modal(p)).ToBeHiddenAsync();
        await Expect(p.Locator(".modal-backdrop")).ToHaveCountAsync(0);
    }

    private static async Task<ILocator> OpenModalAsync(IPage p, string title)
    {
        await Expect(Modal(p)).ToHaveClassAsync(new Regex(@"\bshow\b"));
        await Expect(Modal(p).Locator(".modal-title")).ToHaveTextAsync(new Regex(Regex.Escape(title)));
        return Modal(p);
    }

    // ---------- Tests ----------

    [Fact]
    public async Task A_walk_in_is_booked_with_an_id_photo_checked_in_charged_paid_and_checked_out()
    {
        var (h, api) = await HotelAsync();
        var p = await browser.OpenAsync(SystemRoles.Manager, h);

        // A click on today in an empty room starts the booking with room and dates filled in.
        var cell = await CellAsync(p, "101", 0);
        await p.Mouse.ClickAsync(cell.X, cell.Y);
        var form = await OpenModalAsync(p, "New reservation");
        await Expect(form.GetByLabel("Room", new() { Exact = true })).ToHaveValueAsync($"{h.Std}|{await RoomAsync(h, "101")}");
        await form.Locator($"[name=RatePlanId][value='{h.Bar}']").CheckAsync();
        await Expect(form.Locator("[data-stay-book]")).ToHaveTextAsync("Book for MYR 200.00");

        await form.GetByLabel("First name").FillAsync("Wendy");
        await Button(form, "Book for MYR 200.00").ClickAsync();
        await Expect(form.GetByText("Enter the last name")).ToBeVisibleAsync(); // nothing is lost, and the reason is beside the field
        await Expect(form.GetByLabel("First name")).ToHaveValueAsync("Wendy");
        await form.GetByLabel("Last name").FillAsync("Walker");
        await form.GetByLabel("Phone").FillAsync("+60 12-345 6789");
        await form.GetByText("ID document and photo").ClickAsync();
        await form.GetByLabel("ID number").FillAsync("A1234567");
        await form.Locator("[name=DocumentCountry]").SelectOptionAsync("MY", new() { Force = true });
        await form.Locator("[name=DocumentImage]").SetInputFilesAsync(new FilePayload { Name = "id.png", MimeType = "image/png", Buffer = Png });
        await form.Locator("[name=SourceId]").SelectOptionAsync(new SelectOptionValue { Index = 0 });
        await form.Locator($"[name=RatePlanId][value='{h.Bar}']").CheckAsync();
        await form.Locator("[data-stay-book]").ClickAsync();
        await ToastAsync(p, "Booked");

        var panel = Panel(p);
        await Expect(panel.GetByRole(AriaRole.Heading, new() { Name = "Wendy Walker" })).ToBeVisibleAsync();
        await Expect(Bars(p, "101")).ToContainTextAsync("Wendy Walker");
        (await h.WithDbAsync(App, db => db.GuestIdentityDocuments.CountAsync(Ct))).ShouldBe(1);

        await Button(panel, "Check in").ClickAsync();
        await Button(await OpenModalAsync(p, "Check in Wendy Walker"), "Check in").ClickAsync();
        await Expect(panel.GetByText("In house")).ToBeVisibleAsync();

        await Button(panel, "Add service").ClickAsync();
        var service = await OpenModalAsync(p, "Add a service");
        await service.GetByLabel("Service", new() { Exact = true }).SelectOptionAsync(new SelectOptionValue { Index = 1 });
        await service.GetByLabel("Unit price").FillAsync("30");
        await Button(service, "Add service").ClickAsync();
        await Expect(panel.Locator(".stay-bill")).ToContainTextAsync("MYR 30.00");

        (await api.PostAsJsonAsync("/api/v1/billing/room-charges", new RoomChargeRunRequest(null), Ct)).EnsureSuccessStatusCode();
        await Button(panel, "Add payment").ClickAsync();
        var payment = await OpenModalAsync(p, "Add a payment");
        await Expect(payment.GetByLabel("Amount")).ToHaveValueAsync("230.00");
        await payment.GetByLabel("Amount").FillAsync("100");
        await Button(payment, "Record payment").ClickAsync();
        await Expect(panel.Locator("dd.stay-balance")).ToHaveTextAsync("MYR 130.00");

        await Button(panel, "Check out").ClickAsync();
        var leave = await OpenModalAsync(p, "Check out Wendy Walker");
        await Expect(leave).ToContainTextAsync("To pay: MYR 130.00");
        await leave.GetByLabel("Reason for leaving early").FillAsync("Flight tonight");
        await Button(leave, "Check out").ClickAsync();
        await ToastAsync(p, "Checked out");
        await Expect(panel.Locator("dd.stay-balance")).ToHaveTextAsync("MYR 0.00");
        await Expect(Row(p, "101").Locator(".stay-hk")).ToContainTextAsync("Dirty");
    }

    [Fact]
    public async Task A_bar_is_dragged_to_another_room_and_dates_after_showing_the_price_and_goes_back_when_not_confirmed()
    {
        var (h, api) = await HotelAsync();
        var id = await BookAsync(api, h, "101", 2, 2);
        var p = await browser.OpenAsync(SystemRoles.FrontOffice, h);

        await DragAsync(p, await CellAsync(p, "101", 3), await CellAsync(p, "102", 5));
        var form = await OpenModalAsync(p, "Change dates or room");
        await Expect(form.Locator("[data-stay-difference]")).ToHaveTextAsync("no change");
        await Expect(Row(p, "102").Locator(".stay-ghost")).ToBeVisibleAsync();
        await Button(form.Locator(".modal-footer"), "Close").ClickAsync();
        await ClosedAsync(p);
        await Expect(p.Locator(".stay-ghost")).ToHaveCountAsync(0);
        await Expect(Bars(p, "101")).ToHaveCountAsync(1);
        (await GetAsync(api, id)).Arrival.ShouldBe(h.Today.AddDays(2));

        await DragAsync(p, await CellAsync(p, "101", 3), await CellAsync(p, "102", 5));
        await Button(await OpenModalAsync(p, "Change dates or room"), "Save the change").ClickAsync();
        await ToastAsync(p, "room 102");
        await ClosedAsync(p);
        await Expect(Bars(p, "102")).ToHaveCountAsync(1);
        var moved = await GetAsync(api, id);
        (moved.Arrival, moved.Departure, moved.Rooms[0].AssignedRoomNumber).ShouldBe((h.Today.AddDays(4), h.Today.AddDays(6), "102"));

        // The right edge changes the length, here by two nights.
        var bar = (await Bars(p, "102").BoundingBoxAsync())!;
        var day = (await Row(p, "102").Locator("[data-stay-track]").BoundingBoxAsync())!.Width / 15;
        await DragAsync(p, (bar.X + bar.Width - 4, bar.Y + bar.Height / 2), (bar.X + bar.Width - 4 + 2 * day, bar.Y + bar.Height / 2));
        form = await OpenModalAsync(p, "Change dates or room");
        await Expect(form.Locator("[data-stay-difference]")).ToHaveTextAsync("+MYR 400.00");
        await Button(form, "Save the change").ClickAsync();
        await ClosedAsync(p);
        (await GetAsync(api, id)).Departure.ShouldBe(h.Today.AddDays(8));
    }

    [Fact]
    public async Task A_drop_on_a_taken_room_or_a_failing_server_puts_the_bar_back()
    {
        var (h, api) = await HotelAsync();
        var id = await BookAsync(api, h, "101", 2, 2);
        await BookAsync(api, h, "102", 2, 2, "Other", "Guest");
        var p = await browser.OpenAsync(SystemRoles.FrontOffice, h);
        await DragAsync(p, await CellAsync(p, "101", 3), await CellAsync(p, "102", 3));
        var form = await OpenModalAsync(p, "Change dates or room");
        await Expect(form.Locator(".alert-danger")).ToContainTextAsync("102");
        await Expect(form.Locator("[data-stay-submit]")).ToHaveTextAsync("Check the price"); // it cannot be saved
        await Button(form.Locator(".modal-footer"), "Close").ClickAsync();
        await ClosedAsync(p);
        await Expect(p.Locator(".stay-ghost")).ToHaveCountAsync(0);

        await p.RouteAsync("**/StayView/Change/**", r => r.AbortAsync());
        await DragAsync(p, await CellAsync(p, "101", 3), await CellAsync(p, "103", 3));
        await Expect(p.Locator(".stay-ghost, .is-moving")).ToHaveCountAsync(0);

        // When the grid itself cannot be loaded, the page says so and offers another try.
        await p.RouteAsync(new Regex(@"/StayView\?"), r => r.AbortAsync());
        await p.GetByRole(AriaRole.Link, new() { Name = "7 days", Exact = true }).ClickAsync();
        await Expect(p.Locator("[data-stay-error]")).ToBeVisibleAsync();
        await p.UnrouteAllAsync();
        await p.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
        await Expect(p.Locator("[data-stay-error]")).ToBeHiddenAsync();
        (await GetAsync(api, id)).Rooms[0].AssignedRoomNumber.ShouldBe("101");
    }

    [Fact]
    public async Task Two_people_booking_the_same_room_get_one_booking_and_one_explanation()
    {
        var (h, _) = await HotelAsync();
        var pages = new[] { await browser.OpenAsync(SystemRoles.FrontOffice, h), await browser.OpenAsync(SystemRoles.FrontOffice, h) };
        foreach (var p in pages)
        {
            await DragAsync(p, await CellAsync(p, "103", 1), await CellAsync(p, "103", 3)); // three nights
            var form = await OpenModalAsync(p, "New reservation");
            await form.GetByLabel("First name").FillAsync("Same");
            await form.GetByLabel("Last name").FillAsync("Room");
        }
        await Task.WhenAll(pages.Select(p => Modal(p).Locator("[data-stay-book]").ClickAsync()));
        var refused = 0;
        foreach (var p in pages)
        {
            await Expect(p.Locator(".swal2-toast, #pms-modal .alert-danger li").First).ToBeVisibleAsync();
            if (await Modal(p).Locator(".alert-danger li").CountAsync() > 0) refused++;
        }
        refused.ShouldBe(1);
        (await h.WithDbAsync(App, db => db.Reservations.Where(r => r.Status == DomainStatus.Confirmed).Select(r => r.Departure.DayNumber - r.Arrival.DayNumber).ToListAsync(Ct))).ShouldBe([3]);
    }

    [Fact]
    public async Task An_unassigned_booking_gets_a_room_by_dragging_or_through_the_form()
    {
        var (h, api) = await HotelAsync();
        var a = await BookAsync(api, h, null, 1, 2, "Una", "Ssigned");
        var b = await BookAsync(api, h, null, 1, 2, "Fran", "Form");
        var p = await browser.OpenAsync(SystemRoles.FrontOffice, h);
        var toggle = p.Locator("[data-stay-unassigned-toggle]");
        await Expect(toggle).ToContainTextAsync("2");
        await toggle.ClickAsync();

        var chip = (await p.Locator(".stay-chip", new() { HasText = "Una" }).BoundingBoxAsync())!;
        await DragAsync(p, (chip.X + 20, chip.Y + 20), await CellAsync(p, "103", 6));
        await Button(await OpenModalAsync(p, "Change dates or room"), "Save the change").ClickAsync();
        await Expect(Bars(p, "103")).ToContainTextAsync("Una");
        (await GetAsync(api, a)).Arrival.ShouldBe(h.Today.AddDays(1)); // the drop chooses the room; the dates stay

        await Expect(toggle).ToContainTextAsync("1");
        await p.Locator(".stay-chip", new() { HasText = "Fran" }).ClickAsync();
        var form = await OpenModalAsync(p, "Change dates or room");
        await form.GetByLabel("Room", new() { Exact = true }).SelectOptionAsync((await RoomAsync(h, "101")).ToString());
        await Button(form, "Check the price").ClickAsync();
        await Button(form, "Save the change").ClickAsync();
        await Expect(Bars(p, "101")).ToContainTextAsync("Fran");
        (await GetAsync(api, b)).Rooms[0].AssignedRoomNumber.ShouldBe("101");
    }

    [Fact]
    public async Task Groups_complimentary_rooms_and_blocks_are_added_from_one_form()
    {
        var (h, _) = await HotelAsync();
        await h.WithDbAsync(App, async db =>
        {
            var plan = new RatePlan(h.PropertyId, "COMP", "Complimentary", RatePlanType.Bar, "MYR");
            plan.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.FrontDesk, false, false, null, null, 90);
            plan.SetPrices([(h.Std, new Money(0, "MYR"), new Money(0, "MYR"), new Money(0, "MYR"))]);
            plan.SetRoomUse(RoomUse.Complimentary);
            db.RatePlans.Add(plan);
            return await db.SaveChangesAsync(Ct);
        });
        var p = await browser.OpenAsync(SystemRoles.Manager, h);

        await p.Mouse.ClickAsync((await CellAsync(p, "101", 1)).X, (await CellAsync(p, "101", 1)).Y);
        var form = await OpenModalAsync(p, "New reservation");
        await Button(form, "Group").ClickAsync();
        await OpenModalAsync(p, "New group booking"); // the room and dates come along
        await Button(form, "Add a room").ClickAsync();
        await Expect(form.Locator("[data-stay-room-row]")).ToHaveCountAsync(2);
        await Expect(form.Locator("[data-stay-book]")).ToHaveTextAsync("Book for MYR 360.00"); // two rooms at the cheapest rate, NONREF
        await form.GetByLabel("Group name").FillAsync("Rotary Club");
        await form.GetByLabel("First name").FillAsync("Gina");
        await form.GetByLabel("Last name").FillAsync("Contact");
        await form.Locator("[data-stay-book]").ClickAsync();
        await ToastAsync(p, "Booked");
        await Expect(Bars(p, "101")).ToContainTextAsync("Gina");
        await Expect(Bars(p, "102")).ToContainTextAsync("Gina");

        await ClosedAsync(p);
        await Expect(Panel(p)).ToContainTextAsync("Gina");
        await p.Keyboard.PressAsync("Escape");
        await Expect(Panel(p)).ToBeHiddenAsync();
        await p.GetByRole(AriaRole.Button, new() { Name = "New", Exact = true }).ClickAsync();
        await p.GetByRole(AriaRole.Button, new() { Name = "Complimentary room" }).ClickAsync();
        await OpenModalAsync(p, "New complimentary room");
        await form.GetByLabel("Room", new() { Exact = true }).SelectOptionAsync($"{h.Std}|{await RoomAsync(h, "103")}");
        await Expect(form.Locator("[data-stay-book]")).ToHaveTextAsync("Book for MYR 0.00");
        await form.GetByLabel("First name").FillAsync("Carl");
        await form.GetByLabel("Last name").FillAsync("Comp");
        await form.Locator("[data-stay-book]").ClickAsync();
        await Expect(Bars(p, "103").Locator(".bi-gift")).ToBeVisibleAsync();

        await Button(Panel(p), "Close").ClickAsync();
        var cell = await CellAsync(p, "201", 2);
        await DragAsync(p, cell, await CellAsync(p, "201", 4));
        await OpenModalAsync(p, "New reservation");
        await Button(form, "Out of order").ClickAsync();
        await OpenModalAsync(p, "Block a room");
        await form.GetByLabel("Reason").FillAsync("Leaking tap");
        await Button(form, "Block the room").ClickAsync();
        await Expect(Bars(p, "201")).ToContainTextAsync("Leaking tap");
        (await h.WithDbAsync(App, db => db.RoomStatusPeriods.Select(x => x.EndDate).SingleAsync(Ct))).ShouldBe(h.Today.AddDays(4));

        await Bars(p, "201").ClickAsync();
        await Button(Panel(p), "Release the block").ClickAsync();
        await p.Locator(".swal2-confirm").ClickAsync();
        await Expect(Bars(p, "201")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Bookings_are_found_and_filters_dim_what_does_not_match()
    {
        var (h, api) = await HotelAsync();
        await BookAsync(api, h, "102", 40, 2, "Zelda", "Fitzmoore");
        await BookAsync(api, h, "101", 1, 2);
        var p = await browser.OpenAsync(SystemRoles.FrontOffice, h);
        await Expect(p.Locator("[data-stay-page]").GetByText("Zelda")).ToHaveCountAsync(0);

        await p.Locator("#stay-search").FillAsync("5550199"); // the phone number of both
        await Expect(p.Locator(".stay-result")).ToHaveCountAsync(2);
        await p.Locator("#stay-search").FillAsync("zelda");
        await Expect(p.Locator(".stay-result")).ToHaveCountAsync(1);
        await p.Locator(".stay-result").ClickAsync();
        await Expect(Bars(p, "102")).ToContainTextAsync("Zelda"); // the calendar moved to her dates
        await Expect(Panel(p)).ToContainTextAsync("Zelda Fitzmoore");
        p.Url.ShouldContain("from=");

        await Button(Panel(p), "Close").ClickAsync();
        await p.GetByRole(AriaRole.Link, new() { Name = "Today", Exact = true }).ClickAsync();
        await Expect(Bars(p, "101")).ToHaveCountAsync(1);
        await p.GetByLabel("Status", new() { Exact = true }).SelectOptionAsync("CheckedIn");
        await Expect(Bars(p, "101")).ToHaveClassAsync(new Regex("is-dim"));
        await p.GetByLabel("Floor", new() { Exact = true }).SelectOptionAsync("2");
        await Expect(p.Locator(".stay-row")).ToHaveCountAsync(1);
        await p.GetByRole(AriaRole.Link, new() { Name = "Clear filters" }).ClickAsync();
        await Expect(p.Locator(".stay-row")).ToHaveCountAsync(4);

        await Bars(p, "101").HoverAsync();
        await Expect(p.Locator("#stay-tip")).ToContainTextAsync("Balance due: MYR 400.00");
    }

    [Fact]
    public async Task Everything_a_drag_does_can_be_done_with_the_keyboard()
    {
        var (h, api) = await HotelAsync();
        var id = await BookAsync(api, h, "101", 2, 2);
        var p = await browser.OpenAsync(SystemRoles.FrontOffice, h);
        await Bars(p, "101").FocusAsync();
        await p.Keyboard.PressAsync("Enter");
        var change = Button(Panel(p), "Change dates or room");
        await change.FocusAsync();
        await p.Keyboard.PressAsync("Enter");
        var form = await OpenModalAsync(p, "Change dates or room");
        var departure = form.Locator("#Departure-picker");
        await departure.FillAsync(h.Today.AddDays(5).ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture));
        await departure.PressAsync("Tab");
        await Button(form, "Check the price").FocusAsync();
        await p.Keyboard.PressAsync("Enter");
        await Expect(form.Locator("[data-stay-difference]")).ToHaveTextAsync("+MYR 200.00");
        await Button(form, "Save the change").FocusAsync();
        await p.Keyboard.PressAsync("Enter");
        await ToastAsync(p, "Betty");
        (await GetAsync(api, id)).Departure.ShouldBe(h.Today.AddDays(5));
    }

    [Fact]
    public async Task On_a_tablet_a_swipe_scrolls_and_hold_then_drag_moves_a_booking()
    {
        var (h, api) = await HotelAsync();
        await BookAsync(api, h, "101", 1, 2);
        var p = await browser.OpenAsync(SystemRoles.FrontOffice, h, touch: true, width: 1024, height: 768);
        (await p.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth")).ShouldBeTrue();
        var cdp = await p.Context.NewCDPSessionAsync(p);
        Task Touch(string type, (float X, float Y)? at) => cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
        {
            ["type"] = type, ["touchPoints"] = at is { } a ? new object[] { new Dictionary<string, object> { ["x"] = a.X, ["y"] = a.Y } } : [],
        });
        async Task Gesture(int hold)
        {
            var (from, to) = (await CellAsync(p, "101", 2), await CellAsync(p, "102", 2));
            await Touch("touchStart", from);
            await p.WaitForTimeoutAsync(hold);
            for (var i = 1; i <= 6; i++) await Touch("touchMove", (from.X, from.Y + (to.Y - from.Y) * i / 6));
            await Touch("touchEnd", null);
        }
        await Gesture(0);
        await p.WaitForTimeoutAsync(500);
        await Expect(Modal(p)).ToBeHiddenAsync();
        await Gesture(500);
        await Button(await OpenModalAsync(p, "Change dates or room"), "Save the change").ClickAsync();
        await Expect(Bars(p, "102")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Housekeeping_sees_names_without_money_and_can_only_mark_rooms()
    {
        var (h, api) = await HotelAsync();
        await BookAsync(api, h, "101", 1, 2);
        var p = await browser.OpenAsync(SystemRoles.Housekeeping, h);
        await Expect(Bars(p, "101")).ToContainTextAsync("Betty Booked");
        foreach (var hidden in new[] { "#stay-search", "[data-stay-unassigned-toggle]", ".stay-toolbar #stay-source", ".stay-row .stay-due", "[data-stay-page] .dropdown-toggle" })
            await Expect(p.Locator(hidden)).ToHaveCountAsync(0);
        await Bars(p, "101").HoverAsync();
        await Expect(p.Locator("#stay-tip")).ToContainTextAsync("Betty Booked");
        (await p.Locator("#stay-tip").TextContentAsync())!.ShouldNotContain("MYR");
        await Bars(p, "101").ClickAsync();
        await p.Mouse.ClickAsync((await CellAsync(p, "103", 5)).X, (await CellAsync(p, "103", 5)).Y);
        await Expect(Panel(p)).ToBeHiddenAsync();
        await Expect(Modal(p)).ToBeHiddenAsync();

        await Row(p, "102").Locator(".stay-hk").ClickAsync();
        var form = await OpenModalAsync(p, "Room 102");
        await form.GetByLabel("Dirty").CheckAsync();
        await Button(form, "Save").ClickAsync();
        await Expect(Row(p, "102").Locator(".stay-hk")).ToContainTextAsync("Dirty");
    }

    /// <summary>A 1 × 1 PNG.</summary>
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
}
