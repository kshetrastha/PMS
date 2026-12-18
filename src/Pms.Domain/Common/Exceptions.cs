namespace Pms.Domain.Common;

/// <summary>A business rule was broken. Maps to HTTP 422 with <see cref="Code"/> as the errorCode.</summary>
public class DomainException(string message, string? code = null) : Exception(message)
{
    public string Code { get; } = code ?? "business_rule";
}

public sealed class ImmutableFinancialEntityException(string entityName, object? id)
    : DomainException($"{entityName} {id} is a posted financial record and cannot be modified or deleted. Post a void or adjustment instead.");
