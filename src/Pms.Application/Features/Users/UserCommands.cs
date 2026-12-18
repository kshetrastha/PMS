using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Security;
using Pms.Contracts.Security;
using Pms.Domain.Identity;

namespace Pms.Application.Features.Users;

public sealed record CreateUserCommand(
    string UserName, string Email, string DisplayName, string Password,
    IReadOnlyList<Guid> RoleIds, IReadOnlyList<Guid> PropertyIds, bool HasAllProperties)
    : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.UsersManage;
}

public sealed record UpdateUserCommand(
    Guid Id, string Email, string DisplayName, string? NewPassword, bool IsActive,
    IReadOnlyList<Guid> RoleIds, IReadOnlyList<Guid> PropertyIds, bool HasAllProperties, uint Version)
    : IRequest, IRequirePermission
{
    public string RequiredPermission => Permissions.Admin.UsersManage;
}

internal static class UserRules
{
    public const int MinPasswordLength = 12;

    public static IRuleBuilderOptions<T, string> ValidPassword<T>(this IRuleBuilder<T, string> rule) =>
        rule.MinimumLength(MinPasswordLength).MaximumLength(128)
            .WithMessage($"Password must be between {MinPasswordLength} and 128 characters.");
}

internal sealed class CreateUserCommandValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.UserName).NotEmpty().MaximumLength(64).Matches("^[A-Za-z0-9._@-]+$")
            .WithMessage("User name may contain letters, digits and . _ @ - only.")
            .MustAsync(async (name, ct) => !await db.Users.AnyAsync(u => u.NormalizedUserName == User.Normalize(name), ct))
            .WithMessage("That user name is already taken.");
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Password).NotEmpty().ValidPassword();
        RuleFor(x => x.RoleIds).NotEmpty().WithMessage("Select at least one role.");
        RuleFor(x => x.PropertyIds).NotEmpty().When(x => !x.HasAllProperties).WithMessage("Select at least one property, or grant access to all properties.");
    }
}

internal sealed class UpdateUserCommandValidator : AbstractValidator<UpdateUserCommand>
{
    public UpdateUserCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.DisplayName).NotEmpty().MaximumLength(128);
        RuleFor(x => x.NewPassword!).ValidPassword().When(x => !string.IsNullOrEmpty(x.NewPassword));
        RuleFor(x => x.RoleIds).NotEmpty().WithMessage("Select at least one role.");
        RuleFor(x => x.PropertyIds).NotEmpty().When(x => !x.HasAllProperties).WithMessage("Select at least one property, or grant access to all properties.");
    }
}

internal sealed class CreateUserCommandHandler(IPmsDbContext db, IPasswordHasher hasher) : IRequestHandler<CreateUserCommand, Guid>
{
    public async Task<Guid> Handle(CreateUserCommand request, CancellationToken cancellationToken)
    {
        var user = new User(request.UserName, request.Email, request.DisplayName);
        user.SetPasswordHash(hasher.Hash(request.Password));
        user.SetAllPropertiesAccess(request.HasAllProperties);
        user.SetRoles(await ExistingRoleIds(db, request.RoleIds, cancellationToken));
        user.SetPropertyAccess(request.HasAllProperties ? [] : request.PropertyIds);
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);
        return user.Id;
    }

    internal static async Task<List<Guid>> ExistingRoleIds(IPmsDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var found = await db.Roles.Where(r => ids.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        if (found.Count != ids.Distinct().Count())
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(CreateUserCommand.RoleIds), "Unknown role.")]);
        return found;
    }
}

internal sealed class UpdateUserCommandHandler(
    IPmsDbContext db, IPasswordHasher hasher, IPermissionService permissions, ICurrentUser currentUser, Features.Auth.TokenIssuer tokens)
    : IRequestHandler<UpdateUserCommand>
{
    public async Task Handle(UpdateUserCommand request, CancellationToken cancellationToken)
    {
        var user = await db.Users.Include(u => u.Roles).Include(u => u.PropertyAccess)
                       .SingleOrDefaultAsync(u => u.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("User", request.Id);

        if (user.Version != request.Version)
            throw new ConflictException("This user was changed by someone else. Reload and try again.");
        if (user.Id == currentUser.UserId && !request.IsActive)
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(request.IsActive), "You cannot deactivate your own account.")]);

        user.UpdateProfile(request.Email, request.DisplayName);
        if (!string.IsNullOrEmpty(request.NewPassword)) user.SetPasswordHash(hasher.Hash(request.NewPassword));
        user.SetAllPropertiesAccess(request.HasAllProperties);
        user.SetRoles(await CreateUserCommandHandler.ExistingRoleIds(db, request.RoleIds, cancellationToken));
        user.SetPropertyAccess(request.HasAllProperties ? [] : request.PropertyIds);
        if (request.IsActive && !user.IsActive) user.Activate();
        if (!request.IsActive && user.IsActive) user.Deactivate();

        // A password reset or deactivation ends every session of that user.
        if (!string.IsNullOrEmpty(request.NewPassword) || !user.IsActive)
            await tokens.RevokeAllForUserAsync(user.Id, user.IsActive ? "Password reset by administrator" : "User deactivated", cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        permissions.Invalidate(user.Id);
    }
}
