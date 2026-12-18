using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pms.Contracts.Common;
using Pms.Contracts.Rates;
using Pms.Contracts.Rooms;
using Pms.Domain.Common;
using Pms.IntegrationTests.Infrastructure;
using Shouldly;

namespace Pms.IntegrationTests;

/// <summary>
/// Phase 2: rates and taxes through the API against PostgreSQL. Tests that add taxes or rules work in the second property,
/// which has no demo data, so they cannot change the demo quotes the other tests check.
/// </summary>
[Collection(PmsCollection.Name)]
public sealed class RatesApiTests(PmsAppFixture app)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Tag() => Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    /// <summary>A Monday more than a year ahead: outside the demo seasons, past the 60-day early-bird rule, not a weekend.</summary>
    private static DateOnly FarMonday()
    {
        var d = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(420);
        while (d.DayOfWeek != DayOfWeek.Monday) d = d.AddDays(1);
        return d;
    }

    private Task<HttpClient> Admin(Guid? property = null) =>
        app.SignedInAsync(PmsAppFixture.AdminUserName, PmsAppFixture.AdminPassword, property ?? app.MainPropertyId);

    private static async Task<T> OkAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    private static async Task<JsonElement> ErrorsAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
    }

    private static async Task<RatePlanListItem> PlanAsync(HttpClient client, string code) =>
        (await client.GetFromJsonAsync<PagedResponse<RatePlanListItem>>($"/api/v1/rate-plans?search={code}", Ct))!.Items.Single(p => p.Code == code);

    private static async Task<RoomTypeListItem> RoomTypeAsync(HttpClient client, string code) =>
        (await client.GetFromJsonAsync<PagedResponse<RoomTypeListItem>>($"/api/v1/room-types?search={code}", Ct))!.Items.Single(t => t.Code == code);

    private static Task<HttpResponseMessage> QuoteAsync(HttpClient client, Guid planId, Guid typeId, DateOnly arrival, int nights, string? nationality = "SG",
        int adults = 2) =>
        client.PostAsJsonAsync("/api/v1/rates/quote", new RateQuoteRequest
        {
            RatePlanId = planId, RoomTypeId = typeId, Arrival = arrival, Departure = arrival.AddDays(nights), Adults = adults, Nationality = nationality,
        }, Ct);

    /// <summary>A room type and own-price plan in the second property.</summary>
    private async Task<(HttpClient Client, Guid TypeId, Guid PlanId)> OtherPropertyPlanAsync(string tag, decimal price = 200m, bool taxInclusive = false)
    {
        var client = await Admin(app.OtherPropertyId);
        var type = await OkAsync<RoomTypeDetail>(await client.PostAsJsonAsync("/api/v1/room-types", new CreateRoomTypeRequest
        {
            Code = $"T{tag}", Name = $"Type {tag}", MaxAdults = 2, MaxChildren = 1, MaxOccupancy = 3, BaseOccupancy = 2, BaseRate = price, MinimumRate = 50m,
        }, Ct), HttpStatusCode.Created);
        var plan = await OkAsync<RatePlanDetail>(await client.PostAsJsonAsync("/api/v1/rate-plans", new CreateRatePlanRequest
        {
            Code = $"P{tag}", Name = $"Plan {tag}", Type = RatePlanType.Standard, TaxInclusive = taxInclusive,
            RoomTypes = [new RatePlanRoomTypePriceDto(type.Id, price, 50m, 25m)],
        }, Ct), HttpStatusCode.Created);
        return (client, type.Id, plan.Id);
    }

    [Fact]
    public async Task Demo_bar_quote_applies_dynamic_rules_and_taxes_in_order_and_exempts_malaysians_from_tourism_tax()
    {
        var client = await Admin();
        var bar = await PlanAsync(client, "BAR");
        var dlx = await RoomTypeAsync(client, "DLX");
        var monday = FarMonday();

        var q = await OkAsync<RateQuoteResponse>(await QuoteAsync(client, bar.Id, dlx.Id, monday, 2));
        q.Sellable.ShouldBeTrue();
        q.CurrencyCode.ShouldBe("MYR");
        q.NightlyBreakdown.Count.ShouldBe(2);
        var night = q.NightlyBreakdown[0];
        night.BasePrice.ShouldBe(320m);
        night.Adjustments.Single().Rule.ShouldBe("Early bird (60+ days)");
        night.Price.ShouldBe(288m);
        night.Taxes.Select(t => t.Code).ShouldBe(["SERVICE_CHARGE", "SST", "TOURISM_TAX"]);
        night.Taxes.Select(t => t.Amount).ShouldBe([28.80m, 25.34m, 10m]); // SST on 288 + 28.80
        night.Total.ShouldBe(352.14m);
        q.Total.ShouldBe(704.28m);
        q.Deposit!.Amount.ShouldBe(352.14m); // first night
        q.Cancellation!.PolicyName.ShouldContain("Flexible");

        var local = await OkAsync<RateQuoteResponse>(await QuoteAsync(client, bar.Id, dlx.Id, monday, 2, "MY"));
        local.NightlyBreakdown[0].Taxes.ShouldNotContain(t => t.Code == "TOURISM_TAX");
        local.Total.ShouldBe(684.28m);

        var unknown = await OkAsync<RateQuoteResponse>(await QuoteAsync(client, bar.Id, dlx.Id, monday, 1, null));
        unknown.NightlyBreakdown[0].Taxes.Single(t => t.Code == "TOURISM_TAX").Conditional.ShouldBeTrue();
    }

    [Fact]
    public async Task Ota_plan_follows_bar_with_its_markup_and_package_parts_sum_to_the_package_price()
    {
        var client = await Admin();
        var dlx = await RoomTypeAsync(client, "DLX");
        var monday = FarMonday();

        var ota = await OkAsync<RateQuoteResponse>(await QuoteAsync(client, (await PlanAsync(client, "BKG")).Id, dlx.Id, monday, 1));
        ota.NightlyBreakdown[0].ParentPrice.ShouldBe(288m);
        ota.NightlyBreakdown[0].Price.ShouldBe(331.20m); // 288 × 1.15

        var channels = await client.GetFromJsonAsync<PagedResponse<ChannelItem>>("/api/v1/channels?search=BOOKING", Ct);
        var booking = channels!.Items.Single(c => c.Code == "BOOKING");
        booking.Type.ShouldBe(ChannelType.Ota);
        booking.RatePlanCount.ShouldBe(1);
        (await client.GetFromJsonAsync<ChannelItem>($"/api/v1/channels/{booking.Id}", Ct))!.Name.ShouldBe("Booking.com");

        var bb = await OkAsync<RateQuoteResponse>(await QuoteAsync(client, (await PlanAsync(client, "BB")).Id, dlx.Id, monday, 2));
        foreach (var n in bb.NightlyBreakdown)
        {
            (n.RoomRevenue + n.Components.Sum(c => c.Amount) + n.Taxes.Where(t => t.IncludedInPrice).Sum(t => t.Amount)).ShouldBe(n.Price);
            n.Components.Single(c => c.Name == "Breakfast").Amount.ShouldBe(70m);
        }
        bb.NightlyBreakdown[0].Components.ShouldContain(c => c.Name == "Welcome minibar");
        bb.NightlyBreakdown[1].Components.ShouldNotContain(c => c.Name == "Welcome minibar");
    }

    [Fact]
    public async Task Overrides_need_a_reason_respect_the_floor_are_audited_and_win_in_the_quote()
    {
        var client = await Admin();
        var corp = await PlanAsync(client, "CORP");
        var std = await RoomTypeAsync(client, "STD");
        var date = FarMonday().AddDays(7);

        var noReason = await client.PostAsJsonAsync("/api/v1/rates/overrides", new SetRateOverridesRequest
        {
            RatePlanId = corp.Id, RoomTypeIds = [std.Id], From = date, To = date, Price = 199m, Reason = "",
        }, Ct);
        (await ErrorsAsync(noReason)).TryGetProperty("Reason", out _).ShouldBeTrue();

        var belowFloor = await client.PostAsJsonAsync("/api/v1/rates/overrides", new SetRateOverridesRequest
        {
            RatePlanId = corp.Id, RoomTypeIds = [std.Id], From = date, To = date, Price = std.MinimumRate - 1, Reason = "Too cheap",
        }, Ct);
        (await ErrorsAsync(belowFloor)).TryGetProperty("Price", out _).ShouldBeTrue();

        var set = await OkAsync<BulkChangeResponse>(await client.PostAsJsonAsync("/api/v1/rates/overrides", new SetRateOverridesRequest
        {
            RatePlanId = corp.Id, RoomTypeIds = [std.Id], From = date, To = date, Price = 199m, Reason = "Conference block",
        }, Ct));
        set.Changed.ShouldBe(1);

        var q = await OkAsync<RateQuoteResponse>(await QuoteAsync(client, corp.Id, std.Id, date, 1));
        q.NightlyBreakdown[0].OverridePrice.ShouldBe(199m);
        q.NightlyBreakdown[0].OverrideReason.ShouldBe("Conference block");
        q.NightlyBreakdown[0].Price.ShouldBe(199m);

        var cal = await client.GetFromJsonAsync<RateCalendarResponse>($"/api/v1/rates/calendar?ratePlanId={corp.Id}&from={date:yyyy-MM-dd}&days=3", Ct);
        var cell = cal!.Rows.Single(r => r.RoomTypeId == std.Id).Cells[0];
        cell.IsOverride.ShouldBeTrue();
        cell.Price.ShouldBe(199m);

        await using var db = app.CreateAppContext(new TestCurrentUser { PropertyId = app.MainPropertyId });
        var row = await db.RateOverrides.AsNoTracking().SingleAsync(o => o.RatePlanId == corp.Id && o.RoomTypeId == std.Id && o.Date == date, Ct);
        var audit = await db.AuditLogs.AsNoTracking().Where(a => a.EntityName == "RateOverride" && a.EntityId == row.Id.ToString()).ToListAsync(Ct);
        audit.ShouldNotBeEmpty();
        audit[0].NewValues!.ShouldContain("Conference block");

        // Removing keeps the row (soft) with the reason, and the quote falls back to the plan price.
        await OkAsync<BulkChangeResponse>(await client.PostAsJsonAsync("/api/v1/rates/overrides", new SetRateOverridesRequest
        {
            RatePlanId = corp.Id, RoomTypeIds = [std.Id], From = date, To = date, Price = null, Reason = "Block released",
        }, Ct));
        (await OkAsync<RateQuoteResponse>(await QuoteAsync(client, corp.Id, std.Id, date, 1))).NightlyBreakdown[0].OverridePrice.ShouldBeNull();
    }

    [Fact]
    public async Task Min_stay_on_arrival_makes_the_stay_not_sellable_but_still_priced()
    {
        var tag = Tag();
        var (client, typeId, planId) = await OtherPropertyPlanAsync(tag);
        var arrival = FarMonday();
        await OkAsync<BulkChangeResponse>(await client.PostAsJsonAsync("/api/v1/rates/restrictions", new SetRestrictionsRequest
        {
            RatePlanId = planId, RoomTypeIds = [typeId], From = arrival, To = arrival, MinStay = 3,
        }, Ct));

        var q = await OkAsync<RateQuoteResponse>(await QuoteAsync(client, planId, typeId, arrival, 2));
        q.Sellable.ShouldBeFalse();
        q.Violations.ShouldContain(v => v.Code == "MIN_STAY");
        q.TotalPrice.ShouldBe(400m);
        (await OkAsync<RateQuoteResponse>(await QuoteAsync(client, planId, typeId, arrival, 3))).Sellable.ShouldBeTrue();
    }

    [Fact]
    public async Task Tax_rate_change_mid_stay_uses_each_nights_rate_and_overlapping_rates_are_rejected()
    {
        var tag = Tag();
        var (client, typeId, planId) = await OtherPropertyPlanAsync(tag);
        var arrival = FarMonday();
        var code = $"VAT{tag}";
        var first = new TaxRequest
        {
            Code = code, Name = "Test VAT", Type = TaxType.Percentage, Rate = 5m, EffectiveFrom = arrival.AddDays(-30), EffectiveTo = arrival.AddDays(1),
            AppliesTo = [ChargeCategory.Room], CalculationOrder = 900,
        };
        await OkAsync<TaxItem>(await client.PostAsJsonAsync("/api/v1/taxes", first, Ct), HttpStatusCode.Created);

        var overlapping = await client.PostAsJsonAsync("/api/v1/taxes", first with { Rate = 7m, EffectiveFrom = arrival, EffectiveTo = null }, Ct);
        (await ErrorsAsync(overlapping)).TryGetProperty("EffectiveFrom", out _).ShouldBeTrue();

        await OkAsync<TaxItem>(await client.PostAsJsonAsync("/api/v1/taxes", first with { Rate = 7m, EffectiveFrom = arrival.AddDays(2), EffectiveTo = null }, Ct),
            HttpStatusCode.Created);

        var q = await OkAsync<RateQuoteResponse>(await QuoteAsync(client, planId, typeId, arrival, 4));
        q.NightlyBreakdown.Select(n => n.Taxes.Single(t => t.Code == code).Amount).ShouldBe([10m, 10m, 14m, 14m]);
    }

    [Fact]
    public async Task Ota_parity_below_bar_and_same_priority_overlapping_seasons_are_rejected()
    {
        var tag = Tag();
        var (client, typeId, planId) = await OtherPropertyPlanAsync(tag);

        var cheapOta = await client.PostAsJsonAsync("/api/v1/rate-plans", new CreateRatePlanRequest
        {
            Code = $"O{tag}", Name = "Cheap OTA", Type = RatePlanType.Ota, Channels = [SalesChannel.Ota], ParentRatePlanId = planId,
            ParentAdjustmentType = PriceAdjustmentType.Percent, ParentAdjustmentValue = -10m, RateParity = true,
            RoomTypes = [new RatePlanRoomTypePriceDto(typeId, 0, 0, 0)],
        }, Ct);
        (await ErrorsAsync(cheapOta)).EnumerateObject().ShouldNotBeEmpty();

        var dup = await client.PostAsJsonAsync("/api/v1/rate-plans", new CreateRatePlanRequest
        {
            Code = $"p{tag.ToLowerInvariant()}", Name = "Duplicate", RoomTypes = [new RatePlanRoomTypePriceDto(typeId, 100, 0, 0)],
        }, Ct);
        (await ErrorsAsync(dup)).TryGetProperty("Code", out _).ShouldBeTrue();

        var from = FarMonday();
        var season = new SeasonRequest { Name = $"High {tag}", Priority = 77, Ranges = [new DateRangeDto(from, from.AddDays(10))] };
        await OkAsync<SeasonDetail>(await client.PostAsJsonAsync("/api/v1/seasons", season, Ct), HttpStatusCode.Created);
        var clash = await client.PostAsJsonAsync("/api/v1/seasons", season with { Name = $"Clash {tag}", Ranges = [new DateRangeDto(from.AddDays(5), from.AddDays(20))] }, Ct);
        (await ErrorsAsync(clash)).TryGetProperty("Priority", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Season_price_replaces_the_base_and_the_season_shows_in_the_quote()
    {
        var tag = Tag();
        var (client, typeId, planId) = await OtherPropertyPlanAsync(tag);
        var from = FarMonday().AddDays(14);
        var season = await OkAsync<SeasonDetail>(await client.PostAsJsonAsync("/api/v1/seasons", new SeasonRequest
        {
            Name = $"Peak {tag}", Priority = 500, Ranges = [new DateRangeDto(from, from)],
        }, Ct), HttpStatusCode.Created);
        (await client.PutAsJsonAsync($"/api/v1/seasons/{season.Id}/prices",
            new SeasonPricesRequest([new SeasonPriceDto(planId, typeId, 260m)], season.Version), Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var q = await OkAsync<RateQuoteResponse>(await QuoteAsync(client, planId, typeId, from, 2));
        q.NightlyBreakdown[0].SeasonName.ShouldBe($"Peak {tag}");
        q.NightlyBreakdown[0].Price.ShouldBe(260m);
        q.NightlyBreakdown[1].SeasonName.ShouldBeNull();
        q.NightlyBreakdown[1].Price.ShouldBe(200m);
    }

    [Fact]
    public async Task Rates_and_taxes_are_gated_by_permission_and_isolated_by_property()
    {
        var frontOffice = await app.CreateUserAsync("FrontOffice");
        var fo = await app.SignedInAsync(frontOffice.UserName, PmsAppFixture.DefaultPassword, app.MainPropertyId);
        (await fo.GetAsync("/api/v1/rate-plans", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fo.GetAsync("/api/v1/taxes", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fo.PostAsJsonAsync("/api/v1/rate-plans", new CreateRatePlanRequest { Code = "NOPE", Name = "No" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await fo.PostAsJsonAsync("/api/v1/taxes", new TaxRequest { Code = "NOPE", Name = "No" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await fo.PostAsJsonAsync("/api/v1/rates/overrides", new SetRateOverridesRequest { Reason = "x" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var housekeeping = await app.CreateUserAsync("Housekeeping");
        var hk = await app.SignedInAsync(housekeeping.UserName, PmsAppFixture.DefaultPassword, app.MainPropertyId);
        (await hk.GetAsync("/api/v1/rate-plans", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await hk.PostAsJsonAsync("/api/v1/rates/quote", new RateQuoteRequest(), Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var accounting = await app.CreateUserAsync("Accounting", [app.MainPropertyId, app.OtherPropertyId]);
        var acc = await app.SignedInAsync(accounting.UserName, PmsAppFixture.DefaultPassword, app.OtherPropertyId);
        var tag = Tag();
        (await acc.PostAsJsonAsync("/api/v1/taxes", new TaxRequest
        {
            Code = $"ACC{tag}", Name = "Accounting tax", Type = TaxType.Percentage, Rate = 1m, EffectiveFrom = new DateOnly(2040, 1, 1),
            AppliesTo = [ChargeCategory.Minibar], CalculationOrder = 990,
        }, Ct)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var main = await Admin();
        var bar = await PlanAsync(main, "BAR");
        var other = await Admin(app.OtherPropertyId);
        (await other.GetAsync($"/api/v1/rate-plans/{bar.Id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var otherPlans = await other.GetFromJsonAsync<PagedResponse<RatePlanListItem>>("/api/v1/rate-plans?pageSize=100", Ct);
        otherPlans!.Items.ShouldNotContain(p => p.Id == bar.Id);
        (await other.GetFromJsonAsync<PagedResponse<TaxItem>>("/api/v1/taxes?pageSize=100", Ct))!.Items.ShouldNotContain(t => t.Code == "SST");
    }

    [Fact]
    public async Task Package_breakdown_endpoint_sums_exactly_for_unsaved_components()
    {
        var client = await Admin();
        var r = await OkAsync<PackageBreakdownResponse>(await client.PostAsJsonAsync("/api/v1/rates/package-breakdown", new PackageBreakdownRequest
        {
            Price = 457.77m, TaxInclusive = true, Adults = 2, Date = FarMonday(), Nationality = "MY",
            Components =
            [
                new PackageComponentDto("Breakfast", ChargeCategory.FoodAndBeverage, ComponentValueType.Amount, 35m, PostingFrequency.PerPersonPerNight, "4100"),
                new PackageComponentDto("Spa", ChargeCategory.Other, ComponentValueType.PercentOfPrice, 3.33m, PostingFrequency.PerNight, null),
            ],
        }, Ct));
        (r.RoomRevenue + r.Components.Sum(c => c.Amount) + r.Taxes.Where(t => t.IncludedInPrice).Sum(t => t.Amount)).ShouldBe(457.77m);
        r.Taxes.Select(t => t.Code).ShouldBe(["SERVICE_CHARGE", "SST"]);
    }
}
