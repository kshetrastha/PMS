namespace Pms.Domain.Common;

internal static class Text
{
    /// <summary>Trims; blank becomes null.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
