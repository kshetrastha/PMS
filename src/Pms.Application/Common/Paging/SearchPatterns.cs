namespace Pms.Application.Common.Paging;

/// <summary>
/// LIKE patterns for search boxes (Phase 10, P2). <c>EF.Functions.Like(column, SearchPatterns.Contains(term))</c> becomes
/// <c>column LIKE '%term%'</c>, which the trigram (pg_trgm) indexes serve; <c>string.Contains</c> becomes <c>strpos()</c>, which no
/// index can. The term's own % and _ are escaped (backslash is PostgreSQL's default LIKE escape).
/// </summary>
public static class SearchPatterns
{
    public static string Contains(string term) =>
        "%" + term.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
}
