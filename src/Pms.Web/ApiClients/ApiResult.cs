using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pms.Web.ApiClients;

/// <summary>A ProblemDetails body returned by Pms.Api.</summary>
public sealed class ApiProblem
{
    public int? Status { get; set; }
    public string? Title { get; set; }
    public string? Detail { get; set; }
    public string? ErrorCode { get; set; }
    public string? TraceId { get; set; }
    public string? CorrelationId { get; set; }
    /// <summary>Validation errors: field name => messages.</summary>
    public Dictionary<string, string[]>? Errors { get; set; }

    [JsonIgnore] public string Message => Detail ?? Title ?? "The request could not be completed.";

    public static ApiProblem FromStatus(HttpStatusCode status) =>
        new() { Status = (int)status, Title = status == HttpStatusCode.ServiceUnavailable ? "The PMS service is not available." : $"Request failed ({(int)status})." };
}

/// <summary>Success data or the API's ProblemDetails. Use for calls whose failures the controller handles (forms).</summary>
public sealed class ApiResult<T>
{
    private ApiResult(T? data, ApiProblem? problem, HttpStatusCode status) { Data = data; Problem = problem; StatusCode = status; }

    public bool IsSuccess => Problem is null;
    public T? Data { get; }
    public ApiProblem? Problem { get; }
    public HttpStatusCode StatusCode { get; }
    public bool IsValidationError => Problem?.Errors is { Count: > 0 };

    public static ApiResult<T> Success(T? data, HttpStatusCode status) => new(data, null, status);
    public static ApiResult<T> Failure(ApiProblem problem, HttpStatusCode status) => new(default, problem, status);

    /// <summary>The data, or throw <see cref="ApiException"/> (rendered by <see cref="ApiExceptionFilter"/>).</summary>
    public T Value => IsSuccess ? Data! : throw new ApiException(StatusCode, Problem!);
}

/// <summary>Marker for responses without a body.</summary>
public readonly record struct NoContent;

/// <summary>An API call failed in a way the controller did not handle. 401 means the session ended.</summary>
public sealed class ApiException(HttpStatusCode status, ApiProblem problem) : Exception(problem.Message)
{
    public HttpStatusCode StatusCode { get; } = status;
    public ApiProblem Problem { get; } = problem;
}

internal static class ApiJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

/// <summary>A file returned by the API (e.g. an identity-document scan).</summary>
public sealed record ApiFile(byte[] Content, string ContentType, string? FileName);
