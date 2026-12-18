using System.Text.Json;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pms.Domain.Integrations;
using Pms.Infrastructure.Persistence;

namespace Pms.Infrastructure.Web;

/// <summary>
/// Phase 9: CORS for the booking engine API. The allowed origins come from the active booking-engine interfaces' settings
/// ("allowedOrigins": ["https://www.hotel.example"]), cached for a minute. Other policies are served as configured.
/// </summary>
public sealed class IbeCorsPolicyProvider(IOptions<CorsOptions> options, IMemoryCache cache, IServiceScopeFactory scopes) : ICorsPolicyProvider
{
    public const string PolicyName = "ibe";
    private readonly DefaultCorsPolicyProvider _default = new(options);

    public async Task<CorsPolicy?> GetPolicyAsync(HttpContext context, string? policyName)
    {
        if (policyName != PolicyName) return await _default.GetPolicyAsync(context, policyName);
        var origins = await cache.GetOrCreateAsync("cors:ibe", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PmsDbContext>();
            // Cross-property read: CORS runs before authentication, for every property's website (reason: build the origin list).
            var settings = await db.IntegrationConfigs.IgnoreQueryFilters([PmsDbContext.PropertyFilter]).AsNoTracking()
                .Where(c => c.Kind == IntegrationKind.Ibe && c.IsActive).Select(c => c.SettingsJson).ToListAsync();
            return settings.SelectMany(Origins).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }) ?? [];
        var builder = new CorsPolicyBuilder().WithMethods("GET", "POST").AllowAnyHeader().SetPreflightMaxAge(TimeSpan.FromMinutes(10));
        return (origins.Length == 0 ? builder.DisallowCredentials() : builder.WithOrigins(origins)).Build();
    }

    private static IEnumerable<string> Origins(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("allowedOrigins", out var list)
                && list.ValueKind == JsonValueKind.Array)
                return list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString()!.Trim().TrimEnd('/'))
                    .Where(o => Uri.TryCreate(o, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.AbsolutePath == "/")
                    .ToList();
        }
        catch (JsonException) { }
        return [];
    }
}
