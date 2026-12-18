using Microsoft.AspNetCore.Routing;
using Pms.Contracts.Common;

namespace Pms.Web.Infrastructure;

/// <summary>
/// A Razor-rendered page of rows plus the list state (page, size, sort, search, filters). Everything lives in the query
/// string, so lists are bookmarkable and the back button works. Drives _Pager and the sortable-header tag helper.
/// </summary>
public sealed class PagedViewModel<T>
{
    public static readonly int[] PageSizes = [10, 20, 50, 100];

    public PagedViewModel(PagedResponse<T> page, ListQuery query, IDictionary<string, object?>? filters = null)
    {
        Items = page.Items;
        TotalCount = page.TotalCount;
        Page = page.Page;
        PageSize = page.PageSize;
        TotalPages = page.TotalPages;
        SortBy = query.SortBy;
        SortDir = string.Equals(query.SortDir, "desc", StringComparison.OrdinalIgnoreCase) ? "desc" : "asc";
        Search = query.Search;
        Filters = new Dictionary<string, object?>(filters ?? new Dictionary<string, object?>(), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<T> Items { get; }
    public int TotalCount { get; }
    public int Page { get; }
    public int PageSize { get; }
    public int TotalPages { get; }
    public string? SortBy { get; }
    public string SortDir { get; }
    public string? Search { get; }
    public IReadOnlyDictionary<string, object?> Filters { get; }

    public int FirstItem => TotalCount == 0 ? 0 : (Page - 1) * PageSize + 1;
    public int LastItem => Math.Min(Page * PageSize, TotalCount);
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < TotalPages;

    /// <summary>Route values for this list with some values changed (used by pager and sort links).</summary>
    public RouteValueDictionary RouteValues(int? page = null, int? pageSize = null, string? sortBy = null, string? sortDir = null)
    {
        var values = new RouteValueDictionary();
        foreach (var (k, v) in Filters) if (v is not null && !(v is string s && s.Length == 0)) values[k] = v;
        if (!string.IsNullOrWhiteSpace(Search)) values["search"] = Search;
        var sb = sortBy ?? SortBy;
        if (!string.IsNullOrWhiteSpace(sb)) { values["sortBy"] = sb; values["sortDir"] = sortDir ?? SortDir; }
        values["page"] = page ?? Page;
        values["pageSize"] = pageSize ?? PageSize;
        return values;
    }

    /// <summary>Page numbers to show around the current one.</summary>
    public IEnumerable<int> PageWindow(int radius = 2)
    {
        var start = Math.Max(1, Page - radius);
        var end = Math.Min(TotalPages, Page + radius);
        for (var i = start; i <= end; i++) yield return i;
    }
}

/// <summary>Non-generic view of a paged list for the shared _Pager partial.</summary>
public sealed record PagerViewModel(
    int Page, int PageSize, int TotalPages, int TotalCount, int FirstItem, int LastItem,
    Func<int?, int?, RouteValueDictionary> Route, IEnumerable<int> Window)
{
    public static PagerViewModel From<T>(PagedViewModel<T> m) =>
        new(m.Page, m.PageSize, m.TotalPages, m.TotalCount, m.FirstItem, m.LastItem, (p, s) => m.RouteValues(p, s), m.PageWindow().ToList());
}
