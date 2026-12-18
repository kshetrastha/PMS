using Pms.Domain.Identity;
using Shouldly;

namespace Pms.UnitTests;

public class UserTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Locks_out_after_max_failed_attempts()
    {
        var user = new User("jane", "jane@example.com", "Jane");
        for (var i = 0; i < User.MaxFailedAccessAttempts - 1; i++) user.RecordFailedLogin(Now);
        user.IsLockedOut(Now).ShouldBeFalse();

        user.RecordFailedLogin(Now);
        user.IsLockedOut(Now).ShouldBeTrue();
        user.IsLockedOut(Now + User.LockoutDuration + TimeSpan.FromSeconds(1)).ShouldBeFalse();
    }

    [Fact]
    public void Access_changes_rotate_security_stamp_only_when_something_changes()
    {
        var user = new User("jane", "jane@example.com", "Jane");
        var role = Guid.NewGuid();
        var stamp = user.SecurityStamp;

        user.SetRoles([role]);
        user.SecurityStamp.ShouldNotBe(stamp);

        stamp = user.SecurityStamp;
        user.SetRoles([role]);
        user.SecurityStamp.ShouldBe(stamp);
    }
}
