using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Contracts.Auth;
using Pms.Domain.Identity;

namespace Pms.Application.Features.Auth;

// ---- Login ---------------------------------------------------------------------------------

/// <summary>Verifies credentials (with lockout) and starts a new refresh-token family. Anonymous by design.</summary>
public sealed record LoginCommand(string UserName, string Password) : IRequest<AuthResult>;

internal sealed class LoginCommandHandler(
    IPmsDbContext db, IPasswordHasher hasher, IDateTimeProvider clock, TokenIssuer issuer, AuthTokenSettings settings)
    : IRequestHandler<LoginCommand, AuthResult>
{
    public const string InvalidCredentials = "Invalid user name or password.";
    public const string LockedOut = "This account is temporarily locked after too many failed attempts. Try again later.";

    public async Task<AuthResult> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrEmpty(request.Password))
            return AuthResult.Fail(InvalidCredentials);

        var normalized = User.Normalize(request.UserName);
        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalizedUserName == normalized, cancellationToken);
        var now = clock.UtcNow;

        if (user is null || !user.IsActive || string.IsNullOrEmpty(user.PasswordHash))
        {
            hasher.Hash(request.Password); // similar timing for unknown users
            return AuthResult.Fail(InvalidCredentials);
        }

        if (user.IsLockedOut(now)) return AuthResult.Fail(LockedOut);

        var check = hasher.Verify(user.PasswordHash, request.Password);
        if (check == PasswordCheck.Failed)
        {
            user.RecordFailedLogin(now);
            await db.SaveChangesAsync(cancellationToken);
            return AuthResult.Fail(user.IsLockedOut(now) ? LockedOut : InvalidCredentials);
        }

        if (check == PasswordCheck.SuccessRehashNeeded) user.SetPasswordHash(hasher.Hash(request.Password));
        user.RecordSuccessfulLogin(now);

        var (tokens, _) = await issuer.IssueAsync(user, Guid.CreateVersion7(), now.Add(settings.RefreshTokenLifetime), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return AuthResult.Ok(tokens);
    }
}

// ---- Refresh -------------------------------------------------------------------------------

/// <summary>Rotates a refresh token. Re-using a rotated token revokes the whole family.</summary>
public sealed record RefreshTokenCommand(string RefreshToken) : IRequest<AuthResult>;

internal sealed class RefreshTokenCommandHandler(IPmsDbContext db, IDateTimeProvider clock, TokenIssuer issuer)
    : IRequestHandler<RefreshTokenCommand, AuthResult>
{
    public const string Invalid = "The refresh token is invalid or expired. Sign in again.";

    public async Task<AuthResult> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken)) return AuthResult.Fail(Invalid);

        var hash = TokenIssuer.Hash(request.RefreshToken);
        var current = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        var now = clock.UtcNow;
        if (current is null) return AuthResult.Fail(Invalid);

        if (current.RevokedAtUtc is not null)
        {
            if (current.ReplacedByTokenId is not null)
            {
                await issuer.RevokeFamilyAsync(current.FamilyId, "Reuse of a rotated refresh token", cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
            }
            return AuthResult.Fail(Invalid);
        }

        if (current.ExpiresAtUtc <= now) return AuthResult.Fail(Invalid);

        var user = await db.Users.SingleAsync(u => u.Id == current.UserId, cancellationToken);
        if (!user.IsActive)
        {
            await issuer.RevokeFamilyAsync(current.FamilyId, "User deactivated", cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return AuthResult.Fail(Invalid);
        }

        var (tokens, next) = await issuer.IssueAsync(user, current.FamilyId, current.ExpiresAtUtc, cancellationToken);
        current.Revoke(now, "Rotated", next.Id);
        await db.SaveChangesAsync(cancellationToken);
        return AuthResult.Ok(tokens);
    }
}

// ---- Logout --------------------------------------------------------------------------------

/// <summary>Revokes the refresh-token family the token belongs to. Holding the token is the proof; unknown tokens are ignored.</summary>
public sealed record LogoutCommand(string RefreshToken) : IRequest;

internal sealed class LogoutCommandHandler(IPmsDbContext db, TokenIssuer issuer) : IRequestHandler<LogoutCommand>
{
    public async Task Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken)) return;
        var hash = TokenIssuer.Hash(request.RefreshToken);
        var token = await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        if (token is null) return;
        await issuer.RevokeFamilyAsync(token.FamilyId, "Logout", cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---- Change password -----------------------------------------------------------------------

/// <summary>Current user changes their password. All existing sessions are revoked and a fresh token pair is returned.</summary>
public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword) : IRequest<TokenResponse>;

internal sealed class ChangePasswordCommandValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordCommandValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPassword).NotEmpty().MinimumLength(12).MaximumLength(128)
            .NotEqual(x => x.CurrentPassword).WithMessage("The new password must be different from the current one.");
    }
}

internal sealed class ChangePasswordCommandHandler(
    IPmsDbContext db, ICurrentUser currentUser, IPasswordHasher hasher, IDateTimeProvider clock, TokenIssuer issuer,
    IPermissionService permissions, AuthTokenSettings settings)
    : IRequestHandler<ChangePasswordCommand, TokenResponse>
{
    public async Task<TokenResponse> Handle(ChangePasswordCommand request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId) throw new UnauthorizedAccessException();
        var user = await db.Users.SingleAsync(u => u.Id == userId, cancellationToken);

        if (hasher.Verify(user.PasswordHash, request.CurrentPassword) == PasswordCheck.Failed)
            throw new ValidationException([new FluentValidation.Results.ValidationFailure(nameof(request.CurrentPassword), "The current password is incorrect.")]);

        user.SetPasswordHash(hasher.Hash(request.NewPassword)); // rotates the security stamp => old access tokens stop working
        await issuer.RevokeAllForUserAsync(user.Id, "Password changed", cancellationToken);
        var (tokens, _) = await issuer.IssueAsync(user, Guid.CreateVersion7(), clock.UtcNow.Add(settings.RefreshTokenLifetime), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        permissions.Invalidate(user.Id);
        return tokens;
    }
}
