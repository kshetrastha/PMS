using System.Net;
using System.Net.Http.Json;
using Pms.Contracts.Common;
using Pms.Contracts.Rooms;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Phase 1 screens end to end: browser => MVC => typed API client => Pms.Api => PostgreSQL.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebRoomsTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> AdminWeb()
    {
        var client = app.WebClient();
        await WebForms.LoginAsync(client, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        return client;
    }

    private Task<HttpClient> AdminApi() =>
        app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, app.MainPropertyId);

    private static Task<HttpResponseMessage> PostFormAsync(HttpClient client, string url, string token, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = token;
        return client.PostAsync(url, new FormUrlEncodedContent(fields), Ct);
    }

    private static HttpRequestMessage Ajax(string url) => new(HttpMethod.Get, url) { Headers = { { "X-Requested-With", "XMLHttpRequest" } } };

    private async Task<RoomListItem> RoomAsync(string number)
    {
        var api = await AdminApi();
        var page = await api.GetFromJsonAsync<PagedResponse<RoomListItem>>($"/api/v1/rooms?search={number}&pageSize=100", Ct);
        return page!.Items.Single(r => r.RoomNumber == number);
    }

    [Fact]
    public async Task Rooms_grid_is_grouped_by_floor_with_status_chips_and_an_ajax_partial()
    {
        var client = await AdminWeb();

        var html = await client.GetStringAsync("/Admin/Rooms", Ct);
        html.ShouldContain("id=\"rooms-list\"");
        html.ShouldContain("data-pms-list-filter=\"#rooms-list\"");
        html.ShouldContain("Floor 1");
        html.ShouldContain("Floor 3");
        html.ShouldContain("data-room=\"101\"");
        html.ShouldContain("data-room=\"310\"");
        html.ShouldContain("Executive Suite");
        html.ShouldContain("Bulk create");
        html.IndexOf("Floor 1", StringComparison.Ordinal).ShouldBeLessThan(html.IndexOf("Floor 2", StringComparison.Ordinal));

        var partial = await (await client.SendAsync(Ajax("/Admin/Rooms?floor=2"), Ct)).Content.ReadAsStringAsync(Ct);
        partial.ShouldNotContain("<html");
        partial.ShouldContain("data-room=\"201\"");
        partial.ShouldNotContain("data-room=\"101\"");

        var none = await client.GetStringAsync("/Admin/Rooms?search=NO-SUCH-ROOM", Ct);
        none.ShouldContain("No rooms match these filters.");
    }

    [Fact]
    public async Task Bulk_create_previews_first_then_creates_all_rooms()
    {
        var client = await AdminWeb();
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/Admin/Rooms/Bulk");
        var dlx = (await RoomAsync("201")).RoomTypeId;
        var fields = new Dictionary<string, string>
        {
            ["FloorFrom"] = "160", ["FloorTo"] = "161", ["NumberFrom"] = "1", ["NumberTo"] = "3",
            ["Pattern"] = "{floor}{nn}", ["RoomTypeId"] = dlx.ToString(), ["Confirm"] = "false",
        };

        // Step 1: preview (API dry run), re-rendered in the modal with a Create button.
        var preview = await PostFormAsync(client, "/Admin/Rooms/Bulk", token, new(fields));
        preview.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var previewHtml = await preview.Content.ReadAsStringAsync(Ct);
        previewHtml.ShouldContain("Preview: 6 rooms");
        previewHtml.ShouldContain("16001");
        previewHtml.ShouldContain("16103");
        previewHtml.ShouldContain("Create 6 rooms");
        (await RoomCountOnFloor(160)).ShouldBe(0);

        // Step 2: confirm.
        var created = await PostFormAsync(client, "/Admin/Rooms/Bulk", token, new(fields) { ["Confirm"] = "true" });
        created.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await created.Content.ReadAsStringAsync(Ct)).ShouldContain("6 rooms created.");
        (await RoomCountOnFloor(160)).ShouldBe(3);
        (await RoomCountOnFloor(161)).ShouldBe(3);

        // Running it again previews the conflicts and offers no Create button.
        var again = await PostFormAsync(client, "/Admin/Rooms/Bulk", token, new(fields));
        var againHtml = await again.Content.ReadAsStringAsync(Ct);
        againHtml.ShouldContain("6 already exist");
        againHtml.ShouldNotContain("Create 6 rooms");
    }

    private async Task<int> RoomCountOnFloor(int floor)
    {
        var api = await AdminApi();
        return (await api.GetFromJsonAsync<PagedResponse<RoomListItem>>($"/api/v1/rooms?floor={floor}", Ct))!.TotalCount;
    }

    [Fact]
    public async Task Out_of_order_dialog_requires_a_reason_shows_on_the_grid_and_can_be_released()
    {
        var client = await AdminWeb();
        var room = await RoomAsync("110");
        var url = $"/Admin/Rooms/Status/{room.Id}";
        var dialog = await client.GetStringAsync(url, Ct);
        dialog.ShouldContain("Room 110");
        dialog.ShouldContain("never been out of order");
        var token = await WebForms.GetAntiforgeryTokenAsync(client, url);
        var today = (await (await AdminApi()).GetFromJsonAsync<RoomDetail>($"/api/v1/rooms/{room.Id}", Ct))!.BusinessDate;

        var noReason = await PostFormAsync(client, url, token, new()
        {
            ["RoomNumber"] = "110", ["Status"] = "OutOfOrder", ["StartDate"] = today.ToString("yyyy-MM-dd"), ["EndDate"] = today.AddDays(2).ToString("yyyy-MM-dd"), ["Reason"] = "",
        });
        noReason.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await noReason.Content.ReadAsStringAsync(Ct)).ShouldContain("A reason is required.");

        var saved = await PostFormAsync(client, url, token, new()
        {
            ["RoomNumber"] = "110", ["Status"] = "OutOfOrder", ["StartDate"] = today.ToString("yyyy-MM-dd"), ["EndDate"] = today.AddDays(2).ToString("yyyy-MM-dd"), ["Reason"] = "Aircon compressor replaced",
        });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));

        var grid = await client.GetStringAsync("/Admin/Rooms?status=OutOfOrder", Ct);
        grid.ShouldContain("data-room=\"110\"");
        grid.ShouldContain("Aircon compressor replaced");
        grid.ShouldContain("text-bg-danger");

        var history = await client.GetStringAsync(url, Ct);
        history.ShouldContain("Aircon compressor replaced");
        history.ShouldContain("Back in service");

        var period = (await (await AdminApi()).GetFromJsonAsync<List<RoomStatusPeriodDto>>($"/api/v1/rooms/{room.Id}/status-periods", Ct))!.Single(p => !p.IsOver);
        var releaseUrl = $"/Admin/Rooms/Release/{room.Id}?periodId={period.Id}";
        var releaseToken = await WebForms.GetAntiforgeryTokenAsync(client, releaseUrl);
        var released = await PostFormAsync(client, releaseUrl, releaseToken, new() { ["RoomNumber"] = "110", ["Note"] = "Fixed early" });
        released.StatusCode.ShouldBe(HttpStatusCode.OK, await released.Content.ReadAsStringAsync(Ct));
        (await RoomAsync("110")).Status.ShouldBe(RoomOperationalStatus.InService);
    }

    [Fact]
    public async Task Room_type_form_shows_api_errors_and_blocks_deactivating_a_type_with_active_rooms()
    {
        var client = await AdminWeb();
        var list = await client.GetStringAsync("/Admin/RoomTypes", Ct);
        list.ShouldContain("id=\"room-types-list\"");
        list.ShouldContain("Deluxe");
        list.ShouldContain("MYR 220.00");

        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/Admin/RoomTypes/Create");
        var form = new Dictionary<string, string>
        {
            ["Code"] = $"W{Guid.NewGuid():N}"[..8], ["Name"] = "Web type", ["MaxAdults"] = "2", ["MaxChildren"] = "1", ["MaxOccupancy"] = "3",
            ["BaseOccupancy"] = "2", ["BaseRate"] = "100", ["MinimumRate"] = "150", ["SortOrder"] = "50",
            ["CurrencyCode"] = "", // the browser posts the hidden field, which is blank on a new type
        };
        var invalid = await PostFormAsync(client, "/Admin/RoomTypes/Create", token, new(form));
        invalid.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await invalid.Content.ReadAsStringAsync(Ct)).ShouldContain("The minimum rate cannot be higher than the base rate.");

        var ok = await PostFormAsync(client, "/Admin/RoomTypes/Create", token, new(form) { ["MinimumRate"] = "80" });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync(Ct));

        // Deactivating STD (active demo rooms) is refused by the API and shown in the form.
        var api = await AdminApi();
        var std = (await api.GetFromJsonAsync<PagedResponse<RoomTypeListItem>>("/api/v1/room-types?search=STD", Ct))!.Items.Single(t => t.Code == "STD");
        var editUrl = $"/Admin/RoomTypes/Edit/{std.Id}";
        var editHtml = await client.GetStringAsync(editUrl, Ct);
        editHtml.ShouldContain("active room(s) use this type");
        var detail = await api.GetFromJsonAsync<RoomTypeDetail>($"/api/v1/room-types/{std.Id}", Ct);
        var editToken = await WebForms.GetAntiforgeryTokenAsync(client, editUrl);
        var deactivate = await PostFormAsync(client, editUrl, editToken, new()
        {
            ["Version"] = detail!.Version.ToString(), ["Code"] = detail.Code, ["Name"] = detail.Name, ["MaxAdults"] = detail.MaxAdults.ToString(),
            ["MaxChildren"] = detail.MaxChildren.ToString(), ["MaxOccupancy"] = detail.MaxOccupancy.ToString(), ["BaseOccupancy"] = detail.BaseOccupancy.ToString(),
            ["BaseRate"] = detail.BaseRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["MinimumRate"] = detail.MinimumRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["SortOrder"] = detail.SortOrder.ToString(), ["IsActive"] = "false",
        });
        deactivate.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await deactivate.Content.ReadAsStringAsync(Ct)).ShouldContain("still has");
    }

    [Fact]
    public async Task Property_settings_page_saves_through_the_api_and_shows_a_flash()
    {
        var client = await AdminWeb();
        var html = await client.GetStringAsync("/Admin/PropertySettings", Ct);
        html.ShouldContain("Property settings");
        html.ShouldContain("Asia/Kuala_Lumpur");
        html.ShouldContain("Locked: room types already have rates in this currency.");

        var api = await AdminApi();
        var p = await api.GetFromJsonAsync<Pms.Contracts.Properties.PropertyDetail>($"/api/v1/properties/{app.MainPropertyId}", Ct);
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/Admin/PropertySettings");
        var fields = new Dictionary<string, string>
        {
            ["Version"] = p!.Version.ToString(), ["Name"] = p.Name, ["TimeZoneId"] = p.TimeZoneId, ["CurrencyCode"] = p.CurrencyCode,
            ["CheckInTime"] = p.CheckInTime.ToString("HH:mm"), ["CheckOutTime"] = p.CheckOutTime.ToString("HH:mm"),
            ["NightAuditCutoffTime"] = p.NightAuditCutoffTime.ToString("HH:mm"), ["City"] = "George Town", ["CountryCode"] = "MY",
        };

        var bad = await PostFormAsync(client, "/Admin/PropertySettings", token, new(fields) { ["TimeZoneId"] = "Mars/Olympus" });
        bad.StatusCode.ShouldBe(HttpStatusCode.OK); // full page re-rendered with the API error
        (await bad.Content.ReadAsStringAsync(Ct)).ShouldContain("field-validation-error");

        var saved = await PostFormAsync(client, "/Admin/PropertySettings", token, fields);
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var after = await client.GetStringAsync("/Admin/PropertySettings", Ct);
        after.ShouldContain("Property settings saved.");
        after.ShouldContain("George Town");
    }

    [Fact]
    public async Task Amenities_and_attributes_pages_render_and_front_office_sees_rooms_read_only()
    {
        var admin = await AdminWeb();
        (await admin.GetStringAsync("/Admin/Amenities", Ct)).ShouldContain("Free Wi-Fi");
        (await admin.GetStringAsync("/Admin/RoomAttributes", Ct)).ShouldContain("Sea view");
        (await admin.GetStringAsync("/Admin/Properties", Ct)).ShouldContain("New property");

        var user = await app.CreateUserAsync("FrontOffice");
        var client = app.WebClient();
        await WebForms.LoginAsync(client, user.UserName, PmsAppFixture.DefaultPassword);
        var grid = await client.GetStringAsync("/Admin/Rooms", Ct);
        grid.ShouldContain("data-room=\"101\"");
        grid.ShouldNotContain("Bulk create");
        grid.ShouldNotContain(">New room<");

        var room = await RoomAsync("102");
        var dialog = await client.GetStringAsync($"/Admin/Rooms/Status/{room.Id}", Ct);
        dialog.ShouldContain("needs the \"rooms.outoforder\" permission");

        // The API, not the hidden button, is the boundary: posting the bulk form anyway is refused (403 page).
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/Admin/Rooms/Bulk");
        var forbidden = await PostFormAsync(client, "/Admin/Rooms/Bulk", token, new()
        {
            ["FloorFrom"] = "170", ["FloorTo"] = "170", ["NumberFrom"] = "1", ["NumberTo"] = "1", ["Pattern"] = "{floor}{nn}",
            ["RoomTypeId"] = room.RoomTypeId.ToString(), ["Confirm"] = "true",
        });
        ((int)forbidden.StatusCode is 302 or 403).ShouldBeTrue();
        if (forbidden.StatusCode == HttpStatusCode.Redirect) forbidden.Headers.Location!.ToString().ShouldContain("AccessDenied");
        (await RoomCountOnFloor(170)).ShouldBe(0);
    }
}
