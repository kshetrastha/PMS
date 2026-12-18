using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Common.Paging;
using Pms.Application.Features.Properties;
using Pms.Contracts.Common;
using Pms.Contracts.Rates;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.Rates;
using W = Pms.Contracts.Rates;
using RatePlanType = Pms.Domain.Rates.RatePlanType;
using MealPlan = Pms.Domain.Rates.MealPlan;
using PriceAdjustmentType = Pms.Domain.Rates.PriceAdjustmentType;
using DynamicRuleKind = Pms.Domain.Rates.DynamicRuleKind;
using DepositType = Pms.Domain.Rates.DepositType;
using DepositDue = Pms.Domain.Rates.DepositDue;
using PenaltyType = Pms.Domain.Rates.PenaltyType;
using ChannelType = Pms.Domain.Rates.ChannelType;
using ComponentValueType = Pms.Domain.Rates.ComponentValueType;
using PostingFrequency = Pms.Domain.Rates.PostingFrequency;
using TaxType = Pms.Domain.Taxes.TaxType;
using TaxExemptionKind = Pms.Domain.Taxes.TaxExemptionKind;

namespace Pms.Application.Features.Rates;

// ---------- Seasons (doc 8(c)(1)) ----------

public sealed record GetSeasonsQuery : PagedQuery, IRequest<PagedResponse<SeasonItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Rates.Read;

    public static readonly SortMap<Season> Sorts = new("priority",
        SortMap<Season>.Key("priority", s => s.Priority).Then(s => s.Name),
        SortMap<Season>.Key("name", s => s.Name));
}

internal sealed class GetSeasonsQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetSeasonsQuery, PagedResponse<SeasonItem>>
{
    public async Task<PagedResponse<SeasonItem>> Handle(GetSeasonsQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = db.Seasons.AsNoTracking();
        if (request.IsActive is { } active) q = q.Where(s => s.IsActive == active);
        if (request.Term is { } term) { var t = term.ToLower(); q = q.Where(s => s.Name.ToLower().Contains(t)); }
        var page = await GetSeasonsQuery.Sorts.Apply(q, request).Include(s => s.Ranges).ToPagedResultAsync(request, cancellationToken);
        var ids = page.Items.Select(s => s.Id).ToList();
        var counts = await db.SeasonPrices.Where(p => ids.Contains(p.SeasonId)).GroupBy(p => p.SeasonId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        return new PagedResponse<SeasonItem>(page.Items.Select(s => new SeasonItem(s.Id, s.Name, s.Priority,
                s.Ranges.OrderBy(r => r.From).Select(r => new DateRangeDto(r.From, r.To)).ToList(), counts.GetValueOrDefault(s.Id), s.IsActive, s.Version)).ToList(),
            page.TotalCount, page.Page, page.PageSize, page.TotalPages);
    }
}

public sealed record GetSeasonQuery(Guid Id) : IRequest<SeasonDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Read;
}

internal sealed class GetSeasonQueryHandler(IPmsDbContext db) : IRequestHandler<GetSeasonQuery, SeasonDetail>
{
    public async Task<SeasonDetail> Handle(GetSeasonQuery request, CancellationToken cancellationToken)
    {
        var s = await db.Seasons.AsNoTracking().Include(x => x.Ranges).Include(x => x.Prices)
            .SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Season", request.Id);
        return new SeasonDetail(s.Id, s.Name, s.Priority, s.Ranges.OrderBy(r => r.From).Select(r => new DateRangeDto(r.From, r.To)).ToList(),
            s.Prices.Select(p => new SeasonPriceDto(p.RatePlanId, p.RoomTypeId, p.Price.Amount)).ToList(), s.IsActive, s.Version);
    }
}

public sealed record SaveSeasonCommand(Guid? Id, SeasonRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Id is null ? Permissions.Rates.Create : Data.IsActive ? Permissions.Rates.Update : Permissions.Rates.Delete;
}

internal sealed class SaveSeasonCommandValidator : AbstractValidator<SaveSeasonCommand>
{
    public SaveSeasonCommandValidator()
    {
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(SeasonRequest.Name));
        RuleFor(x => x.Data.Priority).InclusiveBetween(0, 999).OverridePropertyName(nameof(SeasonRequest.Priority));
        RuleFor(x => x.Data.Ranges).NotEmpty().WithMessage("Add at least one date range.")
            .Must(r => r.Count <= Season.MaxRanges).WithMessage($"At most {Season.MaxRanges} date ranges.")
            .OverridePropertyName(nameof(SeasonRequest.Ranges));
        RuleForEach(x => x.Data.Ranges).Must(r => r.To >= r.From).WithMessage("A date range ends before it starts.")
            .Must(r => r.To.DayNumber - r.From.DayNumber < 366).WithMessage("A single range can cover at most 366 days.")
            .OverridePropertyName(nameof(SeasonRequest.Ranges));
    }
}

internal sealed class SaveSeasonCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveSeasonCommand, Guid>
{
    public async Task<Guid> Handle(SaveSeasonCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        Season season;
        if (request.Id is { } id)
        {
            season = await db.Seasons.Include(s => s.Ranges).SingleOrDefaultAsync(s => s.Id == id, cancellationToken)
                ?? throw new NotFoundException("Season", id);
            if (season.Version != d.Version) throw new ConflictException("This season was changed by someone else. Reload and try again.");
            season.Update(d.Name, d.Priority);
        }
        else
        {
            season = new Season(currentUser.RequireProperty(), d.Name, d.Priority);
            db.Seasons.Add(season);
        }
        season.SetRanges(d.Ranges.Select(r => (r.From, r.To)));
        season.SetActive(d.IsActive);

        // Overlapping seasons need different priorities, or the winner would be ambiguous.
        if (season.IsActive)
        {
            var same = await db.Seasons.Include(s => s.Ranges)
                .Where(s => s.IsActive && s.Priority == season.Priority && s.Id != season.Id).ToListAsync(cancellationToken);
            var clash = same.FirstOrDefault(season.OverlapsWith);
            if (clash is not null)
                throw PropertyRules.Invalid(nameof(SeasonRequest.Priority),
                    $"\"{clash.Name}\" overlaps these dates with the same priority ({season.Priority}). Give one of them a different priority.");
        }

        await db.SaveChangesAsync(cancellationToken);
        return season.Id;
    }
}

/// <summary>Replace the season's prices (per rate plan and room type). Derived plans have no prices of their own.</summary>
public sealed record SetSeasonPricesCommand(Guid Id, SeasonPricesRequest Data) : IRequest, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Update;
}

internal sealed class SetSeasonPricesCommandValidator : AbstractValidator<SetSeasonPricesCommand>
{
    public SetSeasonPricesCommandValidator(IPmsDbContext db)
    {
        RuleForEach(x => x.Data.Prices).ChildRules(p => p.RuleFor(x => x.Price).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true))
            .OverridePropertyName(nameof(SeasonPricesRequest.Prices));
        RuleFor(x => x.Data.Prices).MustAsync(async (prices, ct) =>
            {
                var planIds = prices.Select(p => p.RatePlanId).Distinct().ToList();
                var links = await db.RatePlanRoomTypes.Where(l => planIds.Contains(l.RatePlanId))
                    .Join(db.RatePlans.Where(p => p.ParentRatePlanId == null), l => l.RatePlanId, p => p.Id, (l, _) => new { l.RatePlanId, l.RoomTypeId })
                    .ToListAsync(ct);
                return prices.All(p => links.Any(l => l.RatePlanId == p.RatePlanId && l.RoomTypeId == p.RoomTypeId));
            })
            .WithMessage("Each price must be for a room type sold under a rate plan with its own prices.")
            .OverridePropertyName(nameof(SeasonPricesRequest.Prices));
    }
}

internal sealed class SetSeasonPricesCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SetSeasonPricesCommand>
{
    public async Task Handle(SetSeasonPricesCommand request, CancellationToken cancellationToken)
    {
        var currency = await db.PropertyCurrencyAsync(currentUser.RequireProperty(), cancellationToken);
        var season = await db.Seasons.Include(s => s.Prices).SingleOrDefaultAsync(s => s.Id == request.Id, cancellationToken)
            ?? throw new NotFoundException("Season", request.Id);
        if (season.Version != request.Data.Version) throw new ConflictException("This season was changed by someone else. Reload and try again.");
        season.SetPrices(request.Data.Prices.Select(p => (p.RatePlanId, p.RoomTypeId, new Money(p.Price, currency))));
        await db.SaveChangesAsync(cancellationToken);
    }
}

// ---------- Dynamic pricing rules (doc 2(e)(1), 8(c)(2)) ----------

public sealed record GetDynamicRulesQuery : PagedQuery, IRequest<PagedResponse<DynamicRuleItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public W.DynamicRuleKind? Kind { get; init; }
    public string RequiredPermission => Permissions.Rates.Read;

    public static readonly SortMap<DynamicPricingRule> Sorts = new("kind",
        SortMap<DynamicPricingRule>.Key("kind", r => r.Kind).Then(r => r.Priority).Then(r => r.Name),
        SortMap<DynamicPricingRule>.Key("priority", r => r.Priority).Then(r => r.Name),
        SortMap<DynamicPricingRule>.Key("name", r => r.Name));
}

internal sealed class GetDynamicRulesQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetDynamicRulesQuery, PagedResponse<DynamicRuleItem>>
{
    public async Task<PagedResponse<DynamicRuleItem>> Handle(GetDynamicRulesQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = db.DynamicPricingRules.AsNoTracking();
        if (request.IsActive is { } active) q = q.Where(r => r.IsActive == active);
        if (request.Kind is { } kind) { var k = kind.Map<DynamicRuleKind>(); q = q.Where(r => r.Kind == k); }
        if (request.Term is { } term) { var t = term.ToLower(); q = q.Where(r => r.Name.ToLower().Contains(t)); }
        var page = await GetDynamicRulesQuery.Sorts.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        return new PagedResponse<DynamicRuleItem>(await DynamicRuleMapping.ToItemsAsync(db, page.Items, cancellationToken),
            page.TotalCount, page.Page, page.PageSize, page.TotalPages);
    }
}

public sealed record GetDynamicRuleQuery(Guid Id) : IRequest<DynamicRuleItem>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Read;
}

internal sealed class GetDynamicRuleQueryHandler(IPmsDbContext db) : IRequestHandler<GetDynamicRuleQuery, DynamicRuleItem>
{
    public async Task<DynamicRuleItem> Handle(GetDynamicRuleQuery request, CancellationToken cancellationToken)
    {
        var rule = await db.DynamicPricingRules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
            ?? throw new NotFoundException("Dynamic pricing rule", request.Id);
        return (await DynamicRuleMapping.ToItemsAsync(db, [rule], cancellationToken))[0];
    }
}

internal static class DynamicRuleMapping
{
    public static async Task<List<DynamicRuleItem>> ToItemsAsync(IPmsDbContext db, IReadOnlyList<DynamicPricingRule> rules, CancellationToken ct)
    {
        var planIds = rules.Where(r => r.RatePlanId != null).Select(r => r.RatePlanId!.Value).Distinct().ToList();
        var typeIds = rules.Where(r => r.RoomTypeId != null).Select(r => r.RoomTypeId!.Value).Distinct().ToList();
        var plans = await db.RatePlans.Where(p => planIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Code, ct);
        var types = await db.RoomTypes.Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Code, ct);
        return rules.Select(r => new DynamicRuleItem(r.Id, r.Name, r.Kind.Map<W.DynamicRuleKind>(),
            r.RatePlanId, r.RatePlanId is { } p ? plans.GetValueOrDefault(p) : null,
            r.RoomTypeId, r.RoomTypeId is { } t ? types.GetValueOrDefault(t) : null,
            r.Priority, r.AdjustmentType.Map<W.PriceAdjustmentType>(), r.AdjustmentValue, r.OccupancyFrom, r.OccupancyTo,
            r.Days.ToList(), r.LeadDaysFrom, r.LeadDaysTo, Condition(r), r.IsActive, r.Version)).ToList();
    }

    public static string Condition(DynamicPricingRule r) => r.Kind switch
    {
        DynamicRuleKind.Occupancy => $"Occupancy {r.OccupancyFrom:0.##}–{r.OccupancyTo:0.##}%",
        DynamicRuleKind.DayOfWeek => string.Join(", ", r.Days.ToList().Select(d => d.ToString()[..3])),
        DynamicRuleKind.LeadTime => r.LeadDaysTo is null ? $"Booked {r.LeadDaysFrom}+ days ahead" : $"Booked {r.LeadDaysFrom}–{r.LeadDaysTo} days ahead",
        _ => "",
    };
}

public sealed record SaveDynamicRuleCommand(Guid? Id, DynamicRuleRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Id is null ? Permissions.Rates.Create : Data.IsActive ? Permissions.Rates.Update : Permissions.Rates.Delete;
}

internal sealed class SaveDynamicRuleCommandValidator : AbstractValidator<SaveDynamicRuleCommand>
{
    public SaveDynamicRuleCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(DynamicRuleRequest.Name));
        RuleFor(x => x.Data.Kind).IsInEnum().OverridePropertyName(nameof(DynamicRuleRequest.Kind));
        RuleFor(x => x.Data.Priority).InclusiveBetween(0, 999).OverridePropertyName(nameof(DynamicRuleRequest.Priority));
        RuleFor(x => x.Data.AdjustmentValue).GreaterThan(-100m).LessThanOrEqualTo(500m)
            .When(x => x.Data.AdjustmentType == W.PriceAdjustmentType.Percent).WithMessage("Enter a percentage above −100 and at most 500.")
            .OverridePropertyName(nameof(DynamicRuleRequest.AdjustmentValue));
        RuleFor(x => x.Data.AdjustmentValue).PrecisionScale(18, 2, true).OverridePropertyName(nameof(DynamicRuleRequest.AdjustmentValue));
        When(x => x.Data.Kind == W.DynamicRuleKind.Occupancy, () =>
        {
            RuleFor(x => x.Data.OccupancyFrom).NotNull().InclusiveBetween(0m, 100m).OverridePropertyName(nameof(DynamicRuleRequest.OccupancyFrom));
            RuleFor(x => x.Data.OccupancyTo).NotNull().InclusiveBetween(0m, 100m).GreaterThanOrEqualTo(x => x.Data.OccupancyFrom)
                .OverridePropertyName(nameof(DynamicRuleRequest.OccupancyTo));
        });
        RuleFor(x => x.Data.Days).NotEmpty().When(x => x.Data.Kind == W.DynamicRuleKind.DayOfWeek)
            .WithMessage("Choose at least one day.").OverridePropertyName(nameof(DynamicRuleRequest.Days));
        When(x => x.Data.Kind == W.DynamicRuleKind.LeadTime, () =>
        {
            RuleFor(x => x.Data.LeadDaysFrom).NotNull().InclusiveBetween(0, 730).OverridePropertyName(nameof(DynamicRuleRequest.LeadDaysFrom));
            RuleFor(x => x.Data.LeadDaysTo).InclusiveBetween(0, 730).GreaterThanOrEqualTo(x => x.Data.LeadDaysFrom)
                .When(x => x.Data.LeadDaysTo is not null).OverridePropertyName(nameof(DynamicRuleRequest.LeadDaysTo));
        });
        RuleFor(x => x.Data.RatePlanId).MustAsync(async (id, ct) => await db.RatePlans.AnyAsync(p => p.Id == id, ct))
            .When(x => x.Data.RatePlanId is not null).WithMessage("Unknown rate plan.").OverridePropertyName(nameof(DynamicRuleRequest.RatePlanId));
        RuleFor(x => x.Data.RoomTypeId).MustAsync(async (id, ct) => await db.RoomTypes.AnyAsync(t => t.Id == id, ct))
            .When(x => x.Data.RoomTypeId is not null).WithMessage("Unknown room type.").OverridePropertyName(nameof(DynamicRuleRequest.RoomTypeId));
    }
}

internal sealed class SaveDynamicRuleCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveDynamicRuleCommand, Guid>
{
    public async Task<Guid> Handle(SaveDynamicRuleCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        DynamicPricingRule rule;
        if (request.Id is { } id)
        {
            rule = await db.DynamicPricingRules.SingleOrDefaultAsync(r => r.Id == id, cancellationToken)
                ?? throw new NotFoundException("Dynamic pricing rule", id);
            if (rule.Version != d.Version) throw new ConflictException("This rule was changed by someone else. Reload and try again.");
        }
        else
        {
            rule = new DynamicPricingRule(currentUser.RequireProperty(), d.Name, d.Kind.Map<DynamicRuleKind>());
            db.DynamicPricingRules.Add(rule);
        }
        rule.Update(d.Name, d.Kind.Map<DynamicRuleKind>(), d.RatePlanId, d.RoomTypeId, d.Priority, d.AdjustmentType.Map<PriceAdjustmentType>(),
            d.AdjustmentValue, d.OccupancyFrom, d.OccupancyTo, d.Days.ToFlags(), d.LeadDaysFrom, d.LeadDaysTo);
        rule.SetActive(d.IsActive);
        await db.SaveChangesAsync(cancellationToken);
        return rule.Id;
    }
}
