using System.Linq.Expressions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Pms.Contracts.Common;

namespace Pms.Application.Common.Paging;

/// <summary>
/// Base for list queries. Page is 1-based; PageSize defaults to 20 and is capped at 100 (never rejected).
/// Sorting is whitelisted per query through <see cref="SortMap{T}"/>; unknown sortBy/sortDir => 400.
/// </summary>
public abstract record PagedQuery
{
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = ListQuery.DefaultPageSize;
    public string? SortBy { get; init; }
    public string? SortDir { get; init; }
    public string? Search { get; init; }

    public int EffectivePage => Math.Max(1, Page);
    public int EffectivePageSize => PageSize < 1 ? ListQuery.DefaultPageSize : Math.Min(PageSize, ListQuery.MaxPageSize);
    public string? Term => string.IsNullOrWhiteSpace(Search) ? null : Search.Trim();
}

/// <summary>One whitelisted sort field: a primary key selector plus optional tie-breakers in the same direction.</summary>
public sealed record SortKey<T>(string Name, IReadOnlyList<LambdaExpression> Selectors)
{
    public SortKey<T> Then<TKey>(Expression<Func<T, TKey>> selector) => this with { Selectors = [.. Selectors, selector] };
}

/// <summary>Whitelist of sortable fields for one list endpoint, applied inside the database query.</summary>
public sealed class SortMap<T>
{
    private readonly string _defaultKey;
    private readonly Dictionary<string, SortKey<T>> _keys = new(StringComparer.OrdinalIgnoreCase);

    public SortMap(string defaultKey, params SortKey<T>[] keys)
    {
        _defaultKey = defaultKey;
        foreach (var key in keys) _keys[key.Name] = key;
        if (!_keys.ContainsKey(defaultKey)) throw new ArgumentException("Default sort key must be in the whitelist.", nameof(defaultKey));
    }

    public static SortKey<T> Key<TKey>(string name, Expression<Func<T, TKey>> selector) => new(name, [selector]);

    public IReadOnlyCollection<string> Allowed => _keys.Keys;

    public IOrderedQueryable<T> Apply(IQueryable<T> query, PagedQuery paging)
    {
        var failures = new List<ValidationFailure>();
        var name = string.IsNullOrWhiteSpace(paging.SortBy) ? _defaultKey : paging.SortBy.Trim();
        if (!_keys.TryGetValue(name, out var key))
            failures.Add(new ValidationFailure(nameof(PagedQuery.SortBy), $"Cannot sort by '{name}'. Allowed: {string.Join(", ", _keys.Keys)}."));

        var dir = paging.SortDir?.Trim().ToLowerInvariant();
        if (dir is not (null or "" or "asc" or "desc"))
            failures.Add(new ValidationFailure(nameof(PagedQuery.SortDir), "sortDir must be 'asc' or 'desc'."));

        if (failures.Count > 0) throw new ValidationException(failures);

        var descending = dir == "desc";
        IOrderedQueryable<T>? ordered = null;
        foreach (var selector in key!.Selectors)
            ordered = Order(ordered ?? query, selector, descending, first: ordered is null);
        if (!string.Equals(key.Name, _defaultKey, StringComparison.OrdinalIgnoreCase))
            foreach (var selector in _keys[_defaultKey].Selectors)
                ordered = Order(ordered!, selector, descending: false, first: false); // stable paging
        return ordered!;
    }

    private static IOrderedQueryable<T> Order(IQueryable<T> source, LambdaExpression selector, bool descending, bool first)
    {
        var method = (first, descending) switch
        {
            (true, false) => nameof(Queryable.OrderBy),
            (true, true) => nameof(Queryable.OrderByDescending),
            (false, false) => nameof(Queryable.ThenBy),
            _ => nameof(Queryable.ThenByDescending),
        };
        var call = Expression.Call(typeof(Queryable), method, [typeof(T), selector.ReturnType], source.Expression, Expression.Quote(selector));
        return (IOrderedQueryable<T>)source.Provider.CreateQuery<T>(call);
    }
}

public static class PagingExtensions
{
    /// <summary>COUNT + Skip/Take executed in the database. The query must already be filtered and ordered.</summary>
    public static async Task<PagedResponse<T>> ToPagedResultAsync<T>(this IQueryable<T> query, PagedQuery paging, CancellationToken cancellationToken = default)
    {
        var page = paging.EffectivePage;
        var size = paging.EffectivePageSize;
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new PagedResponse<T>(items, total, page, size, (int)Math.Ceiling(total / (double)size));
    }

    public static PagedResponse<TOut> Map<TIn, TOut>(this PagedResponse<TIn> page, Func<TIn, TOut> map) =>
        new(page.Items.Select(map).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages);
}
