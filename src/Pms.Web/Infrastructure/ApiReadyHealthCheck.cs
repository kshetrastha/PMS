using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Pms.Web.Infrastructure;

/// <summary>The Web is only ready when the API it calls is: /health/ready of the Web includes the API's /health/ready.</summary>
public sealed class ApiReadyHealthCheck(IHttpClientFactory factory) : IHealthCheck
{
    public const string ClientName = "api-health";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await factory.CreateClient(ClientName).GetAsync("health/ready", cancellationToken);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy("The API is ready.")
                : HealthCheckResult.Unhealthy($"The API answered {(int)response.StatusCode}.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return HealthCheckResult.Unhealthy("The API cannot be reached.");
        }
    }
}
