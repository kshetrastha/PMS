using System.Net;
using System.Net.Http.Json;
using System.Text;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.Reservations;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Phase 5 screens end to end: browser => MVC => BillingApiClient => Pms.Api => PostgreSQL, each test in its own hotel.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebBillingTests(PmsAppFixture app)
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

    private static async Task<T> OkAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static async Task<(Guid Reservation, Guid Folio)> StayWithFolioAsync(HttpClient api, ReservationHotel h)
    {
        var res = (await OkAsync<CreateReservationResponse>(await api.PostAsJsonAsync("/api/v1/reservations", h.Booking(h.Today.AddDays(3), 1), Ct),
            HttpStatusCode.Created)).Id;
        var folio = (await OkAsync<OpenFoliosResponse>(await api.PostAsync($"/api/v1/folios/reservation/{res}", null, Ct))).FolioIds[0];
        return (res, folio);
    }

    private static async Task<Dictionary<string, Guid>> CodesAsync(HttpClient api) =>
        (await OkAsync<PagedResponse<TransactionCodeDto>>(await api.GetAsync("/api/v1/transaction-codes?pageSize=100", Ct))).Items.ToDictionary(x => x.Code, x => x.Id);

    [Fact]
    public async Task Every_billing_screen_renders()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var api = await Api(h);
        var (res, folio) = await StayWithFolioAsync(api, h);
        var codes = await CodesAsync(api);
        var charge = await OkAsync<PostingResponse>(await api.PostAsJsonAsync($"/api/v1/folios/{folio}/charges",
            new PostChargeRequest(codes["5000"], 1, 40m, null, null, null, null), Ct));
        var payment = await OkAsync<PostingResponse>(await api.PostAsJsonAsync($"/api/v1/folios/{folio}/payments",
            new PaymentRequest(PaymentMethod.Cash, 10m, 1, null, null), Ct));
        var folioNumber = (await OkAsync<FolioDetail>(await api.GetAsync($"/api/v1/folios/{folio}", Ct))).Number;

        (await web.GetAsync("/Billing", Ct)).Headers.Location!.ToString().ShouldContain("/Billing/Folios");
        (await PageAsync(web, "/Billing/Folios")).ShouldContain(folioNumber);
        var list = await PageAsync(web, "/Billing/Folios?withBalance=true", ajax: true);
        list.ShouldContain(folioNumber);
        list.ShouldNotContain("<html");

        var details = await PageAsync(web, $"/Billing/Folios/Details/{folio}");
        details.ShouldContain("Post charge");
        details.ShouldContain("30.00");           // running balance after 40 − 10
        details.ShouldContain("Routing rules");

        foreach (var (url, text) in new[]
                 {
                     ($"/Billing/Folios/Charge/{folio}", "Transaction code"),
                     ($"/Billing/Folios/Payment/{folio}", "Never type a card number"),
                     ($"/Billing/Folios/Allowance/{folio}", "goodwill credit"),
                     ($"/Billing/Folios/Window/{folio}", "Who pays"),
                     ($"/Billing/Folios/Routing/{folio}", "Charges to route"),
                     ($"/Billing/Folios/BalanceTransfer/{folio}?window=1", "Transfer balance of window 1"),
                     ($"/Billing/Folios/Invoice/{folio}?window=1", "Issue invoice"),
                     ($"/Billing/Folios/Void/{charge.EntryIds[0]}?folioId={folio}", "Void entry"),
                     ($"/Billing/Folios/Adjust/{charge.EntryIds[0]}?folioId={folio}", "Adjust entry"),
                     ($"/Billing/Folios/Transfer/{charge.EntryIds[0]}?folioId={folio}", "Transfer entry"),
                     ($"/Billing/Folios/Refund/{payment.EntryIds[0]}?folioId={folio}&refundable=10.00", "Refund payment"),
                     ("/Billing/TransactionCodes/Create", "New transaction code"),
                     ($"/Billing/TransactionCodes/Edit/{codes["5000"]}", "Edit 5000"),
                     ($"/Billing/Deposits/Take?reservationId={res}", "Take deposit"),
                 })
            (await PageAsync(web, url, ajax: true)).ShouldContain(text);

        (await PageAsync(web, $"/Billing/Folios/Lookup?term={folioNumber}")).ShouldContain(folioNumber);
        (await PageAsync(web, "/Billing/Invoices")).ShouldContain("Invoices and credit notes");
        (await PageAsync(web, "/Billing/TransactionCodes")).ShouldContain("5000");
        (await PageAsync(web, "/Billing/RoomCharges")).ShouldContain("Post room charges");

        var reservation = await PageAsync(web, $"/Reservations/Reservations/Details/{res}");
        reservation.ShouldContain("Deposits and folio");
        reservation.ShouldContain($"Folio {folioNumber}");

        var print = await web.GetAsync($"/Billing/Folios/Print/{folio}?window=1", Ct);
        print.StatusCode.ShouldBe(HttpStatusCode.OK);
        print.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
    }

    [Fact]
    public async Task A_charge_and_a_payment_post_through_the_modals()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var api = await Api(h);
        var (_, folio) = await StayWithFolioAsync(api, h);
        var codes = await CodesAsync(api);
        var token = await WebForms.GetAntiforgeryTokenAsync(web, $"/Billing/Folios/Details/{folio}");

        // A missing code re-renders the form (422) without posting anything.
        var invalid = await PostFormAsync(web, $"/Billing/Folios/Charge/{folio}", token,
            new Dictionary<string, string> { ["Quantity"] = "1", ["UnitPrice"] = "50", ["AutoRoute"] = "true" }, ajax: true);
        invalid.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await invalid.Content.ReadAsStringAsync(Ct)).ShouldContain("Choose a transaction code.");

        var ok = await PostFormAsync(web, $"/Billing/Folios/Charge/{folio}", token, new Dictionary<string, string>
        {
            ["TransactionCodeId"] = codes["5000"].ToString(), ["Quantity"] = "2", ["UnitPrice"] = "25.00", ["AutoRoute"] = "true", ["WindowNumber"] = "1",
        }, ajax: true);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync(Ct));
        (await ok.Content.ReadAsStringAsync(Ct)).ShouldContain("Posted 50.00 to window 1");

        // A declined card is shown on the form, not as an error page.
        var declined = await PostFormAsync(web, $"/Billing/Folios/Payment/{folio}", token, new Dictionary<string, string>
        {
            ["WindowNumber"] = "1", ["Method"] = "Card", ["Amount"] = "20", ["CardToken"] = "decline_4111",
        }, ajax: true);
        declined.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var paid = await PostFormAsync(web, $"/Billing/Folios/Payment/{folio}", token, new Dictionary<string, string>
        {
            ["WindowNumber"] = "1", ["Method"] = "Card", ["Amount"] = "20", ["CardToken"] = "tok_visa_4111",
        }, ajax: true);
        paid.StatusCode.ShouldBe(HttpStatusCode.OK, await paid.Content.ReadAsStringAsync(Ct));

        var detail = await OkAsync<FolioDetail>(await api.GetAsync($"/api/v1/folios/{folio}", Ct));
        detail.Balance.ShouldBe(30m);
        var page = await PageAsync(web, $"/Billing/Folios/Details/{folio}");
        page.ShouldContain(" 4111");
        page.ShouldNotContain("tok_visa_4111");
    }

    [Fact]
    public async Task A_deposit_is_taken_on_the_reservation_and_an_invoice_is_issued_and_downloaded()
    {
        var h = await ReservationHotel.CreateAsync(app);
        var web = await SignedInWeb(h);
        var api = await Api(h);
        var (res, folio) = await StayWithFolioAsync(api, h);
        var codes = await CodesAsync(api);
        var token = await WebForms.GetAntiforgeryTokenAsync(web, $"/Reservations/Reservations/Details/{res}");

        var deposit = await PostFormAsync(web, $"/Billing/Deposits/Take?reservationId={res}", token, new Dictionary<string, string>
        {
            ["Method"] = "BankTransfer", ["Amount"] = "75.00", ["Reference"] = "TT-1",
        }, ajax: true);
        deposit.StatusCode.ShouldBe(HttpStatusCode.OK, await deposit.Content.ReadAsStringAsync(Ct));
        var summary = await OkAsync<DepositSummary>(await api.GetAsync($"/api/v1/reservations/{res}/deposits", Ct));
        summary.Held.ShouldBe(75m);
        (await PageAsync(web, $"/Reservations/Reservations/Details/{res}")).ShouldContain("75.00");

        // Move it to the folio, post a charge, invoice the window.
        (await PostFormAsync(web, $"/Billing/Deposits/Apply?reservationId={res}", token, [])).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await OkAsync<DepositSummary>(await api.GetAsync($"/api/v1/reservations/{res}/deposits", Ct))).Applied.ShouldBe(75m);
        await OkAsync<PostingResponse>(await api.PostAsJsonAsync($"/api/v1/folios/{folio}/charges",
            new PostChargeRequest(codes["5000"], 1, 100m, null, null, null, null), Ct));

        var issued = await PostFormAsync(web, $"/Billing/Folios/IssueInvoice/{folio}?window=1", token, []);
        issued.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = issued.Headers.Location!.ToString();
        location.ShouldContain("/Billing/Invoices/Details/");
        var invoiceId = Guid.Parse(location[(location.LastIndexOf('/') + 1)..]);

        var invoicePage = await PageAsync(web, location);
        invoicePage.ShouldContain("100.00");
        invoicePage.ShouldContain("Credit note");

        var pdf = await web.GetAsync($"/Billing/Invoices/Pdf/{invoiceId}", Ct);
        pdf.StatusCode.ShouldBe(HttpStatusCode.OK);
        pdf.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
        Encoding.ASCII.GetString(await pdf.Content.ReadAsByteArrayAsync(Ct))[..5].ShouldBe("%PDF-");

        var credit = await PostFormAsync(web, $"/Billing/Invoices/CreditNote/{invoiceId}", token,
            new Dictionary<string, string> { ["Reason"] = "Wrong payee" }, ajax: true);
        credit.StatusCode.ShouldBe(HttpStatusCode.OK, await credit.Content.ReadAsStringAsync(Ct));
        (await credit.Content.ReadAsStringAsync(Ct)).ShouldContain("-CN-");
        (await PageAsync(web, "/Billing/Invoices?type=CreditNote", ajax: true)).ShouldContain("Credit note");
    }
}
