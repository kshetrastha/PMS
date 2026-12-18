using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Pms.Domain.Identity;
using Pms.Infrastructure.Persistence;

namespace Pms.Infrastructure.Security;

/// <summary>
/// API keys look like "pms_{prefix}_{secret}". The prefix is stored in clear for lookup; the full key is stored as SHA-256.
/// (High-entropy random keys do not need a slow hash.)
/// </summary>
public sealed class ApiKeyService(PmsDbContext db)
{
    public sealed record IssuedKey(ApiClient Client, string PlainTextKey);

    public async Task<IssuedKey> CreateAsync(string name, Guid roleId, Guid? propertyId, CancellationToken ct = default)
    {
        var prefix = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var key = $"pms_{prefix}_{secret}";
        var client = new ApiClient(name, prefix, Hash(key), roleId, propertyId);
        db.ApiClients.Add(client);
        await db.SaveChangesAsync(ct);
        return new IssuedKey(client, key);
    }

    public async Task<ApiClient?> ValidateAsync(string presentedKey, CancellationToken ct = default)
    {
        var parts = presentedKey.Split('_');
        if (parts.Length != 3 || parts[0] != "pms") return null;

        var client = await db.ApiClients.AsNoTracking().SingleOrDefaultAsync(c => c.KeyPrefix == parts[1] && c.IsActive, ct);
        if (client is null) return null;

        var expected = Convert.FromHexString(client.KeyHash);
        var actual = Convert.FromHexString(Hash(presentedKey));
        return CryptographicOperations.FixedTimeEquals(expected, actual) ? client : null;
    }

    private static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
