namespace Pms.Api.Infrastructure;

/// <summary>Used by the Docker HEALTHCHECK (<c>dotnet Pms.Api.dll --healthcheck</c>): the image needs no curl or shell tools.</summary>
public static class HealthProbe
{
    public static async Task<int> RunAsync(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var response = await http.GetAsync(url);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }
}
