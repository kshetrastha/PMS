using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Rates;
using Pms.Contracts.Common;
using Pms.Contracts.Rates;
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

// Rates (doc 2(e), 2(f), 8(c)) and tax configuration (doc 4(b)). Every endpoint works on the property selected with X-Property-Id.
// Retiring (isActive = false) also needs rates.delete; the command checks it.

[ApiController]
[Route("api/v1/taxes")]
public sealed class TaxesController(ISender sender) : ControllerBase
{
    /// <summary>Paged taxes and charges. sortBy: order (default), code, effectiveFrom. Filters: search, isActive, onDate.</summary>
    [HttpGet]
    [HasPermission(Permissions.Taxes.Read)]
    public Task<PagedResponse<TaxItem>> List([FromQuery] TaxListQuery q, CancellationToken ct) =>
        sender.Send(new GetTaxesQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive, OnDate = q.OnDate,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Taxes.Read)]
    public Task<TaxItem> Get(Guid id, CancellationToken ct) => sender.Send(new GetTaxQuery(id), ct);

    /// <summary>Add a tax, or a new rate of an existing tax from a later date (same code, non-overlapping dates).</summary>
    [HttpPost]
    [HasPermission(Permissions.Taxes.Manage)]
    [ProducesResponseType<TaxItem>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] TaxRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveTaxCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetTaxQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Taxes.Manage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Update(Guid id, [FromBody] TaxRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveTaxCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/rate-plans")]
public sealed class RatePlansController(ISender sender) : ControllerBase
{
    /// <summary>Paged rate plans. sortBy: sortOrder (default), code, name, type. Filters: search, isActive, type, roomTypeId.</summary>
    [HttpGet]
    [HasPermission(Permissions.Rates.Read)]
    public Task<PagedResponse<RatePlanListItem>> List([FromQuery] RatePlanListQuery q, CancellationToken ct) =>
        sender.Send(new GetRatePlansQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive,
            Type = q.Type, RoomTypeId = q.RoomTypeId,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Rates.Read)]
    public Task<RatePlanDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetRatePlanQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Rates.Create)]
    [ProducesResponseType<RatePlanDetail>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateRatePlanRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new CreateRatePlanCommand(r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetRatePlanQuery(id), ct));
    }

    /// <summary>Update. Setting isActive = false retires the plan and needs rates.delete.</summary>
    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Rates.Update)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateRatePlanRequest r, CancellationToken ct)
    {
        await sender.Send(new UpdateRatePlanCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/seasons")]
public sealed class SeasonsController(ISender sender) : ControllerBase
{
    /// <summary>Paged seasons. sortBy: priority (default), name.</summary>
    [HttpGet]
    [HasPermission(Permissions.Rates.Read)]
    public Task<PagedResponse<SeasonItem>> List([FromQuery] RatesListQuery q, CancellationToken ct) =>
        sender.Send(new GetSeasonsQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Rates.Read)]
    public Task<SeasonDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetSeasonQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Rates.Create)]
    [ProducesResponseType<SeasonDetail>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] SeasonRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveSeasonCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetSeasonQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Rates.Update)]
    public async Task<IActionResult> Update(Guid id, [FromBody] SeasonRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveSeasonCommand(id, r), ct);
        return NoContent();
    }

    /// <summary>Replace the season's prices (rate plan × room type).</summary>
    [HttpPut("{id:guid}/prices")]
    [HasPermission(Permissions.Rates.Update)]
    public async Task<IActionResult> SetPrices(Guid id, [FromBody] SeasonPricesRequest r, CancellationToken ct)
    {
        await sender.Send(new SetSeasonPricesCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/dynamic-rules")]
public sealed class DynamicRulesController(ISender sender) : ControllerBase
{
    /// <summary>Paged dynamic pricing rules. sortBy: kind (default), priority, name.</summary>
    [HttpGet]
    [HasPermission(Permissions.Rates.Read)]
    public Task<PagedResponse<DynamicRuleItem>> List([FromQuery] RatesListQuery q, [FromQuery] DynamicRuleKind? kind, CancellationToken ct) =>
        sender.Send(new GetDynamicRulesQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive, Kind = kind,
        }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Rates.Read)]
    public Task<DynamicRuleItem> Get(Guid id, CancellationToken ct) => sender.Send(new GetDynamicRuleQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Rates.Create)]
    [ProducesResponseType<DynamicRuleItem>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] DynamicRuleRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveDynamicRuleCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetDynamicRuleQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Rates.Update)]
    public async Task<IActionResult> Update(Guid id, [FromBody] DynamicRuleRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveDynamicRuleCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/deposit-policies")]
public sealed class DepositPoliciesController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.Rates.Read)]
    public Task<PagedResponse<DepositPolicyItem>> List([FromQuery] RatesListQuery q, CancellationToken ct) =>
        sender.Send(new GetDepositPoliciesQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Rates.Read)]
    public Task<DepositPolicyItem> Get(Guid id, CancellationToken ct) => sender.Send(new GetDepositPolicyQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Rates.Create)]
    [ProducesResponseType<DepositPolicyItem>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] DepositPolicyRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveDepositPolicyCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetDepositPolicyQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Rates.Update)]
    public async Task<IActionResult> Update(Guid id, [FromBody] DepositPolicyRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveDepositPolicyCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/cancellation-policies")]
public sealed class CancellationPoliciesController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.Rates.Read)]
    public Task<PagedResponse<CancellationPolicyItem>> List([FromQuery] RatesListQuery q, CancellationToken ct) =>
        sender.Send(new GetCancellationPoliciesQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Rates.Read)]
    public Task<CancellationPolicyItem> Get(Guid id, CancellationToken ct) => sender.Send(new GetCancellationPolicyQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Rates.Create)]
    [ProducesResponseType<CancellationPolicyItem>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CancellationPolicyRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveCancellationPolicyCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetCancellationPolicyQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Rates.Update)]
    public async Task<IActionResult> Update(Guid id, [FromBody] CancellationPolicyRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveCancellationPolicyCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/channels")]
public sealed class ChannelsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.Rates.Read)]
    public Task<PagedResponse<ChannelItem>> List([FromQuery] RatesListQuery q, CancellationToken ct) =>
        sender.Send(new GetChannelsQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Rates.Read)]
    public Task<ChannelItem> Get(Guid id, CancellationToken ct) => sender.Send(new GetChannelQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Rates.Create)]
    [ProducesResponseType<ChannelItem>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] ChannelRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveChannelCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetChannelQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Rates.Update)]
    public async Task<IActionResult> Update(Guid id, [FromBody] ChannelRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveChannelCommand(id, r), ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/v1/rates")]
public sealed class RatesController(ISender sender) : ControllerBase
{
    /// <summary>
    /// Price a stay: nightly breakdown (base, season, dynamic adjustments, override, floor, package components, taxes), totals,
    /// restriction violations, deposit due and cancellation terms. The single source of truth for prices.
    /// </summary>
    [HttpPost("quote")]
    [HasPermission(Permissions.Rates.Read)]
    public Task<RateQuoteResponse> Quote([FromBody] RateQuoteRequest r, CancellationToken ct) => sender.Send(new GetRateQuoteQuery(r), ct);

    /// <summary>Live package breakdown for unsaved components (package builder).</summary>
    [HttpPost("package-breakdown")]
    [HasPermission(Permissions.Rates.Read)]
    public Task<PackageBreakdownResponse> PackageBreakdown([FromBody] PackageBreakdownRequest r, CancellationToken ct) =>
        sender.Send(new GetPackageBreakdownQuery(r), ct);

    /// <summary>Rate calendar: room types × dates for one plan (1–62 days), with overrides and restrictions.</summary>
    [HttpGet("calendar")]
    [HasPermission(Permissions.Rates.Read)]
    public Task<RateCalendarResponse> Calendar([FromQuery] Guid ratePlanId, [FromQuery] DateOnly from, [FromQuery] int days = 14, CancellationToken ct = default) =>
        sender.Send(new GetRateCalendarQuery(ratePlanId, from, days), ct);

    /// <summary>Set (price) or remove (price null) overrides over a date range. A reason is required; every change is audited.</summary>
    [HttpPost("overrides")]
    [HasPermission(Permissions.Rates.Update)]
    public Task<BulkChangeResponse> SetOverrides([FromBody] SetRateOverridesRequest r, CancellationToken ct) => sender.Send(new SetRateOverridesCommand(r), ct);

    /// <summary>Replace min/max stay, closed to arrival/departure and stop sell over a date range.</summary>
    [HttpPost("restrictions")]
    [HasPermission(Permissions.Rates.Update)]
    public Task<BulkChangeResponse> SetRestrictions([FromBody] SetRestrictionsRequest r, CancellationToken ct) => sender.Send(new SetRestrictionsCommand(r), ct);
}
