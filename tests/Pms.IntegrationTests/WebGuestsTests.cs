using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Phase 3 screens end to end: browser => MVC => typed API client => Pms.Api => PostgreSQL.</summary>
[Collection(PmsCollection.Name)]
public sealed partial class WebGuestsTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Tag() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private async Task<HttpClient> SignedInWeb(string user = PmsAppFixture.AdminUserName, string password = PmsAppFixture.AdminPassword)
    {
        var client = app.WebClient();
        await WebForms.LoginAsync(client, user, password);
        var token = await WebForms.GetAntiforgeryTokenAsync(client, "/");
        (await PostFormAsync(client, "/Account/SwitchProperty", token, new Dictionary<string, string> { ["propertyId"] = app.MainPropertyId.ToString() }))
            .StatusCode.ShouldBeOneOf(HttpStatusCode.Redirect, HttpStatusCode.OK);
        return client;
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

    private static async Task<string> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{url}: {html[..Math.Min(400, html.Length)]}");
        return html;
    }

    private async Task<GuestListItem> DemoGuestAsync(string search)
    {
        var api = await AdminApi();
        return (await api.GetFromJsonAsync<PagedResponse<GuestListItem>>($"/api/v1/guests?search={Uri.EscapeDataString(search)}", Ct))!.Items.First();
    }

    [Fact]
    public async Task Every_guest_screen_renders()
    {
        var web = await SignedInWeb();
        var emma = await DemoGuestAsync("Emma Wilson");

        (await PageAsync(web, "/Guests/Guests")).ShouldContain("Find by ID document number");
        (await PageAsync(web, "/Guests/Guests/Create")).ShouldContain("Save guest");
        (await PageAsync(web, $"/Guests/Guests/Edit/{emma.Id}")).ShouldContain("Emma");

        var profile = await PageAsync(web, $"/Guests/Guests/Details/{emma.Id}");
        foreach (var tab in new[] { "Details", "ID documents", "Preferences", "Communication", "Loyalty", "Stay history" }) profile.ShouldContain(tab);
        profile.ShouldContain("&#x2022;");   // masked number (Razor encodes the bullets)
        profile.ShouldContain("Reveal");     // admin has guests.identity.read

        (await PageAsync(web, "/Guests/Duplicates")).ShouldContain("Duplicate review");
        (await PageAsync(web, "/Guests/Companies")).ShouldContain("Companies and travel agents");
        (await PageAsync(web, "/Guests/Sources")).ShouldContain("IBE");
        (await PageAsync(web, "/Guests/Segments")).ShouldContain("CORPORATE");
        (await PageAsync(web, "/Guests/Regions")).ShouldContain("DOMESTIC");

        foreach (var modal in new[]
                 {
                     $"/Guests/Guests/AddDocument/{emma.Id}", $"/Guests/Guests/AddPreference/{emma.Id}", $"/Guests/Guests/AddCommunication/{emma.Id}",
                     $"/Guests/Guests/EditLoyalty/{emma.Id}", $"/Guests/Guests/AddLoyaltyNote/{emma.Id}", "/Guests/Companies/Create", "/Guests/Sources/Create",
                     "/Guests/Regions/Create",
                 })
        {
            (await PageAsync(web, modal)).ShouldContain("data-pms-modal-form");
        }
    }

    [Fact]
    public async Task The_sidebar_shows_the_guest_section_by_permission()
    {
        var admin = await SignedInWeb();
        var html = await PageAsync(admin, "/");
        html.ShouldContain("/Guests/Guests");
        html.ShouldContain("/Guests/Duplicates");

        var user = await app.CreateUserAsync(Pms.Application.Security.SystemRoles.FrontOffice);
        var frontOffice = await SignedInWeb(user.UserName, PmsAppFixture.DefaultPassword);
        var fo = await PageAsync(frontOffice, "/");
        fo.ShouldContain("/Guests/Guests");
        fo.ShouldNotContain("/Guests/Duplicates"); // no guests.merge
    }

    [Fact]
    public async Task Search_filters_through_the_api_and_ajax_returns_the_partial()
    {
        var web = await SignedInWeb();
        var full = await PageAsync(web, "/Guests/Guests?search=Hiroshi");
        full.ShouldContain("Hiroshi");
        full.ShouldNotContain("Aisyah");

        var request = new HttpRequestMessage(HttpMethod.Get, "/Guests/Guests?search=Rahman");
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        var partial = await (await web.SendAsync(request, Ct)).Content.ReadAsStringAsync(Ct);
        partial.ShouldContain("Rahman");
        partial.ShouldNotContain("<html");
    }

    [Fact]
    public async Task Find_by_document_number_is_a_post_and_finds_the_holder()
    {
        var web = await SignedInWeb();
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Guests/Guests");
        // The seeded passport of the deliberate Emma Wilson duplicate pair, typed differently.
        var response = await PostFormAsync(web, "/Guests/Guests/FindByDocument", token, new Dictionary<string, string> { ["number"] = "gb 5123-4567" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync(Ct);
        html.ShouldContain("2 guest(s) hold a document with that number.");
        html.ShouldContain("Emma Wilson-Hart");
    }

    [Fact]
    public async Task Creating_a_guest_redirects_to_the_profile_and_warns_about_duplicates()
    {
        var web = await SignedInWeb();
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Guests/Guests/Create");
        var last = $"Web{Tag()}";
        var fields = new Dictionary<string, string>
        {
            ["FirstName"] = "Paula", ["LastName"] = last, ["Email"] = $"paula.{Tag()}@example.com",
            ["Phones[0].Type"] = "Mobile", ["Phones[0].Number"] = "+60 12-678 9012", ["Phones[0].IsPrimary"] = "true",
            ["NationalityCode"] = "MY", ["VipLevel"] = "2", ["LanguageCode"] = "en",
        };

        // The live duplicate check returns a partial (empty here: nobody else is called Paula <tag>).
        var check = await PostFormAsync(web, "/Guests/Guests/DuplicateCheck", token, fields, ajax: true);
        check.StatusCode.ShouldBe(HttpStatusCode.OK);

        var created = await PostFormAsync(web, "/Guests/Guests/Create", token, fields);
        created.StatusCode.ShouldBe(HttpStatusCode.Redirect, await created.Content.ReadAsStringAsync(Ct));
        var location = created.Headers.Location!.ToString();
        location.ShouldStartWith("/Guests/Guests/Details/");

        var profile = await PageAsync(web, location);
        profile.ShouldContain($"Paula {last}");
        profile.ShouldContain("VIP 2");

        // Same name and phone again: still saved, and the duplicate warning partial lists the first one.
        var dupCheck = await (await PostFormAsync(web, "/Guests/Guests/DuplicateCheck", token, fields, ajax: true)).Content.ReadAsStringAsync(Ct);
        dupCheck.ShouldContain("may already have a profile");
        dupCheck.ShouldContain(last);
    }

    [Fact]
    public async Task Invalid_input_re_renders_the_form_with_the_api_errors()
    {
        var web = await SignedInWeb();
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Guests/Guests/Create");
        var response = await PostFormAsync(web, "/Guests/Guests/Create", token, new Dictionary<string, string>
        {
            ["FirstName"] = "Only", ["LastName"] = $"Name{Tag()}", // no email, no phone, not flagged
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync(Ct);
        html.ShouldContain("validation-summary-errors");
        html.ShouldContain("Save guest");
    }

    [Fact]
    public async Task Revealing_a_number_through_the_web_is_an_ajax_post_and_needs_identity_read()
    {
        var emma = await DemoGuestAsync("Emma Wilson-Hart");
        var api = await AdminApi();
        var doc = (await api.GetFromJsonAsync<List<IdentityDocumentItem>>($"/api/v1/guests/{emma.Id}/documents", Ct))!.First();

        var web = await SignedInWeb();
        var token = await WebForms.GetAntiforgeryTokenAsync(web, $"/Guests/Guests/Details/{emma.Id}");
        var reveal = await PostFormAsync(web, $"/Guests/Guests/RevealNumber/{emma.Id}?docId={doc.Id}", token, [], ajax: true);
        reveal.StatusCode.ShouldBe(HttpStatusCode.OK);
        reveal.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await reveal.Content.ReadAsStringAsync(Ct)).ShouldContain("GB51234567", Case.Insensitive);

        var accountant = await app.CreateUserAsync(Pms.Application.Security.SystemRoles.Accounting);
        var acc = await SignedInWeb(accountant.UserName, PmsAppFixture.DefaultPassword);
        var page = await PageAsync(acc, $"/Guests/Guests/Details/{emma.Id}");
        page.ShouldNotContain("data-pms-reveal");
        var accToken = TokenRegex().Match(page).Groups[1].Value;
        var denied = await PostFormAsync(acc, $"/Guests/Guests/RevealNumber/{emma.Id}?docId={doc.Id}", WebUtility.HtmlDecode(accToken), [], ajax: true);
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_merge_wizard_preselects_blanks_and_merges()
    {
        var api = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, app.MainPropertyId);
        var last = $"Wiz{Tag()}";
        async Task<Guid> Create(GuestRequest r) =>
            (await (await api.PostAsJsonAsync("/api/v1/guests", r, Ct)).Content.ReadFromJsonAsync<GuestSaveResult>(Ct))!.Id;
        var survivor = await Create(new GuestRequest { FirstName = "Kai", LastName = last, Phones = [new PhoneDto(PhoneType.Mobile, "+60 12-111 0001", true)] });
        var merged = await Create(new GuestRequest
        {
            FirstName = "Kai", LastName = last, Email = $"kai.{Tag()}@example.com", Phones = [new PhoneDto(PhoneType.Mobile, "+60 12-111 0001", true)],
        });

        var web = await SignedInWeb();
        var wizard = await PageAsync(web, $"/Guests/Duplicates/Merge?survivorId={survivor}&mergedId={merged}");
        wizard.ShouldContain("Merge guest profiles");
        // The survivor has no email, so the merged profile's email is picked by default.
        EmailPickRegex().IsMatch(wizard).ShouldBeTrue();

        var token = TokenRegex().Match(wizard).Groups[1].Value;
        var s = await api.GetFromJsonAsync<GuestDetail>($"/api/v1/guests/{survivor}", Ct);
        var m = await api.GetFromJsonAsync<GuestDetail>($"/api/v1/guests/{merged}", Ct);
        var post = await PostFormAsync(web, "/Guests/Duplicates/Merge", WebUtility.HtmlDecode(token), new Dictionary<string, string>
        {
            ["SurvivorId"] = survivor.ToString(), ["MergedId"] = merged.ToString(),
            ["SurvivorVersion"] = s!.Version.ToString(), ["MergedVersion"] = m!.Version.ToString(),
            ["pick-Email"] = "Email",
        });
        post.StatusCode.ShouldBe(HttpStatusCode.Redirect, await post.Content.ReadAsStringAsync(Ct));
        post.Headers.Location!.ToString().ShouldBe($"/Guests/Guests/Details/{survivor}");

        (await api.GetFromJsonAsync<GuestDetail>($"/api/v1/guests/{survivor}", Ct))!.Email.ShouldBe(m.Email);
        (await api.GetFromJsonAsync<GuestDetail>($"/api/v1/guests/{merged}", Ct))!.MergedIntoGuestId.ShouldBe(survivor);
        (await PageAsync(web, $"/Guests/Guests/Details/{merged}")).ShouldContain("was merged");
    }

    [Fact]
    public async Task Setup_forms_save_through_the_api()
    {
        var web = await SignedInWeb();
        var token = await WebForms.GetAntiforgeryTokenAsync(web, "/Guests/Sources");
        var code = $"W{Tag()}";
        var saved = await PostFormAsync(web, "/Guests/Sources/Create", token,
            new Dictionary<string, string> { ["Code"] = code, ["Name"] = "Web source", ["SortOrder"] = "500" }, ajax: true);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));

        var duplicate = await PostFormAsync(web, "/Guests/Sources/Create", token,
            new Dictionary<string, string> { ["Code"] = code, ["Name"] = "Again", ["SortOrder"] = "501" }, ajax: true);
        duplicate.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity); // re-rendered modal with the API's error

        var company = await PostFormAsync(web, "/Guests/Companies/Create", token, new Dictionary<string, string>
        {
            ["Code"] = $"C{Tag()}", ["Name"] = "Web Travel", ["Type"] = "TravelAgent", ["IataNumber"] = "1234567", ["CommissionPercent"] = "10",
        }, ajax: true);
        company.StatusCode.ShouldBe(HttpStatusCode.OK, await company.Content.ReadAsStringAsync(Ct));
        (await PageAsync(web, "/Guests/Guests/CompanyLookup?term=Web%20Travel")).ShouldContain("Web Travel");
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();

    [GeneratedRegex("id=\"pick-Email-m\" value=\"Email\" checked=\"checked\"")]
    private static partial Regex EmailPickRegex();
}
