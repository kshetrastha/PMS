using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pms.Domain.Common;
using Pms.Domain.Rates;
using Pms.Domain.Taxes;

namespace Pms.Infrastructure.Persistence.Seeding;

/// <summary>
/// Development demo rates for the default property (Phase 2): Malaysian taxes as data (service charge 10%, SST 8% compounding on it,
/// Tourism Tax MYR 10 per room-night, Malaysians exempt), channels, policies, BAR / Corporate / B&amp;B package / Booking.com / complimentary plans,
/// two seasons, dynamic rules and a year-end minimum stay. Runs only when the property has room types and no rate plans yet.
/// </summary>
internal static class DemoRatesSeeder
{
    public static async Task SeedAsync(PmsDbContext db, SeedOptions options, ILogger logger, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.DefaultPropertyCode)) return;
        var code = options.DefaultPropertyCode.Trim().ToUpperInvariant();
        var property = await db.Properties.SingleOrDefaultAsync(p => p.Code == code, ct);
        if (property is null) return;
        var pid = property.Id;
        var all = new[] { PmsDbContext.PropertyFilter };
        if (await db.RatePlans.IgnoreQueryFilters(all).AnyAsync(p => p.PropertyId == pid, ct)) return;
        var types = await db.RoomTypes.IgnoreQueryFilters(all).Where(t => t.PropertyId == pid).OrderBy(t => t.SortOrder).ToListAsync(ct);
        if (types.Count == 0) return;
        var cur = property.CurrencyCode;
        Money M(decimal v) => new(v, cur);

        // Taxes (doc 4(b)) — data, never code.
        var sc = new TaxDefinition(pid, "SERVICE_CHARGE", "Service charge", TaxType.Percentage, 10m, null, new DateOnly(2020, 1, 1), null,
            ChargeCategory.Room | ChargeCategory.FoodAndBeverage, 10);
        sc.Update(sc.Code, sc.Name, sc.Type, 10m, null, sc.EffectiveFrom, null, sc.AppliesTo, 10, false, true, "2100-SVC");
        var sst = new TaxDefinition(pid, "SST", "Sales and service tax", TaxType.Percentage, 8m, null, new DateOnly(2024, 3, 1), null,
            ChargeCategory.Room | ChargeCategory.FoodAndBeverage | ChargeCategory.Minibar, 20);
        sst.Update(sst.Code, sst.Name, sst.Type, 8m, null, sst.EffectiveFrom, null, sst.AppliesTo, 20, true, true, "2200-SST");
        var ttx = new TaxDefinition(pid, "TOURISM_TAX", "Tourism tax", TaxType.FixedPerRoomPerNight, null, M(10m), new DateOnly(2023, 1, 1), null,
            ChargeCategory.Room, 30);
        ttx.Update(ttx.Code, ttx.Name, ttx.Type, null, M(10m), ttx.EffectiveFrom, null, ttx.AppliesTo, 30, false, false, "2300-TTX");
        ttx.SetExemption(TaxExemptionKind.NationalityIn, ["MY"]);
        db.TaxDefinitions.AddRange(sc, sst, ttx);

        var booking = new Channel(pid, "BOOKING", "Booking.com", ChannelType.Ota);
        db.Channels.AddRange(booking, new Channel(pid, "EXPEDIA", "Expedia", ChannelType.Ota), new Channel(pid, "AGODA", "Agoda", ChannelType.Ota));

        var firstNight = new DepositPolicy(pid, "FIRST1", "First night at booking");
        firstNight.SetRule(DepositType.FirstNights, 0, 1, DepositDue.AtBooking, 0);
        var half = new DepositPolicy(pid, "HALF7", "50% seven days before arrival");
        half.SetRule(DepositType.PercentOfStay, 50m, 0, DepositDue.DaysBeforeArrival, 7);
        db.DepositPolicies.AddRange(firstNight, half);

        var flex = new CancellationPolicy(pid, "FLEX24", "Flexible: free until 24 h before");
        flex.SetRule(24, PenaltyType.FirstNight, 0, PenaltyType.FirstNight, 0);
        var nonRef = new CancellationPolicy(pid, "NONREF", "Non-refundable");
        nonRef.SetRule(24 * 365, PenaltyType.PercentOfStay, 100m, PenaltyType.PercentOfStay, 100m);
        db.CancellationPolicies.AddRange(flex, nonRef);

        var bar = new RatePlan(pid, "BAR", "Best available rate", RatePlanType.Bar, cur);
        bar.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.FrontDesk | SalesChannels.Website | SalesChannels.Ota, false, true, flex.Id, firstNight.Id, 10);
        bar.SetPrices(types.Select(t => (t.Id, t.BaseRate, M(60m), M(30m))));

        var corp = new RatePlan(pid, "CORP", "Corporate", RatePlanType.Corporate, cur);
        corp.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.FrontDesk | SalesChannels.Corporate, false, false, flex.Id, null, 20);
        corp.SetPrices(types.Select(t => (t.Id, M(Math.Max(t.MinimumRate.Amount, Math.Round(t.BaseRate.Amount * 0.9m, 0))), M(50m), M(25m))));

        var bb = new RatePlan(pid, "BB", "Bed and breakfast package", RatePlanType.Package, cur);
        bb.SetTerms(MealPlan.Breakfast, null, null, SalesChannels.FrontDesk | SalesChannels.Website, true, false, flex.Id, firstNight.Id, 30);
        bb.SetPrices(types.Select(t => (t.Id, M(t.BaseRate.Amount + 120m), M(90m), M(45m))));
        bb.SetPackage("4000-ROOM",
        [
            new PackageComponentSpec("Breakfast", ChargeCategory.FoodAndBeverage, ComponentValueType.Amount, 35m, PostingFrequency.PerPersonPerNight, "4100-FB"),
            new PackageComponentSpec("Welcome minibar", ChargeCategory.Minibar, ComponentValueType.Amount, 20m, PostingFrequency.PerStay, "4200-MINIBAR"),
        ]);

        var ota = new RatePlan(pid, "BKG", "Booking.com (BAR + 15%)", RatePlanType.Ota, cur);
        ota.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.Ota, false, false, nonRef.Id, null, 40);
        ota.SetDerivation(bar.Id, booking.Id, PriceAdjustmentType.Percent, 15m, true);
        ota.SetPrices(types.Select(t => (t.Id, M(0), M(0), M(0))));
        // Zero room rate: occupied but not sold. Extras stay chargeable. Booking it needs rates.override.
        var comp = new RatePlan(pid, "COMP", "Complimentary", RatePlanType.Standard, cur);
        comp.SetTerms(MealPlan.RoomOnly, null, null, SalesChannels.FrontDesk, false, false, flex.Id, null, 90);
        comp.SetPrices(types.Select(t => (t.Id, M(0), M(0), M(0))));
        comp.SetRoomUse(RoomUse.Complimentary);
        db.RatePlans.AddRange(bar, corp, bb, ota, comp);

        var school = new Season(pid, "School holidays", 10);
        school.SetRanges([(new DateOnly(2026, 11, 21), new DateOnly(2027, 1, 3)), (new DateOnly(2027, 5, 22), new DateOnly(2027, 6, 6))]);
        school.SetPrices(types.Select(t => (bar.Id, t.Id, M(Math.Round(t.BaseRate.Amount * 1.2m, 0)))));
        var peak = new Season(pid, "Year-end peak", 20);
        peak.SetRanges([(new DateOnly(2026, 12, 24), new DateOnly(2027, 1, 1))]);
        peak.SetPrices(types.Select(t => (bar.Id, t.Id, M(Math.Round(t.BaseRate.Amount * 1.4m, 0)))));
        db.Seasons.AddRange(school, peak);

        var high = new DynamicPricingRule(pid, "High occupancy", DynamicRuleKind.Occupancy);
        high.Update(high.Name, DynamicRuleKind.Occupancy, null, null, 10, PriceAdjustmentType.Percent, 15m, 80.01m, 100m, DaysOfWeek.None, null, null);
        var weekend = new DynamicPricingRule(pid, "Weekend", DynamicRuleKind.DayOfWeek);
        weekend.Update(weekend.Name, DynamicRuleKind.DayOfWeek, null, null, 10, PriceAdjustmentType.Percent, 10m, null, null,
            DaysOfWeek.Friday | DaysOfWeek.Saturday, null, null);
        var early = new DynamicPricingRule(pid, "Early bird (60+ days)", DynamicRuleKind.LeadTime);
        early.Update(early.Name, DynamicRuleKind.LeadTime, null, null, 10, PriceAdjustmentType.Percent, -10m, null, null, DaysOfWeek.None, 60, null);
        db.DynamicPricingRules.AddRange(high, weekend, early);

        var nye = new RateRestriction(pid, bar.Id, null, new DateOnly(2026, 12, 31));
        nye.Set(2, null, false, false, false);
        db.RateRestrictions.Add(nye);

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Seeded demo rates for property {Code}: 3 taxes, 5 rate plans, 2 seasons, 3 dynamic rules", code);
    }
}
