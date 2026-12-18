using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Integrations;
using Pms.Domain.Identity;
using Pms.Infrastructure.Persistence;

namespace Pms.Infrastructure.Security;

/// <summary>Phase 9: the secrets that sign inbound interface calls and vendor webhooks (decrypted only to verify a signature).</summary>
public sealed class InterfaceRequestSecrets(PmsDbContext db, IntegrationSecrets secrets, IDateTimeProvider clock)
{
    /// <summary>The client's signing secret, plus the previous one during the 24-hour rotation overlap.</summary>
    public IReadOnlyList<string> ClientSecrets(ApiClient client)
    {
        var list = new List<string>();
        if (client.EncryptedSigningSecret is { } current) list.Add(secrets.Decrypt(current, client.Id));
        if (client.PreviousEncryptedSigningSecret is { } previous && client.PreviousSecretValidUntilUtc > clock.UtcNow)
            list.Add(secrets.Decrypt(previous, client.Id));
        return list;
    }

    public sealed record WebhookTarget(Guid ConfigId, Guid PropertyId, string? Secret);

    /// <summary>
    /// The active interface a webhook URL names. Cross-property read: no property is selected before the webhook is authenticated
    /// (reason: the URL's config id identifies the property).
    /// </summary>
    public async Task<WebhookTarget?> WebhookAsync(Guid configId, CancellationToken ct)
    {
        var config = await db.IntegrationConfigs.IgnoreQueryFilters([PmsDbContext.PropertyFilter]).AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == configId && c.IsActive, ct);
        if (config is null) return null;
        return new WebhookTarget(config.Id, config.PropertyId,
            config.EncryptedWebhookSecret is { } s ? secrets.Decrypt(s, config.Id) : null);
    }
}
