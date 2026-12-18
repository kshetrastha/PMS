using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reporting;
using Pms.Contracts.Reservations;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;
using D = Pms.Domain.Reporting;

namespace Pms.IntegrationTests;

/// <summary>Phase 8 screens end to end: browser => MVC => ReportingApiClient => Pms.Api => PostgreSQL.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebReportsTests(PmsAppFixture app)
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

    private static Task<HttpResponseMessage> PostFormAsync(HttpClient client, string url, string token, IEnumerable<KeyValuePair<string, string>> fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields.Append(new("__RequestVerificationToken", token))) };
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

    /// <summary>A hotel whose stored business date is yesterday (property time), so a manual audit is allowed whatever the time.</summary>
    private async Task<(ReservationHotel Hotel, DateOnly Day)> HotelAsync()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var day = h.Today.AddDays(-1);
        await h.WithDbAsync(app, async db =>
        {
            db.BusinessDays.Add(new D.BusinessDay(h.PropertyId, day, DateTime.UtcNow));
            return await db.SaveChangesAsync(Ct);
        });
        return (h, day);
    }

    [Fact]
    public async Task The_night_audit_wizard_runs_the_audit_and_the_dashboard_and_reports_show_the_closed_day()
    {
        var (h, day) = await HotelAsync();
        var api = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, h.PropertyId);
        (await api.PostAsJsonAsync("/api/v1/reservations", h.Booking(day, 1), Ct)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var web = await SignedInWeb(h);

        var wizard = await PageAsync(web, "/Reports/NightAudit");
        wizard.ShouldContain("Run night audit");
        wizard.ShouldContain("OverrideReason"); // a pending arrival is a warning: the reason box is shown
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Reports/NightAudit");
        var started = await PostFormAsync(web, "/Reports/NightAudit/Start", token, new Dictionary<string, string> { ["OverrideReason"] = "Guest is not coming" });
        started.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var runUrl = started.Headers.Location!.OriginalString;
        runUrl.ShouldContain("/Reports/NightAudit/Run/");
        var id = runUrl[(runUrl.LastIndexOf('/') + 1)..];

        // The wizard polls the MVC JSON action until the run stops.
        JsonElement state = default;
        for (var i = 0; i < 120; i++)
        {
            state = JsonDocument.Parse(await PageAsync(web, $"/Reports/NightAudit/State/{id}", ajax: true)).RootElement;
            if (!state.GetProperty("active").GetBoolean()) break;
            await Task.Delay(250, Ct);
        }
        state.GetProperty("status").GetString().ShouldBe("Completed");
        state.GetProperty("steps").GetArrayLength().ShouldBe(7);

        var run = await PageAsync(web, runUrl);
        run.ShouldContain("is closed");
        run.ShouldContain("Download the audit pack");
        var pack = await web.GetAsync($"/Reports/NightAudit/Pack/{id}", Ct);
        pack.StatusCode.ShouldBe(HttpStatusCode.OK);
        pack.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
        Encoding.ASCII.GetString((await pack.Content.ReadAsByteArrayAsync(Ct))[..5]).ShouldBe("%PDF-");

        var dashboard = await PageAsync(web, "/Reports");
        dashboard.ShouldContain("Management dashboard");
        dashboard.ShouldContain("data-pms-chart");
        dashboard.ShouldContain("Last closed day");

        var centre = await PageAsync(web, "/Reports/Centre");
        centre.ShouldContain("Manager");
        var noShows = await PageAsync(web, $"/Reports/Centre/Report?name={ReportNames.NoShows}&from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}");
        noShows.ShouldContain("No-shows");
        noShows.ShouldContain("Booker");
        (await PageAsync(web, $"/Reports/Centre/Report?name={ReportNames.NoShows}&from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}&sortBy=confirmation", ajax: true))
            .ShouldNotContain("<html");

        var csv = await web.GetAsync($"/Reports/Centre/Export?name={ReportNames.RevenueSummary}&format=Csv&from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}", Ct);
        csv.StatusCode.ShouldBe(HttpStatusCode.OK);
        csv.Content.Headers.ContentType!.MediaType.ShouldBe("text/csv");
        csv.Content.Headers.ContentDisposition!.FileName!.ShouldContain("revenue-summary");
        (await csv.Content.ReadAsStringAsync(Ct)).ShouldContain("1010");
        var pdf = await web.GetAsync($"/Reports/Centre/Export?name={ReportNames.ManagerFlash}&format=Pdf", Ct);
        pdf.StatusCode.ShouldBe(HttpStatusCode.OK);
        pdf.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");

        // The day is closed: the wizard now offers the next day.
        (await PageAsync(web, "/Reports/NightAudit")).ShouldContain($"Close {day.AddDays(1):ddd d MMM yyyy}");
    }

    [Fact]
    public async Task A_cashier_opens_and_closes_a_shift_and_housekeeping_saves_a_room_count()
    {
        var (h, _) = await HotelAsync();
        var web = await SignedInWeb(h);

        (await PageAsync(web, "/Reports/Shifts")).ShouldContain("Open a shift");
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Reports/Shifts");
        (await PostFormAsync(web, "/Reports/Shifts/Open", token, new Dictionary<string, string>
        {
            ["OpenForm.Kind"] = "Cashier", ["OpenForm.OpeningFloat"] = "100",
        })).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var open = await PageAsync(web, "/Reports/Shifts");
        open.ShouldContain("Close and hand over");
        var shiftId = await h.WithDbAsync(app, db => db.CashierShifts.Select(s => s.Id).SingleAsync(Ct));

        // A difference without a reason is refused and the form shows the API's message.
        token = await WebForms.GetAntiforgeryTokenAsync(web, "/Reports/Shifts");
        var refused = await PostFormAsync(web, "/Reports/Shifts/Close", token, new Dictionary<string, string>
        {
            ["CloseForm.ShiftId"] = shiftId.ToString(), ["CloseForm.CountedCash"] = "90",
        });
        refused.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("give the reason");

        (await PostFormAsync(web, "/Reports/Shifts/Close", token, new Dictionary<string, string>
        {
            ["CloseForm.ShiftId"] = shiftId.ToString(), ["CloseForm.CountedCash"] = "90", ["CloseForm.VarianceReason"] = "Change given twice",
        })).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await h.WithDbAsync(app, db => db.CashierShifts.Select(s => s.Status).SingleAsync(Ct))).ShouldBe(D.ShiftStatus.SignedOff); // under the limit
        (await PageAsync(web, "/Reports/Shifts/All?status=")).ShouldContain("Change given twice");

        var count = await PageAsync(web, "/Housekeeping/RoomCount");
        count.ShouldContain("Save count");
        var rooms = await h.WithDbAsync(app, db => db.Rooms.OrderBy(r => r.RoomNumber).Select(r => new { r.Id, r.RoomNumber }).ToListAsync(Ct));
        token = await WebForms.GetAntiforgeryTokenAsync(web, "/Housekeeping/RoomCount");
        var fields = new Dictionary<string, string>();
        for (var i = 0; i < rooms.Count; i++)
        {
            fields[$"Rooms[{i}].RoomId"] = rooms[i].Id.ToString();
            fields[$"Rooms[{i}].RoomNumber"] = rooms[i].RoomNumber;
        }
        fields["Rooms[0].Observed"] = "Occupied";
        fields["Rooms[0].Persons"] = "2";
        fields["Rooms[1].Observed"] = "Vacant";
        (await PostFormAsync(web, "/Housekeeping/RoomCount", token, fields)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await h.WithDbAsync(app, db => db.HousekeepingRoomCountLines.CountAsync(Ct))).ShouldBe(2);

        var report = await PageAsync(web, $"/Reports/Centre/Report?name={ReportNames.HousekeepingDiscrepancies}");
        report.ShouldContain("Sleep"); // 101 seen occupied, nobody in house
    }

    [Fact]
    public async Task The_sidebar_and_reports_follow_permissions()
    {
        var (h, _) = await HotelAsync();
        var desk = await app.CreateUserAsync(Pms.Application.Security.SystemRoles.FrontOffice, [h.PropertyId]);
        var web = app.WebClient();
        await WebForms.LoginAsync(web, desk.UserName, PmsAppFixture.DefaultPassword);

        var home = await PageAsync(web, "/");
        home.ShouldContain("My shift");
        home.ShouldNotContain("Night audit");
        // Without financial reports the dashboard sends the user to the reports centre, which lists only what they may open.
        var r = await web.GetAsync("/Reports", Ct);
        r.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        r.Headers.Location!.OriginalString.ShouldContain("/Reports/Centre");
        var centre = await PageAsync(web, "/Reports/Centre");
        centre.ShouldContain("Arrivals");
        centre.ShouldNotContain("Rate discrepancies");
        (await web.GetAsync("/Reports/NightAudit", Ct)).StatusCode.ShouldBeOneOf(HttpStatusCode.Redirect, HttpStatusCode.Forbidden);
    }
}
