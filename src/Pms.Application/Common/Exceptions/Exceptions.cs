namespace Pms.Application.Common.Exceptions;

public sealed class NotFoundException(string entity, object key)
    : Exception($"{entity} '{key}' was not found.");

/// <summary>Authenticated but not allowed. Maps to HTTP 403. Use <see cref="Because"/> for a reason that is not a missing permission.</summary>
public sealed class ForbiddenAccessException : Exception
{
    public ForbiddenAccessException(string? permission = null)
        : base(permission is null ? "Access denied." : $"Missing permission '{permission}'.") => Permission = permission;

    private ForbiddenAccessException(string reason, bool _) : base(reason) => Reason = reason;

    public static ForbiddenAccessException Because(string reason) => new(reason, true);

    public string? Permission { get; }
    public string? Reason { get; }

    /// <summary>Safe to return to the caller.</summary>
    public string? Detail => Reason ?? (Permission is null ? null : $"Missing permission '{Permission}'.");
}

/// <summary>Maps to HTTP 409 with <see cref="Code"/> as the errorCode (default "conflict").</summary>
public sealed class ConflictException(string message, string? code = null) : Exception(message)
{
    public string Code { get; } = code ?? "conflict";
}

/// <summary>The operation needs a selected property (X-Property-Id) and none was given. Maps to HTTP 400.</summary>
public sealed class PropertyRequiredException()
    : Exception("Select a property: send the X-Property-Id header.");

/// <summary>The payment gateway declined a charge or refund. Maps to HTTP 402 with errorCode "payment_declined".</summary>
public sealed class PaymentDeclinedException(string message) : Exception(message);
