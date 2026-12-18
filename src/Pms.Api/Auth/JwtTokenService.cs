using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Auth;
using Pms.Contracts.Common;
using Pms.Domain.Common;

namespace Pms.Api.Auth;

/// <summary>
/// Signs access tokens. Permissions ("perm") and allowed properties ("prop") are in the token for clients (Pms.Web hides
/// UI with them); the API itself still authorizes against the database on every request.
/// </summary>
public sealed class JwtTokenService(IOptions<JwtOptions> options, IDateTimeProvider clock) : IAccessTokenFactory
{
    public AccessToken Create(AccessTokenSubject subject)
    {
        var o = options.Value;
        var now = clock.UtcNow;
        var expires = now.AddMinutes(o.AccessTokenMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, subject.UserId.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.CreateVersion7().ToString()),
            new(PmsClaims.Name, subject.UserName),
            new(PmsClaims.DisplayName, subject.DisplayName),
            new(PmsClaims.ActorType, nameof(ActorType.User)),
            new(PmsClaims.SecurityStamp, subject.SecurityStamp),
        };
        claims.AddRange(subject.Permissions.Order().Select(p => new Claim(PmsClaims.Permission, p)));
        claims.AddRange(subject.PropertyIds.Select(p => new Claim(PmsClaims.Property, p.ToString())));

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = o.Issuer,
            Audience = o.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            Subject = new ClaimsIdentity(claims),
            SigningCredentials = new SigningCredentials(Key(o), SecurityAlgorithms.HmacSha256),
        };

        return new AccessToken(new JsonWebTokenHandler().CreateToken(descriptor), expires);
    }

    public static SymmetricSecurityKey Key(JwtOptions o)
    {
        var bytes = Encoding.UTF8.GetBytes(o.SigningKey);
        if (bytes.Length < 32) throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes.");
        return new SymmetricSecurityKey(bytes);
    }
}
