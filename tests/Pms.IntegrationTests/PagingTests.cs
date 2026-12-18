using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentValidation;
using Pms.Application.Common.Paging;
using Pms.Contracts.Common;
using Pms.Contracts.Users;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

[Collection(PmsCollection.Name)]
public sealed class PagingTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record NotesQuery : PagedQuery;

    [Fact]
    public async Task ToPagedResultAsync_counts_and_pages_in_the_database()
    {
        var actor = new TestCurrentUser { PropertyId = Guid.NewGuid() };
        await using (var db = app.CreateModelContext(actor))
        {
            for (var i = 1; i <= 23; i++) db.Notes.Add(new TestNote($"note {i:00}", actor.PropertyId!.Value));
            await db.SaveChangesAsync(Ct);
        }

        await using var read = app.CreateModelContext(actor);
        var sorts = new SortMap<TestNote>("text", SortMap<TestNote>.Key("text", n => n.Text));

        var page3 = await sorts.Apply(read.Notes, new NotesQuery { Page = 3, PageSize = 10 }).ToPagedResultAsync(new NotesQuery { Page = 3, PageSize = 10 }, Ct);
        page3.TotalCount.ShouldBe(23);
        page3.TotalPages.ShouldBe(3);
        page3.Page.ShouldBe(3);
        page3.Items.Select(n => n.Text).ShouldBe(["note 21", "note 22", "note 23"]);

        var desc = new NotesQuery { PageSize = 5, SortBy = "text", SortDir = "desc" };
        (await sorts.Apply(read.Notes, desc).ToPagedResultAsync(desc, Ct)).Items[0].Text.ShouldBe("note 23");

        var huge = new NotesQuery { PageSize = 10_000 };
        (await sorts.Apply(read.Notes, huge).ToPagedResultAsync(huge, Ct)).PageSize.ShouldBe(ListQuery.MaxPageSize);

        var empty = new NotesQuery { Page = 9 };
        var beyond = await sorts.Apply(read.Notes, empty).ToPagedResultAsync(empty, Ct);
        beyond.Items.ShouldBeEmpty();
        beyond.TotalCount.ShouldBe(23);

        Should.Throw<ValidationException>(() => sorts.Apply(read.Notes, new NotesQuery { SortBy = "createdBy" }));
    }

    [Fact]
    public async Task Users_endpoint_pages_sorts_and_filters()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        for (var i = 0; i < 12; i++) await app.CreateUserAsync("FrontOffice", userName: $"pg{tag}_{i:00}");

        var client = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);

        var page = await client.GetFromJsonAsync<PagedResponse<UserListItem>>($"/api/v1/users?search=pg{tag}&pageSize=5&page=3&sortBy=userName&sortDir=desc", Ct);
        page!.TotalCount.ShouldBe(12);
        page.TotalPages.ShouldBe(3);
        page.PageSize.ShouldBe(5);
        page.Items.Select(u => u.UserName).ShouldBe([$"pg{tag}_01", $"pg{tag}_00"]);
        page.Items[0].Roles.ShouldBe(["FrontOffice"]);

        var defaults = await client.GetFromJsonAsync<PagedResponse<UserListItem>>($"/api/v1/users?search=pg{tag}", Ct);
        defaults!.PageSize.ShouldBe(20);
        defaults.Page.ShouldBe(1);
        defaults.Items[0].UserName.ShouldBe($"pg{tag}_00");

        var capped = await client.GetFromJsonAsync<PagedResponse<UserListItem>>("/api/v1/users?pageSize=500", Ct);
        capped!.PageSize.ShouldBe(100);

        var inactive = await client.GetFromJsonAsync<PagedResponse<UserListItem>>($"/api/v1/users?search=pg{tag}&isActive=false", Ct);
        inactive!.TotalCount.ShouldBe(0);
    }

    [Fact]
    public async Task Unknown_sort_field_is_rejected_with_400()
    {
        var client = await app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword);

        var response = await client.GetAsync("/api/v1/users?sortBy=passwordHash", Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("errorCode").GetString().ShouldBe("validation_failed");
        problem.GetProperty("errors").GetProperty("SortBy")[0].GetString()!.ShouldContain("passwordHash");

        (await client.GetAsync("/api/v1/users?sortDir=sideways", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
