using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Pms.Application.Security;
using Pms.Contracts.Rates;
using Pms.IntegrationTests.Infrastructure;
using static Microsoft.Playwright.Assertions;

namespace Pms.E2ETests;

/// <summary>Choosing nights on the availability calendar, in a real browser. Each test has a hotel of its own: 3 STD rooms and 1 ONE room.</summary>
[Collection(BrowserCollection.Name)]
public sealed class AvailabilityTests(BrowserFixture browser)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(ReservationHotel Hotel, HttpClient Api)> HotelAsync()
    {
        var h = await ReservationHotel.CreateAsync(browser.App);
        return (h, await browser.App.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, h.PropertyId));
    }

    private async Task<IPage> OpenAsync(ReservationHotel h, bool touch = false, int width = 1440)
    {
        var p = await browser.OpenAsync(SystemRoles.FrontOffice, h, touch, width);
        await p.GotoAsync("/Reservations/Availability");
        await p.Locator("[data-avail-grid]").WaitForAsync();
        return p;
    }

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");
    private static ILocator Cell(IPage p, Guid type, DateOnly date) => p.Locator($"[data-avail-type='{type}'] .avail-cell[data-date='{Iso(date)}']");
    private static ILocator Night(IPage p, Guid type, DateOnly date) => Cell(p, type, date).Locator("[data-avail-pick]");
    private static ILocator Bar(IPage p) => p.Locator("[data-avail-bar]");

    private static async Task DragAsync(IPage p, ILocator from, ILocator to)
    {
        var a = (await from.BoundingBoxAsync())!;
        var b = (await to.BoundingBoxAsync())!;
        await p.Mouse.MoveAsync(a.X + a.Width / 2, a.Y + a.Height / 2);
        await p.Mouse.DownAsync();
        await p.Mouse.MoveAsync(b.X + b.Width / 2, b.Y + b.Height / 2, new() { Steps = 8 });
        await p.Mouse.UpAsync();
    }

    [Fact]
    public async Task Dragging_over_nights_books_that_stay()
    {
        var (h, _) = await HotelAsync();
        var p = await OpenAsync(h);
        var d = h.Today.AddDays(2);

        await DragAsync(p, Cell(p, h.Std, d), Cell(p, h.Std, d.AddDays(2)));
        await Expect(p.Locator(".is-chosen")).ToHaveCountAsync(3);
        await Expect(Bar(p)).ToContainTextAsync("3 nights, 3 rooms free");
        await Bar(p).GetByRole(AriaRole.Link, new() { Name = "Book" }).ClickAsync();
        await Expect(p).ToHaveURLAsync(new Regex($"/Reservations/New\\?arrival={Iso(d)}&departure={Iso(d.AddDays(3))}&roomTypeId={h.Std}"));
    }

    [Fact]
    public async Task Two_clicks_choose_a_stay_that_warns_of_restrictions_and_can_be_held()
    {
        var (h, api) = await HotelAsync();
        var d = h.Today.AddDays(2);
        (await api.PostAsJsonAsync("/api/v1/rates/restrictions",
            new SetRestrictionsRequest { RatePlanId = h.Bar, RoomTypeIds = [h.Std], From = d, To = d, MinStay = 4 }, Ct)).EnsureSuccessStatusCode();
        var p = await OpenAsync(h);

        await Night(p, h.Std, d).ClickAsync();
        await Expect(Bar(p)).ToContainTextAsync("1 night, 3 rooms free");
        await Expect(Bar(p)).ToContainTextAsync("need at least 4 nights");
        await Night(p, h.Std, d.AddDays(3)).ClickAsync();
        await Expect(Bar(p)).ToContainTextAsync("4 nights");
        await Expect(Bar(p).Locator("[data-avail-note]")).ToHaveTextAsync("");

        await Bar(p).GetByRole(AriaRole.Button, new() { Name = "Hold rooms" }).ClickAsync();
        var form = p.Locator("#pms-modal");
        await Expect(form.Locator("input[name=Departure]")).ToHaveValueAsync(Iso(d.AddDays(4)));
        await form.GetByLabel("Reason").FillAsync("Family still deciding");
        await form.GetByRole(AriaRole.Button, new() { Name = "Hold", Exact = true }).ClickAsync();
        await Expect(Cell(p, h.Std, d.AddDays(3))).ToHaveAttributeAsync("data-left", "2");
        await Expect(Bar(p)).ToBeHiddenAsync();
    }

    [Fact]
    public async Task A_stay_across_a_full_night_cannot_be_booked()
    {
        var (h, api) = await HotelAsync();
        var d = h.Today.AddDays(2);
        (await api.PostAsJsonAsync("/api/v1/reservations", h.Booking(d.AddDays(1), 1, h.One), Ct)).EnsureSuccessStatusCode();
        var p = await OpenAsync(h);

        await DragAsync(p, Cell(p, h.One, d), Cell(p, h.One, d.AddDays(2)));
        await Expect(Bar(p)).ToContainTextAsync("Full on ");
        await Expect(Cell(p, h.One, d.AddDays(1))).ToHaveClassAsync(new Regex("is-blocked"));
        await Expect(Bar(p).Locator("[data-avail-book]")).ToHaveAttributeAsync("aria-disabled", "true");
        await Expect(Bar(p).Locator("[data-avail-hold]")).ToBeDisabledAsync();
        await p.Keyboard.PressAsync("Escape");
        await Expect(Bar(p)).ToBeHiddenAsync();
    }

    [Fact]
    public async Task A_change_elsewhere_updates_the_numbers_and_keeps_the_chosen_nights()
    {
        var (h, api) = await HotelAsync();
        var p = await OpenAsync(h);
        var d = h.Today.AddDays(2);
        await Night(p, h.Std, d).ClickAsync();
        await Expect(Bar(p)).ToContainTextAsync("3 rooms free");

        // The browser cannot reach the hub here, so the message realtime.js would pass on is raised by hand.
        (await api.PostAsJsonAsync("/api/v1/reservations", h.Booking(d, 1), Ct)).EnsureSuccessStatusCode();
        await p.EvaluateAsync("document.dispatchEvent(new CustomEvent('pms:staysChanged'))");
        await Expect(Bar(p)).ToContainTextAsync("2 rooms free");
        await Expect(Cell(p, h.Std, d)).ToHaveClassAsync(new Regex("is-chosen"));
    }

    [Fact]
    public async Task Keyboard_breakdown_and_month_work_and_a_phone_does_not_scroll_sideways()
    {
        var (h, api) = await HotelAsync();
        var d = h.Today;
        (await api.PostAsJsonAsync("/api/v1/reservations", h.Booking(d, 1), Ct)).EnsureSuccessStatusCode();
        var p = await OpenAsync(h);

        await Night(p, h.Std, d).FocusAsync();
        await p.Keyboard.PressAsync("ArrowRight");
        await Expect(Night(p, h.Std, d.AddDays(1))).ToBeFocusedAsync();
        await p.Keyboard.PressAsync("Enter");
        await p.Keyboard.PressAsync("ArrowRight");
        await p.Keyboard.PressAsync("Enter");
        await Expect(Bar(p)).ToContainTextAsync("2 nights");

        var sold = p.Locator($"[data-avail-type='{h.Std}'] [data-avail-detail]").Filter(new() { HasText = "Sold" });
        await Expect(sold).ToBeHiddenAsync();
        await p.Locator($"[data-avail-type='{h.Std}'] [data-avail-toggle]").ClickAsync();
        await Expect(sold.Locator("td").First).ToHaveTextAsync("1");

        await p.GetByRole(AriaRole.Link, new() { Name = "Month", Exact = true }).ClickAsync();
        await Expect(p.Locator(".avail-month .is-today")).ToHaveCountAsync(1);
        // The first column keeps its own look: the shared rule for scrolling tables would paint it white and pin it.
        await Expect(p.Locator(".avail-month tbody tr").Last.Locator("td").First).ToHaveCSSAsync("position", "static");
        await Expect(Bar(p)).ToBeHiddenAsync();
        await p.Locator(".avail-month .is-today a").ClickAsync();
        await Expect(sold).ToBeVisibleAsync(); // the open breakdown is remembered

        var phone = await OpenAsync(h, touch: true, width: 360);
        foreach (var view in new[] { "grid", "month" })
        {
            await phone.GotoAsync($"/Reservations/Availability?view={view}");
            Assert.True(await phone.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"), $"{view} scrolls sideways");
        }
    }
}
