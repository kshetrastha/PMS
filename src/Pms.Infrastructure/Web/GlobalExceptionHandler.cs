using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pms.Application.Common.Exceptions;
using Pms.Domain.Common;

namespace Pms.Infrastructure.Web;

public sealed class PmsExceptionHandlerOptions
{
    /// <summary>Return false to let the host's error page handle the request (e.g. full-page MVC requests).</summary>
    public Func<HttpContext, bool> ShouldHandle { get; set; } = _ => true;
}

/// <summary>Maps exceptions to RFC 9457 ProblemDetails with errorCode, traceId and correlationId. Never leaks exception details for 500s.</summary>
public sealed class GlobalExceptionHandler(
    IProblemDetailsService problemDetails,
    Microsoft.Extensions.Options.IOptions<PmsExceptionHandlerOptions> options,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (!options.Value.ShouldHandle(httpContext)) return false;

        var (status, code, title, detail) = Map(exception);
        if (status >= 500) logger.LogError(exception, "Unhandled exception");
        else logger.LogInformation("Request failed with {Status} {ErrorCode}: {Message}", status, code, exception.Message);

        var problem = new ProblemDetails { Status = status, Title = title, Detail = detail, Type = $"https://httpstatuses.io/{status}" };
        problem.Extensions["errorCode"] = code;
        problem.Extensions["traceId"] = httpContext.TraceIdentifier;
        if (httpContext.Items[CorrelationIdMiddleware.ItemKey] is string cid) problem.Extensions["correlationId"] = cid;
        if (exception is Application.Features.FrontDesk.PreCheckFailedException pre)
            problem.Extensions["errors"] = pre.Errors;
        if (exception is ValidationException ve)
            problem.Extensions["errors"] = ve.Errors.GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem, Exception = exception });
    }

    public static (int Status, string Code, string Title, string? Detail) Map(Exception exception) => exception switch
    {
        ValidationException => (400, "validation_failed", "One or more validation errors occurred.", null),
        PropertyRequiredException p => (400, "property_required", "No property selected.", p.Message),
        UnauthorizedAccessException => (401, "unauthenticated", "Authentication required.", null),
        ForbiddenAccessException f => (403, "forbidden", "You do not have permission to do this.", f.Detail),
        NotFoundException n => (404, "not_found", "Not found.", n.Message),
        ImmutableFinancialEntityException i => (409, "immutable_financial_record", "Posted financial records cannot be changed.", i.Message),
        ConflictException c => (409, c.Code, "Conflict.", c.Message),
        PaymentDeclinedException p => (402, "payment_declined", "The payment was declined.", p.Message),
        DbUpdateException { InnerException: Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } } =>
            (409, "duplicate", "Duplicate value.", "A record with the same code or number already exists."),
        // room_occupancies: the database's own guard against double-booking a room (checked at commit, so it can arrive unwrapped).
        _ when IsRoomOverlap(exception) => (409, Application.Features.FrontDesk.FrontDeskErrorCodes.RoomUnavailable, "Conflict.",
            "The room was just taken for some of these dates. Reload and choose another room or other dates."),
        DbUpdateConcurrencyException => (409, "concurrency_conflict", "The record was changed by someone else. Reload and try again.", null),
        Application.Features.FrontDesk.PreCheckFailedException f => (f.Status, f.Code, f.Status == 409 ? "Conflict." : "Business rule violated.", f.Message),
        DomainException d => (422, d.Code, "Business rule violated.", d.Message),
        Domain.Common.MissingTimeZoneException t => (500, "time_zone_missing", "The server cannot convert times for this property.", t.Message),
        _ => (500, "server_error", "An unexpected error occurred.", null),
    };

    internal static bool IsRoomOverlap(Exception exception) =>
        (exception as Npgsql.PostgresException ?? exception.InnerException as Npgsql.PostgresException)
            is { SqlState: Npgsql.PostgresErrorCodes.ExclusionViolation, ConstraintName: "ex_room_occupancies_overlap" };
}
