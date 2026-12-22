using Pms.Application.Features.StayView;
using Pms.Domain.Common;
using Pms.Domain.FrontDesk;
using Pms.Domain.Guests;
using Pms.Domain.Properties;
using Pms.Domain.Reservations;
using Shouldly;

namespace Pms.UnitTests;

/// <summary>Phase 6 domain rules: room suggestion scoring, the no-show cut-off, guarantees, identity documents and the status guards.</summary>
public sealed class FrontDeskRulesTests
{
    private static readonly Guid P = Guid.NewGuid();
    private static readonly Guid Std = Guid.NewGuid();
    private static readonly Guid Dlx = Guid.NewGuid();
    private static readonly Guid SeaView = Guid.NewGuid();
    private static readonly DateOnly D = new(2027, 3, 1);
    private static readonly DateTime Now = new(2027, 2, 1, 8, 0, 0, DateTimeKind.Utc);

    // ---------- Suggestions ----------

    private static RoomCandidate Room(string number, int floor, Guid type, int rank = 0, bool ready = true, bool oos = false, params string[] attributes) =>
        new(Guid.NewGuid(), number, floor, type, type == Std ? "STD" : "DLX", rank, ready, oos, oos ? "Aircon" : null,
            attributes.Contains("Sea view") ? [SeaView] : [], attributes);

    [Fact]
    public void Ready_same_type_rooms_come_first_and_ties_go_to_the_lower_room_number()
    {
        var ranked = RoomSuggestionRules.Rank([Room("110", 1, Std), Room("9", 1, Std), Room("105", 1, Std, ready: false), Room("301", 3, Dlx, rank: 1)],
            Std, 0, arrivalToday: true, [], [], 3);
        ranked.Select(r => r.Room.RoomNumber).ShouldBe(["9", "110", "301", "105"]);
        ranked[0].Score.ShouldBe(RoomSuggestionRules.ReadyPoints);
        ranked[2].IsUpgrade.ShouldBeTrue();
        ranked[2].Score.ShouldBe(RoomSuggestionRules.ReadyPoints - RoomSuggestionRules.UpgradeStepPenalty);
        ranked[3].Reasons.ShouldContain("Not ready (dirty)");
    }

    [Fact]
    public void Preferences_and_requested_attributes_add_points_and_out_of_service_takes_them_away()
    {
        GuestPreferenceHint[] prefs = [new(PreferenceCategory.Floor, "High floor"), new(PreferenceCategory.View, "sea view"), new(PreferenceCategory.Pillow, "Feather")];
        var high = Room("801", 8, Std, attributes: "Sea view");
        var low = Room("101", 1, Std);
        var broken = Room("802", 8, Std, oos: true, attributes: "Sea view");
        var ranked = RoomSuggestionRules.Rank([low, broken, high], Std, 0, arrivalToday: false, prefs, [SeaView], 8);

        ranked.Select(r => r.Room.RoomNumber).ShouldBe(["801", "802", "101"]);
        ranked[0].Score.ShouldBe(2 * RoomSuggestionRules.PreferencePoints + RoomSuggestionRules.AttributePoints);
        ranked[1].Score.ShouldBe(ranked[0].Score - RoomSuggestionRules.OutOfServicePenalty);
        ranked[2].Score.ShouldBe(0); // pillow preferences say nothing about rooms; future arrivals ignore readiness
    }

    [Theory]
    [InlineData("High floor", 7, true)]
    [InlineData("High floor", 2, false)]
    [InlineData("low", 1, true)]
    [InlineData("Floor 5", 5, true)]
    [InlineData("Floor 5", 6, false)]
    [InlineData("quiet", 5, false)]
    public void Floor_preferences_understand_high_low_and_numbers(string value, int floor, bool matches) =>
        RoomSuggestionRules.Matches(Room("x", floor, Std), new GuestPreferenceHint(PreferenceCategory.Floor, value), 10).ShouldBe(matches);

    [Fact]
    public void Room_numbers_sort_numerically_when_they_are_numbers() =>
        new[] { "10", "9", "A1", "100" }.Order(RoomNumberComparer.Instance).ShouldBe(["9", "10", "100", "A1"]);

    // ---------- No-show cut-off ----------

    private static TimeZoneInfo Zone(string id) => TimeZoneInfo.FindSystemTimeZoneById(id);

    [Fact]
    public void The_cut_off_is_property_local_time_on_the_arrival_date()
    {
        NoShowRules.CutoffUtc(D, new TimeOnly(23, 0), new TimeOnly(15, 0), Zone("Asia/Kuala_Lumpur")).ShouldBe(new DateTime(2027, 3, 1, 15, 0, 0, DateTimeKind.Utc));
        // London in summer is UTC+1.
        NoShowRules.CutoffUtc(new DateOnly(2027, 7, 1), new TimeOnly(23, 0), new TimeOnly(15, 0), Zone("Europe/London"))
            .ShouldBe(new DateTime(2027, 7, 1, 22, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void A_cut_off_before_check_in_time_means_the_next_morning()
    {
        NoShowRules.CutoffUtc(D, new TimeOnly(2, 0), new TimeOnly(15, 0), Zone("Asia/Kuala_Lumpur"))
            .ShouldBe(new DateTime(2027, 3, 1, 18, 0, 0, DateTimeKind.Utc)); // 02:00 on 2 March in KL
        var kl = Zone("Asia/Kuala_Lumpur");
        NoShowRules.IsPast(D, new TimeOnly(2, 0), new TimeOnly(15, 0), kl, new DateTime(2027, 3, 1, 17, 59, 0, DateTimeKind.Utc)).ShouldBeFalse();
        NoShowRules.IsPast(D, new TimeOnly(2, 0), new TimeOnly(15, 0), kl, new DateTime(2027, 3, 1, 18, 0, 0, DateTimeKind.Utc)).ShouldBeTrue();
    }

    [Fact]
    public void A_cut_off_in_the_hour_skipped_by_daylight_saving_moves_forward_an_hour()
    {
        // Clocks in London go from 01:00 to 02:00 on 28 March 2027; 01:30 does not exist and becomes 02:30 BST (01:30 UTC).
        NoShowRules.CutoffUtc(new DateOnly(2027, 3, 27), new TimeOnly(1, 30), new TimeOnly(15, 0), Zone("Europe/London"))
            .ShouldBe(new DateTime(2027, 3, 28, 1, 30, 0, DateTimeKind.Utc));
    }

    [Theory]
    [InlineData(GuaranteeType.None, false)]
    [InlineData(GuaranteeType.CardOnFile, true)]
    [InlineData(GuaranteeType.Deposit, true)]
    [InlineData(GuaranteeType.Company, true)]
    public void Only_guaranteed_bookings_carry_the_no_show_penalty(GuaranteeType g, bool guaranteed) => NoShowRules.IsGuaranteed(g).ShouldBe(guaranteed);

    // ---------- Guarantee ----------

    [Theory]
    [InlineData(GuaranteeType.CardOnFile, 0, 0, false, false, true)]
    [InlineData(GuaranteeType.Deposit, 200, 100, false, false, false)]
    [InlineData(GuaranteeType.Deposit, 200, 200, false, false, true)]
    [InlineData(GuaranteeType.Deposit, 200, 0, false, true, true)]
    [InlineData(GuaranteeType.Company, 0, 0, false, false, false)]
    [InlineData(GuaranteeType.Company, 0, 0, true, false, true)]
    [InlineData(GuaranteeType.TravelAgent, 500, 0, true, false, true)]
    public void Check_in_is_guaranteed_by_deposit_company_or_card_hold(GuaranteeType g, int required, int held, bool company, bool preAuth, bool ok) =>
        GuaranteeRules.IsSatisfied(g, required, held, company, preAuth).ShouldBe(ok);

    [Fact]
    public void The_default_card_hold_is_the_open_stay_balance_plus_incidentals_per_night()
    {
        GuaranteeRules.DefaultPreAuthorization(400m, 50m, 2).ShouldBe(500m);
        GuaranteeRules.DefaultPreAuthorization(-30m, 50m, 0).ShouldBe(50m);
    }

    // ---------- Identity documents ----------

    [Fact]
    public void Id_requirements_name_who_must_show_a_document()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var none = IdRules.RequiredFor(IdRequirement.None, 2, [a]);
        none.Required.ShouldBeEmpty();
        none.Unnamed.ShouldBe(0);
        var primary = IdRules.RequiredFor(IdRequirement.PrimaryGuest, 2, [a, b]);
        primary.Required.ShouldBe([a]);
        primary.Unnamed.ShouldBe(0);
        IdRules.RequiredFor(IdRequirement.PrimaryGuest, 1, []).Unnamed.ShouldBe(1);
        var all = IdRules.RequiredFor(IdRequirement.AllAdults, 3, [a, b]);
        all.Required.ShouldBe([a, b]);
        all.Unnamed.ShouldBe(1);
    }

    [Theory]
    [InlineData(true, 10, false, false, true)]
    [InlineData(true, -1, false, false, false)]
    [InlineData(false, 10, true, false, false)]
    [InlineData(true, 10, false, true, false)]
    [InlineData(true, 10, true, true, true)]
    public void A_document_counts_when_active_unexpired_and_scanned_if_required(bool active, int daysToExpiry, bool scan, bool requireScan, bool counts) =>
        IdRules.Counts(active, D.AddDays(daysToExpiry), scan, requireScan, D).ShouldBe(counts);

    // ---------- Status guards ----------

    private static Reservation Booking()
    {
        var r = new Reservation(P, "MAIN-200001", Guid.NewGuid(), D, D.AddDays(2), "MYR", D.AddDays(-30), ReservationStatus.Confirmed, null, Now);
        var room = r.AddRoom(Std, Guid.NewGuid(), 2, 0);
        room.SetNights([Night(D, 150m), Night(D.AddDays(1), 150m)], _ => false);
        room.SetTerms(null, null, null, "Flex", Now, 150m, 150m);
        return r;
    }

    private static ReservationNight Night(DateOnly d, decimal price) =>
        new(P, d, new Money(price, "MYR"), new Money(price, "MYR"), Money.Zero("MYR"), new Money(price, "MYR"), "{}");

    [Fact]
    public void A_checked_in_guest_cannot_be_moved_here_and_an_upgrade_keeps_the_booked_type()
    {
        var r = Booking();
        var line = r.ActiveRooms.Single();
        Should.Throw<DomainException>(() => r.ChangeLineRoomType(line.Id, Dlx, " ")).ShouldNotBeNull();
        r.ChangeLineRoomType(line.Id, Dlx, "Loyal guest");
        line.RoomTypeId.ShouldBe(Dlx);
        line.OriginalRoomTypeId.ShouldBe(Std);
        line.UpgradeReason.ShouldBe("Loyal guest");
        r.Total.Amount.ShouldBe(300m);

        r.AssignRoom(line.Id, Guid.NewGuid());
        r.CheckIn(D);
        Should.Throw<DomainException>(() => r.AssignRoom(line.Id, Guid.NewGuid())).Code.ShouldBe("room_move_not_supported");
    }

    [Fact]
    public void A_non_guaranteed_no_show_carries_no_penalty_and_undo_is_possible_until_departure()
    {
        var r = Booking();
        r.MarkNoShow("No-show at cut-off", D, chargePenalty: false).Amount.ShouldBe(0m);
        r.PenaltyAmount.ShouldBe(0m);
        Should.Throw<DomainException>(() => r.UndoNoShow("Arrived", D.AddDays(2)));
        r.UndoNoShow("Arrived late", D.AddDays(1));
        r.Status.ShouldBe(ReservationStatus.Confirmed);
        r.PenaltyAmount.ShouldBeNull();

        var guaranteed = Booking();
        guaranteed.MarkNoShow("No-show at cut-off", D).Amount.ShouldBe(150m);
    }

    // ---------- Stay View ----------

    [Fact]
    public void An_in_house_stay_can_leave_earlier_but_keeps_a_night_and_never_the_past()
    {
        var r = Booking();
        Should.Throw<DomainException>(() => r.Shorten(D.AddDays(1), D)); // not in house yet
        r.AssignRoom(r.ActiveRooms.Single().Id, Guid.NewGuid());
        r.CheckIn(D);
        Should.Throw<DomainException>(() => r.Shorten(D.AddDays(2), D));
        Should.Throw<DomainException>(() => r.Shorten(D, D));
        Should.Throw<DomainException>(() => r.Shorten(D.AddDays(1), D.AddDays(2)));
        r.Shorten(D.AddDays(1), D);
        r.Departure.ShouldBe(D.AddDays(1));
        r.Total.Amount.ShouldBe(150m);
        r.ActiveRooms.Single().Nights.Select(n => n.Date).ShouldBe([D]);
    }

    [Fact]
    public void Checking_out_with_a_balance_records_the_amount_and_needs_a_reason()
    {
        var record = new CheckOutRecord(P, Guid.NewGuid(), Now, null, false, null, []);
        Should.Throw<DomainException>(() => record.SetBalanceOverride(10m, " "));
        record.SetBalanceOverride(10m, " Pays by transfer ");
        (record.OverriddenBalance, record.BalanceOverrideReason).ShouldBe((10m, "Pays by transfer"));
    }

    [Fact]
    public void A_moved_stay_is_drawn_in_each_room_for_the_nights_spent_there()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        RoomStretch[] Of(Guid now, params (DateOnly, Guid)[] moves) => StayStretches.Of(now, D, D.AddDays(5), moves).ToArray();
        Of(a).ShouldBe([new RoomStretch(a, D, D.AddDays(5), true)]);
        Of(b, (D.AddDays(2), a)).ShouldBe([new RoomStretch(a, D, D.AddDays(2), false), new RoomStretch(b, D.AddDays(2), D.AddDays(5), true)]);
        // Moved on the arrival day, and twice on one day: no night was spent in the room in between.
        Of(b, (D, a)).ShouldBe([new RoomStretch(b, D, D.AddDays(5), true)]);
        Of(c, (D.AddDays(2), a), (D.AddDays(2), b)).ShouldBe([new RoomStretch(a, D, D.AddDays(2), false), new RoomStretch(c, D.AddDays(2), D.AddDays(5), true)]);
    }
}
