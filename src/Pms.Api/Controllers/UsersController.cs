using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Users;
using Pms.Contracts.Common;
using Pms.Contracts.Security;
using Pms.Contracts.Users;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

[ApiController]
[Route("api/v1/users")]
[HasPermission(Permissions.Admin.UsersManage)]
public sealed class UsersController(ISender sender) : ControllerBase
{
    /// <summary>Paged users. sortBy: userName (default), displayName, email, lastLoginAtUtc. Filters: search, isActive.</summary>
    [HttpGet]
    [ProducesResponseType<PagedResponse<UserListItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<PagedResponse<UserListItem>> List([FromQuery] UserListQuery q, CancellationToken ct) =>
        sender.Send(new GetUsersQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive, RoleId = q.RoleId,
        }, ct);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<UserDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<UserDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetUserQuery(id), ct);

    [HttpPost]
    [ProducesResponseType<UserDetail>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateUserRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new CreateUserCommand(r.UserName, r.Email, r.DisplayName, r.Password, r.RoleIds, r.PropertyIds, r.HasAllProperties), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetUserQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateUserRequest r, CancellationToken ct)
    {
        await sender.Send(new UpdateUserCommand(id, r.Email, r.DisplayName, r.NewPassword, r.IsActive, r.RoleIds, r.PropertyIds, r.HasAllProperties, r.Version), ct);
        return NoContent();
    }
}

/// <summary>
/// Roles and their permissions (roles.manage). System roles are read only (409 system_role_read_only): the application
/// re-applies them on every start. Roles are never deleted; take a custom role off its users instead.
/// </summary>
[ApiController]
[Route("api/v1/roles")]
public sealed class RolesController(ISender sender) : ControllerBase
{
    /// <summary>Paged roles. sortBy: name (default), type. Filters: search, isSystem.</summary>
    [HttpGet]
    [HasPermission(Permissions.Admin.RolesManage)]
    [ProducesResponseType<PagedResponse<RoleListItem>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<PagedResponse<RoleListItem>> List([FromQuery] RoleListQuery q, CancellationToken ct) =>
        sender.Send(new GetRolesQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsSystem = q.IsSystem,
        }, ct);

    /// <summary>Every role as id and name, for the user form's role picker (users.manage).</summary>
    [HttpGet("options")]
    [HasPermission(Permissions.Admin.UsersManage)]
    [ProducesResponseType<IReadOnlyList<OptionDto>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<OptionDto>> Options(CancellationToken ct) => sender.Send(new GetRoleOptionsQuery(), ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Admin.RolesManage)]
    [ProducesResponseType<RoleDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<RoleDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetRoleQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Admin.RolesManage)]
    [ProducesResponseType<RoleDetail>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateRoleRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new CreateRoleCommand(r.Name, r.Description, r.Permissions), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetRoleQuery(id), ct));
    }

    /// <summary>Changes a custom role. Users holding it get the new permissions on their next request.</summary>
    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Admin.RolesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateRoleRequest r, CancellationToken ct)
    {
        await sender.Send(new UpdateRoleCommand(id, r.Name, r.Description, r.Permissions, r.Version), ct);
        return NoContent();
    }
}

/// <summary>The permission catalogue and which roles hold each permission (roles.manage).</summary>
[ApiController]
[Route("api/v1/permissions")]
[HasPermission(Permissions.Admin.RolesManage)]
public sealed class PermissionsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<PermissionMatrix>(StatusCodes.Status200OK)]
    public Task<PermissionMatrix> Matrix(CancellationToken ct) => sender.Send(new GetPermissionMatrixQuery(), ct);
}
