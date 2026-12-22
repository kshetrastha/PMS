namespace Pms.Domain.Common;

/// <summary>
/// Property-local wall time ↔ UTC, safe across daylight-saving changes (global rule 7: store UTC, think in the property's time zone).
/// <list type="bullet">
/// <item>A local time that does not exist (the clocks jump forward over it) moves forward by the gap: 02:30 in a 02:00 → 03:00 jump is 03:30.</item>
/// <item>A local time that happens twice (the clocks go back) is the first occurrence, so a cut-off is never late.</item>
/// <item>An unknown time zone is an error, never a silent fall-back to UTC.</item>
/// </list>
/// </summary>
public static class LocalTime
{
    public static TimeZoneInfo Zone(string timeZoneId)
    {
        try { return TimeZones.TryFind(timeZoneId, out var zone) ? zone : throw new TimeZoneNotFoundException(timeZoneId); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new MissingTimeZoneException(timeZoneId, e);
        }
    }

    /// <summary>The UTC instant of a property-local wall time (its <see cref="DateTime.Kind"/> is ignored).</summary>
    public static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            // In the gap: the offset in force just before the jump maps it to the instant that many minutes after the jump.
            var before = zone.GetUtcOffset(local.AddHours(-3));
            return DateTime.SpecifyKind(local - before, DateTimeKind.Utc);
        }
        if (zone.IsAmbiguousTime(local))
        {
            var first = zone.GetAmbiguousTimeOffsets(local).Max(); // the larger offset is the earlier instant
            return DateTime.SpecifyKind(local - first, DateTimeKind.Utc);
        }
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    public static DateTime ToUtc(DateOnly date, TimeOnly time, TimeZoneInfo zone) => ToUtc(date.ToDateTime(time), zone);

    /// <summary>Local midnight at the start of <paramref name="date"/>, in UTC (a day can start at 01:00 where midnight is skipped).</summary>
    public static DateTime StartOfDayUtc(DateOnly date, TimeZoneInfo zone) => ToUtc(date, TimeOnly.MinValue, zone);

    public static DateTime ToLocal(DateTime utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);
}

/// <summary>The server has no data for a property's time zone (for example a container image without tzdata).</summary>
public sealed class MissingTimeZoneException(string timeZoneId, Exception inner)
    : Exception($"The time zone '{timeZoneId}' is not available on this server. Install the time-zone database (tzdata) or correct the property's time zone.", inner)
{
    public string TimeZoneId { get; } = timeZoneId;
}
