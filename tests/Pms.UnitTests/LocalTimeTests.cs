using Pms.Domain.Common;
using Pms.Domain.FrontDesk;
using Shouldly;

namespace Pms.UnitTests;

/// <summary>Phase 10 (T1, T2): property-local times across daylight-saving changes, midnight, and unknown zones.</summary>
public sealed class LocalTimeTests
{
    // Europe/London 2026: clocks jump 01:00 → 02:00 on 29 March and fall back 02:00 → 01:00 on 25 October.
    private static readonly TimeZoneInfo London = LocalTime.Zone("Europe/London");
    private static readonly TimeZoneInfo KualaLumpur = LocalTime.Zone("Asia/Kuala_Lumpur");

    private static DateTime Utc(int y, int mo, int d, int h, int mi) => new(y, mo, d, h, mi, 0, DateTimeKind.Utc);

    [Fact]
    public void A_skipped_local_time_moves_forward_by_the_gap()
    {
        // 01:30 does not exist on 29 March; it means 02:30 BST, which is 01:30 UTC.
        LocalTime.ToUtc(new DateTime(2026, 3, 29, 1, 30, 0), London).ShouldBe(Utc(2026, 3, 29, 1, 30));
        // Either side of the gap is ordinary.
        LocalTime.ToUtc(new DateTime(2026, 3, 29, 0, 59, 0), London).ShouldBe(Utc(2026, 3, 29, 0, 59));
        LocalTime.ToUtc(new DateTime(2026, 3, 29, 2, 0, 0), London).ShouldBe(Utc(2026, 3, 29, 1, 0));
    }

    [Fact]
    public void A_repeated_local_time_is_its_first_occurrence()
    {
        // 01:30 happens twice on 25 October: first in BST (00:30 UTC), then in GMT (01:30 UTC).
        LocalTime.ToUtc(new DateTime(2026, 10, 25, 1, 30, 0), London).ShouldBe(Utc(2026, 10, 25, 0, 30));
    }

    [Fact]
    public void Days_start_at_local_midnight_and_a_day_can_be_23_or_25_hours_long()
    {
        var spring = LocalTime.StartOfDayUtc(new DateOnly(2026, 3, 30), London) - LocalTime.StartOfDayUtc(new DateOnly(2026, 3, 29), London);
        var autumn = LocalTime.StartOfDayUtc(new DateOnly(2026, 10, 26), London) - LocalTime.StartOfDayUtc(new DateOnly(2026, 10, 25), London);
        spring.ShouldBe(TimeSpan.FromHours(23));
        autumn.ShouldBe(TimeSpan.FromHours(25));
        // A zone without daylight saving: midnight in Kuala Lumpur (UTC+8) is 16:00 UTC the day before.
        LocalTime.StartOfDayUtc(new DateOnly(2026, 12, 18), KualaLumpur).ShouldBe(Utc(2026, 12, 17, 16, 0));
    }

    [Fact]
    public void A_no_show_cut_off_inside_the_gap_is_not_lost()
    {
        // Cut-off 01:30 (before check-in time, so the morning after arrival): 29 March in London, inside the gap.
        var cutoff = NoShowRules.CutoffUtc(new DateOnly(2026, 3, 28), new TimeOnly(1, 30), new TimeOnly(15, 0), London);
        cutoff.ShouldBe(Utc(2026, 3, 29, 1, 30));
        NoShowRules.IsPast(new DateOnly(2026, 3, 28), new TimeOnly(1, 30), new TimeOnly(15, 0), London, Utc(2026, 3, 29, 1, 29)).ShouldBeFalse();
        NoShowRules.IsPast(new DateOnly(2026, 3, 28), new TimeOnly(1, 30), new TimeOnly(15, 0), London, Utc(2026, 3, 29, 1, 30)).ShouldBeTrue();
    }

    [Fact]
    public void An_unknown_time_zone_is_an_error_not_utc()
    {
        var e = Should.Throw<MissingTimeZoneException>(() => LocalTime.Zone("Mars/Olympus_Mons"));
        e.TimeZoneId.ShouldBe("Mars/Olympus_Mons");
        e.Message.ShouldContain("tzdata");
    }

    [Fact]
    public void Local_and_utc_round_trip_outside_the_changes()
    {
        var local = new DateTime(2026, 7, 1, 23, 59, 0);
        LocalTime.ToLocal(LocalTime.ToUtc(local, London), London).ShouldBe(local);
    }
}
