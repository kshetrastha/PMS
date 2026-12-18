using System.Collections.Concurrent;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Reporting;

namespace Pms.IntegrationTests.Infrastructure;

/// <summary>Makes one audit step of one property fail once, just before it commits (resume tests). Per property, so tests do not collide.</summary>
public sealed class TestAuditStepHook(ICurrentUser user) : IAuditStepHook
{
    public static readonly ConcurrentDictionary<Guid, string> FailNext = new();

    public Task BeforeCommitAsync(string step, CancellationToken cancellationToken)
    {
        if (user.PropertyId is { } p && FailNext.TryGetValue(p, out var s) && s == step && FailNext.TryRemove(p, out _))
            throw new InvalidOperationException($"Injected failure in step {step}.");
        return Task.CompletedTask;
    }
}
