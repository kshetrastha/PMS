namespace Pms.Contracts.Common;

/// <summary>
/// Standard list query string: page (1-based), pageSize (default 20, capped at 100), sortBy (whitelisted per endpoint),
/// sortDir (asc|desc), search. Endpoint-specific filters are added by subclasses.
/// </summary>
public class ListQuery
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = DefaultPageSize;
    public string? SortBy { get; set; }
    public string? SortDir { get; set; }
    public string? Search { get; set; }
}

/// <summary>Paged list envelope returned by every list endpoint.</summary>
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize, int TotalPages);

public sealed record OptionDto(Guid Id, string Name);
