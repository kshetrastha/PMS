namespace Pms.Application.Common.Behaviors;

/// <summary>
/// Put on a MediatR request to require a permission. Checked by <see cref="AuthorizationBehavior{TRequest,TResponse}"/>
/// in addition to [HasPermission] on the controller, so in-process callers cannot skip authorization.
/// </summary>
public interface IRequirePermission
{
    string RequiredPermission { get; }
}
