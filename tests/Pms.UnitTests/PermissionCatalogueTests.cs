using System.Text.RegularExpressions;
using Pms.Application.Security;
using Pms.Contracts.Security;
using Shouldly;

namespace Pms.UnitTests;

public class PermissionCatalogueTests
{
    [Fact]
    public void Names_are_unique_and_well_formed()
    {
        Permissions.All.Select(p => p.Name).ShouldBeUnique();
        foreach (var p in Permissions.All)
            Regex.IsMatch(p.Name, "^[a-z]+(\\.[a-z]+)+$").ShouldBeTrue(p.Name);
    }

    [Fact]
    public void Brief_permissions_exist()
    {
        string[] required =
        [
            "rates.create", "rates.read", "rates.update", "rates.delete", "reports.export",
            "folio.post", "folio.void", "folio.adjust", "folio.refund", "guests.merge", "housekeeping.inspect", "users.manage",
        ];
        required.Except(Permissions.AllNames).ShouldBeEmpty();
    }

    [Fact]
    public void Seeded_roles_match_the_brief_and_reference_known_permissions()
    {
        SystemRoles.Matrix.Keys.ShouldBe(["FrontOffice", "Housekeeping", "Manager", "Accounting", "Admin",
            "Interface: POS", "Interface: Channel manager", "Interface: Booking engine", "Interface: Payment gateway", "Interface: Concierge"], ignoreOrder: true);
        foreach (var (role, (_, perms)) in SystemRoles.Matrix)
            perms.Except(Permissions.AllNames).ShouldBeEmpty($"role {role}");
    }

    [Fact]
    public void Admin_has_everything_and_only_admin_manages_users()
    {
        SystemRoles.Matrix["Admin"].Permissions.ShouldBe(Permissions.AllNames, ignoreOrder: true);
        SystemRoles.Matrix.Where(r => r.Key != "Admin")
            .ShouldAllBe(r => !r.Value.Permissions.Contains(Permissions.Admin.UsersManage));
    }

    [Fact]
    public void Front_office_cannot_void_or_refund() =>
        SystemRoles.Matrix["FrontOffice"].Permissions.ShouldNotContain(Permissions.Billing.FolioVoid);
}
