using System.Net;
using System.Net.Http.Json;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.Integrations;
using Pms.Contracts.Reservations;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Phase 9 screens end to end: browser => MVC => InterfacesApiClient => Pms.Api => PostgreSQL, each test in its own hotel.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebInterfacesTests(PmsAppFixture app)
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

    [Fact]
    public async Task Every_interface_screen_renders()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var api = await Api(h);
        var res = (await (await api.PostAsJsonAsync("/api/v1/reservations", h.Booking(h.Today.AddDays(3), 1), Ct)).Content
            .ReadFromJsonAsync<CreateReservationResponse>(Ct))!.Id;

        (await PageAsync(web, "/Admin/Integrations")).ShouldContain("Configured interfaces");
        (await PageAsync(web, "/Admin/Integrations/CreateConfig", ajax: true)).ShouldContain("data-pms-modal-form");
        (await PageAsync(web, "/Admin/Integrations/NewClient")).ShouldContain("Create key");
        (await PageAsync(web, "/Admin/InterfaceMonitor")).ShouldContain("Outgoing messages");
        (await PageAsync(web, "/Admin/InterfaceMonitor?status=DeadLetter", ajax: true)).ShouldContain("No messages match");
        (await PageAsync(web, "/Admin/InterfaceMonitor/Inbox")).ShouldContain("Incoming messages");
        (await PageAsync(web, "/Admin/InterfaceMonitor/Logs")).ShouldContain("Call log");
        (await PageAsync(web, "/Admin/InterfaceMonitor/Alerts")).ShouldContain("Open payment disputes");
        (await PageAsync(web, "/Admin/ChannelMapping")).ShouldContain("Set up and activate a channel manager");
        (await PageAsync(web, "/Billing/Outlets")).ShouldContain("POS outlets");
        (await PageAsync(web, "/Billing/Outlets/Create", ajax: true)).ShouldContain("Per item category");
        (await PageAsync(web, "/Billing/AccountingExports")).ShouldContain("Accounting export");
        (await PageAsync(web, $"/Billing/Cards?reservationId={res}")).ShouldContain("No cards on file");
        (await PageAsync(web, $"/Billing/Cards/Add?reservationId={res}", ajax: true)).ShouldContain("visa-approve");
        (await PageAsync(web, "/FrontDesk/Concierge")).ShouldContain("Concierge");
        (await PageAsync(web, "/FrontDesk/Concierge/Vendors")).ShouldContain("Concierge vendors");
        (await PageAsync(web, $"/FrontDesk/Concierge/Create?reservationId={res}", ajax: true)).ShouldContain("New concierge request");
    }

    [Fact]
    public async Task A_new_api_key_is_shown_once_on_a_page_that_is_not_cached()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Admin/Integrations/NewClient");
        var response = await PostFormAsync(web, "/Admin/Integrations/NewClient", token, new Dictionary<string, string>
        {
            ["Name"] = "Bar POS", ["Kind"] = "Pos", ["RequireSignature"] = "true",
        });
        var html = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, html[..Math.Min(600, html.Length)]);
        response.Headers.CacheControl?.NoStore.ShouldBeTrue();
        html.ShouldContain("pms_");
        html.ShouldContain("not shown again");
        (await PageAsync(web, "/Admin/Integrations")).ShouldContain("Bar POS");
    }

    [Fact]
    public async Task A_card_is_added_with_the_test_gateway_and_only_its_last_four_are_shown()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var api = await Api(h);
        var res = (await (await api.PostAsJsonAsync("/api/v1/reservations", h.Booking(h.Today.AddDays(5), 1), Ct)).Content
            .ReadFromJsonAsync<CreateReservationResponse>(Ct))!.Id;

        var token = await WebForms.GetAntiforgeryTokenAsync(web, $"/Billing/Cards?reservationId={res}");
        var saved = await PostFormAsync(web, "/Billing/Cards/Add", token, new Dictionary<string, string>
        {
            ["ReservationId"] = res.ToString(), ["Mode"] = "test-picker", ["Scenario"] = "visa-approve", ["HolderName"] = "Ana Lopez", ["UseAsGuarantee"] = "true",
        }, ajax: true);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        var html = await PageAsync(web, $"/Billing/Cards?reservationId={res}");
        html.ShouldContain("Guarantee");
        html.ShouldContain("•••• 4242");
    }

    [Fact]
    public async Task Outlets_are_saved_through_the_modal_form()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var api = await Api(h);
        var fb = (await (await api.GetAsync("/api/v1/transaction-codes?pageSize=100", Ct)).Content.ReadFromJsonAsync<PagedResponse<TransactionCodeDto>>(Ct))!
            .Items.Single(c => c.Code == "2000");
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Billing/Outlets");
        var saved = await PostFormAsync(web, "/Billing/Outlets/Save", token, new Dictionary<string, string>
        {
            ["Code"] = "BAR", ["Name"] = "Lobby bar", ["DefaultTransactionCodeId"] = fb.Id.ToString(), ["AmountsIncludeTax"] = fb.PriceIncludesTax.ToString().ToLowerInvariant(),
            ["IsActive"] = "true", ["Mappings[0].Category"] = "Food", ["Mappings[0].TransactionCodeId"] = "",
        }, ajax: true);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        (await api.GetFromJsonAsync<List<OutletDto>>("/api/v1/outlets", Ct))!.ShouldContain(o => o.Code == "BAR" && o.DefaultTransactionCodeId == fb.Id);
    }
}
