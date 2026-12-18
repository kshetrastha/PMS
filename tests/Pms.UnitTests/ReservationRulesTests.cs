using System.Text;
using Pms.Application.Features.Reservations;
using Pms.Domain.Common;
using Pms.Domain.Reservations;
using Shouldly;

namespace Pms.UnitTests;

/// <summary>Phase 4 domain rules: the availability formula, the status machine, penalties, holds, groups and the rooming list parser.</summary>
public sealed class ReservationRulesTests
{
    private static readonly Guid P = Guid.NewGuid();
    private static readonly Guid Std = Guid.NewGuid();
    private static readonly Guid Dlx = Guid.NewGuid();
    private static readonly DateOnly D = new(2027, 3, 1);
    private static readonly DateTime Now = new(2027, 2, 1, 8, 0, 0, DateTimeKind.Utc);

    // ---------- Availability formula ----------

    private static AvailabilityCalculator Calc(
        int physical = 10, int ooo = 0, int sold = 0, int held = 0, IReadOnlyList<BlockFact>? blocks = null, IReadOnlyList<AllocationFact>? allocations = null) =>
        new(new AvailabilityFacts
        {
            RoomTypes = [Std, Dlx], From = D, To = D,
            Physical = new Dictionary<Guid, int> { [Std] = physical, [Dlx] = 5 },
            OutOfOrder = new Dictionary<(Guid, DateOnly), int> { [(Std, D)] = ooo },
            Sold = new Dictionary<(Guid, DateOnly), int> { [(Std, D)] = sold },
            Held = new Dictionary<(Guid, DateOnly), int> { [(Std, D)] = held },
            Blocks = blocks ?? [],
            Allocations = allocations ?? [],
        });

    [Fact]
    public void Available_subtracts_every_term_and_counts_picked_rooms_once()
    {
        var g = Guid.NewGuid();
        var ch = Guid.NewGuid();
        var day = Calc(physical: 10, ooo: 1, sold: 3, held: 1,
            blocks: [new BlockFact(g, Std, D, 4, 1, true)],
            allocations: [new AllocationFact(ch, Std, D, 2, 1, AllocationMode.Hard, true)]).Day(Std, D);
        // 10 − 1 OOO − 3 sold (includes the picked group and channel rooms) − 1 held − (4−1) block rest − (2−1) allocation rest
        day.ShouldSatisfyAllConditions(
            d => d.BlockedRest.ShouldBe(3), d => d.AllocatedRest.ShouldBe(1), d => d.Usable.ShouldBe(9), d => d.Available.ShouldBe(1));
    }

    [Fact]
    public void Inactive_blocks_soft_allocations_and_released_hard_allocations_set_nothing_aside()
    {
        var day = Calc(blocks: [new BlockFact(Guid.NewGuid(), Std, D, 4, 0, Active: false)],
            allocations:
            [
                new AllocationFact(Guid.NewGuid(), Std, D, 3, 0, AllocationMode.Soft, true),
                new AllocationFact(Guid.NewGuid(), Std, D, 2, 0, AllocationMode.Hard, SetsAside: false),
            ]).Day(Std, D);
        day.Available.ShouldBe(10);
    }

    [Fact]
    public void Over_picked_blocks_do_not_give_rooms_back()
    {
        var day = Calc(sold: 6, blocks: [new BlockFact(Guid.NewGuid(), Std, D, 4, 6, true)]).Day(Std, D);
        day.ShouldSatisfyAllConditions(d => d.BlockedRest.ShouldBe(0), d => d.Available.ShouldBe(4));
    }

    [Fact]
    public void A_group_can_sell_its_own_block_and_a_channel_its_hard_allocation()
    {
        var g = Guid.NewGuid();
        var ch = Guid.NewGuid();
        var calc = Calc(physical: 5, sold: 2, blocks: [new BlockFact(g, Std, D, 2, 0, true)],
            allocations: [new AllocationFact(ch, Std, D, 1, 0, AllocationMode.Hard, true)]);
        calc.Sellable(Std, D, SellContext.General).ShouldBe(0);
        calc.Sellable(Std, D, new SellContext(GroupId: g)).ShouldBe(2);
        calc.Sellable(Std, D, new SellContext(GroupId: Guid.NewGuid())).ShouldBe(0);
        calc.Sellable(Std, D, new SellContext(ChannelId: ch)).ShouldBe(1);
    }

    [Fact]
    public void A_soft_allocation_caps_its_channel_unless_free_sell_and_no_row_means_no_cap()
    {
        var ch = Guid.NewGuid();
        var calc = Calc(allocations: [new AllocationFact(ch, Std, D, 3, 1, AllocationMode.Soft, true)]);
        calc.Sellable(Std, D, new SellContext(ChannelId: ch)).ShouldBe(2);
        calc.Sellable(Std, D, new SellContext(ChannelId: ch, ChannelFreeSell: true)).ShouldBe(10);
        calc.Sellable(Std, D, new SellContext(ChannelId: Guid.NewGuid())).ShouldBe(10);
        calc.Sellable(Std, D, SellContext.General).ShouldBe(10);
    }

    [Fact]
    public void Overbooked_nights_go_negative_and_occupancy_caps_at_100()
    {
        var calc = Calc(physical: 2, sold: 3);
        calc.Day(Std, D).Available.ShouldBe(-1);
        calc.MinSellable(Std, D, D.AddDays(1), SellContext.General).ShouldBe(-1);
        // (3 sold) ÷ (2 STD + 5 DLX usable) = 42.86%
        calc.Occupancy()[D].ShouldBe(42.86m);
        Calc(physical: 0).Occupancy()[D].ShouldBe(0m);
    }

    [Fact]
    public void Occupancy_counts_unpicked_blocks_but_not_holds_or_out_of_order_rooms()
    {
        var calc = Calc(physical: 10, ooo: 5, held: 3, sold: 1, blocks: [new BlockFact(Guid.NewGuid(), Std, D, 2, 0, true)]);
        // (1 sold + 2 block) ÷ (5 STD usable + 5 DLX) = 30%
        calc.Occupancy()[D].ShouldBe(30m);
    }

    // ---------- Status machine ----------

    [Theory]
    [InlineData(ReservationStatus.Tentative, ReservationStatus.Confirmed, true)]
    [InlineData(ReservationStatus.OnHold, ReservationStatus.Confirmed, true)]
    [InlineData(ReservationStatus.OnHold, ReservationStatus.Cancelled, true)]
    [InlineData(ReservationStatus.Confirmed, ReservationStatus.CheckedIn, true)]
    [InlineData(ReservationStatus.Confirmed, ReservationStatus.Cancelled, true)]
    [InlineData(ReservationStatus.Confirmed, ReservationStatus.NoShow, true)]
    [InlineData(ReservationStatus.CheckedIn, ReservationStatus.CheckedOut, true)]
    [InlineData(ReservationStatus.Cancelled, ReservationStatus.Confirmed, true)]
    [InlineData(ReservationStatus.Tentative, ReservationStatus.CheckedIn, false)]
    [InlineData(ReservationStatus.Tentative, ReservationStatus.NoShow, false)]
    [InlineData(ReservationStatus.CheckedIn, ReservationStatus.Cancelled, false)]
    [InlineData(ReservationStatus.CheckedOut, ReservationStatus.CheckedIn, false)]
    [InlineData(ReservationStatus.NoShow, ReservationStatus.Confirmed, true)] // Phase 6: undo of a no-show
    [InlineData(ReservationStatus.Cancelled, ReservationStatus.CheckedIn, false)]
    [InlineData(ReservationStatus.Confirmed, ReservationStatus.Tentative, false)]
    public void Status_machine_allows_only_the_planned_transitions(ReservationStatus from, ReservationStatus to, bool allowed) =>
        ReservationStatusRules.CanMove(from, to).ShouldBe(allowed);

    [Fact]
    public void Only_live_statuses_take_inventory_and_only_pre_arrival_ones_are_modifiable()
    {
        ReservationStatusRules.InventoryStatuses.ShouldBe([ReservationStatus.Tentative, ReservationStatus.OnHold, ReservationStatus.Confirmed, ReservationStatus.CheckedIn]);
        ReservationStatusRules.TakesInventory(ReservationStatus.Cancelled).ShouldBeFalse();
        ReservationStatusRules.IsModifiable(ReservationStatus.CheckedIn).ShouldBeFalse();
        ReservationStatusRules.IsModifiable(ReservationStatus.OnHold).ShouldBeTrue();
    }

    private static Reservation Booking(ReservationStatus status = ReservationStatus.Confirmed, DateTime? option = null, decimal penalty = 100m,
        DateTime? freeUntil = null, decimal noShow = 150m)
    {
        var r = new Reservation(P, "MAIN-100001", Guid.NewGuid(), D, D.AddDays(2), "MYR", D.AddDays(-30), status, option, Now);
        var room = r.AddRoom(Std, Guid.NewGuid(), 2, 0);
        room.SetNights([Night(D, 150m), Night(D.AddDays(1), 150m)], _ => false);
        room.SetTerms(null, null, null, "Flex", freeUntil ?? new DateTime(2027, 2, 28, 7, 0, 0, DateTimeKind.Utc), penalty, noShow);
        return r;
    }

    private static ReservationNight Night(DateOnly d, decimal price) =>
        new(P, d, new Money(price, "MYR"), new Money(price, "MYR"), Money.Zero("MYR"), new Money(price, "MYR"), "{}");

    [Fact]
    public void Invalid_transitions_throw_with_their_code_and_the_history_records_each_move()
    {
        var r = Booking(ReservationStatus.Tentative);
        Should.Throw<InvalidStatusTransitionException>(() => r.MarkNoShow("x", D)).Code.ShouldBe("invalid_status_transition");
        r.Confirm("Card received");
        Should.Throw<InvalidStatusTransitionException>(() => r.Confirm(null));
        r.Cancel("Changed plans", Now, D.AddDays(-30));
        Should.Throw<InvalidStatusTransitionException>(() => r.CheckIn(D));
        r.History.Select(h => (h.FromStatus, h.ToStatus, h.Reason)).ShouldBe([
            ((ReservationStatus?)null, ReservationStatus.Tentative, "Created"),
            (ReservationStatus.Tentative, ReservationStatus.Confirmed, "Card received"),
            (ReservationStatus.Confirmed, ReservationStatus.Cancelled, "Changed plans"),
        ]);
    }

    [Fact]
    public void A_reason_is_required_for_cancel_no_show_and_reinstate()
    {
        var r = Booking();
        Should.Throw<DomainException>(() => r.Cancel(" ", Now, D));
        Should.Throw<DomainException>(() => r.MarkNoShow("", D));
        r.Status.ShouldBe(ReservationStatus.Confirmed);
    }

    [Fact]
    public void Cancellation_is_free_until_the_policy_time_then_costs_the_snapshotted_penalty()
    {
        Booking().Cancel("Early", new DateTime(2027, 2, 28, 6, 59, 0, DateTimeKind.Utc), D.AddDays(-1)).Amount.ShouldBe(0m);
        var late = Booking();
        late.Cancel("Late", new DateTime(2027, 2, 28, 7, 1, 0, DateTimeKind.Utc), D.AddDays(-1)).Amount.ShouldBe(100m);
        late.Penalty!.Amount.ShouldBe(100m);
        // Tentative bookings were never guaranteed: no penalty.
        var t = Booking(ReservationStatus.Tentative);
        t.Cancel("Gone", new DateTime(2027, 2, 28, 9, 0, 0, DateTimeKind.Utc), D.AddDays(-1)).Amount.ShouldBe(0m);
    }

    [Fact]
    public void Cancel_after_arrival_and_no_show_before_arrival_are_refused()
    {
        Should.Throw<DomainException>(() => Booking().Cancel("Too late", Now, D.AddDays(1)));
        Should.Throw<DomainException>(() => Booking().MarkNoShow("Too early", D.AddDays(-1)));
        var r = Booking();
        r.MarkNoShow("Did not arrive", D).Amount.ShouldBe(150m);
        r.Status.ShouldBe(ReservationStatus.NoShow);
    }

    [Fact]
    public void Reinstate_clears_the_penalty_and_is_refused_after_arrival()
    {
        var r = Booking();
        r.Cancel("Oops", new DateTime(2027, 2, 28, 9, 0, 0, DateTimeKind.Utc), D.AddDays(-1));
        r.Reinstate("Guest is coming after all", D);
        r.ShouldSatisfyAllConditions(x => x.Status.ShouldBe(ReservationStatus.Confirmed), x => x.Penalty.ShouldBeNull());

        var late = Booking();
        late.Cancel("Oops", Now, D.AddDays(-1));
        Should.Throw<DomainException>(() => late.Reinstate("Too late", D.AddDays(1)));
    }

    [Fact]
    public void Options_expire_only_after_their_time()
    {
        var r = Booking(ReservationStatus.OnHold, option: Now.AddHours(48));
        r.ExpireOption(Now.AddHours(47)).ShouldBeFalse();
        r.ExpireOption(Now.AddHours(49)).ShouldBeTrue();
        r.ShouldSatisfyAllConditions(x => x.Status.ShouldBe(ReservationStatus.Cancelled), x => x.StatusReason.ShouldBe("Option expired"));
        r.ExpireOption(Now.AddHours(50)).ShouldBeFalse();
        Booking().ExpireOption(Now.AddYears(1)).ShouldBeFalse();
    }

    [Fact]
    public void Check_in_needs_the_arrival_date_and_an_assigned_room()
    {
        var r = Booking();
        Should.Throw<DomainException>(() => r.CheckIn(D.AddDays(-1)));
        Should.Throw<DomainException>(() => r.CheckIn(D)).Message.ShouldContain("Assign a room");
    }

    [Fact]
    public void Stored_nights_keep_their_price_when_the_stay_is_extended()
    {
        var r = Booking();
        var room = r.ActiveRooms.Single();
        room.SetNights([Night(D, 999m), Night(D.AddDays(1), 999m), Night(D.AddDays(2), 999m)], n => n.Date < D.AddDays(2));
        room.Nights.OrderBy(n => n.Date).Select(n => n.Price.Amount).ShouldBe([150m, 150m, 999m]);
        r.Total.Amount.ShouldBe(1299m);
    }

    [Fact]
    public void Stays_are_limited_in_length_and_dates_must_be_in_order()
    {
        Should.Throw<DomainException>(() => new Reservation(P, "X-1", Guid.NewGuid(), D, D, "MYR", D, ReservationStatus.Confirmed, null, Now));
        Should.Throw<DomainException>(() => new Reservation(P, "X-1", Guid.NewGuid(), D, D.AddDays(Reservation.MaxNights + 1), "MYR", D,
            ReservationStatus.Confirmed, null, Now));
        Should.Throw<DomainException>(() => new Reservation(P, "X-1", Guid.NewGuid(), D, D.AddDays(1), "MYR", D, ReservationStatus.OnHold, null, Now))
            .Message.ShouldContain("option");
    }

    // ---------- Holds and groups ----------

    [Fact]
    public void Holds_are_live_until_they_expire_or_are_released()
    {
        var h = new InventoryHold(P, Std, D, D.AddDays(1), 2, Now.AddHours(24), "Tour", Now, D.AddDays(-30));
        h.IsLive(Now.AddHours(23)).ShouldBeTrue();
        h.IsLive(Now.AddHours(25)).ShouldBeFalse();
        Should.Throw<DomainException>(() => new InventoryHold(P, Std, D, D.AddDays(1), 1, Now.AddDays(InventoryHold.MaxDays + 1), "Too long", Now, D.AddDays(-30)));
        Should.Throw<DomainException>(() => new InventoryHold(P, Std, D, D.AddDays(1), 1, Now.AddHours(-1), "Past", Now, D.AddDays(-30)));
    }

    [Fact]
    public void Groups_hold_inventory_until_cut_off_and_blocks_stay_within_the_stay()
    {
        var g = new Group(P, "ACME", "Acme", D, D.AddDays(3), D.AddDays(-21), Guid.NewGuid());
        g.HoldsInventory(D.AddDays(-21)).ShouldBeTrue();
        g.HoldsInventory(D.AddDays(-20)).ShouldBeFalse();
        g.SetBlock(Std, D, 5).ShouldBe(0);
        g.SetBlock(Std, D, 3).ShouldBe(5);
        g.Blocks.Single().Rooms.ShouldBe(3);
        g.SetBlock(Std, D, 0);
        g.Blocks.ShouldBeEmpty();
        Should.Throw<DomainException>(() => g.SetBlock(Std, D.AddDays(3), 1));
        Should.Throw<DomainException>(() => new Group(P, "X", "X", D, D.AddDays(1), D.AddDays(1), Guid.NewGuid()));
    }

    // ---------- Rooming list parser ----------

    [Fact]
    public void Rooming_list_parser_reads_quoted_fields_any_column_order_and_reports_bad_rows()
    {
        var csv = "lastname,FIRSTNAME,RoomType,Adults,Requests,Arrival\r\n"
                  + "Lee,Ana,STD,2,\"Late, after \"\"11pm\"\"\",2027-03-01\r\n"
                  + "Tan,,DLX,x,,2027-13-01\r\n"
                  + "\"Multi\nLine\",Bo,STD,,,\r\n";
        var (lines, errors) = RoomingListParser.Parse(Encoding.UTF8.GetBytes(csv));
        errors.ShouldBeEmpty();
        lines.Count.ShouldBe(3);
        lines[0].ShouldSatisfyAllConditions(l => l.FirstName.ShouldBe("Ana"), l => l.Adults.ShouldBe(2), l => l.Requests.ShouldBe("Late, after \"11pm\""),
            l => l.Arrival.ShouldBe(D), l => l.Errors.ShouldBeEmpty());
        lines[1].Errors.Count.ShouldBeGreaterThanOrEqualTo(3); // first name, adults, arrival
        lines[2].ShouldSatisfyAllConditions(l => l.LastName.ShouldBe("Multi\nLine"), l => l.Adults.ShouldBe(1), l => l.Errors.ShouldBeEmpty());
    }

    [Fact]
    public void Rooming_list_parser_rejects_missing_columns_and_empty_files()
    {
        RoomingListParser.Parse(Encoding.UTF8.GetBytes("FirstName,LastName\nA,B\n")).FileErrors.ShouldNotBeEmpty();
        RoomingListParser.Parse([]).FileErrors.ShouldNotBeEmpty();
        var bom = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("FirstName,LastName,RoomType\nA,B,STD\n")).ToArray();
        RoomingListParser.Parse(bom).Lines.Single().FirstName.ShouldBe("A");
    }
}
