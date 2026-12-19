using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reservations;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using R = Pms.Domain.Reservations;

namespace Pms.IntegrationTests;

/// <summary>Phase 6 screens end to end: browser => MVC => FrontDeskApiClient => Pms.Api => PostgreSQL, each test in its own hotel.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebFrontDeskTests(PmsAppFixture app)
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

    private async Task<HttpClient> Api(ReservationHotel h)
    {
        var c = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, h.PropertyId);
        var s = (await c.GetFromJsonAsync<FrontDeskSettings>("/api/v1/front-desk/settings", Ct))!;
        (await c.PutAsJsonAsync("/api/v1/front-desk/settings", new UpdateFrontDeskSettingsRequest(s.NoShowCutoffTime, s.AutoAssignTime, IdRequirement.None,
            false, true, s.IncidentalHoldPerNight, "Check-out is at noon.", s.BalanceAlertThreshold), Ct)).IsSuccessStatusCode.ShouldBeTrue();
        return c;
    }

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

    private static async Task<Guid> BookAsync(HttpClient api, CreateReservationRequest r)
    {
        var response = await api.PostAsJsonAsync("/api/v1/reservations", r, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CreateReservationResponse>(Ct))!.Id;
    }

    private Task<Guid> LineAsync(ReservationHotel h, Guid id) =>
        h.WithDbAsync(app, db => db.ReservationRooms.Where(l => l.ReservationId == id).Select(l => l.Id).SingleAsync(Ct));

    private Task<R.ReservationStatus> StatusAsync(ReservationHotel h, Guid id) =>
        h.WithDbAsync(app, db => db.Reservations.Where(r => r.Id == id).Select(r => r.Status).SingleAsync(Ct));

    [Fact]
    public async Task Dashboard_and_lists_render_and_a_room_is_assigned_through_the_modal()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var api = await Api(h);
        var web = await SignedInWeb(h);
        var id = await BookAsync(api, h.Booking(h.Today, 1));
        var number = (await api.GetFromJsonAsync<ReservationResponse>($"/api/v1/reservations/{id}", Ct))!.ConfirmationNumber;

        var dash = await PageAsync(web, "/FrontDesk");
        dash.ShouldContain("Auto-assign tomorrow");
        dash.ShouldContain("1 without a room");
        var arrivals = await PageAsync(web, "/FrontDesk/Lists/Arrivals");
        arrivals.ShouldContain(number);
        arrivals.ShouldContain("Unassigned");
        (await PageAsync(web, "/FrontDesk/Lists/Arrivals?unassigned=true", ajax: true)).ShouldNotContain("<html");
        foreach (var page in new[] { "/FrontDesk/Lists/InHouse", "/FrontDesk/Lists/Departures", "/FrontDesk/Lists/NoShows", "/FrontDesk/WalkIn" })
            await PageAsync(web, page);

        var line = await LineAsync(h, id);
        var modal = await PageAsync(web, $"/FrontDesk/Assign?reservationId={id}&lineId={line}", ajax: true);
        modal.ShouldContain("101");
        var room = await h.WithDbAsync(app, db => db.Rooms.Where(r => r.RoomNumber == "102").Select(r => r.Id).SingleAsync(Ct));
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/FrontDesk");
        var saved = await PostFormAsync(web, "/FrontDesk/Assign", token, new Dictionary<string, string>
        {
            ["ReservationId"] = id.ToString(), ["LineId"] = line.ToString(), ["RoomId"] = room.ToString(),
        }, ajax: true);
        (await saved.Content.ReadAsStringAsync(Ct)).ShouldContain("Room 102 assigned");

        (await PageAsync(web, $"/Reservations/Reservations/Details/{id}")).ShouldContain("Check in");
    }

    [Fact]
    public async Task The_check_in_page_shows_the_failed_checks_then_checks_in_and_the_check_out_page_settles()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var api = await Api(h);
        var web = await SignedInWeb(h);
        var id = await BookAsync(api, h.Booking(h.Today, 1));

        var page = await PageAsync(web, $"/FrontDesk/CheckIn/Index/{id}");
        page.ShouldContain("Rooms assigned");
        page.ShouldContain("Assign a room");

        var token = await WebForms.GetAntiforgeryTokenAsync(web, $"/FrontDesk/CheckIn/Index/{id}");
        var refused = await PostFormAsync(web, $"/FrontDesk/CheckIn/Index/{id}", token, new Dictionary<string, string>());
        refused.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("Assign a room to room 1");
        (await StatusAsync(h, id)).ShouldBe(R.ReservationStatus.Confirmed);

        var room = await h.WithDbAsync(app, db => db.Rooms.Where(r => r.RoomNumber == "103").Select(r => r.Id).SingleAsync(Ct));
        (await api.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/rooms/{await LineAsync(h, id)}/assign", new AssignRoomRequest(room, null), Ct))
            .IsSuccessStatusCode.ShouldBeTrue();
        var done = await PostFormAsync(web, $"/FrontDesk/CheckIn/Index/{id}", token, new Dictionary<string, string> { ["Form.CardToken"] = "tok_visa_4242" });
        done.StatusCode.ShouldBe(HttpStatusCode.Redirect, await done.Content.ReadAsStringAsync(Ct));
        (await StatusAsync(h, id)).ShouldBe(R.ReservationStatus.CheckedIn);
        (await PageAsync(web, done.Headers.Location!.ToString())).ShouldContain("Registration card");
        var card = await web.GetAsync($"/FrontDesk/CheckIn/RegistrationCard/{id}", Ct);
        card.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");

        // Tonight's charge, then check out (early, the stay ends tomorrow) with the card hold.
        (await api.PostAsJsonAsync("/api/v1/billing/room-charges", new Pms.Contracts.Billing.RoomChargeRunRequest(null), Ct)).IsSuccessStatusCode.ShouldBeTrue();
        var summary = (await api.GetFromJsonAsync<CheckOutSummary>($"/api/v1/front-desk/reservations/{id}/check-out", Ct))!;
        var w = summary.Windows.Single();
        var checkout = await PageAsync(web, $"/FrontDesk/CheckOut/Index/{id}");
        checkout.ShouldContain("Capture the card hold");
        checkout.ShouldContain("leaving before the departure date");

        token = await WebForms.GetAntiforgeryTokenAsync(web, $"/FrontDesk/CheckOut/Index/{id}");
        var outResponse = await PostFormAsync(web, $"/FrontDesk/CheckOut/Index/{id}", token, new Dictionary<string, string>
        {
            ["EarlyDepartureReason"] = "Plans changed",
            ["Windows[0].FolioId"] = w.FolioId.ToString(), ["Windows[0].WindowNumber"] = "1", ["Windows[0].Method"] = "Card",
            ["Windows[0].Amount"] = "200.00", ["Windows[0].UsePreAuthorization"] = "true",
        });
        outResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect, await outResponse.Content.ReadAsStringAsync(Ct));
        (await StatusAsync(h, id)).ShouldBe(R.ReservationStatus.CheckedOut);
        (await PageAsync(web, outResponse.Headers.Location!.ToString())).ShouldContain("Invoices issued");
    }

    [Fact]
    public async Task A_walk_in_from_the_web_form_ends_checked_in()
    {
        var h = await ReservationHotel.CreateAsync(app);
        await Api(h);
        var web = await SignedInWeb(h);
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/FrontDesk/WalkIn");

        var missing = await PostFormAsync(web, "/FrontDesk/WalkIn", token, new Dictionary<string, string>
        {
            ["RoomTypeId"] = h.Std.ToString(), ["RatePlanId"] = h.Bar.ToString(), ["Nights"] = "1", ["Adults"] = "1",
        });
        (await missing.Content.ReadAsStringAsync(Ct)).ShouldContain("Pick an existing guest or enter the new guest");

        var response = await PostFormAsync(web, "/FrontDesk/WalkIn", token, new Dictionary<string, string>
        {
            ["RoomTypeId"] = h.Std.ToString(), ["RatePlanId"] = h.Bar.ToString(), ["Nights"] = "1", ["Adults"] = "1", ["ExpectedTotal"] = "200",
            ["FirstName"] = "Webb", ["LastName"] = "Walker", ["Nationality"] = "AU", ["Payment"] = "Cash", ["PaymentAmount"] = "200",
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync(Ct));
        var walkIn = await h.WithDbAsync(app, db => (from r in db.Reservations
                                                      join g in db.Guests on r.BookerGuestId equals g.Id
                                                      where g.LastName == "Walker"
                                                      select r).SingleAsync(Ct));
        walkIn.Status.ShouldBe(R.ReservationStatus.CheckedIn);
        response.Headers.Location!.ToString().ShouldContain(walkIn.Id.ToString());
    }

    [Fact]
    public async Task A_walk_in_for_two_adults_takes_the_second_adult_and_their_document_from_the_form()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var api = await Api(h);
        var s = (await api.GetFromJsonAsync<FrontDeskSettings>("/api/v1/front-desk/settings", Ct))!;
        (await api.PutAsJsonAsync("/api/v1/front-desk/settings", new UpdateFrontDeskSettingsRequest(s.NoShowCutoffTime, s.AutoAssignTime,
            IdRequirement.AllAdults, false, true, s.IncidentalHoldPerNight, s.RegistrationTerms, s.BalanceAlertThreshold), Ct)).IsSuccessStatusCode.ShouldBeTrue();
        var web = await SignedInWeb(h);

        var form = await PageAsync(web, "/FrontDesk/WalkIn");
        form.ShouldContain("Other guests in the room");
        form.ShouldContain("name=\"Companions[0].FirstName\"");
        form.ShouldContain("name=\"Companions[4].Document.Number\"");
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/FrontDesk/WalkIn");

        var fields = new Dictionary<string, string>
        {
            ["RoomTypeId"] = h.Std.ToString(), ["RatePlanId"] = h.Bar.ToString(), ["Nights"] = "1", ["Adults"] = "2", ["Children"] = "0",
            ["FirstName"] = "Kiran", ["LastName"] = "Shrestha", ["Nationality"] = "NP", ["Payment"] = "Cash", ["PaymentAmount"] = "200",
            ["Document.Type"] = "Passport", ["Document.Country"] = "NP", ["Document.Number"] = "PK1111111", ["Document.Expiry"] = h.Today.AddYears(2).ToString("yyyy-MM-dd"),
        };

        // The second adult named but without a country on their document: the API's field error lands on that row.
        var invalid = await PostFormAsync(web, "/FrontDesk/WalkIn", token, new Dictionary<string, string>(fields)
        {
            ["Companions[0].FirstName"] = "Sita", ["Companions[0].LastName"] = "Shrestha",
            ["Companions[0].Document.Type"] = "Passport", ["Companions[0].Document.Number"] = "PS2222222",
        });
        invalid.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await invalid.Content.ReadAsStringAsync(Ct)).ShouldMatch("data-valmsg-for=\"Companions\\[0\\]\\.Document\\.Country\"[^>]*>[^<]+<");

        var response = await PostFormAsync(web, "/FrontDesk/WalkIn", token, new Dictionary<string, string>(fields)
        {
            ["Companions[0].FirstName"] = "Sita", ["Companions[0].LastName"] = "Shrestha", ["Companions[0].Nationality"] = "NP",
            ["Companions[0].Document.Type"] = "Passport", ["Companions[0].Document.Country"] = "NP", ["Companions[0].Document.Number"] = "PS2222222",
            ["Companions[0].Document.Expiry"] = h.Today.AddYears(2).ToString("yyyy-MM-dd"),
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync(Ct));
        var walkIn = await h.WithDbAsync(app, db => (from r in db.Reservations
                                                      join g in db.Guests on r.BookerGuestId equals g.Id
                                                      where g.FirstName == "Kiran" && g.LastName == "Shrestha"
                                                      select r).SingleAsync(Ct));
        walkIn.Status.ShouldBe(R.ReservationStatus.CheckedIn);
    }
}
