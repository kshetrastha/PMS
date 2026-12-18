using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace Pms.Web.ApiClients;

/// <summary>Shared HTTP plumbing for the typed API clients. Every call returns an <see cref="ApiResult{T}"/>.</summary>
public abstract class ApiClientBase(HttpClient http)
{
    protected HttpClient Http { get; } = http;

    protected Task<ApiResult<T>> GetAsync<T>(string url, CancellationToken ct) =>
        SendAsync<T>(new HttpRequestMessage(HttpMethod.Get, url), ct);

    protected Task<ApiResult<T>> PostAsync<T>(string url, object? body, CancellationToken ct) =>
        SendAsync<T>(new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: ApiJson.Options) }, ct);

    protected Task<ApiResult<T>> PutAsync<T>(string url, object? body, CancellationToken ct) =>
        SendAsync<T>(new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body, options: ApiJson.Options) }, ct);

    protected Task<ApiResult<T>> SendFormAsync<T>(HttpMethod method, string url, MultipartFormDataContent content, CancellationToken ct) =>
        SendAsync<T>(new HttpRequestMessage(method, url) { Content = content }, ct);

    /// <summary>Downloads a file (e.g. a scan). Errors come back as the API's ProblemDetails like any other call.</summary>
    protected async Task<ApiResult<ApiFile>> GetFileAsync(string url, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Get, url), ct); }
        catch (HttpRequestException) { return ApiResult<ApiFile>.Failure(ApiProblem.FromStatus(HttpStatusCode.ServiceUnavailable), HttpStatusCode.ServiceUnavailable); }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                ApiProblem? problem = null;
                if (response.Content.Headers.ContentType?.MediaType is "application/problem+json" or "application/json")
                {
                    try { problem = await response.Content.ReadFromJsonAsync<ApiProblem>(ApiJson.Options, ct); }
                    catch (System.Text.Json.JsonException) { }
                }
                problem ??= ApiProblem.FromStatus(response.StatusCode);
                return ApiResult<ApiFile>.Failure(problem, response.StatusCode);
            }
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            var type = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            var name = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"');
            return ApiResult<ApiFile>.Success(new ApiFile(bytes, type, name), response.StatusCode);
        }
    }

    protected async Task<ApiResult<T>> SendAsync<T>(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, ct);
        }
        catch (HttpRequestException)
        {
            return ApiResult<T>.Failure(ApiProblem.FromStatus(HttpStatusCode.ServiceUnavailable), HttpStatusCode.ServiceUnavailable);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                if (typeof(T) == typeof(NoContent) || response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0)
                    return ApiResult<T>.Success(default, response.StatusCode);
                return ApiResult<T>.Success(await response.Content.ReadFromJsonAsync<T>(ApiJson.Options, ct), response.StatusCode);
            }

            ApiProblem? problem = null;
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is "application/problem+json" or "application/json")
            {
                try { problem = await response.Content.ReadFromJsonAsync<ApiProblem>(ApiJson.Options, ct); }
                catch (System.Text.Json.JsonException) { }
            }
            problem ??= ApiProblem.FromStatus(response.StatusCode);
            problem.Status ??= (int)response.StatusCode;
            return ApiResult<T>.Failure(problem, response.StatusCode);
        }
    }

    /// <summary>Builds "path?a=1&b=x" skipping null values.</summary>
    protected static string WithQuery(string path, params (string Key, object? Value)[] query)
    {
        var sb = new StringBuilder(path);
        var first = true;
        foreach (var (key, value) in query)
        {
            if (value is null || value is string s && string.IsNullOrWhiteSpace(s)) continue;
            var text = value is bool b ? (b ? "true" : "false") : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            sb.Append(first ? '?' : '&').Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(text!));
            first = false;
        }
        return sb.ToString();
    }
}
