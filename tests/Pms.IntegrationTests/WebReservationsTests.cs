using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Pms.Contracts.Common;
using Pms.Contracts.Reservations;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Phase 4 screens end to end: browser => MVC => typed API client => Pms.Api => PostgreSQL, each test in its own hotel.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebReservationsTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> SignedInWeb(ReservationHotel h)
    {
        var client = app.WebClient();
        await WebForms.LoginAsync(client, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/");
        (await PostFormAsync(client, "/Account/SwitchProperty", token, new Dictionary<string, string> { ["propertyId"] = h.PropertyId.ToString() }))
            .StatusCode.ShouldBeOneOf(HttpStatusCode.Redirect, HttpStatusCode.OK);
        return client;
    }

    private Task<HttpClient> Api(ReservationHotel h) => app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, h.PropertyId);

    private static Task<HttpResponseMessage> PostFormAsync(HttpClient client, string url, string token, IEnumerable<KeyValuePair<string, string>> fields, bool ajax = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields.Append(new("__RequestVerificationToken", token))) };
        if (ajax) request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return client.SendAsync(request, Ct);
    }

    private static async Task<string> PageAsync(HttpClient client, string url, bool ajax = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (ajax) request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        var response = await client.SendAsync(request, Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{url}: {html[..Math.Min(600, html.Length)]}");
        return html;
    }

    private static string D(DateOnly d) => d.ToString("yyyy-MM-dd");

    private static async Task<CreateReservationResponse> BookAsync(HttpClient api, CreateReservationRequest r)
    {
        var response = await api.PostAsJsonAsync("/api/v1/reservations", r, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CreateReservationResponse>(Ct))!;
    }

    [Fact]
    public async Task Every_reservation_screen_renders()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var api = await Api(h);
        var arrival = h.Today.AddDays(5);
        var res = await BookAsync(api, h.Booking(arrival, 2));
        var group = (await (await api.PostAsJsonAsync("/api/v1/groups",
            new GroupRequest($"W{Guid.NewGuid():N}"[..8], "Web group", arrival, arrival.AddDays(2), null, h.Bar), Ct)).Content.ReadFromJsonAsync<GroupResponse>(Ct))!;

        var calendar = await PageAsync(web, $"/Reservations/Availability?from={D(h.Today)}&days=7");
        calendar.ShouldContain("STD");
        calendar.ShouldContain("Occupancy");

        (await web.GetAsync("/Reservations", Ct)).Headers.Location!.ToString().ShouldContain("/Reservations/Reservations");
        (await PageAsync(web, "/Reservations/Reservations")).ShouldContain("New booking");
        var list = await PageAsync(web, "/Reservations/Reservations?status=Confirmed", ajax: true);
        list.ShouldContain(res.ConfirmationNumber);
        list.ShouldNotContain("<html");

        (await PageAsync(web, "/Reservations/Reservations/New")).ShouldContain("Find rooms");
        var step2 = await PageAsync(web, $"/Reservations/Reservations/New?arrival={D(arrival)}&departure={D(arrival.AddDays(2))}&adults=2");
        step2.ShouldContain("The only suite");
        step2.ShouldContain("MYR 400.00");
        var step3 = await PageAsync(web, $"/Reservations/Reservations/New?arrival={D(arrival)}&departure={D(arrival.AddDays(2))}&adults=2&roomTypeId={h.Std}&ratePlanId={h.Bar}");
        step3.ShouldContain("Confirm booking");
        step3.ShouldContain("Free until 24 h before");

        var details = await PageAsync(web, $"/Reservations/Reservations/Details/{res.Id}");
        details.ShouldContain(res.ConfirmationNumber);
        details.ShouldContain("MYR 200.00");
        details.ShouldContain("Modify");
        (await PageAsync(web, $"/Reservations/Reservations/Edit/{res.Id}")).ShouldContain("Save changes");
        (await PageAsync(web, $"/Reservations/Reservations/Cancel/{res.Id}", ajax: true)).ShouldContain("Cancelling now is free of charge.");

        (await PageAsync(web, "/Reservations/Groups")).ShouldContain(group.Code);
        var groupPage = await PageAsync(web, $"/Reservations/Groups/Details/{group.Id}");
        groupPage.ShouldContain("Block and pickup");
        groupPage.ShouldContain("Rooming list import");
        (await PageAsync(web, "/Reservations/Groups/Create", ajax: true)).ShouldContain("New group");

        (await PageAsync(web, "/Reservations/Holds")).ShouldContain("Hold rooms");
        (await PageAsync(web, "/Reservations/Holds/Create", ajax: true)).ShouldContain("Hold for (hours)");
        (await PageAsync(web, "/Reservations/Waitlist")).ShouldContain("Add request");
        (await PageAsync(web, "/Reservations/Waitlist/Create", ajax: true)).ShouldContain("Contact name");
        (await PageAsync(web, "/Reservations/Waitlist/LostDemand")).ShouldContain("Record denial or regret");
        (await PageAsync(web, "/Reservations/Allocations")).ShouldContain("Channel allocations");
        (await PageAsync(web, "/Reservations/Allocations/Set", ajax: true)).ShouldContain("Release (days before arrival)");
        (await PageAsync(web, "/Reservations/Reservations/GuestLookup?term=Booker")).ShouldContain("Booker");
    }

    private static string Cell(string html, Guid type, DateOnly date)
    {
        var row = html[html.IndexOf($"data-avail-type=\"{type}\"", StringComparison.Ordinal)..];
        var cell = row[row.IndexOf($"data-date=\"{D(date)}\"", StringComparison.Ordinal)..];
        return cell[..cell.IndexOf("</td>", StringComparison.Ordinal)];
    }

    [Fact]
    public async Task The_availability_calendar_shows_rooms_prices_restrictions_and_the_month()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var api = await Api(h);
        var night = h.Today.AddDays(3);
        await BookAsync(api, h.Booking(night, 1));
        await BookAsync(api, h.Booking(night, 1, h.One));
        (await api.PostAsJsonAsync("/api/v1/rates/restrictions", new Pms.Contracts.Rates.SetRestrictionsRequest
        {
            RatePlanId = h.Bar, RoomTypeIds = [h.Std], From = night, To = night, MinStay = 3, ClosedToArrival = true,
        }, Ct)).EnsureSuccessStatusCode();

        // The first plan's prices and restrictions show without asking; an AJAX call gets the calendar only.
        var url = $"/Reservations/Availability?from={D(h.Today)}&days=7&view=grid";
        var grid = await PageAsync(web, url, ajax: true);
        grid.ShouldNotContain("<html");
        var std = Cell(grid, h.Std, night);
        std.ShouldContain("data-left=\"2\"");
        std.ShouldContain("data-min=\"3\"");
        std.ShouldContain("data-cta=\"true\"");
        std.ShouldContain("MYR 200.00");
        std.ShouldContain($"departure={D(night.AddDays(1))}");
        var full = Cell(grid, h.One, night);
        full.ShouldContain("data-left=\"0\"");
        full.ShouldNotContain("href=");

        var plain = Cell(await PageAsync(web, url + "&rates=none"), h.Std, night);
        plain.ShouldContain("data-left=\"2\"");
        plain.ShouldNotContain("MYR");
        plain.ShouldNotContain("data-cta=\"true\"");

        var one = await PageAsync(web, url + $"&roomTypeId={h.One}");
        one.ShouldContain($"data-avail-type=\"{h.One}\"");
        one.ShouldNotContain($"data-avail-type=\"{h.Std}\"");

        // The month page counts the house: 4 rooms, 2 sold, so the cheapest room left is a STD.
        var month = await PageAsync(web, $"/Reservations/Availability?from={D(night)}&view=month");
        month.ShouldContain($"{night.ToString("ddd d MMM", System.Globalization.CultureInfo.InvariantCulture)}: 2 left, 50% occupied, from MYR 200");

        (await PageAsync(web, $"/Reservations/Holds/Create?roomTypeId={h.Std}&arrival={D(night)}&departure={D(night.AddDays(4))}", ajax: true))
            .ShouldContain($"value=\"{D(night.AddDays(4))}\"");
    }

    private static Dictionary<string, string> BookingForm(ReservationHotel h, DateOnly arrival, int nights, decimal expected) => new()
    {
        ["Arrival"] = D(arrival), ["Departure"] = D(arrival.AddDays(nights)), ["Adults"] = "2", ["Children"] = "0", ["Rooms"] = "1",
        ["RoomTypeId"] = h.Std.ToString(), ["RatePlanId"] = h.Bar.ToString(), ["ExpectedTotal"] = expected.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["NewFirstName"] = "Walk", ["NewLastName"] = $"In{Guid.NewGuid():N}"[..10], ["NewEmail"] = $"walk.{Guid.NewGuid():N}@example.com",
        ["Status"] = "Confirmed", ["Guarantee"] = "CardOnFile", ["SpecialRequests"] = "Quiet room",
    };

    [Fact]
    public async Task The_wizard_books_with_a_new_guest_and_reports_a_changed_price()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var arrival = h.Today.AddDays(9);
        var url = $"/Reservations/Reservations/New?arrival={D(arrival)}&departure={D(arrival.AddDays(2))}&roomTypeId={h.Std}&ratePlanId={h.Bar}";
        var token = await WebForms.GetAntiforgeryTokenAsync(web, url);

        // The guest was shown 350, the quote is 400: nothing is booked and the page says why.
        var changed = await PostFormAsync(web, "/Reservations/Reservations/New", token, BookingForm(h, arrival, 2, 350m));
        changed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await changed.Content.ReadAsStringAsync(Ct)).ShouldContain("price");

        var booked = await PostFormAsync(web, "/Reservations/Reservations/New", token, BookingForm(h, arrival, 2, 400m));
        booked.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        booked.Headers.Location!.ToString().ShouldStartWith("/Reservations/Reservations/Details/");

        var api = await Api(h);
        var list = (await api.GetFromJsonAsync<PagedResponse<ReservationListItem>>("/api/v1/reservations", Ct))!;
        var item = list.Items.Single();
        item.ShouldSatisfyAllConditions(x => x.Total.ShouldBe(400m), x => x.BookerName.ShouldStartWith("In"));
        var detail = (await api.GetFromJsonAsync<ReservationResponse>($"/api/v1/reservations/{item.Id}", Ct))!;
        detail.SpecialRequests.ShouldBe("Quiet room");

        // Cancel through the modal.
        var detailsPage = await PageAsync(web, $"/Reservations/Reservations/Details/{item.Id}");
        var cancelToken = await WebForms.GetAntiforgeryTokenAsync(web, $"/Reservations/Reservations/Details/{item.Id}");
        detailsPage.ShouldContain("Cancel");
        var cancel = await PostFormAsync(web, $"/Reservations/Reservations/Cancel/{item.Id}", cancelToken,
            new Dictionary<string, string> { ["Reason"] = "Guest phoned", ["Title"] = "Cancel reservation", ["Button"] = "Cancel", ["ButtonCss"] = "btn-danger" }, ajax: true);
        cancel.StatusCode.ShouldBe(HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync(Ct));
        (await cancel.Content.ReadAsStringAsync(Ct)).ShouldContain("cancelled free of charge");
        (await api.GetFromJsonAsync<ReservationResponse>($"/api/v1/reservations/{item.Id}", Ct))!.Status.ShouldBe(ReservationStatus.Cancelled);
    }

    [Fact]
    public async Task The_wizard_needs_a_guest_and_shows_api_refusals_on_the_form()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var arrival = h.Today.AddDays(12);
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Reservations/Reservations/New");
        var form = BookingForm(h, arrival, 1, 200m);
        form.Remove("NewFirstName");
        var noGuest = await PostFormAsync(web, "/Reservations/Reservations/New", token, form);
        noGuest.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await noGuest.Content.ReadAsStringAsync(Ct)).ShouldContain("Choose a guest");

        // Sold out: the one-room type is booked, so the API's no_availability message lands on the form.
        await BookAsync(await Api(h), h.Booking(arrival, 1, h.One));
        var sold = BookingForm(h, arrival, 1, 300m);
        sold["RoomTypeId"] = h.One.ToString();
        var refused = await PostFormAsync(web, "/Reservations/Reservations/New", token, sold);
        refused.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("Not enough rooms");
    }

    [Fact]
    public async Task Group_block_and_rooming_list_work_through_the_web()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var api = await Api(h);
        var arrival = h.Today.AddDays(40);
        var group = (await (await api.PostAsJsonAsync("/api/v1/groups",
            new GroupRequest($"W{Guid.NewGuid():N}"[..8], "Web wedding", arrival, arrival.AddDays(1), null, h.Bar), Ct)).Content.ReadFromJsonAsync<GroupResponse>(Ct))!;
        var page = $"/Reservations/Groups/Details/{group.Id}";
        var token = await WebForms.GetAntiforgeryTokenAsync(web, page);

        var blocks = await PostFormAsync(web, $"/Reservations/Groups/Blocks/{group.Id}", token, new Dictionary<string, string>
        {
            ["cells[0].RoomTypeId"] = h.Std.ToString(), ["cells[0].Date"] = D(arrival), ["cells[0].Rooms"] = "2",
            ["cells[1].RoomTypeId"] = h.One.ToString(), ["cells[1].Date"] = D(arrival), ["cells[1].Rooms"] = "0",
        });
        blocks.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await api.GetFromJsonAsync<GroupPickupResponse>($"/api/v1/groups/{group.Id}/pickup", Ct))!.Blocked.ShouldBe(2);

        var csv = new ByteArrayContent(Encoding.UTF8.GetBytes($"FirstName,LastName,Email,RoomType\nAna,Lee,ana.{Guid.NewGuid():N}@example.com,STD\n"));
        csv.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        var upload = new MultipartFormDataContent { { csv, "file", "list.csv" }, { new StringContent(token), "__RequestVerificationToken" } };
        var preview = await web.PostAsync($"/Reservations/Groups/RoomingList/{group.Id}", upload, Ct);
        var html = await preview.Content.ReadAsStringAsync(Ct);
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, html[..Math.Min(500, html.Length)]);
        html.ShouldContain("Import 1 reservation(s)");
        var content = System.Text.RegularExpressions.Regex.Match(html, "name=\"content\" value=\"([^\"]+)\"").Groups[1].Value;
        content.ShouldNotBeEmpty();

        var commit = await PostFormAsync(web, $"/Reservations/Groups/CommitRoomingList/{group.Id}", token,
            new Dictionary<string, string> { ["content"] = content, ["fileName"] = "list.csv" });
        commit.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await commit.Content.ReadAsStringAsync(Ct)).ShouldContain("Booked:");
        (await api.GetFromJsonAsync<GroupPickupResponse>($"/api/v1/groups/{group.Id}/pickup", Ct))!.Picked.ShouldBe(1);
    }

    [Fact]
    public async Task Housekeeping_sees_no_reservations_menu_and_is_refused()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var user = await app.CreateUserAsync(Pms.Application.Security.SystemRoles.Housekeeping, [h.PropertyId]);
        var web = app.WebClient();
        await WebForms.LoginAsync(web, user.UserName, PmsAppFixture.DefaultPassword);
        var home = await (await web.GetAsync("/", Ct)).Content.ReadAsStringAsync(Ct);
        home.ShouldNotContain("/Reservations/Availability");
        var response = await web.GetAsync("/Reservations/Reservations", Ct);
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.Redirect, HttpStatusCode.Forbidden);
        if (response.StatusCode == HttpStatusCode.Redirect) response.Headers.Location!.ToString().ShouldContain("AccessDenied");
    }
}
