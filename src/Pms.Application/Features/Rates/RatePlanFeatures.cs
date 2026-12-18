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

// Rate plans (doc 8(c)): own prices per room type, or derived from a parent (OTA, 2(e)(3)); packages carry components (2(e)(2)).

public sealed record GetRatePlansQuery : PagedQuery, IRequest<PagedResponse<RatePlanListItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public W.RatePlanType? Type { get; init; }
    public Guid? RoomTypeId { get; init; }
    public string RequiredPermission => Permissions.Rates.Read;

    public static readonly SortMap<RatePlan> Sorts = new("sortOrder",
        SortMap<RatePlan>.Key("sortOrder", p => p.SortOrder).Then(p => p.Code),
        SortMap<RatePlan>.Key("code", p => p.Code),
        SortMap<RatePlan>.Key("name", p => p.Name),
        SortMap<RatePlan>.Key("type", p => p.Type).Then(p => p.Code));
}

internal sealed class GetRatePlansQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetRatePlansQuery, PagedResponse<RatePlanListItem>>
{
    public async Task<PagedResponse<RatePlanListItem>> Handle(GetRatePlansQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = db.RatePlans.AsNoTracking();
        if (request.IsActive is { } active) q = q.Where(p => p.IsActive == active);
        if (request.Type is { } type) { var t = type.Map<RatePlanType>(); q = q.Where(p => p.Type == t); }
        if (request.RoomTypeId is { } rt) q = q.Where(p => p.RoomTypes.Any(r => r.RoomTypeId == rt));
        if (request.Term is { } term)
        {
            var s = term.ToLower();
            q = q.Where(p => p.Code.ToLower().Contains(s) || p.Name.ToLower().Contains(s));
        }

        var page = await GetRatePlansQuery.Sorts.Apply(q, request)
            .Select(p => new
            {
                Plan = p,
                ParentCode = db.RatePlans.Where(x => x.Id == p.ParentRatePlanId).Select(x => x.Code).FirstOrDefault(),
                ChannelName = db.Channels.Where(c => c.Id == p.ChannelId).Select(c => c.Name).FirstOrDefault(),
                RoomTypes = db.RoomTypes.Where(r => p.RoomTypes.Select(x => x.RoomTypeId).Contains(r.Id)).OrderBy(r => r.SortOrder).Select(r => r.Code).ToList(),
            })
            .ToPagedResultAsync(request, cancellationToken);

        return new PagedResponse<RatePlanListItem>(page.Items.Select(x => new RatePlanListItem(
                x.Plan.Id, x.Plan.Code, x.Plan.Name, x.Plan.Type.Map<W.RatePlanType>(), x.Plan.MealPlan.Map<W.MealPlan>(), x.Plan.CurrencyCode,
                x.Plan.ValidFrom, x.Plan.ValidTo, x.Plan.ChannelVisibility.ToList(), x.Plan.TaxInclusive, x.Plan.UseDynamicPricing,
                x.ParentCode, x.ChannelName, x.RoomTypes, x.Plan.SortOrder, x.Plan.IsActive)).ToList(),
            page.TotalCount, page.Page, page.PageSize, page.TotalPages);
    }
}

public sealed record GetRatePlanQuery(Guid Id) : IRequest<RatePlanDetail>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Read;
}

internal sealed class GetRatePlanQueryHandler(IPmsDbContext db) : IRequestHandler<GetRatePlanQuery, RatePlanDetail>
{
    public async Task<RatePlanDetail> Handle(GetRatePlanQuery request, CancellationToken cancellationToken)
    {
        var p = await db.RatePlans.AsNoTracking().Include(x => x.RoomTypes).Include(x => x.Components)
            .SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Rate plan", request.Id);
        return new RatePlanDetail
        {
            Id = p.Id, Code = p.Code, Name = p.Name, Description = p.Description, Type = p.Type.Map<W.RatePlanType>(),
            MealPlan = p.MealPlan.Map<W.MealPlan>(), RoomUse = p.RoomUse.Map<W.RoomUse>(), SoldOnIbe = p.SoldOnIbe, ValidFrom = p.ValidFrom, ValidTo = p.ValidTo, Channels = p.ChannelVisibility.ToList(),
            TaxInclusive = p.TaxInclusive, UseDynamicPricing = p.UseDynamicPricing, CancellationPolicyId = p.CancellationPolicyId,
            DepositPolicyId = p.DepositPolicyId, SortOrder = p.SortOrder,
            RoomTypes = p.RoomTypes.Select(r => new RatePlanRoomTypePriceDto(r.RoomTypeId, r.BasePrice.Amount, r.ExtraAdultPrice.Amount, r.ExtraChildPrice.Amount)).ToList(),
            ParentRatePlanId = p.ParentRatePlanId, ChannelId = p.ChannelId,
            ParentAdjustmentType = p.ParentAdjustmentType?.Map<W.PriceAdjustmentType>(), ParentAdjustmentValue = p.ParentAdjustmentValue,
            RateParity = p.RateParity, RoomRevenueAccountCode = p.RoomRevenueAccountCode,
            Components = p.Components.OrderBy(c => c.SortOrder).Select(c => c.ToDto()).ToList(),
            CurrencyCode = p.CurrencyCode, IsActive = p.IsActive, Version = p.Version,
        };
    }
}

public sealed record CreateRatePlanCommand : RatePlanFields, IRequest<Guid>, IRequirePermission
{
    public CreateRatePlanCommand(RatePlanFields fields) : base(fields) { }
    public string RequiredPermission => Permissions.Rates.Create;
}

/// <summary>Update; deactivating (retiring) a plan also needs rates.delete.</summary>
public sealed record UpdateRatePlanCommand : RatePlanFields, IRequest, IRequirePermission
{
    public UpdateRatePlanCommand(Guid id, UpdateRatePlanRequest request) : base(request)
    {
        Id = id;
        IsActive = request.IsActive;
        Version = request.Version;
    }

    public Guid Id { get; }
    public bool IsActive { get; }
    public uint Version { get; }
    public string RequiredPermission => IsActive ? Permissions.Rates.Update : Permissions.Rates.Delete;
}

internal abstract class RatePlanValidator<T> : AbstractValidator<T> where T : RatePlanFields
{
    protected RatePlanValidator(IPmsDbContext db, Func<T, Guid?> id)
    {
        RuleFor(x => x.Code).ValidCode()
            .MustAsync(async (x, code, ct) => { var self = id(x); return !await db.RatePlans.AnyAsync(p => p.Code == code.Trim().ToUpper() && p.Id != self, ct); })
            .WithMessage("Another rate plan already uses this code.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.MealPlan).IsInEnum();
        RuleFor(x => x.ValidTo).GreaterThanOrEqualTo(x => x.ValidFrom).When(x => x.ValidFrom is not null && x.ValidTo is not null)
            .WithMessage("The end date cannot be before the start date.");
        RuleFor(x => x.Channels).NotEmpty().WithMessage("Choose at least one channel.");
        RuleFor(x => x.SortOrder).InclusiveBetween(0, 9999);
        RuleFor(x => x.RoomTypes).NotEmpty().WithMessage("Choose at least one room type.");
        RuleFor(x => x.RoomTypes).Must(r => r.Select(p => p.RoomTypeId).Distinct().Count() == r.Count).WithMessage("A room type is listed twice.");
        RuleForEach(x => x.RoomTypes).ChildRules(r =>
        {
            r.RuleFor(p => p.BasePrice).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
            r.RuleFor(p => p.ExtraAdultPrice).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
            r.RuleFor(p => p.ExtraChildPrice).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
        });
        RuleFor(x => x.RoomTypes).MustAsync(async (r, ct) =>
            {
                var ids = r.Select(p => p.RoomTypeId).Distinct().ToList();
                return await db.RoomTypes.CountAsync(t => ids.Contains(t.Id), ct) == ids.Count;
            })
            .WithMessage("Unknown room type.");

        RuleFor(x => x.CancellationPolicyId).MustAsync(async (v, ct) => await db.CancellationPolicies.AnyAsync(p => p.Id == v && p.IsActive, ct))
            .When(x => x.CancellationPolicyId is not null).WithMessage("Unknown or inactive cancellation policy.");
        RuleFor(x => x.DepositPolicyId).MustAsync(async (v, ct) => await db.DepositPolicies.AnyAsync(p => p.Id == v && p.IsActive, ct))
            .When(x => x.DepositPolicyId is not null).WithMessage("Unknown or inactive deposit policy.");
        RuleFor(x => x.ChannelId).MustAsync(async (v, ct) => await db.Channels.AnyAsync(c => c.Id == v && c.IsActive, ct))
            .When(x => x.ChannelId is not null).WithMessage("Unknown or inactive channel.");

        // Derived plans.
        RuleFor(x => x.ParentRatePlanId).NotEqual(x => id(x)).When(x => x.ParentRatePlanId is not null).WithMessage("A rate plan cannot derive from itself.");
        RuleFor(x => x.ParentRatePlanId).MustAsync(async (v, ct) => await db.RatePlans.AnyAsync(p => p.Id == v && p.IsActive && p.ParentRatePlanId == null, ct))
            .When(x => x.ParentRatePlanId is not null).WithMessage("The parent must be an active plan with its own prices (not itself derived).");
        RuleFor(x => x.RoomTypes).MustAsync(async (x, r, ct) =>
            {
                var ids = r.Select(p => p.RoomTypeId).ToList();
                var parentTypes = await db.RatePlanRoomTypes.Where(l => l.RatePlanId == x.ParentRatePlanId).Select(l => l.RoomTypeId).ToListAsync(ct);
                return ids.All(parentTypes.Contains);
            })
            .When(x => x.ParentRatePlanId is not null).WithMessage("A derived plan can only sell room types its parent sells.");
        RuleFor(x => x.ParentAdjustmentValue).NotNull().GreaterThan(-100m).LessThanOrEqualTo(1000m)
            .When(x => x.ParentRatePlanId is not null && x.ParentAdjustmentType != W.PriceAdjustmentType.Fixed)
            .WithMessage("Enter a markup or markdown percentage (more than −100).");
        RuleFor(x => x.ParentAdjustmentValue).NotNull().PrecisionScale(18, 2, true)
            .When(x => x.ParentRatePlanId is not null && x.ParentAdjustmentType == W.PriceAdjustmentType.Fixed)
            .WithMessage("Enter a markup or markdown amount.");
        RuleFor(x => x.RateParity).Equal(false).When(x => x.ParentRatePlanId is null).WithMessage("Rate parity needs a parent plan.");
        RuleFor(x => x.ParentAdjustmentValue).GreaterThanOrEqualTo(0).When(x => x.RateParity && x.ParentRatePlanId is not null)
            .WithMessage("A rate-parity plan cannot be priced below its parent: use a markup of 0 or more.");

        // Packages.
        RuleFor(x => x.Components).Empty().When(x => x.Type != W.RatePlanType.Package).WithMessage("Only package plans have components.");
        RuleFor(x => x.Components).NotEmpty().When(x => x.Type == W.RatePlanType.Package).WithMessage("A package needs at least one component.");
        RuleFor(x => x.Components.Count).LessThanOrEqualTo(RatePlan.MaxComponents).OverridePropertyName(nameof(RatePlanFields.Components));
        RuleForEach(x => x.Components).ChildRules(c =>
        {
            c.RuleFor(p => p.Name).NotEmpty().MaximumLength(64);
            c.RuleFor(p => p.Category).Must(v => v is W.ChargeCategory.FoodAndBeverage or W.ChargeCategory.Minibar or W.ChargeCategory.Other)
                .WithMessage("A component is food and beverage, minibar or other (taxes come from the tax settings).");
            c.RuleFor(p => p.Value).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true);
            c.RuleFor(p => p.Value).LessThanOrEqualTo(100).When(p => p.ValueType == W.ComponentValueType.PercentOfPrice).WithMessage("A percentage cannot exceed 100.");
            c.RuleFor(p => p.RevenueAccountCode).MaximumLength(32);
        });
        RuleFor(x => x.RoomRevenueAccountCode).MaximumLength(32);
        RuleFor(x => x.ParentRatePlanId).Null().When(x => x.Type == W.RatePlanType.Package).WithMessage("A package cannot derive from another plan.");
    }
}

internal sealed class CreateRatePlanCommandValidator : RatePlanValidator<CreateRatePlanCommand>
{
    public CreateRatePlanCommandValidator(IPmsDbContext db) : base(db, _ => null) { }
}

internal sealed class UpdateRatePlanCommandValidator : RatePlanValidator<UpdateRatePlanCommand>
{
    public UpdateRatePlanCommandValidator(IPmsDbContext db) : base(db, x => x.Id) { }
}

internal static class RatePlanApply
{
    public static void Apply(RatePlan plan, RatePlanFields d)
    {
        plan.SetIdentity(d.Code, d.Name, d.Description, d.Type.Map<RatePlanType>());
        plan.SetTerms(d.MealPlan.Map<MealPlan>(), d.ValidFrom, d.ValidTo, d.Channels.ToFlags(), d.TaxInclusive, d.UseDynamicPricing,
            d.CancellationPolicyId, d.DepositPolicyId, d.SortOrder);
        plan.SetRoomUse(d.RoomUse.Map<Domain.Rates.RoomUse>());
        plan.SetSoldOnIbe(d.SoldOnIbe);
        plan.SetDerivation(d.ParentRatePlanId, d.ChannelId, d.ParentAdjustmentType?.Map<PriceAdjustmentType>(), d.ParentAdjustmentValue, d.RateParity);
        var c = plan.CurrencyCode;
        // Derived plans keep only the link (prices come from the parent).
        plan.SetPrices(d.RoomTypes.Select(r => plan.IsDerived
            ? (r.RoomTypeId, Money.Zero(c), Money.Zero(c), Money.Zero(c))
            : (r.RoomTypeId, new Money(r.BasePrice, c), new Money(r.ExtraAdultPrice, c), new Money(r.ExtraChildPrice, c))));
        plan.SetPackage(d.RoomRevenueAccountCode, d.Components.Select(x => x.ToSpec()));
    }
}

internal sealed class CreateRatePlanCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<CreateRatePlanCommand, Guid>
{
    public async Task<Guid> Handle(CreateRatePlanCommand request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var plan = new RatePlan(propertyId, request.Code, request.Name, request.Type.Map<RatePlanType>(),
            await db.PropertyCurrencyAsync(propertyId, cancellationToken));
        RatePlanApply.Apply(plan, request);
        db.RatePlans.Add(plan);
        await db.SaveChangesAsync(cancellationToken);
        return plan.Id;
    }
}

internal sealed class UpdateRatePlanCommandHandler(IPmsDbContext db) : IRequestHandler<UpdateRatePlanCommand>
{
    public async Task Handle(UpdateRatePlanCommand request, CancellationToken cancellationToken)
    {
        var plan = await db.RatePlans.Include(p => p.RoomTypes).Include(p => p.Components)
            .SingleOrDefaultAsync(p => p.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Rate plan", request.Id);
        if (plan.Version != request.Version) throw new ConflictException("This rate plan was changed by someone else. Reload and try again.");

        if (!request.IsActive && plan.IsActive)
        {
            var children = await db.RatePlans.Where(p => p.ParentRatePlanId == plan.Id && p.IsActive).Select(p => p.Code).ToListAsync(cancellationToken);
            if (children.Count > 0)
                throw new ConflictException($"Rate plan {plan.Code} is the parent of {string.Join(", ", children)}. Retire or re-point those first.");
        }

        RatePlanApply.Apply(plan, request);
        plan.SetActive(request.IsActive);
        await db.SaveChangesAsync(cancellationToken);
    }
}
