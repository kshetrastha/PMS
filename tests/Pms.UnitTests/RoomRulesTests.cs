using FluentValidation;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Rooms;
using Pms.Contracts.Rooms;
using Pms.Domain.Common;
using Pms.Domain.Rooms;
using Shouldly;
using DomainStatus = Pms.Domain.Rooms.RoomOperationalStatus;

namespace Pms.UnitTests;

public class RoomCapacityTests
{
    [Fact]
    public void A_valid_capacity_passes() => Should.NotThrow(() => new RoomCapacity(2, 1, 3, 2).Validate());

    [Theory]
    [InlineData(0, 0, 1, 1)]   // no adults
    [InlineData(2, -1, 2, 2)]  // negative children
    [InlineData(2, 1, 4, 2)]   // occupancy above adults + children
    [InlineData(2, 1, 3, 4)]   // base above max occupancy
    [InlineData(2, 1, 3, 0)]   // base below 1
    [InlineData(21, 0, 21, 1)] // above the limit
    public void Invalid_capacities_are_rejected(int adults, int children, int max, int @base) =>
        Should.Throw<DomainException>(() => new RoomCapacity(adults, children, max, @base).Validate());
}

public class RoomTypeTests
{
    private static RoomType Type() =>
        new(Guid.NewGuid(), "dlx", "Deluxe", new RoomCapacity(2, 1, 3, 2), new Money(300m, "MYR"), new Money(200m, "MYR"));

    [Fact]
    public void Code_is_upper_case_and_rates_are_kept() =>
        Type().Code.ShouldBe("DLX");

    [Fact]
    public void Minimum_rate_cannot_exceed_base_rate() =>
        Should.Throw<DomainException>(() => Type().SetRates(new Money(100m, "MYR"), new Money(150m, "MYR")));

    [Fact]
    public void Rates_cannot_mix_currencies() =>
        Should.Throw<Exception>(() => Type().SetRates(new Money(100m, "MYR"), new Money(50m, "USD")));
}

public class RoomStatusPeriodTests
{
    private static readonly DateOnly Today = new(2026, 12, 16);
    private static readonly DateTime Now = new(2026, 12, 16, 3, 0, 0, DateTimeKind.Utc);

    private static RoomStatusPeriod Period(int startOffset, int endOffset, DateOnly? businessDate = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), DomainStatus.OutOfOrder, Today.AddDays(startOffset), Today.AddDays(endOffset), "  Leak  ", businessDate ?? Today);

    [Fact]
    public void Needs_a_reason_dates_in_order_and_an_out_of_order_or_service_status()
    {
        Period(0, 2).Reason.ShouldBe("Leak");
        Should.Throw<DomainException>(() => new RoomStatusPeriod(Guid.NewGuid(), Guid.NewGuid(), DomainStatus.OutOfOrder, Today, Today, " ", Today));
        Should.Throw<DomainException>(() => Period(2, 1));
        Should.Throw<DomainException>(() => Period(-1, 1));
        Should.Throw<DomainException>(() => new RoomStatusPeriod(Guid.NewGuid(), Guid.NewGuid(), DomainStatus.InService, Today, Today, "x", Today));
    }

    [Fact]
    public void Covers_and_overlaps_use_inclusive_dates()
    {
        var p = Period(1, 3);
        p.Covers(Today).ShouldBeFalse();
        p.Covers(Today.AddDays(1)).ShouldBeTrue();
        p.Covers(Today.AddDays(3)).ShouldBeTrue();
        p.Overlaps(Today.AddDays(3), Today.AddDays(5)).ShouldBeTrue();
        p.Overlaps(Today.AddDays(4), Today.AddDays(5)).ShouldBeFalse();
    }

    [Fact]
    public void Releasing_a_period_that_has_started_ends_it_yesterday()
    {
        var p = Period(0, 5);
        var tomorrow = Today.AddDays(2);
        p.Release(tomorrow, Now, Guid.NewGuid(), "Fixed");
        p.IsCancelled.ShouldBeFalse();
        p.EndDate.ShouldBe(Today.AddDays(1));
        p.Covers(tomorrow).ShouldBeFalse();
        p.ReleaseNote.ShouldBe("Fixed");
        p.IsOver(tomorrow).ShouldBeTrue();
    }

    [Fact]
    public void Releasing_a_period_starting_today_or_later_withdraws_it()
    {
        var p = Period(0, 2);
        p.Release(Today, Now, null, null);
        p.IsCancelled.ShouldBeTrue();
        p.Covers(Today).ShouldBeFalse();
        Should.Throw<DomainException>(() => p.Release(Today, Now, null, null));
    }

    [Fact]
    public void Status_changes_are_audited_as_status_change() =>
        Period(0, 1).AuditAction.ShouldBe(Pms.Domain.Common.AuditAction.StatusChange);
}

public class BulkRoomPatternTests
{
    private static BulkCreateRoomsRequest Request(string pattern, int floorFrom = 1, int floorTo = 2, int from = 1, int to = 3) => new()
    {
        FloorFrom = floorFrom, FloorTo = floorTo, NumberFrom = from, NumberTo = to, Pattern = pattern, RoomTypeId = Guid.NewGuid(),
    };

    [Fact]
    public void Default_pattern_gives_floor_and_two_digit_number() =>
        BulkCreateRoomsCommandHandler.Generate(Request("{floor}{nn}")).Select(r => r.Number)
            .ShouldBe(["101", "102", "103", "201", "202", "203"]);

    [Fact]
    public void Other_tokens_and_prefixes_work()
    {
        BulkCreateRoomsCommandHandler.Generate(Request("b{floor}-{nnn}", 1, 1, 7, 8)).Select(r => r.Number).ShouldBe(["B1-007", "B1-008"]);
        BulkCreateRoomsCommandHandler.Generate(Request("{floor}{n}", 3, 3, 9, 10)).ShouldBe([("39", 3), ("310", 3)]);
    }

    [Fact]
    public void A_pattern_without_the_floor_across_floors_is_rejected_as_duplicate() =>
        Should.Throw<ValidationException>(() => BulkCreateRoomsCommandHandler.Generate(Request("{nn}")))
            .Errors.ShouldContain(e => e.PropertyName == "Pattern" && e.ErrorMessage.Contains("more than once"));

    [Fact]
    public void A_pattern_producing_invalid_numbers_is_rejected() =>
        Should.Throw<ValidationException>(() => BulkCreateRoomsCommandHandler.Generate(Request("{floor} {nn}")))
            .Errors.ShouldContain(e => e.PropertyName == "Pattern");
}

public class SortMapTests
{
    private sealed record Row(string Name, int Floor, string Number);
    private sealed record Query : PagedQuery;

    private static readonly SortMap<Row> Map = new("floor",
        SortMap<Row>.Key("floor", (Row r) => r.Floor).Then(r => r.Number),
        SortMap<Row>.Key("name", (Row r) => r.Name));

    private static readonly Row[] Rows = [new("b", 2, "201"), new("a", 1, "102"), new("a", 1, "101"), new("c", 2, "200")];

    [Fact]
    public void Tie_breakers_follow_the_primary_direction() =>
        Map.Apply(Rows.AsQueryable(), new Query { SortDir = "desc" }).Select(r => r.Number).ShouldBe(["201", "200", "102", "101"]);

    [Fact]
    public void Other_keys_fall_back_to_the_default_key_ascending_for_stable_paging() =>
        Map.Apply(Rows.AsQueryable(), new Query { SortBy = "name" }).Select(r => r.Number).ShouldBe(["101", "102", "201", "200"]);

    [Fact]
    public void Unknown_sort_fields_and_directions_are_rejected()
    {
        Should.Throw<ValidationException>(() => Map.Apply(Rows.AsQueryable(), new Query { SortBy = "notes" }));
        Should.Throw<ValidationException>(() => Map.Apply(Rows.AsQueryable(), new Query { SortDir = "up" }));
    }
}
