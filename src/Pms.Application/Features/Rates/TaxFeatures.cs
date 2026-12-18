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
using Pms.Domain.Taxes;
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

// Tax and charge configuration (doc 4(b)): effective-dated, per property. Never hard-coded.

public sealed record GetTaxesQuery : PagedQuery, IRequest<PagedResponse<TaxItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public DateOnly? OnDate { get; init; }
    public string RequiredPermission => Permissions.Taxes.Read;

    public static readonly SortMap<TaxDefinition> Sorts = new("order",
        SortMap<TaxDefinition>.Key("order", t => t.CalculationOrder).Then(t => t.Code).Then(t => t.EffectiveFrom),
        SortMap<TaxDefinition>.Key("code", t => t.Code).Then(t => t.EffectiveFrom),
        SortMap<TaxDefinition>.Key("effectiveFrom", t => t.EffectiveFrom));
}

internal sealed class GetTaxesQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDate)
    : IRequestHandler<GetTaxesQuery, PagedResponse<TaxItem>>
{
    public async Task<PagedResponse<TaxItem>> Handle(GetTaxesQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var today = await businessDate.GetBusinessDateAsync(propertyId, cancellationToken);
        var currency = await db.PropertyCurrencyAsync(propertyId, cancellationToken);
        var q = db.TaxDefinitions.AsNoTracking();
        if (request.IsActive is { } active) q = q.Where(t => t.IsActive == active);
        if (request.OnDate is { } on) q = q.Where(t => t.EffectiveFrom <= on && (t.EffectiveTo == null || t.EffectiveTo >= on));
        if (request.Term is { } term)
        {
            var s = term.ToLower();
            q = q.Where(t => t.Code.ToLower().Contains(s) || t.Name.ToLower().Contains(s));
        }

        var page = await GetTaxesQuery.Sorts.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        return new PagedResponse<TaxItem>(page.Items.Select(t => TaxMapping.ToItem(t, currency, today)).ToList(),
            page.TotalCount, page.Page, page.PageSize, page.TotalPages);
    }
}

public sealed record GetTaxQuery(Guid Id) : IRequest<TaxItem>, IRequirePermission
{
    public string RequiredPermission => Permissions.Taxes.Read;
}

internal sealed class GetTaxQueryHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDate) : IRequestHandler<GetTaxQuery, TaxItem>
{
    public async Task<TaxItem> Handle(GetTaxQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var t = await db.TaxDefinitions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
            ?? throw new NotFoundException("Tax", request.Id);
        return TaxMapping.ToItem(t, await db.PropertyCurrencyAsync(propertyId, cancellationToken),
            await businessDate.GetBusinessDateAsync(propertyId, cancellationToken));
    }
}

internal static class TaxMapping
{
    public static TaxItem ToItem(TaxDefinition t, string currency, DateOnly today) => new(
        t.Id, t.Code, t.Name, t.Type.Map<W.TaxType>(), t.Rate, t.Amount?.Amount, t.Amount?.CurrencyCode ?? currency,
        t.EffectiveFrom, t.EffectiveTo, t.AppliesTo.ToList(), t.CalculationOrder, t.CompoundOnPriorTaxes, t.IsInclusive, t.RevenueAccountCode,
        t.ExemptionKind.Map<W.TaxExemptionKind>(), t.ExemptionCountries, t.IsActive, t.IsEffectiveOn(today), t.Version);
}

/// <summary>Create (Id null) or update a tax. A new rate from a later date is a new row with the same code.</summary>
public sealed record SaveTaxCommand(Guid? Id, TaxRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Permissions.Taxes.Manage;
}

internal sealed class SaveTaxCommandValidator : AbstractValidator<SaveTaxCommand>
{
    public SaveTaxCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Code).ValidCode().OverridePropertyName(nameof(TaxRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(TaxRequest.Name));
        RuleFor(x => x.Data.Type).IsInEnum().OverridePropertyName(nameof(TaxRequest.Type));
        RuleFor(x => x.Data.Rate).NotNull().InclusiveBetween(0m, 100m).PrecisionScale(7, 4, true)
            .When(x => x.Data.Type == W.TaxType.Percentage).WithMessage("Enter a rate between 0 and 100%.")
            .OverridePropertyName(nameof(TaxRequest.Rate));
        RuleFor(x => x.Data.Amount).NotNull().GreaterThanOrEqualTo(0m).PrecisionScale(18, 2, true)
            .When(x => x.Data.Type != W.TaxType.Percentage).WithMessage("Enter a non-negative amount with at most 2 decimals.")
            .OverridePropertyName(nameof(TaxRequest.Amount));
        RuleFor(x => x.Data.EffectiveTo).GreaterThanOrEqualTo(x => x.Data.EffectiveFrom).When(x => x.Data.EffectiveTo is not null)
            .WithMessage("The end date cannot be before the start date.").OverridePropertyName(nameof(TaxRequest.EffectiveTo));
        RuleFor(x => x.Data.AppliesTo).NotEmpty().WithMessage("Choose at least one charge category.")
            .OverridePropertyName(nameof(TaxRequest.AppliesTo));
        RuleFor(x => x.Data.CalculationOrder).InclusiveBetween(0, 999).OverridePropertyName(nameof(TaxRequest.CalculationOrder));
        RuleFor(x => x.Data.RevenueAccountCode).MaximumLength(32).OverridePropertyName(nameof(TaxRequest.RevenueAccountCode));
        RuleFor(x => x.Data.ExemptionCountries).NotEmpty().When(x => x.Data.ExemptionKind != W.TaxExemptionKind.None)
            .WithMessage("List at least one country for the exemption rule.").OverridePropertyName(nameof(TaxRequest.ExemptionCountries));
        RuleForEach(x => x.Data.ExemptionCountries).Matches("^[A-Za-z]{2}$").WithMessage("Use two-letter ISO country codes, e.g. MY.")
            .OverridePropertyName(nameof(TaxRequest.ExemptionCountries));

        // One row per code per day: effective ranges of the same code must not overlap.
        RuleFor(x => x).MustAsync(async (x, ct) =>
            {
                var code = x.Data.Code.Trim().ToUpper();
                var to = x.Data.EffectiveTo ?? DateOnly.MaxValue;
                return !await db.TaxDefinitions.AnyAsync(t => t.Code == code && t.IsActive && t.Id != x.Id
                    && t.EffectiveFrom <= to && (t.EffectiveTo == null || t.EffectiveTo >= x.Data.EffectiveFrom), ct);
            })
            .When(x => x.Data.IsActive && !string.IsNullOrWhiteSpace(x.Data.Code))
            .WithMessage("Another active row of this tax covers some of these dates. End it first (set its end date), then add the new rate.")
            .OverridePropertyName(nameof(TaxRequest.EffectiveFrom));
    }
}

internal sealed class SaveTaxCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveTaxCommand, Guid>
{
    public async Task<Guid> Handle(SaveTaxCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        var currency = await db.PropertyCurrencyAsync(propertyId, cancellationToken);
        var amount = d.Type == W.TaxType.Percentage ? null : new Money(d.Amount ?? 0, currency);
        TaxDefinition tax;
        if (request.Id is { } id)
        {
            tax = await db.TaxDefinitions.SingleOrDefaultAsync(t => t.Id == id, cancellationToken) ?? throw new NotFoundException("Tax", id);
            if (tax.Version != d.Version) throw new ConflictException("This tax was changed by someone else. Reload and try again.");
        }
        else
        {
            tax = new TaxDefinition(propertyId, d.Code, d.Name, d.Type.Map<TaxType>(), d.Rate, amount, d.EffectiveFrom, d.EffectiveTo,
                d.AppliesTo.ToFlags(), d.CalculationOrder);
            db.TaxDefinitions.Add(tax);
        }

        tax.Update(d.Code, d.Name, d.Type.Map<TaxType>(), d.Rate, amount, d.EffectiveFrom, d.EffectiveTo, d.AppliesTo.ToFlags(),
            d.CalculationOrder, d.CompoundOnPriorTaxes, d.IsInclusive, d.RevenueAccountCode);
        tax.SetExemption(d.ExemptionKind.Map<TaxExemptionKind>(), d.ExemptionCountries);
        tax.SetActive(d.IsActive);
        await db.SaveChangesAsync(cancellationToken);
        return tax.Id;
    }
}
