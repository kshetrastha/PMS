using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Contracts.Rates;
using Pms.Contracts.Security;
using Pms.Domain.Rates;
using Pms.Domain.Rates.Pricing;
using Pms.Domain.Rooms;
using W = Pms.Contracts.Rates;

namespace Pms.Application.Features.Rates;

/// <summary>Occupancy per date in percent (0–100). Stubbed (always 0) until reservations exist; dynamic rules read it.</summary>
public interface IOccupancyProvider
{
    Task<IReadOnlyDictionary<DateOnly, decimal>> GetOccupancyAsync(Guid propertyId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}

/// <summary>The single source of truth for prices from Phase 2 on. Reservations, the IBE and folios must quote through it.</summary>
public interface IRateQuoteService
{
    Task<RateQuote> QuoteAsync(Guid propertyId, Guid roomTypeId, Guid ratePlanId, DateOnly arrival, DateOnly departure, int adults, int children,
        string? nationality = null, CancellationToken cancellationToken = default);

    /// <summary>Quote with the full input (lead time from an earlier booking date, hand-set night prices).</summary>
    Task<RateQuote> QuoteAsync(Guid propertyId, Guid roomTypeId, Guid ratePlanId, QuoteInput input, CancellationToken cancellationToken = default);
}

/// <summary>Loads everything the calculator needs in a few queries (property-scoped by the EF filter).</summary>
internal sealed class PricingDataLoader(IPmsDbContext db, IBusinessDateProvider businessDate, IOccupancyProvider occupancy)
{
    public sealed record Context(
        RatePlan Plan, IReadOnlyDictionary<Guid, RatePlan> Parents, IReadOnlyList<RoomType> RoomTypes, IReadOnlyList<Season> Seasons,
        IReadOnlyList<DynamicPricingRule> Rules, IReadOnlyList<RateOverride> Overrides, IReadOnlyList<RateRestriction> Restrictions,
        IReadOnlyList<Domain.Taxes.TaxDefinition> Taxes, DepositPolicy? Deposit, CancellationPolicy? Cancellation,
        IReadOnlyDictionary<DateOnly, decimal> Occupancy, DateOnly BusinessDate, TimeZoneInfo TimeZone, TimeOnly CheckInTime)
    {
        public PricingData For(RoomType roomType) => new()
        {
            Plan = Plan, Parents = Parents, RoomType = roomType, Seasons = Seasons, Rules = Rules, Overrides = Overrides,
            Restrictions = Restrictions, Taxes = Taxes, DepositPolicy = Deposit, CancellationPolicy = Cancellation,
            Occupancy = d => Occupancy.GetValueOrDefault(d), BusinessDate = BusinessDate, TimeZone = TimeZone, CheckInTime = CheckInTime,
        };
    }

    public async Task<Context> LoadAsync(Guid propertyId, Guid ratePlanId, IReadOnlyCollection<Guid>? roomTypeIds, DateOnly from, DateOnly to, bool withTaxes, CancellationToken ct)
    {
        var plan = await db.RatePlans.AsNoTracking().Include(p => p.RoomTypes).Include(p => p.Components)
            .SingleOrDefaultAsync(p => p.Id == ratePlanId, ct) ?? throw new NotFoundException("Rate plan", ratePlanId);
        var parents = new Dictionary<Guid, RatePlan>();
        for (var next = plan.ParentRatePlanId; next is { } pid && !parents.ContainsKey(pid);)
        {
            var parent = await db.RatePlans.AsNoTracking().Include(p => p.RoomTypes).SingleOrDefaultAsync(p => p.Id == pid, ct);
            if (parent is null) break;
            parents[pid] = parent;
            next = parent.ParentRatePlanId;
        }
        var planIds = parents.Keys.Append(plan.Id).ToList();

        var typesQuery = db.RoomTypes.AsNoTracking();
        typesQuery = roomTypeIds is null
            ? typesQuery.Where(t => plan.RoomTypes.Select(r => r.RoomTypeId).Contains(t.Id))
            : typesQuery.Where(t => roomTypeIds.Contains(t.Id));
        var roomTypes = await typesQuery.OrderBy(t => t.SortOrder).ThenBy(t => t.Code).ToListAsync(ct);

        var seasons = await db.Seasons.AsNoTracking().Include(s => s.Ranges).Include(s => s.Prices)
            .Where(s => s.IsActive && s.Ranges.Any(r => r.From <= to && r.To >= from)).ToListAsync(ct);
        var rules = await db.DynamicPricingRules.AsNoTracking().Where(r => r.IsActive).ToListAsync(ct);
        var overrides = await db.RateOverrides.AsNoTracking()
            .Where(o => o.IsActive && planIds.Contains(o.RatePlanId) && o.Date >= from && o.Date <= to).ToListAsync(ct);
        var restrictions = await db.RateRestrictions.AsNoTracking()
            .Where(r => (r.RatePlanId == null || r.RatePlanId == plan.Id) && r.Date >= from && r.Date <= to).ToListAsync(ct);
        var taxes = withTaxes
            ? await db.TaxDefinitions.AsNoTracking().Where(t => t.IsActive && t.EffectiveFrom <= to && (t.EffectiveTo == null || t.EffectiveTo >= from)).ToListAsync(ct)
            : [];
        var deposit = plan.DepositPolicyId is { } dp ? await db.DepositPolicies.AsNoTracking().SingleOrDefaultAsync(p => p.Id == dp, ct) : null;
        var cancel = plan.CancellationPolicyId is { } cp ? await db.CancellationPolicies.AsNoTracking().SingleOrDefaultAsync(p => p.Id == cp, ct) : null;
        var property = await db.Properties.AsNoTracking().Where(p => p.Id == propertyId)
            .Select(p => new { p.TimeZoneId, p.CheckInTime }).SingleAsync(ct);

        return new Context(plan, parents, roomTypes, seasons, rules, overrides, restrictions, taxes, deposit, cancel,
            await occupancy.GetOccupancyAsync(propertyId, from, to, ct),
            await businessDate.GetBusinessDateAsync(propertyId, ct),
            Pms.Domain.Common.LocalTime.Zone(property.TimeZoneId), property.CheckInTime);
    }
}

internal sealed class RateQuoteService(PricingDataLoader loader) : IRateQuoteService
{
    public Task<RateQuote> QuoteAsync(Guid propertyId, Guid roomTypeId, Guid ratePlanId, DateOnly arrival, DateOnly departure, int adults, int children,
        string? nationality = null, CancellationToken cancellationToken = default) =>
        QuoteAsync(propertyId, roomTypeId, ratePlanId, new QuoteInput(arrival, departure, adults, children, nationality), cancellationToken);

    public async Task<RateQuote> QuoteAsync(Guid propertyId, Guid roomTypeId, Guid ratePlanId, QuoteInput input, CancellationToken cancellationToken = default)
    {
        var ctx = await loader.LoadAsync(propertyId, ratePlanId, [roomTypeId], input.Arrival, input.Departure, withTaxes: true, cancellationToken);
        var roomType = ctx.RoomTypes.SingleOrDefault() ?? throw new NotFoundException("Room type", roomTypeId);
        return RateCalculator.Quote(ctx.For(roomType), input);
    }
}

// ---------- Quote ----------

public sealed record GetRateQuoteQuery(RateQuoteRequest Data) : IRequest<RateQuoteResponse>, IRequirePermission
{
    public const int MaxNights = 90;
    public string RequiredPermission => Permissions.Rates.Read;
}

internal sealed class GetRateQuoteQueryValidator : AbstractValidator<GetRateQuoteQuery>
{
    public GetRateQuoteQueryValidator()
    {
        RuleFor(x => x.Data.RatePlanId).NotEmpty().OverridePropertyName(nameof(RateQuoteRequest.RatePlanId));
        RuleFor(x => x.Data.RoomTypeId).NotEmpty().OverridePropertyName(nameof(RateQuoteRequest.RoomTypeId));
        RuleFor(x => x.Data.Departure).GreaterThan(x => x.Data.Arrival).WithMessage("Departure must be after arrival.")
            .Must((x, d) => d.DayNumber - x.Data.Arrival.DayNumber <= GetRateQuoteQuery.MaxNights)
            .WithMessage($"A quote covers at most {GetRateQuoteQuery.MaxNights} nights.").OverridePropertyName(nameof(RateQuoteRequest.Departure));
        RuleFor(x => x.Data.Adults).InclusiveBetween(1, 20).OverridePropertyName(nameof(RateQuoteRequest.Adults));
        RuleFor(x => x.Data.Children).InclusiveBetween(0, 20).OverridePropertyName(nameof(RateQuoteRequest.Children));
        RuleFor(x => x.Data.Nationality).Matches("^[A-Za-z]{2}$").When(x => !string.IsNullOrWhiteSpace(x.Data.Nationality))
            .WithMessage("Use a two-letter ISO country code, e.g. MY.").OverridePropertyName(nameof(RateQuoteRequest.Nationality));
    }
}

internal sealed class GetRateQuoteQueryHandler(IRateQuoteService quotes, IPmsDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetRateQuoteQuery, RateQuoteResponse>
{
    public async Task<RateQuoteResponse> Handle(GetRateQuoteQuery request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        var q = await quotes.QuoteAsync(propertyId, d.RoomTypeId, d.RatePlanId, d.Arrival, d.Departure, d.Adults, d.Children,
            string.IsNullOrWhiteSpace(d.Nationality) ? null : d.Nationality.Trim().ToUpperInvariant(), cancellationToken);
        var planCode = await db.RatePlans.Where(p => p.Id == d.RatePlanId).Select(p => p.Code).SingleAsync(cancellationToken);
        var typeCode = await db.RoomTypes.Where(t => t.Id == d.RoomTypeId).Select(t => t.Code).SingleAsync(cancellationToken);
        return QuoteMapping.ToResponse(q, d, planCode, typeCode);
    }
}

internal static class QuoteMapping
{
    public static RateQuoteResponse ToResponse(RateQuote q, RateQuoteRequest d, string planCode, string typeCode) => new(
        d.RatePlanId, planCode, d.RoomTypeId, typeCode, d.Arrival, d.Departure, q.Nights.Count, d.Adults, d.Children, q.CurrencyCode,
        q.Nights.Select(n => new QuoteNightDto(n.Date, n.BasePrice, n.SeasonName, n.SeasonPrice, n.ExtraAdults, n.ExtraChildren, n.ExtraPersonsAmount,
            n.Adjustments.Select(a => new QuoteAdjustmentDto(a.Rule, a.Kind.Map<W.DynamicRuleKind>(), a.Amount)).ToList(),
            n.ParentPrice, n.OverridePrice, n.OverrideReason, n.FloorApplied, n.Price,
            n.Components.Select(c => c.ToDto()).ToList(), n.Taxes.Select(t => t.ToDto()).ToList(), n.RoomRevenue, n.Total)).ToList(),
        q.TotalPrice, q.TotalTaxes, q.TotalTaxesAddedOnTop, q.Total, q.Sellable,
        q.Violations.Select(v => v.ToDto()).ToList(), q.Warnings.Select(v => v.ToDto()).ToList(),
        q.Deposit is { } dep ? new QuoteDepositDto(dep.Amount, dep.DueDate, dep.PolicyName) : null,
        q.Cancellation is { } c ? new QuoteCancellationDto(c.PolicyName, c.FreeUntilLocal, c.FreeUntilUtc, c.Penalty, c.NoShowPenalty) : null);
}

// ---------- Package builder: live breakdown of unsaved components ----------

public sealed record GetPackageBreakdownQuery(PackageBreakdownRequest Data) : IRequest<PackageBreakdownResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Read;
}

internal sealed class GetPackageBreakdownQueryValidator : AbstractValidator<GetPackageBreakdownQuery>
{
    public GetPackageBreakdownQueryValidator()
    {
        RuleFor(x => x.Data.Price).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true).OverridePropertyName(nameof(PackageBreakdownRequest.Price));
        RuleFor(x => x.Data.Adults).InclusiveBetween(1, 20).OverridePropertyName(nameof(PackageBreakdownRequest.Adults));
        RuleFor(x => x.Data.Children).InclusiveBetween(0, 20).OverridePropertyName(nameof(PackageBreakdownRequest.Children));
        RuleFor(x => x.Data.Components.Count).LessThanOrEqualTo(RatePlan.MaxComponents).OverridePropertyName(nameof(PackageBreakdownRequest.Components));
        RuleForEach(x => x.Data.Components).ChildRules(c =>
        {
            c.RuleFor(p => p.Name).NotEmpty().MaximumLength(64);
            c.RuleFor(p => p.Category).Must(v => v is W.ChargeCategory.FoodAndBeverage or W.ChargeCategory.Minibar or W.ChargeCategory.Other)
                .WithMessage("A component is food and beverage, minibar or other.");
            c.RuleFor(p => p.Value).GreaterThanOrEqualTo(0);
        }).OverridePropertyName(nameof(PackageBreakdownRequest.Components));
    }
}

internal sealed class GetPackageBreakdownQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDate)
    : IRequestHandler<GetPackageBreakdownQuery, PackageBreakdownResponse>
{
    public async Task<PackageBreakdownResponse> Handle(GetPackageBreakdownQuery request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        var date = d.Date ?? await businessDate.GetBusinessDateAsync(propertyId, cancellationToken);
        var currency = await db.PropertyCurrencyAsync(propertyId, cancellationToken);
        var taxes = await db.TaxDefinitions.AsNoTracking()
            .Where(t => t.IsActive && t.EffectiveFrom <= date && (t.EffectiveTo == null || t.EffectiveTo >= date)).ToListAsync(cancellationToken);
        var warnings = new List<QuoteIssue>();
        var b = RateCalculator.Allocate(d.Price, d.Components.Select(c => c.ToSpec()).ToList(), taxes, d.TaxInclusive, date, date, true,
            d.Adults + d.Children, string.IsNullOrWhiteSpace(d.Nationality) ? null : d.Nationality.Trim(), currency, warnings);
        return new PackageBreakdownResponse(currency, date, d.Price, b.Components.Select(c => c.ToDto()).ToList(), b.Taxes.Select(t => t.ToDto()).ToList(),
            b.RoomRevenue, b.Total, warnings.Select(w => w.ToDto()).ToList());
    }
}
