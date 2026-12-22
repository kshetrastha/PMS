using System.Net;
using System.Net.Http.Json;
using Pms.Contracts.Common;
using Pms.Contracts.Rates;
using Pms.Contracts.Rooms;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Phase 2 screens end to end: browser => MVC => typed API client => Pms.Api => PostgreSQL.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebRatesTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Tag() => Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    private static DateOnly FarMonday()
    {
        var d = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(420);
        while (d.DayOfWeek != DayOfWeek.Monday) d = d.AddDays(1);
        return d;
    }

    private async Task<HttpClient> SignedInWeb(string user = PmsAppFixture.AdminUserName, string password = PmsAppFixture.AdminPassword)
    {
        var client = app.WebClient();
        await WebForms.LoginAsync(client, user, password);
        await SelectMainPropertyAsync(client);
        return client;
    }

    /// <summary>Login selects the first property by name, and other tests add properties: pin the session to the main (demo) property.</summary>
    private async Task SelectMainPropertyAsync(HttpClient client)
    {
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/");
        var switched = await PostFormAsync(client, "/Account/SwitchProperty", token, new Dictionary<string, string> { ["propertyId"] = app.MainPropertyId.ToString() });
        switched.StatusCode.ShouldBeOneOf(HttpStatusCode.Redirect, HttpStatusCode.OK);
    }

    private Task<HttpClient> AdminApi() => app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, app.MainPropertyId);

    private static Task<HttpResponseMessage> PostFormAsync(HttpClient client, string url, string token, IEnumerable<KeyValuePair<string, string>> fields, bool ajax = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(fields.Append(new("__RequestVerificationToken", token))),
        };
        if (ajax) request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        return client.SendAsync(request, Ct);
    }

    private async Task<(RatePlanListItem Bar, RoomTypeListItem Dlx)> DemoAsync()
    {
        var api = await AdminApi();
        var bar = (await api.GetFromJsonAsync<PagedResponse<RatePlanListItem>>("/api/v1/rate-plans?search=BAR", Ct))!.Items.Single(p => p.Code == "BAR");
        var dlx = (await api.GetFromJsonAsync<PagedResponse<RoomTypeListItem>>("/api/v1/room-types?search=DLX", Ct))!.Items.Single(t => t.Code == "DLX");
        return (bar, dlx);
    }

    [Fact]
    public async Task Rate_calendar_shows_room_types_by_date_with_override_and_restriction_links()
    {
        var client = await SignedInWeb();
        var (bar, dlx) = await DemoAsync();
        var from = FarMonday();

        var html = await client.GetStringAsync($"/Rates/Calendar?ratePlanId={bar.Id}&from={from:yyyy-MM-dd}&days=7", Ct);
        html.ShouldContain("id=\"rate-calendar\"");
        html.ShouldContain("Rate calendar");
        html.ShouldContain("STD");
        html.ShouldContain("STE");
        html.ShouldContain($"/Rates/Calendar/Override?ratePlanId={bar.Id}&amp;roomTypeId={dlx.Id}&amp;date={from:yyyy-MM-dd}");
        html.ShouldContain("Restrictions");
        html.ShouldContain("288.00"); // DLX: 320 less the early-bird rule
        html.ShouldContain("Taxes and charges"); // sidebar

        var plans = await client.GetStringAsync("/Rates/RatePlans", Ct);
        plans.ShouldContain("id=\"rate-plans-list\"");
        plans.ShouldContain("BKG");
        plans.ShouldContain("derived from BAR");
    }

    [Fact]
    public async Task Calendar_override_modal_requires_a_reason_and_saves_through_the_api()
    {
        var client = await SignedInWeb();
        var (bar, dlx) = await DemoAsync();
        var date = FarMonday().AddDays(21);
        var url = $"/Rates/Calendar/Override?ratePlanId={bar.Id}&roomTypeId={dlx.Id}&date={date:yyyy-MM-dd}";
        var token = await WebForms.GetAntiforgeryTokenAsync(client, url);
        var fields = new Dictionary<string, string>
        {
            ["RatePlanId"] = bar.Id.ToString(), ["RoomTypeIds"] = dlx.Id.ToString(), ["From"] = date.ToString("yyyy-MM-dd"),
            ["To"] = date.ToString("yyyy-MM-dd"), ["Price"] = "333",
        };

        var invalid = await PostFormAsync(client, "/Rates/Calendar/Override", token, fields, ajax: true);
        invalid.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        fields["Reason"] = "Festival";
        var saved = await PostFormAsync(client, "/Rates/Calendar/Override", token, fields, ajax: true);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        (await saved.Content.ReadAsStringAsync(Ct)).ShouldContain("1 override(s) saved");

        var cal = await (await AdminApi()).GetFromJsonAsync<RateCalendarResponse>($"/api/v1/rates/calendar?ratePlanId={bar.Id}&from={date:yyyy-MM-dd}&days=1", Ct);
        cal!.Rows.Single(r => r.RoomTypeId == dlx.Id).Cells[0].Price.ShouldBe(333m);
    }

    [Fact]
    public async Task Rate_plan_full_page_form_creates_a_plan_and_rerenders_api_errors()
    {
        var client = await SignedInWeb();
        var (_, dlx) = await DemoAsync();
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/Rates/RatePlans/Create");
        var code = $"W{Tag()}";
        var fields = new List<KeyValuePair<string, string>>
        {
            new("Code", code), new("Name", "Weekday saver"), new("Type", "Standard"), new("MealPlan", "RoomOnly"),
            new("Channels", "FrontDesk"), new("Channels", "Website"), new("ParentRatePlanId", ""),
            new("CurrencyCode", ""), // the hidden field is blank when the property has no room types yet
            new("RoomTypes[0].RoomTypeId", dlx.Id.ToString()), new("RoomTypes[0].Selected", "true"),
            new("RoomTypes[0].BasePrice", "300"), new("RoomTypes[0].ExtraAdultPrice", "50"), new("RoomTypes[0].ExtraChildPrice", "20"),
        };

        var created = await PostFormAsync(client, "/Rates/RatePlans/Create", token, fields);
        created.StatusCode.ShouldBe(HttpStatusCode.Redirect, await created.Content.ReadAsStringAsync(Ct));
        created.Headers.Location!.ToString().ShouldEndWith("/Rates/RatePlans");
        var list = await (await AdminApi()).GetFromJsonAsync<PagedResponse<RatePlanListItem>>($"/api/v1/rate-plans?search={code}", Ct);
        list!.Items.Single().RoomTypes.ShouldBe(["DLX"]);

        var again = await PostFormAsync(client, "/Rates/RatePlans/Create", token, fields);
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await again.Content.ReadAsStringAsync(Ct)).ShouldContain("already");
    }

    [Fact]
    public async Task Tax_form_creates_a_tax_when_the_hidden_currency_is_blank()
    {
        var client = await SignedInWeb();
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/Rates/Taxes/Create");
        // Inactive and far in the future, so it cannot change prices in other tests.
        var created = await PostFormAsync(client, "/Rates/Taxes/Create", token, new Dictionary<string, string>
        {
            ["CurrencyCode"] = "", ["Code"] = $"T{Tag()}", ["Name"] = "Web tax", ["Type"] = "Percentage", ["Rate"] = "5",
            ["EffectiveFrom"] = "2099-01-01", ["AppliesTo"] = "Room", ["CalculationOrder"] = "900", ["IsActive"] = "false",
        }, ajax: true);
        created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Package_builder_returns_a_live_breakdown_whose_parts_add_up()
    {
        var client = await SignedInWeb();
        var (_, dlx) = await DemoAsync();
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/Rates/RatePlans/Create");
        var response = await PostFormAsync(client, "/Rates/RatePlans/PackageBreakdown", token, new Dictionary<string, string>
        {
            ["Type"] = "Package", ["TaxInclusive"] = "true",
            ["RoomTypes[0].RoomTypeId"] = dlx.Id.ToString(), ["RoomTypes[0].Selected"] = "true", ["RoomTypes[0].BasePrice"] = "440",
            ["Components[0].Name"] = "Breakfast", ["Components[0].Category"] = "FoodAndBeverage", ["Components[0].ValueType"] = "Amount",
            ["Components[0].Value"] = "35", ["Components[0].Frequency"] = "PerPersonPerNight",
        }, ajax: true);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync(Ct);
        html.ShouldNotContain("<html");
        html.ShouldContain("package-breakdown-table");
        html.ShouldContain("Breakfast");
        html.ShouldContain("70.00");
        html.ShouldContain("Room revenue");
        html.ShouldContain("Service charge");
    }

    [Fact]
    public async Task Quote_page_prices_a_stay_and_shows_the_total()
    {
        var client = await SignedInWeb();
        var (bar, dlx) = await DemoAsync();
        var arrival = FarMonday();
        var html = await client.GetStringAsync(
            $"/Rates/Quote?RatePlanId={bar.Id}&RoomTypeId={dlx.Id}&Arrival={arrival:yyyy-MM-dd}&Departure={arrival.AddDays(2):yyyy-MM-dd}&Adults=2&Nationality=SG", Ct);
        html.ShouldContain("id=\"quote-total\"");
        html.ShouldContain("MYR 704.28");
        html.ShouldContain("Sellable");
        html.ShouldContain("Early bird");

        var bad = await client.GetStringAsync(
            $"/Rates/Quote?RatePlanId={bar.Id}&RoomTypeId={dlx.Id}&Arrival={arrival:yyyy-MM-dd}&Departure={arrival:yyyy-MM-dd}", Ct);
        bad.ShouldContain("Departure must be after arrival");
    }

    [Theory]
    [InlineData("/Rates")]
    [InlineData("/Rates/Seasons")]
    [InlineData("/Rates/Seasons/Create")]
    [InlineData("/Rates/DynamicRules")]
    [InlineData("/Rates/DynamicRules/Create")]
    [InlineData("/Rates/DepositPolicies")]
    [InlineData("/Rates/DepositPolicies/Create")]
    [InlineData("/Rates/CancellationPolicies")]
    [InlineData("/Rates/CancellationPolicies/Create")]
    [InlineData("/Rates/Channels")]
    [InlineData("/Rates/Channels/Create")]
    [InlineData("/Rates/Taxes")]
    [InlineData("/Rates/Taxes/Create")]
    [InlineData("/Rates/Quote")]
    public async Task Every_rates_screen_and_form_renders(string url)
    {
        var client = app.WebClient(followRedirects: true);
        await WebForms.LoginAsync(client, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        await SelectMainPropertyAsync(client);
        var response = await client.GetAsync(url, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, url);
        (await response.Content.ReadAsStringAsync(Ct)).ShouldNotContain("An error occurred");
    }

    [Fact]
    public async Task Season_editors_and_policy_lists_show_the_demo_data()
    {
        var client = await SignedInWeb();
        (await client.GetStringAsync("/Rates/Seasons", Ct)).ShouldContain("Year-end peak");
        (await client.GetStringAsync("/Rates/DynamicRules", Ct)).ShouldContain("Early bird (60&#x2B; days)"); // Razor encodes +
        (await client.GetStringAsync("/Rates/CancellationPolicies", Ct)).ShouldContain("NONREF");
        (await client.GetStringAsync("/Rates/Channels", Ct)).ShouldContain("Booking.com");
        var taxes = await client.GetStringAsync("/Rates/Taxes", Ct);
        taxes.ShouldContain("TOURISM_TAX");
        taxes.ShouldContain("Exempt for nationalities MY");

        var api = await AdminApi();
        var season = (await api.GetFromJsonAsync<PagedResponse<SeasonItem>>("/api/v1/seasons?search=peak", Ct))!.Items.Single();
        var prices = await client.GetStringAsync($"/Rates/Seasons/Prices/{season.Id}", Ct);
        prices.ShouldContain("id=\"season-prices\"");
        prices.ShouldContain("BAR");
        prices.ShouldNotContain(">BKG<"); // derived plans follow their parent
        (await client.GetStringAsync($"/Rates/Seasons/Edit/{season.Id}", Ct)).ShouldContain("data-pms-rows=\"Ranges\"");
    }

    [Fact]
    public async Task Rates_screens_follow_permissions()
    {
        var fo = await app.CreateUserAsync("FrontOffice");
        var frontOffice = await SignedInWeb(fo.UserName, PmsAppFixture.DefaultPassword);
        var taxes = await frontOffice.GetStringAsync("/Rates/Taxes", Ct);
        taxes.ShouldContain("SST");
        taxes.ShouldNotContain("New tax or rate");
        (await frontOffice.GetStringAsync("/Rates/RatePlans", Ct)).ShouldNotContain("New rate plan");

        var hk = await app.CreateUserAsync("Housekeeping");
        var housekeeping = await SignedInWeb(hk.UserName, PmsAppFixture.DefaultPassword);
        (await housekeeping.GetStringAsync("/", Ct)).ShouldNotContain("Rate calendar");
        var denied = await housekeeping.GetAsync("/Rates/RatePlans", Ct);
        denied.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        denied.Headers.Location!.ToString().ShouldContain("AccessDenied");
    }
}
