using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Housekeeping;
using Pms.Contracts.Reservations;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using DomainOp = Pms.Domain.Rooms.RoomOperationalStatus;

namespace Pms.IntegrationTests;

/// <summary>Phase 7 screens end to end: browser => MVC => HousekeepingApiClient / StayChangesApiClient => Pms.Api => PostgreSQL.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebHousekeepingTests(PmsAppFixture app)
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
            false, true, s.IncidentalHoldPerNight, s.RegistrationTerms, s.BalanceAlertThreshold), Ct)).IsSuccessStatusCode.ShouldBeTrue();
        return c;
    }

    private static Task<HttpResponseMessage> PostFormAsync(HttpClient client, string url, string token, IEnumerable<KeyValuePair<string, string>> fields,
        bool ajax = false)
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

    private Task<Guid> RoomAsync(ReservationHotel h, string number) =>
        h.WithDbAsync(app, db => db.Rooms.Where(r => r.RoomNumber == number).Select(r => r.Id).SingleAsync(Ct));

    private async Task<Guid> InHouseAsync(ReservationHotel h, HttpClient api, string room, int nights = 2)
    {
        var booking = h.Booking(h.Today, nights);
        booking.Guarantee = GuaranteeType.CardOnFile;
        var response = await api.PostAsJsonAsync("/api/v1/reservations", booking, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var id = (await response.Content.ReadFromJsonAsync<CreateReservationResponse>(Ct))!.Id;
        var line = await h.WithDbAsync(app, db => db.ReservationRooms.Where(l => l.ReservationId == id).Select(l => l.Id).SingleAsync(Ct));
        (await api.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/rooms/{line}/assign", new AssignRoomRequest(await RoomAsync(h, room), null, false), Ct))
            .IsSuccessStatusCode.ShouldBeTrue();
        (await api.PostAsJsonAsync($"/api/v1/front-desk/reservations/{id}/check-in", new CheckInRequest(), Ct)).IsSuccessStatusCode.ShouldBeTrue();
        return id;
    }

    [Fact]
    public async Task Housekeeping_screens_render_and_tasks_are_dragged_to_an_attendant_and_tickets_reported_through_the_modal()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var api = await Api(h);
        var web = await SignedInWeb(h);
        var r102 = await RoomAsync(h, "102");
        (await api.PostAsJsonAsync($"/api/v1/rooms/{r102}/housekeeping-state", new SetHousekeepingStateRequest(HousekeepingState.Dirty), Ct))
            .IsSuccessStatusCode.ShouldBeTrue();
        (await api.PostAsync("/api/v1/housekeeping/tasks/generate", null, Ct)).IsSuccessStatusCode.ShouldBeTrue();
        var attendant = await app.CreateUserAsync(Pms.Application.Security.SystemRoles.Housekeeping, [h.PropertyId]);

        var board = await PageAsync(web, "/Housekeeping");
        board.ShouldContain("102");
        board.ShouldContain("data-pms-realtime");
        (await PageAsync(web, "/Housekeeping?Housekeeping=Dirty", ajax: true)).ShouldContain("102");
        var tasks = await PageAsync(web, "/Housekeeping/Tasks");
        tasks.ShouldContain(attendant.DisplayName);
        tasks.ShouldContain("Sortable.min.js");
        await PageAsync(web, "/Housekeeping/My");
        await PageAsync(web, "/Housekeeping/Inspections");
        await PageAsync(web, "/Housekeeping/Settings");

        // Drag and drop: the board posts the new column and position.
        var taskId = await h.WithDbAsync(app, db => db.HousekeepingTasks.Where(t => t.RoomId == r102).Select(t => t.Id).SingleAsync(Ct));
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Housekeeping/Tasks");
        (await PostFormAsync(web, "/Housekeeping/Tasks/Assign", token, new Dictionary<string, string>
        {
            ["taskId"] = taskId.ToString(), ["attendantId"] = attendant.Id.ToString(), ["sortOrder"] = "0",
        }, ajax: true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await h.WithDbAsync(app, db => db.HousekeepingTasks.Where(t => t.Id == taskId).Select(t => t.AssignedToUserId).SingleAsync(Ct))).ShouldBe(attendant.Id);

        // Report a ticket that takes 103 out of order.
        var form = await PageAsync(web, "/Housekeeping/Maintenance/Create", ajax: true);
        form.ShouldContain("data-pms-modal-form");
        var invalid = await PostFormAsync(web, "/Housekeeping/Maintenance/Create", token, new Dictionary<string, string> { ["Description"] = "Broken" }, ajax: true);
        invalid.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var saved = await PostFormAsync(web, "/Housekeeping/Maintenance/Create", token, new Dictionary<string, string>
        {
            ["RoomId"] = (await RoomAsync(h, "103")).ToString(), ["Category"] = "Electrical", ["Priority"] = "High", ["Description"] = "No power",
            ["Block"] = "OutOfOrder", ["BlockedUntil"] = h.Today.AddDays(1).ToString("yyyy-MM-dd"),
        }, ajax: true);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        (await saved.Content.ReadAsStringAsync(Ct)).ShouldContain("MT-");
        (await PageAsync(web, "/Housekeeping/Maintenance")).ShouldContain("No power");
        var r103 = await RoomAsync(h, "103");
        (await h.WithDbAsync(app, db => db.RoomStatusPeriods.AnyAsync(p => p.RoomId == r103 && !p.IsCancelled && p.Status == DomainOp.OutOfOrder, Ct))).ShouldBeTrue();
    }

    [Fact]
    public async Task The_realtime_token_needs_antiforgery_and_is_never_cached()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        (await web.PostAsync("/Realtime/Token", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Housekeeping");
        var response = await PostFormAsync(web, "/Realtime/Token", token, [], ajax: true);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        json.GetProperty("accessToken").GetString().ShouldNotBeNullOrEmpty();
        json.GetProperty("hubUrl").GetString()!.ShouldEndWith(RealtimeHub.Path);
        json.GetProperty("propertyId").GetGuid().ShouldBe(h.PropertyId);
        json.TryGetProperty("refreshToken", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task The_reservation_page_moves_extends_and_reprices_a_stay_through_its_dialogs()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var api = await Api(h);
        var web = await SignedInWeb(h);
        var id = await InHouseAsync(h, api, "101", nights: 1);
        var line = await h.WithDbAsync(app, db => db.ReservationRooms.Where(l => l.ReservationId == id).Select(l => l.Id).SingleAsync(Ct));

        var details = await PageAsync(web, $"/Reservations/Reservations/Details/{id}");
        details.ShouldContain("Stay changes");
        details.ShouldContain($"/Reservations/Stay/Move/{id}?lineId={line}");

        (await PageAsync(web, $"/Reservations/Stay/Move?id={id}&lineId={line}", ajax: true)).ShouldContain("Move line 1 from room 101");
        var token = await WebForms.GetAntiforgeryTokenAsync(web, $"/Reservations/Reservations/Details/{id}");
        var moved = await PostFormAsync(web, "/Reservations/Stay/Move", token, new Dictionary<string, string>
        {
            ["Id"] = id.ToString(), ["LineId"] = line.ToString(), ["Line"] = "1", ["CurrentRoom"] = "101",
            ["RoomId"] = (await RoomAsync(h, "102")).ToString(), ["Reason"] = "Guest asked for a quieter room", ["Rate"] = "Keep",
        }, ajax: true);
        moved.StatusCode.ShouldBe(HttpStatusCode.OK, await moved.Content.ReadAsStringAsync(Ct));
        (await moved.Content.ReadAsStringAsync(Ct)).ShouldContain("Moved from 101 to 102");

        // Extension: the preview re-renders the dialog with the quote; then the stay is extended.
        var newDeparture = h.Today.AddDays(2).ToString("yyyy-MM-dd");
        var preview = await PostFormAsync(web, "/Reservations/Stay/Extend", token, new Dictionary<string, string>
        {
            ["Id"] = id.ToString(), ["NewDeparture"] = newDeparture, ["Preview"] = "true",
        }, ajax: true);
        var previewHtml = await preview.Content.ReadAsStringAsync(Ct);
        preview.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, previewHtml);
        previewHtml.ShouldContain("1 night(s)");
        previewHtml.ShouldContain("MYR 200.00");
        var extended = await PostFormAsync(web, "/Reservations/Stay/Extend", token, new Dictionary<string, string>
        {
            ["Id"] = id.ToString(), ["NewDeparture"] = newDeparture, ["Preview"] = "false", ["Reason"] = "Meetings ran over",
        }, ajax: true);
        extended.StatusCode.ShouldBe(HttpStatusCode.OK, await extended.Content.ReadAsStringAsync(Ct));

        // The new night goes on the other plan.
        var rates = await PostFormAsync(web, "/Reservations/Stay/Rates", token, new Dictionary<string, string>
        {
            ["Id"] = id.ToString(), ["LineId"] = line.ToString(), ["Line"] = "1", ["From"] = h.Today.AddDays(1).ToString("yyyy-MM-dd"),
            ["LastNight"] = h.Today.AddDays(1).ToString("yyyy-MM-dd"), ["RatePlanId"] = h.NonRef.ToString(), ["Reason"] = "Corporate rate",
        }, ajax: true);
        rates.StatusCode.ShouldBe(HttpStatusCode.OK, await rates.Content.ReadAsStringAsync(Ct));

        details = await PageAsync(web, $"/Reservations/Reservations/Details/{id}");
        details.ShouldContain("Rate plans by night");
        details.ShouldContain("room 101 &#x2192; 102"); // HTML-encoded arrow
        details.ShouldContain("Meetings ran over");
    }
}
