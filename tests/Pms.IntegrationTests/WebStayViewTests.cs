using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Security;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reservations;
using Pms.Contracts.StayView;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>What Stay View's pages send to whom, and ID uploads through the booking form. The screens themselves are covered by Pms.E2ETests.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebStayViewTests(PmsAppFixture app)
{
    private const string Page = "/FrontDesk/StayView";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> WebAsync(ReservationHotel h, string role)
    {
        var user = await app.CreateUserAsync(role, [h.PropertyId]);
        var web = app.WebClient();
        (await WebForms.LoginAsync(web, user.UserName, PmsAppFixture.DefaultPassword)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return web;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient web, HttpMethod method, string url, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        if (method == HttpMethod.Post) request.Headers.Add("RequestVerificationToken", await TokenAsync(web));
        return await web.SendAsync(request, Ct);
    }

    private static async Task<string> TokenAsync(HttpClient web)
    {
        var html = await web.GetStringAsync(Page, Ct);
        var m = System.Text.RegularExpressions.Regex.Match(html, "name=\"request-verification-token\" content=\"([^\"]+)\"");
        m.Success.ShouldBeTrue();
        return WebUtility.HtmlDecode(m.Groups[1].Value);
    }

    [Fact]
    public async Task Housekeeping_gets_names_but_no_phone_price_or_balance_and_no_booking_action_works()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var api = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, h.PropertyId);
        var room = await h.WithDbAsync(app, db => db.Rooms.Where(r => r.RoomNumber == "101").Select(r => r.Id).SingleAsync(Ct));
        var made = await (await api.PostAsJsonAsync("/api/v1/stay-view/bookings", new StayBookingRequest
        {
            NewGuest = new WalkInGuest("Petra", "Private", "petra@example.com", "+60 12 555 0142", null), Arrival = h.Today.AddDays(1), Departure = h.Today.AddDays(3),
            RatePlanId = h.Bar, Guarantee = GuaranteeType.CardOnFile, Notes = "Allergic to nuts", Rooms = [new StayRoomRequest(h.Std, room, 2)],
        }, Ct)).Content.ReadFromJsonAsync<StayBookingResponse>(Ct);
        var id = made!.Reservations[0].Id;

        var web = await WebAsync(h, SystemRoles.Housekeeping);
        var html = await web.GetStringAsync(Page, Ct);
        html.ShouldContain("Petra Private");
        foreach (var secret in new[] { "555 0142", "petra@example.com", "MYR", "Allergic", made.Reservations[0].ConfirmationNumber }) html.ShouldNotContain(secret);

        foreach (var url in new[] { $"Panel/{id}", "Search?term=petra", $"Unassigned?from={h.Today:yyyy-MM-dd}&to={h.Today.AddDays(9):yyyy-MM-dd}" })
            (await SendAsync(web, HttpMethod.Get, $"{Page}/{url}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden, url);
        (await SendAsync(web, HttpMethod.Post, $"{Page}/Cancel", new FormUrlEncodedContent(new Dictionary<string, string> { ["Id"] = $"{id}", ["Reason"] = "No" })))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await api.GetFromJsonAsync<ReservationResponse>($"/api/v1/reservations/{id}", Ct))!.Status.ShouldBe(ReservationStatus.Confirmed);
    }

    [Fact]
    public async Task An_id_photo_of_a_wrong_type_is_refused_and_a_disguised_file_is_not_stored()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await WebAsync(h, SystemRoles.FrontOffice);
        MultipartFormDataContent Form(string contentType)
        {
            var file = new ByteArrayContent("<script>alert(1)</script>"u8.ToArray());
            file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            var form = new MultipartFormDataContent { { file, "DocumentImage", "id.png" } };
            foreach (var (k, v) in new Dictionary<string, string>
            {
                ["Kind"] = "Reservation", ["Arrival"] = $"{h.Today.AddDays(1):yyyy-MM-dd}", ["Departure"] = $"{h.Today.AddDays(2):yyyy-MM-dd}", ["RatePlanId"] = $"{h.Bar}",
                ["Guarantee"] = "CardOnFile", ["Rooms[0].Room"] = $"{h.Std}|", ["Rooms[0].Adults"] = "1", ["Rooms[0].Children"] = "0", ["FirstName"] = "Ida", ["LastName"] = "Photo",
                ["DocumentType"] = "Passport", ["DocumentCountry"] = "MY", ["DocumentNumber"] = "A9876543",
            }) form.Add(new StringContent(v), k);
            return form;
        }

        var wrong = await SendAsync(web, HttpMethod.Post, $"{Page}/New", Form("image/svg+xml"));
        var body = await wrong.Content.ReadAsStringAsync(Ct);
        wrong.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, body);
        body.ShouldContain("Use a JPEG, PNG or PDF file.");
        body.ShouldNotContain("A9876543"); // a typed ID number is never sent back

        var disguised = await SendAsync(web, HttpMethod.Post, $"{Page}/New", Form("image/png"));
        body = await disguised.Content.ReadAsStringAsync(Ct);
        disguised.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        body.ShouldContain("The ID was not saved");
        (await h.WithDbAsync(app, db => db.GuestIdentityDocuments.CountAsync(Ct))).ShouldBe(0);
        (await h.WithDbAsync(app, db => db.Reservations.CountAsync(Ct))).ShouldBe(1);
    }
}
