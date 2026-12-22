using TimeZoneConverter;

namespace Pms.Domain.Common;

/// <summary>
/// IANA time zones (e.g. Asia/Kuala_Lumpur), resolved through TimeZoneConverter so they work on every host:
/// Linux, and Windows servers without ICU, where <see cref="TimeZoneInfo.FindSystemTimeZoneById"/> rejects IANA ids.
/// </summary>
public static class TimeZones
{
    private static readonly string[] Regions =
        ["Africa/", "America/", "Antarctica/", "Arctic/", "Asia/", "Atlantic/", "Australia/", "Europe/", "Indian/", "Pacific/"];

    private static readonly Lazy<IReadOnlyList<string>> Ids = new(() => TZConvert.KnownIanaTimeZoneNames
        .Where(id => id == "UTC" || Regions.Any(r => id.StartsWith(r, StringComparison.Ordinal)))
        .Where(id => TZConvert.TryGetTimeZoneInfo(id, out _))
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());

    /// <summary>Region-based IANA ids (plus UTC) that this server can resolve: the choices offered for a property.</summary>
    public static IReadOnlyList<string> IanaIds => Ids.Value;

    /// <summary>True for an IANA id (not a Windows id) that this server can resolve.</summary>
    public static bool IsIana(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        id = id.Trim();
        return TZConvert.KnownIanaTimeZoneNames.Contains(id, StringComparer.Ordinal) && TZConvert.TryGetTimeZoneInfo(id, out _);
    }

    public static bool TryFind(string? id, out TimeZoneInfo zone)
    {
        zone = TimeZoneInfo.Utc;
        if (string.IsNullOrWhiteSpace(id) || !TZConvert.TryGetTimeZoneInfo(id.Trim(), out var found)) return false;
        zone = found;
        return true;
    }
}
