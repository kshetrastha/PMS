using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;

namespace Pms.Application.Features.Auth;

/// <summary>
/// Checked on every API request carrying a user access token: the user must still be active and the token's security
/// stamp must match (a password change, role/property change or deactivation rotates the stamp and kills old tokens).
/// </summary>
public sealed record ValidateAccessTokenQuery(Guid UserId, string? SecurityStamp) : IRequest<bool>;

internal sealed class ValidateAccessTokenQueryHandler(IPmsDbContext db) : IRequestHandler<ValidateAccessTokenQuery, bool>
{
    public Task<bool> Handle(ValidateAccessTokenQuery request, CancellationToken cancellationToken) =>
        string.IsNullOrEmpty(request.SecurityStamp)
            ? Task.FromResult(false)
            : db.Users.AnyAsync(u => u.Id == request.UserId && u.IsActive && u.SecurityStamp == request.SecurityStamp, cancellationToken);
}
