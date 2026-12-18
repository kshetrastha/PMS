using System.Net;
using System.Net.Http.Json;
using Pms.Application.Security;
using Pms.Contracts.Common;
using Pms.Contracts.Security;
using Pms.Contracts.Users;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Roles and permissions screens end to end: browser => MVC => typed API client => Pms.Api => PostgreSQL.</summary>
[Collection(PmsCollection.Name)]
public sealed class WebRolesTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> AdminWeb()
    {
        var client = app.WebClient();
        await WebForms.LoginAsync(client, PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        return client;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, params (string Key, string Value)[] fields)
    {
        var token = await WebForms.GetAntiforgeryTokenAsync(client, url);
        var form = fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value))
            .Append(new("__RequestVerificationToken", token));
        return await client.PostAsync(url, new FormUrlEncodedContent(form), Ct);
    }

    private async Task<RoleListItem> RoleAsync(string name)
    {
        var api = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);
        var page = await api.GetFromJsonAsync<PagedResponse<RoleListItem>>($"/api/v1/roles?search={Uri.EscapeDataString(name)}&pageSize=100", Ct);
        return page!.Items.Single(r => r.Name == name);
    }

    [Fact]
    public async Task The_sidebar_links_roles_and_permissions_only_for_roles_manage()
    {
        var admin = await AdminWeb();
        var home = await admin.GetStringAsync("/", Ct);
        home.ShouldContain("href=\"/Admin/Roles\"");
        home.ShouldContain("href=\"/Admin/Permissions\"");

        var user = await app.CreateUserAsync(SystemRoles.Manager);
        var manager = app.WebClient();
        await WebForms.LoginAsync(manager, user.UserName, PmsAppFixture.DefaultPassword);
        var managerHome = await manager.GetStringAsync("/", Ct);
        managerHome.ShouldNotContain("href=\"/Admin/Roles\"");
        managerHome.ShouldNotContain("href=\"/Admin/Permissions\"");
    }

    [Fact]
    public async Task Roles_list_and_permission_matrix_render()
    {
        var client = await AdminWeb();

        var roles = await client.GetStringAsync("/Admin/Roles", Ct);
        roles.ShouldContain("id=\"roles-list\"");
        roles.ShouldContain(">Housekeeping</a>");
        roles.ShouldContain("href=\"/Admin/Permissions\""); // the access tabs

        var partial = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/Admin/Roles?isSystem=true")
            { Headers = { { "X-Requested-With", "XMLHttpRequest" } } }, Ct);
        var rows = await partial.Content.ReadAsStringAsync(Ct);
        rows.ShouldContain("id=\"roles-table\"");
        rows.ShouldNotContain("<html");

        var matrix = await client.GetStringAsync("/Admin/Permissions", Ct);
        matrix.ShouldContain("id=\"permission-matrix\"");
        matrix.ShouldContain(Permissions.Admin.RolesManage);
        matrix.ShouldContain("data-pms-matrix-group=\"front-desk\"");
    }

    [Fact]
    public async Task A_custom_role_is_created_and_edited_on_the_full_page_form()
    {
        var client = await AdminWeb();
        var name = $"Desk lead {Guid.NewGuid():N}"[..24];

        var created = await PostAsync(client, "/Admin/Roles/Create",
            ("Name", name), ("Description", "Front desk lead"),
            ("Permissions", Permissions.FrontDesk.Read), ("Permissions", Permissions.FrontDesk.CheckIn));
        created.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var editUrl = created.Headers.Location!.OriginalString;
        editUrl.ShouldStartWith("/Admin/Roles/Edit/");

        var page = await client.GetStringAsync(editUrl, Ct);
        page.ShouldContain(name);
        page.ShouldContain("Role " + name + " created.");
        page.ShouldMatch($"value=\"{Permissions.FrontDesk.CheckIn}\"[^>]*checked");
        page.ShouldNotMatch($"value=\"{Permissions.FrontDesk.CheckOut}\"[^>]*checked");

        var roleId = (await RoleAsync(name)).Id;
        var detail = await (await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword))
            .GetFromJsonAsync<RoleDetail>($"/api/v1/roles/{roleId}", Ct);
        var saved = await PostAsync(client, editUrl,
            ("Name", name), ("Description", "Front desk lead"), ("Version", detail!.Version.ToString()),
            ("Permissions", Permissions.FrontDesk.Read), ("Permissions", Permissions.FrontDesk.CheckOut));
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        var after = await client.GetStringAsync(editUrl, Ct);
        after.ShouldMatch($"value=\"{Permissions.FrontDesk.CheckOut}\"[^>]*checked");
        after.ShouldNotMatch($"value=\"{Permissions.FrontDesk.CheckIn}\"[^>]*checked");
    }

    [Fact]
    public async Task Api_errors_re_render_the_form_and_system_roles_are_read_only()
    {
        var client = await AdminWeb();

        var empty = await PostAsync(client, "/Admin/Roles/Create", ("Name", $"Empty {Guid.NewGuid():N}"[..20]), ("Description", ""));
        empty.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await empty.Content.ReadAsStringAsync(Ct)).ShouldContain("Select at least one permission.");

        var housekeeping = await RoleAsync(SystemRoles.Housekeeping);
        var view = await client.GetStringAsync($"/Admin/Roles/Edit/{housekeeping.Id}", Ct);
        view.ShouldContain("System roles are defined by the application");
        view.ShouldNotContain("Save role");
        view.ShouldContain($"/Admin/Roles/Create?copyFrom={housekeeping.Id}");

        var copy = await client.GetStringAsync($"/Admin/Roles/Create?copyFrom={housekeeping.Id}", Ct);
        copy.ShouldContain("Housekeeping (copy)");
        copy.ShouldMatch($"value=\"{Permissions.Housekeeping.Read}\"[^>]*checked");
    }

    [Fact]
    public async Task Users_can_be_filtered_by_role()
    {
        var client = await AdminWeb();
        var user = await app.CreateUserAsync(SystemRoles.Accounting);
        var accounting = await RoleAsync(SystemRoles.Accounting);

        var html = await client.GetStringAsync($"/Admin/Users?roleId={accounting.Id}&pageSize=100", Ct);
        html.ShouldContain(user.UserName);
        html.ShouldNotContain("<td>" + PmsAppFixture.AdminUserName + "</td>", Case.Sensitive);
        html.ShouldContain($"<option selected=\"selected\" value=\"{accounting.Id}\">");
    }
}
