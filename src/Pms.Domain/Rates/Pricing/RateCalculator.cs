using Pms.Domain.Common;
using Pms.Domain.Rooms;
using Pms.Domain.Taxes;

namespace Pms.Domain.Rates.Pricing;

/// <summary>Everything the calculator needs, loaded by the application layer (no I/O in here).</summary>
public sealed class PricingData
{
    public required RatePlan Plan { get; init; }
    /// <summary>The plan's parent chain (OTA plans derive from BAR), keyed by id.</summary>
    public IReadOnlyDictionary<Guid, RatePlan> Parents { get; init; } = new Dictionary<Guid, RatePlan>();
    public required RoomType RoomType { get; init; }
    public IReadOnlyList<Season> Seasons { get; init; } = [];
    public IReadOnlyList<DynamicPricingRule> Rules { get; init; } = [];
    public IReadOnlyList<RateOverride> Overrides { get; init; } = [];
    public IReadOnlyList<RateRestriction> Restrictions { get; init; } = [];
    public IReadOnlyList<TaxDefinition> Taxes { get; init; } = [];
    public DepositPolicy? DepositPolicy { get; init; }
    public CancellationPolicy? CancellationPolicy { get; init; }
    /// <summary>Occupancy in percent per date (stubbed to 0 until reservations exist).</summary>
    public Func<DateOnly, decimal> Occupancy { get; init; } = _ => 0m;
    public required DateOnly BusinessDate { get; init; }
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Utc;
    public TimeOnly CheckInTime { get; init; } = new(15, 0);
}

public sealed record QuoteInput(DateOnly Arrival, DateOnly Departure, int Adults, int Children, string? Nationality = null)
{
    public int Nights => Departure.DayNumber - Arrival.DayNumber;

    /// <summary>Count lead time from this date instead of the business date (a modified booking keeps its original booking date).</summary>
    public DateOnly? LeadTimeFrom { get; init; }

    /// <summary>Hand-set plan prices per night (rates.override); components and taxes are worked out from them as usual.</summary>
    public IReadOnlyDictionary<DateOnly, decimal>? ManualPrices { get; init; }
}

public sealed record PriceAdjustment(string Rule, DynamicRuleKind Kind, decimal Amount);
public sealed record ComponentLine(string Name, ChargeCategory Category, decimal Amount, string? RevenueAccountCode);
/// <param name="IncludedInPrice">True when backed out of a tax-inclusive price; false when added on top.</param>
/// <param name="Conditional">True when the guest's nationality is unknown and an exemption might apply.</param>
public sealed record TaxLine(string Code, string Name, decimal Amount, bool IncludedInPrice, bool Conditional, string? RevenueAccountCode);

public sealed record NightQuote(
    DateOnly Date,
    decimal BasePrice,
    string? SeasonName,
    decimal? SeasonPrice,
    int ExtraAdults,
    int ExtraChildren,
    decimal ExtraPersonsAmount,
    IReadOnlyList<PriceAdjustment> Adjustments,
    decimal? ParentPrice,
    decimal? OverridePrice,
    string? OverrideReason,
    bool FloorApplied,
    /// <summary>The plan's price for the night (tax-inclusive or not, per the plan).</summary>
    decimal Price,
    IReadOnlyList<ComponentLine> Components,
    IReadOnlyList<TaxLine> Taxes,
    /// <summary>What remains for room revenue after components and included taxes; absorbs rounding.</summary>
    decimal RoomRevenue,
    /// <summary>Price + taxes added on top.</summary>
    decimal Total);

public sealed record QuoteIssue(string Code, string Message, DateOnly? Date = null);

public sealed record DepositDueInfo(decimal Amount, DateOnly DueDate, string PolicyName);

public sealed record CancellationTerms(string PolicyName, DateTime FreeUntilLocal, DateTime FreeUntilUtc, decimal Penalty, decimal NoShowPenalty);

public sealed record RateQuote(
    string CurrencyCode,
    IReadOnlyList<NightQuote> Nights,
    decimal TotalPrice,
    decimal TotalTaxes,
    decimal TotalTaxesAddedOnTop,
    decimal Total,
    bool Sellable,
    IReadOnlyList<QuoteIssue> Violations,
    IReadOnlyList<QuoteIssue> Warnings,
    DepositDueInfo? Deposit,
    CancellationTerms? Cancellation);

/// <summary>
/// The single source of truth for prices (doc 2(e), 8(c)). Per night:
/// 1. base price, or the highest-priority season price covering the night;
/// 2. plus extra-adult and extra-child prices above the room type's base occupancy;
/// 3. dynamic rules (if the plan uses them): per kind the highest priority wins; kinds stack occupancy → day of week → lead time;
/// 4. a manual override replaces 1–3 for the base occupancy (extra persons still added);
///    derived (OTA) plans take the parent's night price and apply their markup before the override step;
/// 5. round half away from zero to 2 dp; 6. never below the room type's minimum rate (also for overrides);
/// 7. package components are carved out, then taxes in calculation order (backed out for tax-inclusive plans);
///    rounding remainders go to room revenue so the breakdown always sums exactly to the price.
/// </summary>
public static class RateCalculator
{
    private const int MaxParentDepth = 3;

    public static RateQuote Quote(PricingData data, QuoteInput input)
    {
        if (input.Nights < 1) throw new DomainException("Departure must be after arrival.");
        var plan = data.Plan;
        var room = data.RoomType;
        var currency = plan.CurrencyCode;
        var violations = new List<QuoteIssue>();
        var warnings = new List<QuoteIssue>();

        CheckSellability(data, input, violations);

        var leadDays = input.Arrival.DayNumber - (input.LeadTimeFrom ?? data.BusinessDate).DayNumber;
        var nights = new List<NightQuote>();
        for (var i = 0; i < input.Nights; i++)
        {
            var date = input.Arrival.AddDays(i);
            var price = NightPrice(data, plan, date, input, leadDays, 0, warnings);
            if (input.ManualPrices is { } manual && manual.TryGetValue(date, out var set))
                price = price with { Price = Round(set), OverridePrice = Round(set), OverrideReason = "Set by hand", FloorApplied = false };
            // A complimentary room costs nothing, whatever the plan's prices, seasons or the room type's minimum rate say. Fixed taxes still apply.
            var free = plan.RoomUse == RoomUse.Complimentary;
            if (free) price = price with { Price = 0m, FloorApplied = false };
            var breakdown = Allocate(price.Price, free ? [] : plan.Components.Select(c => c.ToSpec()).ToList(), data.Taxes, plan.TaxInclusive, date,
                input.Arrival, i == 0, input.Adults + input.Children, input.Nationality, currency, warnings);
            nights.Add(price with { Components = breakdown.Components, Taxes = breakdown.Taxes, RoomRevenue = breakdown.RoomRevenue, Total = breakdown.Total });
        }

        var total = nights.Sum(n => n.Total);
        var quote = new RateQuote(
            currency, nights,
            TotalPrice: nights.Sum(n => n.Price),
            TotalTaxes: nights.Sum(n => n.Taxes.Sum(t => t.Amount)),
            TotalTaxesAddedOnTop: nights.Sum(n => n.Taxes.Where(t => !t.IncludedInPrice).Sum(t => t.Amount)),
            Total: total,
            Sellable: violations.Count == 0,
            violations, warnings.DistinctBy(w => (w.Code, w.Message)).ToList(),
            Deposit(data, input, nights, total),
            Cancellation(data, input, nights, total));
        return quote;
    }

    /// <summary>Steps 1–6 for one night of one plan (recursing into the parent for derived plans).</summary>
    private static NightQuote NightPrice(PricingData data, RatePlan plan, DateOnly date, QuoteInput input, int leadDays, int depth, List<QuoteIssue> warnings)
    {
        var room = data.RoomType;
        decimal basePrice = 0, extrasAmount = 0, price;
        decimal? parentPrice = null, seasonPrice = null;
        string? seasonName = null;
        var adjustments = new List<PriceAdjustment>();

        var extraAdults = Math.Max(0, input.Adults - room.BaseOccupancy);
        var extraChildren = Math.Max(0, input.Children - Math.Max(0, room.BaseOccupancy - input.Adults));

        if (plan.ParentRatePlanId is { } parentId)
        {
            if (depth >= MaxParentDepth || !data.Parents.TryGetValue(parentId, out var parent))
                throw new DomainException($"Rate plan {plan.Code} has no usable parent plan.");
            var parentNight = NightPrice(data, parent, date, input, leadDays, depth + 1, warnings);
            parentPrice = parentNight.Price;
            basePrice = parentNight.BasePrice;
            seasonName = parentNight.SeasonName;
            seasonPrice = parentNight.SeasonPrice;
            extrasAmount = parentNight.ExtraPersonsAmount;
            price = plan.ParentAdjustmentType == PriceAdjustmentType.Fixed
                ? parentNight.Price + (plan.ParentAdjustmentValue ?? 0)
                : parentNight.Price * (1 + (plan.ParentAdjustmentValue ?? 0) / 100m);
        }
        else
        {
            var link = plan.RoomTypes.FirstOrDefault(r => r.RoomTypeId == room.Id);
            basePrice = link?.BasePrice.Amount ?? 0m;
            var season = data.Seasons
                .Where(s => s.Covers(date) && s.Prices.Any(p => p.RatePlanId == plan.Id && p.RoomTypeId == room.Id))
                .OrderByDescending(s => s.Priority).FirstOrDefault();
            if (season is not null)
            {
                seasonName = season.Name;
                seasonPrice = season.Prices.First(p => p.RatePlanId == plan.Id && p.RoomTypeId == room.Id).Price.Amount;
            }
            extrasAmount = extraAdults * (link?.ExtraAdultPrice.Amount ?? 0) + extraChildren * (link?.ExtraChildPrice.Amount ?? 0);
            price = (seasonPrice ?? basePrice) + extrasAmount;

            if (plan.UseDynamicPricing)
            {
                var occupancy = data.Occupancy(date);
                foreach (var kind in new[] { DynamicRuleKind.Occupancy, DynamicRuleKind.DayOfWeek, DynamicRuleKind.LeadTime })
                {
                    var rule = data.Rules
                        .Where(r => r.Kind == kind && r.AppliesTo(plan.Id, room.Id) && r.Matches(date, occupancy, leadDays))
                        .OrderByDescending(r => r.Priority).ThenBy(r => r.Name, StringComparer.Ordinal).FirstOrDefault();
                    if (rule is null) continue;
                    var before = price;
                    price = rule.AdjustmentType == PriceAdjustmentType.Fixed ? price + rule.AdjustmentValue : price * (1 + rule.AdjustmentValue / 100m);
                    adjustments.Add(new PriceAdjustment(rule.Name, kind, Round(price - before)));
                }
            }
        }

        var ov = data.Overrides.FirstOrDefault(o => o.IsActive && o.RatePlanId == plan.Id && o.RoomTypeId == room.Id && o.Date == date);
        if (ov is not null) price = ov.Price.Amount + extrasAmount;

        price = Round(price);
        var floored = false;
        var floor = room.MinimumRate.Amount;
        if (price < floor)
        {
            price = floor;
            floored = true;
        }

        if (parentPrice is { } pp && plan.RateParity && price < pp)
        {
            price = pp;
            warnings.Add(new QuoteIssue("RATE_PARITY", $"{plan.Code} was raised to the parent rate to keep rate parity.", date));
        }

        return new NightQuote(date, basePrice, seasonName, seasonPrice, extraAdults, extraChildren, Round(extrasAmount), adjustments,
            parentPrice, ov?.Price.Amount, ov?.Reason, floored, price, [], [], price, price);
    }

    public sealed record Breakdown(IReadOnlyList<ComponentLine> Components, IReadOnlyList<TaxLine> Taxes, decimal RoomRevenue, decimal Total);

    /// <summary>
    /// Splits one night's price into package components, taxes and room revenue (step 7). The components plus included taxes plus
    /// room revenue always equal <paramref name="price"/> exactly; taxes not included are added on top.
    /// </summary>
    public static Breakdown Allocate(decimal price, IReadOnlyList<PackageComponentSpec> components, IReadOnlyList<TaxDefinition> taxes,
        bool taxInclusive, DateOnly date, DateOnly arrival, bool firstNight, int persons, string? nationality, string currency,
        List<QuoteIssue>? warnings = null)
    {
        var lines = new List<ComponentLine>();
        foreach (var c in components)
        {
            if (c.Frequency == PostingFrequency.PerStay && !firstNight) continue;
            var amount = c.ValueType == ComponentValueType.PercentOfPrice
                ? Round(price * c.Value / 100m)
                : Round(c.Value * (c.Frequency == PostingFrequency.PerPersonPerNight ? persons : 1));
            lines.Add(new ComponentLine(c.Name, c.Category, amount, c.RevenueAccountCode));
        }
        var componentTotal = lines.Sum(l => l.Amount);

        var applicable = new List<(TaxDefinition Tax, bool Conditional)>();
        foreach (var t in taxes.Where(t => t.CurrencyCompatible(currency)))
        {
            var effectiveDate = t.Type == TaxType.FixedPerStay ? arrival : date;
            if (!t.IsEffectiveOn(effectiveDate)) continue;
            if (t.Type == TaxType.FixedPerStay && !firstNight) continue;
            var (exempt, conditional) = Exemption(t, nationality);
            if (exempt) continue;
            applicable.Add((t, conditional));
        }
        applicable = applicable.OrderBy(a => a.Tax.CalculationOrder).ThenBy(a => a.Tax.Code, StringComparer.Ordinal).ToList();

        bool Carved(TaxDefinition t) => taxInclusive && t.IsInclusive;

        decimal[] Evaluate(decimal room)
        {
            var result = new decimal[applicable.Count];
            for (var i = 0; i < applicable.Count; i++)
            {
                var t = applicable[i].Tax;
                if (t.Type != TaxType.Percentage) { result[i] = t.Amount!.Amount; continue; }
                var taxable = 0m;
                if (t.AppliesTo.HasFlag(ChargeCategory.Room)) taxable += room;
                taxable += lines.Where(l => t.AppliesTo.HasFlag(l.Category)).Sum(l => l.Amount);
                if (t.CompoundOnPriorTaxes) taxable += result.Take(i).Sum();
                result[i] = taxable * t.Rate!.Value / 100m;
            }
            return result;
        }

        decimal CarvedSum(decimal[] values) => values.Where((_, i) => Carved(applicable[i].Tax)).Sum();

        // Room revenue x solves x + carved(x) = price - components; carved(x) is linear in x.
        var target = price - componentTotal;
        var at0 = CarvedSum(Evaluate(0m));
        var slope = 1m + CarvedSum(Evaluate(1m)) - at0;
        var roomNet = (target - at0) / slope;
        if (roomNet < 0)
        {
            warnings?.Add(new QuoteIssue("COMPONENTS_EXCEED_PRICE", "Package components and included taxes exceed the price; room revenue is negative.", date));
        }

        var raw = Evaluate(roomNet);
        var taxLines = applicable.Select((a, i) => new TaxLine(a.Tax.Code, a.Tax.Name, Round(raw[i]), Carved(a.Tax), a.Conditional, a.Tax.RevenueAccountCode))
            .Where(l => l.Amount != 0m).ToList();
        var roomRevenue = price - componentTotal - taxLines.Where(l => l.IncludedInPrice).Sum(l => l.Amount);
        var total = price + taxLines.Where(l => !l.IncludedInPrice).Sum(l => l.Amount);
        return new Breakdown(lines, taxLines, roomRevenue, total);
    }

    private static (bool Exempt, bool Conditional) Exemption(TaxDefinition tax, string? nationality)
    {
        if (tax.ExemptionKind == TaxExemptionKind.None) return (false, false);
        if (string.IsNullOrWhiteSpace(nationality)) return (false, true); // unknown: charge, flag as conditional
        var listed = tax.ExemptionCountries.Contains(nationality.Trim().ToUpperInvariant());
        return (tax.ExemptionKind == TaxExemptionKind.NationalityIn ? listed : !listed, false);
    }

    private static bool CurrencyCompatible(this TaxDefinition t, string currency) =>
        t.Type == TaxType.Percentage || t.Amount!.CurrencyCode == currency;

    private static void CheckSellability(PricingData data, QuoteInput input, List<QuoteIssue> violations)
    {
        var plan = data.Plan;
        var room = data.RoomType;
        if (!plan.IsActive) violations.Add(new("RATE_PLAN_INACTIVE", $"Rate plan {plan.Code} is inactive."));
        if (!room.IsActive) violations.Add(new("ROOM_TYPE_INACTIVE", $"Room type {room.Code} is inactive."));
        if (plan.RoomTypes.All(r => r.RoomTypeId != room.Id))
            violations.Add(new("ROOM_TYPE_NOT_IN_PLAN", $"Room type {room.Code} is not sold under {plan.Code}."));
        if (input.Arrival < data.BusinessDate) violations.Add(new("ARRIVAL_IN_PAST", "Arrival is before the current business date."));
        if (input.Adults < 1) violations.Add(new("OCCUPANCY", "At least one adult is required."));
        if (input.Adults > room.MaxAdults || input.Children > room.MaxChildren || input.Adults + input.Children > room.MaxOccupancy)
            violations.Add(new("OCCUPANCY", $"{room.Code} takes at most {room.MaxAdults} adults, {room.MaxChildren} children and {room.MaxOccupancy} guests."));

        for (var d = input.Arrival; d < input.Departure; d = d.AddDays(1))
            if (!plan.IsValidOn(d)) { violations.Add(new("OUTSIDE_VALIDITY", $"{plan.Code} is not valid on {d:yyyy-MM-dd}.", d)); break; }

        Restriction Combined(DateOnly date)
        {
            var rows = data.Restrictions.Where(r => r.Date == date && r.AppliesTo(plan.Id, room.Id)).ToList();
            return new Restriction(
                rows.Max(r => r.MinStay), rows.Min(r => r.MaxStay),
                rows.Any(r => r.ClosedToArrival), rows.Any(r => r.ClosedToDeparture), rows.Any(r => r.StopSell));
        }

        var arrival = Combined(input.Arrival);
        if (arrival.MinStay is { } min && input.Nights < min)
            violations.Add(new("MIN_STAY", $"Arrivals on {input.Arrival:yyyy-MM-dd} need at least {min} nights.", input.Arrival));
        if (arrival.MaxStay is { } max && input.Nights > max)
            violations.Add(new("MAX_STAY", $"Arrivals on {input.Arrival:yyyy-MM-dd} allow at most {max} nights.", input.Arrival));
        if (arrival.ClosedToArrival)
            violations.Add(new("CLOSED_TO_ARRIVAL", $"Closed to arrival on {input.Arrival:yyyy-MM-dd}.", input.Arrival));
        if (Combined(input.Departure).ClosedToDeparture)
            violations.Add(new("CLOSED_TO_DEPARTURE", $"Closed to departure on {input.Departure:yyyy-MM-dd}.", input.Departure));
        for (var d = input.Arrival; d < input.Departure; d = d.AddDays(1))
            if (Combined(d).StopSell) violations.Add(new("STOP_SELL", $"Stop sell on {d:yyyy-MM-dd}.", d));
    }

    private sealed record Restriction(int? MinStay, int? MaxStay, bool ClosedToArrival, bool ClosedToDeparture, bool StopSell);

    private static DepositDueInfo? Deposit(PricingData data, QuoteInput input, IReadOnlyList<NightQuote> nights, decimal total)
    {
        if (data.DepositPolicy is not { IsActive: true } p || p.Type == DepositType.None) return null;
        var amount = p.Type switch
        {
            DepositType.FixedAmount => Math.Min(p.Value, total),
            DepositType.PercentOfStay => Round(total * p.Value / 100m),
            DepositType.FirstNights => nights.Take(p.Nights).Sum(n => n.Total),
            _ => 0m,
        };
        var due = p.Due == DepositDue.AtBooking ? data.BusinessDate : input.Arrival.AddDays(-p.DueDaysBeforeArrival);
        if (due < data.BusinessDate) due = data.BusinessDate;
        return new DepositDueInfo(amount, due, p.Name);
    }

    private static CancellationTerms? Cancellation(PricingData data, QuoteInput input, IReadOnlyList<NightQuote> nights, decimal total)
    {
        if (data.CancellationPolicy is not { IsActive: true } p) return null;
        var local = input.Arrival.ToDateTime(data.CheckInTime).AddHours(-p.FreeCancellationHours);
        var utc = Common.LocalTime.ToUtc(local, data.TimeZone);
        return new CancellationTerms(p.Name, local, utc, Penalty(p.PenaltyType, p.PenaltyValue), Penalty(p.NoShowPenaltyType, p.NoShowPenaltyValue));

        decimal Penalty(PenaltyType type, decimal value) => type switch
        {
            PenaltyType.FirstNight => nights[0].Total,
            PenaltyType.PercentOfStay => Round(total * value / 100m),
            PenaltyType.FixedAmount => Math.Min(value, total),
            _ => 0m,
        };
    }

    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
