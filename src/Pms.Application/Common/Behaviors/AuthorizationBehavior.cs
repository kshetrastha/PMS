using MediatR;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;

namespace Pms.Application.Common.Behaviors;

/// <summary>Runs before validation so callers without access learn nothing from validation errors.</summary>
public sealed class AuthorizationBehavior<TRequest, TResponse>(ICurrentUser currentUser, IPermissionService permissions)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is IRequirePermission secured)
        {
            if (!currentUser.IsAuthenticated)
                throw new UnauthorizedAccessException();
            if (!await permissions.HasPermissionAsync(secured.RequiredPermission, cancellationToken))
                throw new ForbiddenAccessException(secured.RequiredPermission);
        }

        return await next(cancellationToken);
    }
}
