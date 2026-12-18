using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pms.Application.Security;
using Pms.Contracts.Common;
using Pms.Contracts.Security;
using Pms.Contracts.Users;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>Roles and permissions (roles.manage): custom roles, read-only system roles, and changes that apply at once.</summary>
[Collection(PmsCollection.Name)]
public sealed class RolesApiTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<HttpClient> AdminApi() => app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);

    private static string UniqueName(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..30];

    private static async Task<RoleDetail> CreateAsync(HttpClient api, string name, params string[] permissions)
    {
        var response = await api.PostAsJsonAsync("/api/v1/roles", new CreateRoleRequest(name, "Test role", permissions), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<RoleDetail>(Ct))!;
    }

    private static async Task<IReadOnlyCollection<string>> ErrorFieldsAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return json.GetProperty("errors").EnumerateObject().Select(p => p.Name).ToList();
    }

    [Fact]
    public async Task Lists_system_roles_with_permission_and_user_counts_and_filters_by_type()
    {
        var api = await AdminApi();

        var all = await api.GetFromJsonAsync<PagedResponse<RoleListItem>>("/api/v1/roles?pageSize=100", Ct);
        var admin = all!.Items.Single(r => r.Name == SystemRoles.Admin);
        admin.IsSystem.ShouldBeTrue();
        admin.PermissionCount.ShouldBe(Permissions.All.Count);
        admin.UserCount.ShouldBeGreaterThanOrEqualTo(1);

        var custom = await api.GetFromJsonAsync<PagedResponse<RoleListItem>>("/api/v1/roles?isSystem=false&pageSize=100", Ct);
        custom!.Items.ShouldAllBe(r => !r.IsSystem);

        (await api.GetAsync("/api/v1/roles?sortBy=permissions", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_custom_role_grants_exactly_its_permissions_and_a_change_applies_on_the_next_request()
    {
        var api = await AdminApi();
        var role = await CreateAsync(api, UniqueName("User desk"), Permissions.Admin.UsersManage);
        role.IsSystem.ShouldBeFalse();
        role.Permissions.ShouldBe([Permissions.Admin.UsersManage]);

        var user = await app.CreateUserAsync(role.Name);
        var client = await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword);
        (await client.GetAsync("/api/v1/users", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/api/v1/roles", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var update = await api.PutAsJsonAsync($"/api/v1/roles/{role.Id}", new UpdateRoleRequest(
            role.Name, "Users and roles", [Permissions.Admin.UsersManage, Permissions.Admin.RolesManage], role.Version), Ct);
        update.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The holder's security stamp rotated: the old access token is refused, and a new one carries the new permission.
        (await client.GetAsync("/api/v1/roles", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var again = await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword);
        (await again.GetAsync("/api/v1/roles", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var detail = await api.GetFromJsonAsync<RoleDetail>($"/api/v1/roles/{role.Id}", Ct);
        detail!.Description.ShouldBe("Users and roles");
        detail.Permissions.ShouldBe([Permissions.Admin.RolesManage, Permissions.Admin.UsersManage], ignoreOrder: true);
        detail.UserCount.ShouldBe(1);

        var holders = await api.GetFromJsonAsync<PagedResponse<UserListItem>>($"/api/v1/users?roleId={role.Id}", Ct);
        holders!.Items.ShouldHaveSingleItem().Id.ShouldBe(user.Id);
    }

    [Fact]
    public async Task System_roles_are_read_only()
    {
        var api = await AdminApi();
        var page = await api.GetFromJsonAsync<PagedResponse<RoleListItem>>("/api/v1/roles?isSystem=true&pageSize=100", Ct);
        var housekeeping = page!.Items.Single(r => r.Name == SystemRoles.Housekeeping);
        var detail = await api.GetFromJsonAsync<RoleDetail>($"/api/v1/roles/{housekeeping.Id}", Ct);

        var response = await api.PutAsJsonAsync($"/api/v1/roles/{detail!.Id}", new UpdateRoleRequest(
            detail.Name, detail.Description, [.. detail.Permissions, Permissions.Admin.UsersManage], detail.Version), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ApiHelpers.ErrorCodeAsync(response)).ShouldBe("system_role_read_only");
        (await api.GetFromJsonAsync<RoleDetail>($"/api/v1/roles/{detail.Id}", Ct))!.Permissions.ShouldNotContain(Permissions.Admin.UsersManage);
    }

    [Fact]
    public async Task Invalid_roles_are_refused_with_field_errors()
    {
        var api = await AdminApi();
        var existing = await CreateAsync(api, UniqueName("Night clerk"), Permissions.FrontDesk.Read);

        var duplicate = await api.PostAsJsonAsync("/api/v1/roles", new CreateRoleRequest(existing.Name.ToUpperInvariant(), "", [Permissions.FrontDesk.Read]), Ct);
        duplicate.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ErrorFieldsAsync(duplicate)).ShouldContain("Name");

        var noPermissions = await api.PostAsJsonAsync("/api/v1/roles", new CreateRoleRequest(UniqueName("Empty"), "", []), Ct);
        noPermissions.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ErrorFieldsAsync(noPermissions)).ShouldContain("Permissions");

        var unknown = await api.PostAsJsonAsync("/api/v1/roles", new CreateRoleRequest(UniqueName("Bogus"), "", ["root.everything"]), Ct);
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ErrorFieldsAsync(unknown)).ShouldContain(f => f.StartsWith("Permissions"));

        var stale = await api.PutAsJsonAsync($"/api/v1/roles/{existing.Id}",
            new UpdateRoleRequest(existing.Name, "", [Permissions.FrontDesk.Read], existing.Version + 1), Ct);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task The_permission_matrix_shows_which_roles_hold_each_permission()
    {
        var api = await AdminApi();
        var custom = await CreateAsync(api, UniqueName("Auditor"), Permissions.Admin.AuditRead);

        var matrix = await api.GetFromJsonAsync<PermissionMatrix>("/api/v1/permissions", Ct);
        matrix!.Permissions.Select(p => p.Name).ShouldBe(Permissions.All.Select(p => p.Name));
        var admin = matrix.Roles.Single(r => r.Name == SystemRoles.Admin);
        matrix.Roles.First().IsSystem.ShouldBeTrue();

        var audit = matrix.Permissions.Single(p => p.Name == Permissions.Admin.AuditRead);
        audit.RoleIds.ShouldContain(admin.Id);
        audit.RoleIds.ShouldContain(custom.Id);
        matrix.Permissions.Single(p => p.Name == Permissions.Admin.RolesManage).RoleIds.ShouldNotContain(custom.Id);
    }

    [Fact]
    public async Task Only_roles_manage_may_see_or_change_roles()
    {
        var user = await app.CreateUserAsync(SystemRoles.FrontOffice);
        var client = await app.SignedInAsync(user.UserName, PmsAppFixture.DefaultPassword);

        (await client.GetAsync("/api/v1/roles", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.GetAsync("/api/v1/permissions", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.GetAsync("/api/v1/roles/options", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync("/api/v1/roles", new CreateRoleRequest("Sneaky", "", [Permissions.Admin.UsersManage]), Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var anonymous = app.ApiClient();
        anonymous.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-token");
        (await anonymous.GetAsync("/api/v1/roles", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
