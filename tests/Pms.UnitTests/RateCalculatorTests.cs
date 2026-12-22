using Pms.Domain.Common;
using Pms.Domain.Rates;
using Pms.Domain.Rates.Pricing;
using Pms.Domain.Rooms;
using Pms.Domain.Taxes;
using Shouldly;

namespace Pms.UnitTests;

/// <summary>The quote engine (doc 2(e), 4(b), 8(c)): precedence, floor, restrictions, packages and taxes.</summary>
public class RateCalculatorTests
{
    private static readonly Guid Pid = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 14); // a Monday
    private static Money M(decimal v) => new(v, "MYR");

    private static RoomType Room(decimal baseRate = 300m, decimal minimum = 200m) =>
        new(Pid, "DLX", "Deluxe", new RoomCapacity(2, 2, 4, 2), M(baseRate), M(minimum));

    private static RatePlan Plan(RoomType room, decimal price = 300m, bool dynamic = false, bool taxInclusive = false, RatePlanType type = RatePlanType.Bar)
    {
        var plan = new RatePlan(Pid, type == RatePlanType.Package ? "PKG" : "BAR", "Plan", type, "MYR");
        plan.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.FrontDesk, taxInclusive, dynamic, null, null, 0);
        plan.SetPrices([(room.Id, M(price), M(60m), M(30m))]);
        return plan;
    }

    private static Season Season(RatePlan plan, RoomType room, string name, int priority, decimal price, DateOnly from, DateOnly to)
    {
        var s = new Season(Pid, name, priority);
        s.SetRanges([(from, to)]);
        s.SetPrices([(plan.Id, room.Id, M(price))]);
        return s;
    }

    private static DynamicPricingRule Rule(string name, DynamicRuleKind kind, decimal percent, int priority = 10,
        decimal? occFrom = null, decimal? occTo = null, DaysOfWeek days = DaysOfWeek.None, int? leadFrom = null, int? leadTo = null)
    {
        var r = new DynamicPricingRule(Pid, name, kind);
        r.Update(name, kind, null, null, priority, PriceAdjustmentType.Percent, percent, occFrom, occTo, days, leadFrom, leadTo);
        return r;
    }

    private static TaxDefinition Percent(string code, decimal rate, int order, ChargeCategory applies, bool compound = false, bool inclusive = true,
        DateOnly? from = null, DateOnly? to = null)
    {
        var t = new TaxDefinition(Pid, code, code, TaxType.Percentage, rate, null, from ?? new DateOnly(2020, 1, 1), to, applies, order);
        t.Update(code, code, TaxType.Percentage, rate, null, t.EffectiveFrom, to, applies, order, compound, inclusive, null);
        return t;
    }

    private static TaxDefinition TourismTax(decimal amount = 10m)
    {
        var t = new TaxDefinition(Pid, "TTX", "Tourism tax", TaxType.FixedPerRoomPerNight, null, M(amount), new DateOnly(2020, 1, 1), null, ChargeCategory.Room, 30);
        t.Update("TTX", "Tourism tax", TaxType.FixedPerRoomPerNight, null, M(amount), t.EffectiveFrom, null, ChargeCategory.Room, 30, false, false, null);
        t.SetExemption(TaxExemptionKind.NationalityIn, ["MY"]);
        return t;
    }

    private static PricingData Data(RatePlan plan, RoomType room, IReadOnlyList<Season>? seasons = null, IReadOnlyList<DynamicPricingRule>? rules = null,
        IReadOnlyList<RateOverride>? overrides = null, IReadOnlyList<RateRestriction>? restrictions = null, IReadOnlyList<TaxDefinition>? taxes = null,
        decimal occupancy = 0m, IReadOnlyDictionary<Guid, RatePlan>? parents = null) => new()
    {
        Plan = plan, RoomType = room, Seasons = seasons ?? [], Rules = rules ?? [], Overrides = overrides ?? [], Restrictions = restrictions ?? [],
        Taxes = taxes ?? [], Occupancy = _ => occupancy, BusinessDate = Today, Parents = parents ?? new Dictionary<Guid, RatePlan>(),
    };

    private static QuoteInput Stay(int arriveOffset = 1, int nights = 1, int adults = 2, int children = 0, string? nationality = "SG") =>
        new(Today.AddDays(arriveOffset), Today.AddDays(arriveOffset + nights), adults, children, nationality);

    // ---------- Precedence: override > dynamic > season > base ----------

    [Fact]
    public void Base_price_applies_when_nothing_else_does()
    {
        var room = Room();
        var q = RateCalculator.Quote(Data(Plan(room), room), Stay());
        q.Nights[0].Price.ShouldBe(300m);
        q.Total.ShouldBe(300m);
        q.Sellable.ShouldBeTrue();
    }

    [Fact]
    public void Season_beats_base_and_the_highest_priority_season_wins()
    {
        var room = Room();
        var plan = Plan(room);
        var night = Today.AddDays(1);
        var low = Season(plan, room, "School", 10, 360m, night.AddDays(-5), night.AddDays(5));
        var high = Season(plan, room, "Peak", 20, 420m, night, night);
        var q = RateCalculator.Quote(Data(plan, room, [low, high]), Stay(nights: 2));
        q.Nights[0].SeasonName.ShouldBe("Peak");
        q.Nights[0].Price.ShouldBe(420m);
        q.Nights[1].SeasonName.ShouldBe("School");
        q.Nights[1].Price.ShouldBe(360m);
    }

    [Fact]
    public void Dynamic_rules_apply_on_top_of_the_season_and_stack_by_kind()
    {
        var room = Room();
        var plan = Plan(room, dynamic: true);
        var friday = new DateOnly(2026, 12, 18);
        var season = Season(plan, room, "School", 10, 400m, friday, friday);
        var rules = new[]
        {
            Rule("High occupancy", DynamicRuleKind.Occupancy, 15m, occFrom: 80.01m, occTo: 100m),
            Rule("Busy", DynamicRuleKind.Occupancy, 5m, priority: 1, occFrom: 50m, occTo: 100m), // lower priority, same kind: ignored
            Rule("Weekend", DynamicRuleKind.DayOfWeek, 10m, days: DaysOfWeek.Friday | DaysOfWeek.Saturday),
        };
        var q = RateCalculator.Quote(Data(plan, room, [season], rules, occupancy: 85m), Stay(arriveOffset: 4));
        var n = q.Nights[0];
        n.Adjustments.Select(a => a.Rule).ShouldBe(["High occupancy", "Weekend"]);
        n.Price.ShouldBe(506m); // 400 × 1.15 × 1.10
    }

    [Fact]
    public void Plans_that_do_not_use_dynamic_pricing_ignore_the_rules()
    {
        var room = Room();
        var q = RateCalculator.Quote(Data(Plan(room, dynamic: false), room, rules: [Rule("All", DynamicRuleKind.Occupancy, 50m, occFrom: 0, occTo: 100)]), Stay());
        q.Nights[0].Price.ShouldBe(300m);
        q.Nights[0].Adjustments.ShouldBeEmpty();
    }

    [Fact]
    public void Lead_time_rules_use_days_between_business_date_and_arrival()
    {
        var room = Room();
        var plan = Plan(room, dynamic: true);
        var early = Rule("Early bird", DynamicRuleKind.LeadTime, -10m, leadFrom: 60);
        RateCalculator.Quote(Data(plan, room, rules: [early]), Stay(arriveOffset: 59)).Nights[0].Price.ShouldBe(300m);
        RateCalculator.Quote(Data(plan, room, rules: [early]), Stay(arriveOffset: 60)).Nights[0].Price.ShouldBe(270m);
    }

    [Fact]
    public void Override_beats_dynamic_season_and_base()
    {
        var room = Room();
        var plan = Plan(room, dynamic: true);
        var night = Today.AddDays(1);
        var season = Season(plan, room, "Peak", 10, 500m, night, night);
        var ov = new RateOverride(Pid, plan.Id, room.Id, night, M(350m), "Group negotiated");
        var q = RateCalculator.Quote(Data(plan, room, [season], [Rule("All", DynamicRuleKind.Occupancy, 20m, occFrom: 0, occTo: 100)], [ov]), Stay());
        var n = q.Nights[0];
        n.Price.ShouldBe(350m);
        n.OverridePrice.ShouldBe(350m);
        n.OverrideReason.ShouldBe("Group negotiated");
    }

    [Fact]
    public void Extra_persons_are_added_above_base_occupancy_even_with_an_override()
    {
        var room = Room(); // base occupancy 2
        var plan = Plan(room);
        var night = Today.AddDays(1);
        RateCalculator.Quote(Data(plan, room), Stay(adults: 3, children: 1)).Nights[0].Price.ShouldBe(300m + 60m + 30m);
        RateCalculator.Quote(Data(plan, room), Stay(adults: 1, children: 2)).Nights[0].Price.ShouldBe(300m + 30m); // one child fills the base
        var ov = new RateOverride(Pid, plan.Id, room.Id, night, M(250m), "Promo");
        RateCalculator.Quote(Data(plan, room, overrides: [ov]), Stay(adults: 3)).Nights[0].Price.ShouldBe(310m);
    }

    // ---------- Floor price ----------

    [Fact]
    public void Price_never_goes_below_the_room_type_minimum_rate_even_with_an_override()
    {
        var room = Room(minimum: 250m);
        var plan = Plan(room, dynamic: true);
        var cheap = Rule("Last minute", DynamicRuleKind.LeadTime, -30m, leadFrom: 0, leadTo: 3);
        var q = RateCalculator.Quote(Data(plan, room, rules: [cheap]), Stay());
        q.Nights[0].Price.ShouldBe(250m);
        q.Nights[0].FloorApplied.ShouldBeTrue();

        var ov = new RateOverride(Pid, plan.Id, room.Id, Today.AddDays(1), M(100m), "Mistake");
        RateCalculator.Quote(Data(plan, room, overrides: [ov]), Stay()).Nights[0].Price.ShouldBe(250m);
    }

    // ---------- Derived (OTA) plans ----------

    [Fact]
    public void Ota_plan_applies_its_markup_to_the_parent_price_and_keeps_parity()
    {
        var room = Room();
        var bar = Plan(room);
        var ota = new RatePlan(Pid, "BKG", "Booking", RatePlanType.Ota, "MYR");
        ota.SetDerivation(bar.Id, null, PriceAdjustmentType.Percent, 15m, rateParity: true);
        ota.SetPrices([(room.Id, M(0), M(0), M(0))]);
        var parents = new Dictionary<Guid, RatePlan> { [bar.Id] = bar };
        RateCalculator.Quote(Data(ota, room, parents: parents), Stay()).Nights[0].Price.ShouldBe(345m);

        ota.SetDerivation(bar.Id, null, PriceAdjustmentType.Percent, -10m, rateParity: true);
        var q = RateCalculator.Quote(Data(ota, room, parents: parents), Stay());
        q.Nights[0].Price.ShouldBe(300m); // raised back to BAR
        q.Warnings.ShouldContain(w => w.Code == "RATE_PARITY");
    }

    // ---------- Restrictions ----------

    [Fact]
    public void Min_stay_on_the_arrival_date_is_a_violation_but_the_stay_is_still_priced()
    {
        var room = Room();
        var plan = Plan(room);
        var r = new RateRestriction(Pid, plan.Id, null, Today.AddDays(1));
        r.Set(3, null, false, false, false);
        var q = RateCalculator.Quote(Data(plan, room, restrictions: [r]), Stay(nights: 2));
        q.Sellable.ShouldBeFalse();
        q.Violations.ShouldContain(v => v.Code == "MIN_STAY");
        q.Total.ShouldBe(600m);
        RateCalculator.Quote(Data(plan, room, restrictions: [r]), Stay(nights: 3)).Sellable.ShouldBeTrue();
    }

    [Fact]
    public void Closed_to_arrival_departure_stop_sell_and_max_stay_are_checked_on_the_right_dates()
    {
        var room = Room();
        var plan = Plan(room);
        var cta = new RateRestriction(Pid, null, null, Today.AddDays(1)); cta.Set(null, 2, true, false, false);
        var ctd = new RateRestriction(Pid, plan.Id, room.Id, Today.AddDays(4)); ctd.Set(null, null, false, true, false);
        var stop = new RateRestriction(Pid, plan.Id, room.Id, Today.AddDays(2)); stop.Set(null, null, false, false, true);
        var other = new RateRestriction(Pid, Guid.NewGuid(), null, Today.AddDays(3)); other.Set(null, null, false, false, true); // other plan

        var q = RateCalculator.Quote(Data(plan, room, restrictions: [cta, ctd, stop, other]), Stay(nights: 3));
        q.Violations.Select(v => v.Code).ShouldBe(["MAX_STAY", "CLOSED_TO_ARRIVAL", "CLOSED_TO_DEPARTURE", "STOP_SELL"], ignoreOrder: true);
    }

    [Fact]
    public void Occupancy_and_past_arrival_are_violations()
    {
        var room = Room();
        var q = RateCalculator.Quote(Data(Plan(room), room), new QuoteInput(Today.AddDays(-1), Today, 3, 2));
        q.Violations.Select(v => v.Code).ShouldBe(["ARRIVAL_IN_PAST", "OCCUPANCY"], ignoreOrder: true);
    }

    // ---------- Taxes ----------

    [Fact]
    public void Taxes_are_applied_in_calculation_order_with_sst_compounding_on_the_service_charge()
    {
        var room = Room();
        var sc = Percent("SC", 10m, 10, ChargeCategory.Room);
        var sst = Percent("SST", 8m, 20, ChargeCategory.Room, compound: true);
        var q = RateCalculator.Quote(Data(Plan(room), room, taxes: [sst, TourismTax(), sc]), Stay());
        var n = q.Nights[0];
        n.Taxes.Select(t => t.Code).ShouldBe(["SC", "SST", "TTX"]);
        n.Taxes.Select(t => t.Amount).ShouldBe([30m, 26.40m, 10m]); // SST on 300 + 30
        n.Total.ShouldBe(366.40m);
        n.Taxes.ShouldAllBe(t => !t.IncludedInPrice);

        // Reversed order: SST first, then service charge (not compounding) — a different, configured result.
        var sst1 = Percent("SST", 8m, 5, ChargeCategory.Room, compound: true);
        RateCalculator.Quote(Data(Plan(room), room, taxes: [sst1, sc]), Stay()).Nights[0].Taxes.Select(t => t.Amount).ShouldBe([24m, 30m]);
    }

    [Fact]
    public void Tourism_tax_is_exempt_for_malaysians_and_conditional_when_nationality_is_unknown()
    {
        var room = Room();
        RateCalculator.Quote(Data(Plan(room), room, taxes: [TourismTax()]), Stay(nationality: "MY")).Nights[0].Taxes.ShouldBeEmpty();
        var unknown = RateCalculator.Quote(Data(Plan(room), room, taxes: [TourismTax()]), Stay(nationality: null)).Nights[0].Taxes.Single();
        unknown.Amount.ShouldBe(10m);
        unknown.Conditional.ShouldBeTrue();
    }

    [Fact]
    public void Tax_rate_change_mid_stay_uses_each_nights_rate()
    {
        var room = Room();
        var change = Today.AddDays(2);
        var old = Percent("SST", 6m, 20, ChargeCategory.Room, to: change.AddDays(-1));
        var @new = Percent("SST", 8m, 20, ChargeCategory.Room, from: change);
        var q = RateCalculator.Quote(Data(Plan(room), room, taxes: [old, @new]), Stay(nights: 3));
        q.Nights.Select(n => n.Taxes.Single().Amount).ShouldBe([18m, 24m, 24m]);
        q.TotalTaxes.ShouldBe(66m);
    }

    [Fact]
    public void Tax_inclusive_prices_back_the_taxes_out_and_the_parts_sum_exactly()
    {
        var room = Room(minimum: 0m);
        var plan = Plan(room, price: 299.99m, taxInclusive: true);
        var sc = Percent("SC", 10m, 10, ChargeCategory.Room);
        var sst = Percent("SST", 8m, 20, ChargeCategory.Room, compound: true);
        var q = RateCalculator.Quote(Data(plan, room, taxes: [sc, sst, TourismTax()]), Stay());
        var n = q.Nights[0];
        n.Price.ShouldBe(299.99m);
        n.Taxes.Where(t => t.IncludedInPrice).Sum(t => t.Amount).ShouldBe(299.99m - n.RoomRevenue);
        n.RoomRevenue.ShouldBe(252.52m); // 299.99 / (1.10 × 1.08) = 252.517
        n.Taxes.Single(t => t.Code == "TTX").IncludedInPrice.ShouldBeFalse(); // tourism tax stays on top
        n.Total.ShouldBe(309.99m);
    }

    // ---------- Packages ----------

    [Fact]
    public void Package_breakdown_sums_exactly_to_the_package_price()
    {
        var room = Room(minimum: 0m);
        var plan = Plan(room, price: 457.77m, taxInclusive: true, type: RatePlanType.Package);
        plan.SetPackage("4000-ROOM",
        [
            new PackageComponentSpec("Breakfast", ChargeCategory.FoodAndBeverage, ComponentValueType.Amount, 35m, PostingFrequency.PerPersonPerNight, "4100"),
            new PackageComponentSpec("Minibar", ChargeCategory.Minibar, ComponentValueType.Amount, 20m, PostingFrequency.PerStay, "4200"),
            new PackageComponentSpec("Spa credit", ChargeCategory.Other, ComponentValueType.PercentOfPrice, 3.33m, PostingFrequency.PerNight, "4300"),
        ]);
        var sc = Percent("SC", 10m, 10, ChargeCategory.Room | ChargeCategory.FoodAndBeverage);
        var sst = Percent("SST", 8m, 20, ChargeCategory.Room | ChargeCategory.FoodAndBeverage | ChargeCategory.Minibar, compound: true);
        var q = RateCalculator.Quote(Data(plan, room, taxes: [sc, sst, TourismTax()]), Stay(nights: 3));

        foreach (var n in q.Nights)
        {
            var parts = n.RoomRevenue + n.Components.Sum(c => c.Amount) + n.Taxes.Where(t => t.IncludedInPrice).Sum(t => t.Amount);
            parts.ShouldBe(457.77m);
            n.Components.Single(c => c.Name == "Breakfast").Amount.ShouldBe(70m);
            n.Components.Single(c => c.Name == "Spa credit").Amount.ShouldBe(15.24m);
            n.Total.ShouldBe(467.77m); // + tourism tax on top
        }
        q.Nights[0].Components.ShouldContain(c => c.Name == "Minibar");
        q.Nights[1].Components.ShouldNotContain(c => c.Name == "Minibar"); // per stay: first night only
    }

    [Theory]
    [InlineData(100.00)]
    [InlineData(333.33)]
    [InlineData(1000.01)]
    [InlineData(57.89)]
    public void Package_allocation_never_loses_a_cent(decimal price)
    {
        var sc = Percent("SC", 10m, 10, ChargeCategory.Room | ChargeCategory.FoodAndBeverage);
        var sst = Percent("SST", 8m, 20, ChargeCategory.Room | ChargeCategory.FoodAndBeverage, compound: true);
        var b = RateCalculator.Allocate(price,
            [new PackageComponentSpec("F&B", ChargeCategory.FoodAndBeverage, ComponentValueType.PercentOfPrice, 17.5m, PostingFrequency.PerNight, null)],
            [sc, sst], taxInclusive: true, Today, Today, firstNight: true, persons: 2, nationality: "SG", "MYR");
        (b.RoomRevenue + b.Components.Sum(c => c.Amount) + b.Taxes.Sum(t => t.Amount)).ShouldBe(price);
    }

    // ---------- Deposit and cancellation ----------

    [Fact]
    public void Deposit_and_cancellation_terms_are_computed_from_the_policies()
    {
        var room = Room();
        var plan = Plan(room);
        var deposit = new DepositPolicy(Pid, "FIRST1", "First night");
        deposit.SetRule(DepositType.FirstNights, 0, 1, DepositDue.AtBooking, 0);
        var cancel = new CancellationPolicy(Pid, "FLEX24", "Flexible");
        cancel.SetRule(24, PenaltyType.FirstNight, 0, PenaltyType.PercentOfStay, 100m);
        var data = new PricingData
        {
            Plan = plan, RoomType = room, BusinessDate = Today, DepositPolicy = deposit, CancellationPolicy = cancel,
            TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kuala_Lumpur"), CheckInTime = new TimeOnly(15, 0),
        };
        var q = RateCalculator.Quote(data, Stay(arriveOffset: 10, nights: 3));
        q.Deposit!.Amount.ShouldBe(300m);
        q.Deposit.DueDate.ShouldBe(Today);
        q.Cancellation!.FreeUntilLocal.ShouldBe(new DateTime(2026, 12, 23, 15, 0, 0));
        q.Cancellation.FreeUntilUtc.ShouldBe(new DateTime(2026, 12, 23, 7, 0, 0, DateTimeKind.Utc));
        q.Cancellation.Penalty.ShouldBe(300m);
        q.Cancellation.NoShowPenalty.ShouldBe(900m);
    }

    [Fact]
    public void A_complimentary_room_is_free_whatever_the_minimum_rate_and_only_fixed_taxes_remain()
    {
        var room = Room(minimum: 200m);
        var plan = Plan(room, price: 300m);
        plan.SetRoomUse(RoomUse.Complimentary);
        var quote = RateCalculator.Quote(Data(plan, room, taxes: [Percent("SST", 8m, 10, ChargeCategory.Room, inclusive: false), TourismTax()]), Stay(nights: 2, adults: 3));
        quote.TotalPrice.ShouldBe(0m);
        quote.Nights.ShouldAllBe(n => n.RoomRevenue == 0m && !n.FloorApplied);
        quote.Total.ShouldBe(20m); // tourism tax, 10 a night
    }
}
