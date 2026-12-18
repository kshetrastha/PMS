using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Behaviors;
using Pms.Application.Common.Exceptions;
using Pms.Application.Common.Interfaces;
using Pms.Application.Features.Properties;
using Pms.Contracts.Rates;
using Pms.Contracts.Security;
using Pms.Domain.Common;
using Pms.Domain.Rates;
using Pms.Domain.Rates.Pricing;

namespace Pms.Application.Features.Rates;

// Rate calendar (room type × date), date-specific overrides (8(c)) and restrictions (8(c)(3)).

internal static class CalendarRules
{
    public const int MaxCalendarDays = 62;
    public const int MaxBulkDays = 366;

    public static IEnumerable<DateOnly> Dates(DateOnly from, DateOnly to, IReadOnlyCollection<DayOfWeek> days)
    {
        for (var d = from; d <= to; d = d.AddDays(1))
            if (days.OnDay(d)) yield return d;
    }
}

public sealed record GetRateCalendarQuery(Guid RatePlanId, DateOnly From, int Days) : IRequest<RateCalendarResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Read;
}

internal sealed class GetRateCalendarQueryValidator : AbstractValidator<GetRateCalendarQuery>
{
    public GetRateCalendarQueryValidator()
    {
        RuleFor(x => x.RatePlanId).NotEmpty();
        RuleFor(x => x.Days).InclusiveBetween(1, CalendarRules.MaxCalendarDays);
    }
}

internal sealed class GetRateCalendarQueryHandler(PricingDataLoader loader, ICurrentUser currentUser) : IRequestHandler<GetRateCalendarQuery, RateCalendarResponse>
{
    public async Task<RateCalendarResponse> Handle(GetRateCalendarQuery request, CancellationToken cancellationToken)
    {
        var propertyId = currentUser.RequireProperty();
        var to = request.From.AddDays(request.Days - 1);
        var ctx = await loader.LoadAsync(propertyId, request.RatePlanId, null, request.From, to.AddDays(1), withTaxes: false, cancellationToken);
        var dates = Enumerable.Range(0, request.Days).Select(request.From.AddDays).ToList();

        var rows = ctx.RoomTypes.Select(type =>
        {
            var data = ctx.For(type);
            var adults = Math.Min(type.BaseOccupancy, type.MaxAdults);
            var cells = dates.Select(date =>
            {
                // One-night quote at base occupancy: the calendar shows the plan price before taxes.
                var night = RateCalculator.Quote(data, new QuoteInput(date, date.AddDays(1), adults, type.BaseOccupancy - adults)).Nights[0];
                var r = ctx.Restrictions.Where(x => x.Date == date && x.AppliesTo(ctx.Plan.Id, type.Id)).ToList();
                return new RateCalendarCell(date, night.Price, night.OverridePrice is not null, night.OverrideReason, night.SeasonName, night.FloorApplied,
                    night.Adjustments.Count > 0, r.Max(x => x.MinStay), r.Min(x => x.MaxStay), r.Any(x => x.ClosedToArrival), r.Any(x => x.ClosedToDeparture),
                    r.Any(x => x.StopSell));
            }).ToList();
            return new RateCalendarRow(type.Id, type.Code, type.Name, type.MinimumRate.Amount, cells);
        }).ToList();

        return new RateCalendarResponse(ctx.Plan.Id, ctx.Plan.Code, ctx.Plan.CurrencyCode, ctx.Plan.IsDerived, request.From, dates, rows);
    }
}

// ---------- Overrides ----------

public sealed record SetRateOverridesCommand(SetRateOverridesRequest Data) : IRequest<BulkChangeResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Update;
}

internal sealed class SetRateOverridesCommandValidator : AbstractValidator<SetRateOverridesCommand>
{
    public SetRateOverridesCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.RatePlanId).MustAsync(async (id, ct) => await db.RatePlans.AnyAsync(p => p.Id == id && p.IsActive, ct))
            .WithMessage("Unknown or inactive rate plan.").OverridePropertyName(nameof(SetRateOverridesRequest.RatePlanId));
        RuleFor(x => x.Data.RoomTypeIds).NotEmpty().WithMessage("Choose at least one room type.")
            .MustAsync(async (x, ids, ct) =>
            {
                var linked = await db.RatePlanRoomTypes.Where(l => l.RatePlanId == x.Data.RatePlanId).Select(l => l.RoomTypeId).ToListAsync(ct);
                return ids.All(linked.Contains);
            })
            .WithMessage("Each room type must be sold under the rate plan.").OverridePropertyName(nameof(SetRateOverridesRequest.RoomTypeIds));
        RuleFor(x => x.Data.To).GreaterThanOrEqualTo(x => x.Data.From).WithMessage("The end date cannot be before the start date.")
            .Must((x, to) => to.DayNumber - x.Data.From.DayNumber < CalendarRules.MaxBulkDays)
            .WithMessage($"At most {CalendarRules.MaxBulkDays} days at a time.").OverridePropertyName(nameof(SetRateOverridesRequest.To));
        RuleFor(x => x.Data.Price).GreaterThanOrEqualTo(0).PrecisionScale(18, 2, true).When(x => x.Data.Price is not null)
            .OverridePropertyName(nameof(SetRateOverridesRequest.Price));
        RuleFor(x => x.Data.Reason).NotEmpty().WithMessage("A reason is required.").MaximumLength(RateOverride.MaxReasonLength)
            .OverridePropertyName(nameof(SetRateOverridesRequest.Reason));
    }
}

internal sealed class SetRateOverridesCommandHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDate)
    : IRequestHandler<SetRateOverridesCommand, BulkChangeResponse>
{
    public async Task<BulkChangeResponse> Handle(SetRateOverridesCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        if (d.From < await businessDate.GetBusinessDateAsync(propertyId, cancellationToken))
            throw PropertyRules.Invalid(nameof(SetRateOverridesRequest.From), "Past dates cannot be changed.");

        var currency = await db.PropertyCurrencyAsync(propertyId, cancellationToken);
        var types = await db.RoomTypes.Where(t => d.RoomTypeIds.Contains(t.Id)).ToListAsync(cancellationToken);
        if (d.Price is { } price && types.FirstOrDefault(t => price < t.MinimumRate.Amount) is { } low)
            throw PropertyRules.Invalid(nameof(SetRateOverridesRequest.Price),
                $"{price:0.00} is below the minimum rate of {low.Code} ({low.MinimumRate.Amount:0.00}).");

        var dates = CalendarRules.Dates(d.From, d.To, d.Days).ToList();
        var existing = await db.RateOverrides
            .Where(o => o.RatePlanId == d.RatePlanId && d.RoomTypeIds.Contains(o.RoomTypeId) && o.Date >= d.From && o.Date <= d.To)
            .ToListAsync(cancellationToken);
        var changed = 0;
        foreach (var typeId in d.RoomTypeIds.Distinct())
        foreach (var date in dates)
        {
            var row = existing.FirstOrDefault(o => o.RoomTypeId == typeId && o.Date == date);
            if (d.Price is { } p)
            {
                if (row is null) db.RateOverrides.Add(new RateOverride(propertyId, d.RatePlanId, typeId, date, new Money(p, currency), d.Reason));
                else row.Set(new Money(p, currency), d.Reason);
                changed++;
            }
            else if (row is { IsActive: true })
            {
                row.Clear(d.Reason);
                changed++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return new BulkChangeResponse(changed);
    }
}

// ---------- Restrictions ----------

public sealed record SetRestrictionsCommand(SetRestrictionsRequest Data) : IRequest<BulkChangeResponse>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Update;
}

internal sealed class SetRestrictionsCommandValidator : AbstractValidator<SetRestrictionsCommand>
{
    public SetRestrictionsCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.RatePlanId).MustAsync(async (id, ct) => await db.RatePlans.AnyAsync(p => p.Id == id, ct))
            .When(x => x.Data.RatePlanId is not null).WithMessage("Unknown rate plan.").OverridePropertyName(nameof(SetRestrictionsRequest.RatePlanId));
        RuleFor(x => x.Data.RoomTypeIds).MustAsync(async (ids, ct) =>
            {
                var list = ids.Distinct().ToList();
                return await db.RoomTypes.CountAsync(t => list.Contains(t.Id), ct) == list.Count;
            })
            .WithMessage("Unknown room type.").OverridePropertyName(nameof(SetRestrictionsRequest.RoomTypeIds));
        RuleFor(x => x.Data.To).GreaterThanOrEqualTo(x => x.Data.From).WithMessage("The end date cannot be before the start date.")
            .Must((x, to) => to.DayNumber - x.Data.From.DayNumber < CalendarRules.MaxBulkDays)
            .WithMessage($"At most {CalendarRules.MaxBulkDays} days at a time.").OverridePropertyName(nameof(SetRestrictionsRequest.To));
        RuleFor(x => x.Data.MinStay).InclusiveBetween(1, RateRestriction.MaxStayLimit).When(x => x.Data.MinStay is not null)
            .OverridePropertyName(nameof(SetRestrictionsRequest.MinStay));
        RuleFor(x => x.Data.MaxStay).InclusiveBetween(1, RateRestriction.MaxStayLimit).When(x => x.Data.MaxStay is not null)
            .GreaterThanOrEqualTo(x => x.Data.MinStay).When(x => x.Data.MinStay is not null && x.Data.MaxStay is not null)
            .WithMessage("Max stay cannot be less than min stay.").OverridePropertyName(nameof(SetRestrictionsRequest.MaxStay));
    }
}

internal sealed class SetRestrictionsCommandHandler(IPmsDbContext db, ICurrentUser currentUser, IBusinessDateProvider businessDate)
    : IRequestHandler<SetRestrictionsCommand, BulkChangeResponse>
{
    public async Task<BulkChangeResponse> Handle(SetRestrictionsCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        var propertyId = currentUser.RequireProperty();
        if (d.From < await businessDate.GetBusinessDateAsync(propertyId, cancellationToken))
            throw PropertyRules.Invalid(nameof(SetRestrictionsRequest.From), "Past dates cannot be changed.");

        List<Guid?> typeIds = d.RoomTypeIds.Count == 0 ? [null] : d.RoomTypeIds.Distinct().Select(id => (Guid?)id).ToList();
        var dates = CalendarRules.Dates(d.From, d.To, d.Days).ToList();
        var existing = await db.RateRestrictions
            .Where(r => r.RatePlanId == d.RatePlanId && r.Date >= d.From && r.Date <= d.To).ToListAsync(cancellationToken);
        var empty = d.MinStay is null && d.MaxStay is null && !d.ClosedToArrival && !d.ClosedToDeparture && !d.StopSell;
        var changed = 0;
        foreach (var typeId in typeIds)
        foreach (var date in dates)
        {
            var row = existing.FirstOrDefault(r => r.RoomTypeId == typeId && r.Date == date);
            if (row is null)
            {
                if (empty) continue;
                row = new RateRestriction(propertyId, d.RatePlanId, typeId, date);
                db.RateRestrictions.Add(row);
            }
            row.Set(d.MinStay, d.MaxStay, d.ClosedToArrival, d.ClosedToDeparture, d.StopSell);
            changed++;
        }

        await db.SaveChangesAsync(cancellationToken);
        return new BulkChangeResponse(changed);
    }
}
