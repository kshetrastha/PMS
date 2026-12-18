using MediatR;
using NSubstitute;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Shouldly;

namespace Pms.UnitTests;

public class AuthorizationBehaviorTests
{
    private sealed record Secured : IRequest<int>, IRequirePermission
    {
        public string RequiredPermission => "rates.create";
    }

    private sealed record Open : IRequest<int>;

    private static (ICurrentUser, IPermissionService) Actor(bool authenticated, params string[] perms)
    {
        var user = Substitute.For<ICurrentUser>();
        user.IsAuthenticated.Returns(authenticated);
        var service = Substitute.For<IPermissionService>();
        service.HasPermissionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => perms.Contains(ci.Arg<string>()));
        return (user, service);
    }

    [Fact]
    public async Task Denies_without_permission()
    {
        var (user, perms) = Actor(true);
        var sut = new AuthorizationBehavior<Secured, int>(user, perms);
        await Should.ThrowAsync<ForbiddenAccessException>(() => sut.Handle(new Secured(), _ => Task.FromResult(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Rejects_anonymous()
    {
        var (user, perms) = Actor(false, "rates.create");
        var sut = new AuthorizationBehavior<Secured, int>(user, perms);
        await Should.ThrowAsync<UnauthorizedAccessException>(() => sut.Handle(new Secured(), _ => Task.FromResult(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Allows_with_permission_and_ignores_open_requests()
    {
        var (user, perms) = Actor(true, "rates.create");
        (await new AuthorizationBehavior<Secured, int>(user, perms).Handle(new Secured(), _ => Task.FromResult(7), TestContext.Current.CancellationToken)).ShouldBe(7);

        var (anon, none) = Actor(false);
        (await new AuthorizationBehavior<Open, int>(anon, none).Handle(new Open(), _ => Task.FromResult(3), TestContext.Current.CancellationToken)).ShouldBe(3);
    }
}
