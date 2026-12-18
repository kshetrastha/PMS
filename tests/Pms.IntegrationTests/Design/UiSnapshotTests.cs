using System.Net;
using System.Text.RegularExpressions;
using Pms.IntegrationTests.Infrastructure;

namespace Pms.IntegrationTests.Design;

/// <summary>
/// Design review aid, skipped unless PMS_SNAPSHOT_DIR is set: signs in to the in-memory Web (demo data) and saves the HTML of the main
/// screens to that folder, with a &lt;base&gt; pointing at the snapshot server that also serves wwwroot (PMS_SNAPSHOT_ASSETS, default http://localhost:7199/) so the
/// pages render with the current wwwroot when served from a static file server.
/// </summary>
[Collection(PmsCollection.Name)]
public sealed class UiSnapshotTests(PmsAppFixture app)
{
    private static readonly string? Dir = Environment.GetEnvironmentVariable("PMS_SNAPSHOT_DIR");
    private static readonly string Assets = Environment.GetEnvironmentVariable("PMS_SNAPSHOT_ASSETS") ?? "http://localhost:7199/";

    public static readonly string[] Pages =
    [
        "/", "/FrontDesk", "/FrontDesk/Lists/Arrivals", "/FrontDesk/Lists/InHouse", "/FrontDesk/WalkIn", "/FrontDesk/Concierge",
        "/Reservations/Availability", "/Reservations/Reservations", "/Reservations/Reservations/New", "/Reservations/Groups",
        "/Guests/Guests", "/Guests/Companies",
        "/Housekeeping", "/Housekeeping/Tasks", "/Housekeeping/My", "/Housekeeping/Maintenance", "/Housekeeping/RoomCount",
        "/Billing/Folios", "/Billing/Invoices", "/Billing/TransactionCodes",
        "/Rates/Calendar", "/Rates/RatePlans", "/Rates/Taxes", "/Rates/Quote",
        "/Reports", "/Reports/Centre", "/Reports/NightAudit", "/Reports/Shifts",
        "/Admin/Rooms", "/Admin/RoomTypes", "/Admin/Amenities", "/Admin/PropertySettings", "/Admin/Properties", "/Admin/Users", "/Admin/Roles", "/Admin/Roles/Create", "/Admin/Permissions",
        "/Admin/AuditLogs", "/Admin/Integrations",
    ];

    [Fact]
    public async Task Save_the_main_screens()
    {
        if (Dir is null) Assert.Skip("Set PMS_SNAPSHOT_DIR to save UI snapshots.");
        Directory.CreateDirectory(Dir);

        var anon = app.WebClient();
        await SaveAsync("login", await anon.GetStringAsync("/Account/Login", TestContext.Current.CancellationToken));

        var web = app.WebClient();
        await WebForms.LoginAsync(web, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        var index = new List<string>();
        foreach (var page in Pages)
        {
            var response = await web.GetAsync(page, TestContext.Current.CancellationToken);
            var name = page == "/" ? "home" : page.Trim('/').Replace('/', '-').ToLowerInvariant();
            var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            await SaveAsync(name, response.StatusCode == HttpStatusCode.OK ? html : $"<!-- {(int)response.StatusCode} -->" + html);
            index.Add($"<li><a href=\"{name}.html\">{page}</a> {(int)response.StatusCode}</li>");
        }
        // Dialogs: a create form rendered into the shared modal of a full page, shown open.
        var shell = await web.GetStringAsync("/Admin/RoomTypes", TestContext.Current.CancellationToken);
        foreach (var (name, url) in new[] { ("modal-room-type", "/Admin/RoomTypes/Create"), ("modal-user", "/Admin/Users/Create") })
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url) { Headers = { { "X-Requested-With", "XMLHttpRequest" } } };
            var form = await (await web.SendAsync(request, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            var page = shell.Replace("<div class=\"modal fade\" id=\"pms-modal\" tabindex=\"-1\" aria-hidden=\"true\">", "<div class=\"modal fade show d-block\" id=\"pms-modal\" tabindex=\"-1\">")
                            .Replace("<div class=\"modal-content\"></div>", "<div class=\"modal-content\">" + form + "</div>")
                            .Replace("</body>", "<div class=\"modal-backdrop fade show\"></div></body>");
            await SaveAsync(name, page);
            index.Add($"<li><a href=\"{name}.html\">{url} (dialog)</a></li>");
        }
        await File.WriteAllTextAsync(Path.Combine(Dir, "index.html"), "<!DOCTYPE html><ul>" + string.Join("", index) + "<li><a href=\"login.html\">login</a></li></ul>", TestContext.Current.CancellationToken);
    }

    private static Task SaveAsync(string name, string html)
    {
        html = Regex.Replace(html, "<head>", $"<head><base href=\"{Assets}\">", RegexOptions.IgnoreCase);
        return File.WriteAllTextAsync(Path.Combine(Dir!, name + ".html"), html, TestContext.Current.CancellationToken);
    }
}
