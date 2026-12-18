using Microsoft.AspNetCore.Identity;
using Pms.Application.Common.Interfaces;
using Pms.Domain.Identity;

namespace Pms.Infrastructure.Security;

/// <summary>ASP.NET Core Identity's PBKDF2 hasher (v3 format), without the rest of Identity.</summary>
public sealed class PasswordHasherAdapter : Application.Common.Interfaces.IPasswordHasher
{
    private static readonly PasswordHasher<User> Inner = new();

    public string Hash(string password) => Inner.HashPassword(null!, password);

    public PasswordCheck Verify(string hash, string password) => Inner.VerifyHashedPassword(null!, hash, password) switch
    {
        PasswordVerificationResult.Success => PasswordCheck.Success,
        PasswordVerificationResult.SuccessRehashNeeded => PasswordCheck.SuccessRehashNeeded,
        _ => PasswordCheck.Failed,
    };
}
