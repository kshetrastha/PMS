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

// Deposit and cancellation policies (doc 2(f), 8(c)(5)) and distribution channels (2(e)(3)).

internal static class PolicySearch
{
    public static IQueryable<T> Filter<T>(IQueryable<T> q, bool? isActive, string? term) where T : class
    {
        if (isActive is { } a) q = q.Where(x => EF.Property<bool>(x, "IsActive") == a);
        if (term is not null)
        {
            var t = term.ToLower();
            q = q.Where(x => EF.Property<string>(x, "Code").ToLower().Contains(t) || EF.Property<string>(x, "Name").ToLower().Contains(t));
        }
        return q;
    }
}

// ---------- Deposit policies ----------

public sealed record GetDepositPoliciesQuery : PagedQuery, IRequest<PagedResponse<DepositPolicyItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Rates.Read;

    public static readonly SortMap<DepositPolicy> Sorts = new("code",
        SortMap<DepositPolicy>.Key("code", p => p.Code),
        SortMap<DepositPolicy>.Key("name", p => p.Name));
}

internal sealed class GetDepositPoliciesQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetDepositPoliciesQuery, PagedResponse<DepositPolicyItem>>
{
    public async Task<PagedResponse<DepositPolicyItem>> Handle(GetDepositPoliciesQuery request, CancellationToken cancellationToken)
    {
        var currency = await db.PropertyCurrencyAsync(currentUser.RequireProperty(), cancellationToken);
        var q = PolicySearch.Filter(db.DepositPolicies.AsNoTracking(), request.IsActive, request.Term);
        var page = await GetDepositPoliciesQuery.Sorts.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        return new PagedResponse<DepositPolicyItem>(page.Items.Select(p => PolicyMapping.ToItem(p, currency)).ToList(),
            page.TotalCount, page.Page, page.PageSize, page.TotalPages);
    }
}

public sealed record GetDepositPolicyQuery(Guid Id) : IRequest<DepositPolicyItem>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Read;
}

internal sealed class GetDepositPolicyQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetDepositPolicyQuery, DepositPolicyItem>
{
    public async Task<DepositPolicyItem> Handle(GetDepositPolicyQuery request, CancellationToken cancellationToken)
    {
        var currency = await db.PropertyCurrencyAsync(currentUser.RequireProperty(), cancellationToken);
        var p = await db.DepositPolicies.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
            ?? throw new NotFoundException("Deposit policy", request.Id);
        return PolicyMapping.ToItem(p, currency);
    }
}

public sealed record SaveDepositPolicyCommand(Guid? Id, DepositPolicyRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Id is null ? Permissions.Rates.Create : Data.IsActive ? Permissions.Rates.Update : Permissions.Rates.Delete;
}

internal sealed class SaveDepositPolicyCommandValidator : AbstractValidator<SaveDepositPolicyCommand>
{
    public SaveDepositPolicyCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Code).ValidCode()
            .MustAsync(async (x, code, ct) => !await db.DepositPolicies.AnyAsync(p => p.Code == code.Trim().ToUpper() && p.Id != x.Id, ct))
            .WithMessage("Another deposit policy already uses this code.").OverridePropertyName(nameof(DepositPolicyRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(DepositPolicyRequest.Name));
        RuleFor(x => x.Data.Description).MaximumLength(1000).OverridePropertyName(nameof(DepositPolicyRequest.Description));
        RuleFor(x => x.Data.Value).GreaterThan(0).PrecisionScale(18, 2, true).When(x => x.Data.Type == W.DepositType.FixedAmount)
            .WithMessage("Enter the deposit amount.").OverridePropertyName(nameof(DepositPolicyRequest.Value));
        RuleFor(x => x.Data.Value).GreaterThan(0).LessThanOrEqualTo(100).When(x => x.Data.Type == W.DepositType.PercentOfStay)
            .WithMessage("Enter a percentage between 0 and 100.").OverridePropertyName(nameof(DepositPolicyRequest.Value));
        RuleFor(x => x.Data.Nights).InclusiveBetween(1, 30).When(x => x.Data.Type == W.DepositType.FirstNights)
            .OverridePropertyName(nameof(DepositPolicyRequest.Nights));
        RuleFor(x => x.Data.DueDaysBeforeArrival).InclusiveBetween(1, 365).When(x => x.Data.Due == W.DepositDue.DaysBeforeArrival)
            .OverridePropertyName(nameof(DepositPolicyRequest.DueDaysBeforeArrival));
    }
}

internal sealed class SaveDepositPolicyCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveDepositPolicyCommand, Guid>
{
    public async Task<Guid> Handle(SaveDepositPolicyCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        DepositPolicy policy;
        if (request.Id is { } id)
        {
            policy = await db.DepositPolicies.SingleOrDefaultAsync(p => p.Id == id, cancellationToken) ?? throw new NotFoundException("Deposit policy", id);
            if (policy.Version != d.Version) throw new ConflictException("This policy was changed by someone else. Reload and try again.");
            if (!d.IsActive && policy.IsActive && await db.RatePlans.AnyAsync(p => p.DepositPolicyId == id && p.IsActive, cancellationToken))
                throw new ConflictException("Active rate plans still use this deposit policy.");
        }
        else
        {
            policy = new DepositPolicy(currentUser.RequireProperty(), d.Code, d.Name);
            db.DepositPolicies.Add(policy);
        }
        policy.SetIdentity(d.Code, d.Name, d.Description);
        policy.SetRule(d.Type.Map<DepositType>(), d.Value, d.Nights, d.Due.Map<DepositDue>(), d.DueDaysBeforeArrival);
        policy.SetActive(d.IsActive);
        await db.SaveChangesAsync(cancellationToken);
        return policy.Id;
    }
}

// ---------- Cancellation policies ----------

public sealed record GetCancellationPoliciesQuery : PagedQuery, IRequest<PagedResponse<CancellationPolicyItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Rates.Read;

    public static readonly SortMap<CancellationPolicy> Sorts = new("code",
        SortMap<CancellationPolicy>.Key("code", p => p.Code),
        SortMap<CancellationPolicy>.Key("name", p => p.Name),
        SortMap<CancellationPolicy>.Key("hours", p => p.FreeCancellationHours));
}

internal sealed class GetCancellationPoliciesQueryHandler(IPmsDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetCancellationPoliciesQuery, PagedResponse<CancellationPolicyItem>>
{
    public async Task<PagedResponse<CancellationPolicyItem>> Handle(GetCancellationPoliciesQuery request, CancellationToken cancellationToken)
    {
        var currency = await db.PropertyCurrencyAsync(currentUser.RequireProperty(), cancellationToken);
        var q = PolicySearch.Filter(db.CancellationPolicies.AsNoTracking(), request.IsActive, request.Term);
        var page = await GetCancellationPoliciesQuery.Sorts.Apply(q, request).ToPagedResultAsync(request, cancellationToken);
        return new PagedResponse<CancellationPolicyItem>(page.Items.Select(p => PolicyMapping.ToItem(p, currency)).ToList(),
            page.TotalCount, page.Page, page.PageSize, page.TotalPages);
    }
}

public sealed record GetCancellationPolicyQuery(Guid Id) : IRequest<CancellationPolicyItem>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Read;
}

internal sealed class GetCancellationPolicyQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetCancellationPolicyQuery, CancellationPolicyItem>
{
    public async Task<CancellationPolicyItem> Handle(GetCancellationPolicyQuery request, CancellationToken cancellationToken)
    {
        var currency = await db.PropertyCurrencyAsync(currentUser.RequireProperty(), cancellationToken);
        var p = await db.CancellationPolicies.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
            ?? throw new NotFoundException("Cancellation policy", request.Id);
        return PolicyMapping.ToItem(p, currency);
    }
}

public sealed record SaveCancellationPolicyCommand(Guid? Id, CancellationPolicyRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Id is null ? Permissions.Rates.Create : Data.IsActive ? Permissions.Rates.Update : Permissions.Rates.Delete;
}

internal sealed class SaveCancellationPolicyCommandValidator : AbstractValidator<SaveCancellationPolicyCommand>
{
    public SaveCancellationPolicyCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Code).ValidCode()
            .MustAsync(async (x, code, ct) => !await db.CancellationPolicies.AnyAsync(p => p.Code == code.Trim().ToUpper() && p.Id != x.Id, ct))
            .WithMessage("Another cancellation policy already uses this code.").OverridePropertyName(nameof(CancellationPolicyRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(CancellationPolicyRequest.Name));
        RuleFor(x => x.Data.Description).MaximumLength(1000).OverridePropertyName(nameof(CancellationPolicyRequest.Description));
        RuleFor(x => x.Data.FreeCancellationHours).InclusiveBetween(0, 8760).OverridePropertyName(nameof(CancellationPolicyRequest.FreeCancellationHours));
        RuleFor(x => x.Data.PenaltyValue).Must((x, v) => Valid(x.Data.PenaltyType, v)).WithMessage("Enter a value for this penalty type.")
            .OverridePropertyName(nameof(CancellationPolicyRequest.PenaltyValue));
        RuleFor(x => x.Data.NoShowPenaltyValue).Must((x, v) => Valid(x.Data.NoShowPenaltyType, v)).WithMessage("Enter a value for this penalty type.")
            .OverridePropertyName(nameof(CancellationPolicyRequest.NoShowPenaltyValue));
    }

    private static bool Valid(W.PenaltyType type, decimal value) => type switch
    {
        W.PenaltyType.PercentOfStay => value is > 0 and <= 100,
        W.PenaltyType.FixedAmount => value > 0 && decimal.Round(value, 2) == value,
        _ => true,
    };
}

internal sealed class SaveCancellationPolicyCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveCancellationPolicyCommand, Guid>
{
    public async Task<Guid> Handle(SaveCancellationPolicyCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        CancellationPolicy policy;
        if (request.Id is { } id)
        {
            policy = await db.CancellationPolicies.SingleOrDefaultAsync(p => p.Id == id, cancellationToken) ?? throw new NotFoundException("Cancellation policy", id);
            if (policy.Version != d.Version) throw new ConflictException("This policy was changed by someone else. Reload and try again.");
            if (!d.IsActive && policy.IsActive && await db.RatePlans.AnyAsync(p => p.CancellationPolicyId == id && p.IsActive, cancellationToken))
                throw new ConflictException("Active rate plans still use this cancellation policy.");
        }
        else
        {
            policy = new CancellationPolicy(currentUser.RequireProperty(), d.Code, d.Name);
            db.CancellationPolicies.Add(policy);
        }
        policy.SetIdentity(d.Code, d.Name, d.Description);
        policy.SetRule(d.FreeCancellationHours, d.PenaltyType.Map<PenaltyType>(), d.PenaltyValue, d.NoShowPenaltyType.Map<PenaltyType>(), d.NoShowPenaltyValue);
        policy.SetActive(d.IsActive);
        await db.SaveChangesAsync(cancellationToken);
        return policy.Id;
    }
}

internal static class PolicyMapping
{
    public static DepositPolicyItem ToItem(DepositPolicy p, string currency) => new(
        p.Id, p.Code, p.Name, p.Description, p.Type.Map<W.DepositType>(), p.Value, p.Nights, p.Due.Map<W.DepositDue>(), p.DueDaysBeforeArrival,
        RateMapping.DepositSummary(p.Type, p.Value, p.Nights, p.Due, p.DueDaysBeforeArrival, currency), p.IsActive, p.Version);

    public static CancellationPolicyItem ToItem(CancellationPolicy p, string currency) => new(
        p.Id, p.Code, p.Name, p.Description, p.FreeCancellationHours, p.PenaltyType.Map<W.PenaltyType>(), p.PenaltyValue,
        p.NoShowPenaltyType.Map<W.PenaltyType>(), p.NoShowPenaltyValue,
        RateMapping.CancellationSummary(p.FreeCancellationHours, p.PenaltyType, p.PenaltyValue, p.NoShowPenaltyType, p.NoShowPenaltyValue, currency),
        p.IsActive, p.Version);
}

// ---------- Channels ----------

public sealed record GetChannelsQuery : PagedQuery, IRequest<PagedResponse<ChannelItem>>, IRequirePermission
{
    public bool? IsActive { get; init; }
    public string RequiredPermission => Permissions.Rates.Read;

    public static readonly SortMap<Channel> Sorts = new("code",
        SortMap<Channel>.Key("code", c => c.Code),
        SortMap<Channel>.Key("name", c => c.Name));
}

internal sealed record ChannelRow(Guid Id, string Code, string Name, ChannelType Type, int RatePlanCount, bool IsActive, uint Version, bool FreeSell)
{
    public ChannelItem ToItem() => new(Id, Code, Name, Type.Map<W.ChannelType>(), RatePlanCount, IsActive, Version, FreeSell);
}

internal sealed class GetChannelsQueryHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<GetChannelsQuery, PagedResponse<ChannelItem>>
{
    public async Task<PagedResponse<ChannelItem>> Handle(GetChannelsQuery request, CancellationToken cancellationToken)
    {
        currentUser.RequireProperty();
        var q = PolicySearch.Filter(db.Channels.AsNoTracking(), request.IsActive, request.Term);
        // Type is stored as text: project the domain enum and map to the wire enum in memory (an int cast would be sent to SQL).
        var page = await GetChannelsQuery.Sorts.Apply(q, request)
            .Select(c => new ChannelRow(c.Id, c.Code, c.Name, c.Type, db.RatePlans.Count(p => p.ChannelId == c.Id), c.IsActive, c.Version, c.FreeSell))
            .ToPagedResultAsync(request, cancellationToken);
        return new PagedResponse<ChannelItem>(page.Items.Select(r => r.ToItem()).ToList(), page.TotalCount, page.Page, page.PageSize, page.TotalPages);
    }
}

public sealed record GetChannelQuery(Guid Id) : IRequest<ChannelItem>, IRequirePermission
{
    public string RequiredPermission => Permissions.Rates.Read;
}

internal sealed class GetChannelQueryHandler(IPmsDbContext db) : IRequestHandler<GetChannelQuery, ChannelItem>
{
    public async Task<ChannelItem> Handle(GetChannelQuery request, CancellationToken cancellationToken) =>
        (await db.Channels.AsNoTracking().Where(c => c.Id == request.Id)
            .Select(c => new ChannelRow(c.Id, c.Code, c.Name, c.Type, db.RatePlans.Count(p => p.ChannelId == c.Id), c.IsActive, c.Version, c.FreeSell))
            .SingleOrDefaultAsync(cancellationToken))?.ToItem() ?? throw new NotFoundException("Channel", request.Id);
}

public sealed record SaveChannelCommand(Guid? Id, ChannelRequest Data) : IRequest<Guid>, IRequirePermission
{
    public string RequiredPermission => Id is null ? Permissions.Rates.Create : Data.IsActive ? Permissions.Rates.Update : Permissions.Rates.Delete;
}

internal sealed class SaveChannelCommandValidator : AbstractValidator<SaveChannelCommand>
{
    public SaveChannelCommandValidator(IPmsDbContext db)
    {
        RuleFor(x => x.Data.Code).ValidCode()
            .MustAsync(async (x, code, ct) => !await db.Channels.AnyAsync(c => c.Code == code.Trim().ToUpper() && c.Id != x.Id, ct))
            .WithMessage("Another channel already uses this code.").OverridePropertyName(nameof(ChannelRequest.Code));
        RuleFor(x => x.Data.Name).NotEmpty().MaximumLength(128).OverridePropertyName(nameof(ChannelRequest.Name));
        RuleFor(x => x.Data.Type).IsInEnum().OverridePropertyName(nameof(ChannelRequest.Type));
    }
}

internal sealed class SaveChannelCommandHandler(IPmsDbContext db, ICurrentUser currentUser) : IRequestHandler<SaveChannelCommand, Guid>
{
    public async Task<Guid> Handle(SaveChannelCommand request, CancellationToken cancellationToken)
    {
        var d = request.Data;
        Channel channel;
        if (request.Id is { } id)
        {
            channel = await db.Channels.SingleOrDefaultAsync(c => c.Id == id, cancellationToken) ?? throw new NotFoundException("Channel", id);
            if (channel.Version != d.Version) throw new ConflictException("This channel was changed by someone else. Reload and try again.");
            channel.Update(d.Code, d.Name, (ChannelType)(int)d.Type);
        }
        else
        {
            channel = new Channel(currentUser.RequireProperty(), d.Code, d.Name, (ChannelType)(int)d.Type);
            db.Channels.Add(channel);
        }
        channel.SetActive(d.IsActive);
        channel.SetFreeSell(d.FreeSell);
        await db.SaveChangesAsync(cancellationToken);
        return channel.Id;
    }
}
