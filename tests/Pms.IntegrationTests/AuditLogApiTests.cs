using System.Net;
using System.Net.Http.Json;
using Pms.Contracts.Auditing;
using Pms.Contracts.Common;
using Pms.Contracts.Rooms;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Phase 10 (F3): the audit trail is readable through the API and the Admin › Audit log screen, scoped like everything else.</summary>
[Collection(PmsCollection.Name)]
public sealed class AuditLogApiTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<HttpClient> AdminApi(Guid? property = null) =>
        app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, property ?? app.MainPropertyId);

    private async Task<HttpClient> As(string role)
    {
        var user = await app.CreateUserAsync(role, [app.MainPropertyId, app.OtherPropertyId]);
        return await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword, app.MainPropertyId);
    }

    private static async Task<T> OkAsync<T>(HttpResponseMessage r)
    {
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        return (await r.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<AmenityItem> AmenityAsync(HttpClient c)
    {
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var r = await c.PostAsJsonAsync("/api/v1/amenities", new AmenityRequest($"AU{tag}", "Audit kettle", "cup", 5), Ct);
        r.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await r.Content.ReadFromJsonAsync<AmenityItem>(Ct))!;
    }

    [Fact]
    public async Task A_change_shows_who_made_it_with_its_values_and_only_in_its_own_property()
    {
        var admin = await AdminApi();
        var amenity = await AmenityAsync(admin);

        var page = await OkAsync<PagedResponse<AuditLogItem>>(await admin.GetAsync($"/api/v1/audit-logs?entity=Amenity&entityId={amenity.Id}", Ct));
        var row = page.Items.ShouldHaveSingleItem();
        row.Action.ShouldBe("Create");
        row.Actor.ShouldBe(PmsAppFixture.AdminUserName);
        row.ActorType.ShouldBe("User");

        var detail = await OkAsync<AuditLogDetail>(await admin.GetAsync($"/api/v1/audit-logs/{row.Id}", Ct));
        detail.OldValues.ShouldBeNull();
        detail.NewValues.ShouldNotBeNull().ShouldContain("Audit kettle");

        // The search box takes a record id; the date filter uses the property's days, and newest comes first.
        (await OkAsync<PagedResponse<AuditLogItem>>(await admin.GetAsync($"/api/v1/audit-logs?search={amenity.Id}", Ct))).Items.ShouldContain(i => i.Id == row.Id);
        var today = await OkAsync<Pms.Contracts.Properties.CurrentPropertyResponse>(await admin.GetAsync("/api/v1/properties/current", Ct));
        var local = TimeZoneInfo.ConvertTimeFromUtc(row.TimestampUtc, TimeZoneInfo.FindSystemTimeZoneById(today.TimeZoneId));
        var day = DateOnly.FromDateTime(local).ToString("yyyy-MM-dd");
        (await OkAsync<PagedResponse<AuditLogItem>>(await admin.GetAsync($"/api/v1/audit-logs?entityId={amenity.Id}&fromDate={day}&toDate={day}", Ct)))
            .TotalCount.ShouldBe(1);
        var next = DateOnly.FromDateTime(local).AddDays(1).ToString("yyyy-MM-dd");
        (await OkAsync<PagedResponse<AuditLogItem>>(await admin.GetAsync($"/api/v1/audit-logs?entityId={amenity.Id}&fromDate={next}", Ct)))
            .TotalCount.ShouldBe(0);
        var latest = await OkAsync<PagedResponse<AuditLogItem>>(await admin.GetAsync("/api/v1/audit-logs?pageSize=5", Ct));
        latest.Items.Select(i => i.TimestampUtc).ShouldBeInOrder(SortDirection.Descending);

        // Another property does not see the row, list or detail.
        var other = await AdminApi(app.OtherPropertyId);
        (await OkAsync<PagedResponse<AuditLogItem>>(await other.GetAsync($"/api/v1/audit-logs?entityId={amenity.Id}", Ct))).TotalCount.ShouldBe(0);
        (await other.GetAsync($"/api/v1/audit-logs/{row.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Reading_needs_audit_read_and_rows_without_a_property_need_users_manage()
    {
        var accounts = await As("Accounting");   // audit.read, no users.manage
        var desk = await As("FrontOffice");      // neither

        (await desk.GetAsync("/api/v1/audit-logs", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await accounts.GetAsync("/api/v1/audit-logs", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await accounts.GetAsync("/api/v1/audit-logs?system=true", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // A user created outside any property is a system row: the administrator sees it there.
        var created = await app.CreateUserAsync("Housekeeping");
        var admin = await AdminApi();
        var system = await OkAsync<PagedResponse<AuditLogItem>>(await admin.GetAsync($"/api/v1/audit-logs?system=true&entity=User&entityId={created.Id}", Ct));
        system.Items.ShouldContain(i => i.Action == "Create");
        var systemRow = system.Items.First();
        (await accounts.GetAsync($"/api/v1/audit-logs/{systemRow.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await OkAsync<AuditLogEntityTypes>(await admin.GetAsync("/api/v1/audit-logs/entities?system=true", Ct))).Entities.ShouldContain("User");
    }

    [Fact]
    public async Task Filters_are_validated_and_there_is_no_way_to_change_a_row()
    {
        var admin = await AdminApi();
        (await admin.GetAsync("/api/v1/audit-logs?action=Explode", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.GetAsync("/api/v1/audit-logs?sortBy=nope", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.GetAsync("/api/v1/audit-logs?fromDate=2026-12-10&toDate=2026-12-01", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var any = (await OkAsync<PagedResponse<AuditLogItem>>(await admin.GetAsync("/api/v1/audit-logs?pageSize=1", Ct))).Items.Single();
        (await admin.DeleteAsync($"/api/v1/audit-logs/{any.Id}", Ct)).StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        (await admin.PutAsJsonAsync($"/api/v1/audit-logs/{any.Id}", new { }, Ct)).StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task The_admin_screen_lists_entries_with_an_ajax_partial_and_a_details_modal()
    {
        var amenity = await AmenityAsync(await AdminApi());
        var web = app.WebClient();
        await WebForms.LoginAsync(web, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);

        var html = await web.GetStringAsync("/Admin/AuditLogs", Ct);
        html.ShouldContain("id=\"audit-list\"");
        html.ShouldContain("Users, roles and properties");
        html.ShouldContain("<option value=\"Amenity\"");

        var ajax = new HttpRequestMessage(HttpMethod.Get, $"/Admin/AuditLogs?entity=Amenity&search={amenity.Id}") { Headers = { { "X-Requested-With", "XMLHttpRequest" } } };
        var partial = await (await web.SendAsync(ajax, Ct)).Content.ReadAsStringAsync(Ct);
        partial.ShouldNotContain("<html");
        partial.ShouldContain(amenity.Id.ToString());

        var id = System.Text.RegularExpressions.Regex.Match(partial, @"/Admin/AuditLogs/Details/([0-9a-f\-]{36})").Groups[1].Value;
        id.ShouldNotBeNullOrEmpty();
        var modal = await web.GetStringAsync($"/Admin/AuditLogs/Details/{id}", Ct);
        modal.ShouldContain("Audit kettle");
        modal.ShouldContain("modal-body");
    }
}
