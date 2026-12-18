using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Rates;
using Pms.Contracts.Rooms;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Rates.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Rates.Controllers;

// The Rates area: a UI over /api/v1/rate-plans, seasons, dynamic-rules, policies, channels, taxes and rates/*.
// The API enforces rates.* and taxes.*; the Rights below only hide buttons.

internal sealed class RateLookups(RatesApiClient rates, RoomTypesApiClient types)
{
    public async Task<IReadOnlyList<RoomTypeListItem>> RoomTypesAsync(CancellationToken ct) =>
        (await types.ListAsync(new RoomTypeListQuery { PageSize = 100, SortBy = "sortOrder" }, ct)).Value.Items;

    public async Task<IReadOnlyList<RatePlanListItem>> PlansAsync(CancellationToken ct) =>
        (await rates.PlansAsync(new RatePlanListQuery { PageSize = 100 }, ct)).Value.Items;

    public static IReadOnlyList<SelectListItem> Options<T>(IEnumerable<T> items, Func<T, Guid> id, Func<T, string> text, Func<T, bool> active,
        Guid? selected, string? empty = null)
    {
        var list = items.Where(i => active(i) || id(i) == selected)
            .Select(i => new SelectListItem(active(i) ? text(i) : $"{text(i)} (inactive)", id(i).ToString(), id(i) == selected)).ToList();
        if (empty is not null) list.Insert(0, new SelectListItem(empty, "", selected is null));
        return list;
    }

    public static IReadOnlyList<SelectListItem> MultiOptions(IEnumerable<RoomTypeListItem> types, ICollection<Guid> selected) =>
        types.Where(t => t.IsActive || selected.Contains(t.Id))
            .Select(t => new SelectListItem($"{t.Code} · {t.Name}", t.Id.ToString(), selected.Contains(t.Id))).ToList();
}

internal static class Rights
{
    public static async Task<RateRights> RatesAsync(WebSession session) => new(
        await session.HasPermissionAsync(Permissions.Rates.Create), await session.HasPermissionAsync(Permissions.Rates.Update),
        await session.HasPermissionAsync(Permissions.Rates.Delete));
}

[Area("Rates")]
public sealed class HomeController : Controller
{
    [HttpGet]
    public IActionResult Index() => RedirectToAction("Index", "Calendar");
}

// ---------- Rate plans (full-page form with the package builder) ----------

[Area("Rates")]
public sealed class RatePlansController(RatesApiClient rates, RoomTypesApiClient types, WebSession session) : Controller
{
    private RateLookups Lookups => new(rates, types);

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RatePlanListQuery query, CancellationToken ct)
    {
        var page = (await rates.PlansAsync(query, ct)).Value;
        var model = new RatePlansIndexViewModel(
            Paged.Of(page, RatePlanRowViewModel.From, query, new Dictionary<string, object?> { ["isActive"] = query.IsActive, ["type"] = query.Type }),
            query.IsActive, query.Type, await Rights.RatesAsync(session));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct) => View("Form", await WithOptions(new RatePlanFormViewModel(), ct));

    [HttpPost]
    public async Task<IActionResult> Create(RatePlanFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return View("Form", await WithOptions(model, ct));
        var result = await rates.CreatePlanAsync(model.Fill(new CreateRatePlanRequest()), ct);
        if (ModelState.TryAddFormErrors(result)) return View("Form", await WithOptions(model, ct));
        this.Flash($"Rate plan {model.Code.ToUpperInvariant()} created.");
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) =>
        View("Form", await WithOptions(RatePlanFormViewModel.From((await rates.PlanAsync(id, ct)).Value), ct));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, RatePlanFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return View("Form", await WithOptions(model, ct));
        var result = await rates.UpdatePlanAsync(id, model.Fill(new UpdateRatePlanRequest()) with { IsActive = model.IsActive, Version = model.Version }, ct);
        if (ModelState.TryAddFormErrors(result)) return View("Form", await WithOptions(model, ct));
        this.Flash($"Rate plan {model.Code.ToUpperInvariant()} saved.");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Package builder: live breakdown of the unsaved form (AJAX), priced at the first selected room type's base price.</summary>
    [HttpPost]
    public async Task<IActionResult> PackageBreakdown(RatePlanFormViewModel model, CancellationToken ct)
    {
        ModelState.Clear();
        var row = model.RoomTypes.FirstOrDefault(r => r.Selected && r.BasePrice > 0);
        if (row is null)
            return PartialView("_PackageBreakdown", new PackageBreakdownViewModel(null, "", [], "", "", null, [], "Select a room type and enter its price."));

        var result = await rates.PackageBreakdownAsync(new PackageBreakdownRequest
        {
            Price = row.BasePrice, TaxInclusive = model.TaxInclusive, Adults = 2,
            Components = model.Components.Where(c => !string.IsNullOrWhiteSpace(c.Name)).Select(c => c.ToDto()).ToList(),
        }, ct);
        if (!result.IsSuccess)
        {
            var errors = result.Problem?.Errors?.SelectMany(e => e.Value).ToList() ?? [];
            return PartialView("_PackageBreakdown", new PackageBreakdownViewModel(row.Code, "", [], "", "", null, [],
                errors.Count > 0 ? string.Join(" ", errors) : result.Problem?.Title ?? "The breakdown could not be calculated."));
        }

        var b = result.Value;
        var lines = b.Components.Select(c => (c.Name, RateFormat.Label(c.Category) + (c.RevenueAccountCode is null ? "" : $" · {c.RevenueAccountCode}"), RateFormat.Amount(c.Amount)))
            .Concat(b.Taxes.Where(t => t.IncludedInPrice).Select(t => (t.Name, "Tax (included)" + (t.Conditional ? " · if not exempt" : ""), RateFormat.Amount(t.Amount))))
            .ToList();
        var onTop = b.Taxes.Where(t => !t.IncludedInPrice).ToList();
        return PartialView("_PackageBreakdown", new PackageBreakdownViewModel(
            row.Code, RateFormat.Money(b.Price, b.CurrencyCode), lines, RateFormat.Amount(b.RoomRevenue), RateFormat.Money(b.Total, b.CurrencyCode),
            onTop.Count == 0 ? null : string.Join(", ", onTop.Select(t => $"{t.Name} {RateFormat.Amount(t.Amount)}")),
            b.Warnings.Select(w => w.Message).ToList(), null));
    }

    private async Task<RatePlanFormViewModel> WithOptions(RatePlanFormViewModel model, CancellationToken ct)
    {
        var roomTypes = await Lookups.RoomTypesAsync(ct);
        var plans = await Lookups.PlansAsync(ct);
        var deposits = (await rates.DepositPoliciesAsync(new RatesListQuery { PageSize = 100 }, ct)).Value.Items;
        var cancellations = (await rates.CancellationPoliciesAsync(new RatesListQuery { PageSize = 100 }, ct)).Value.Items;
        var channels = (await rates.ChannelsAsync(new RatesListQuery { PageSize = 100 }, ct)).Value.Items;

        var posted = model.RoomTypes.ToDictionary(r => r.RoomTypeId);
        model.RoomTypes = roomTypes.Where(t => t.IsActive || posted.ContainsKey(t.Id)).Select(t =>
        {
            var row = posted.GetValueOrDefault(t.Id) ?? new PlanRoomTypeRow { BasePrice = t.BaseRate };
            row.RoomTypeId = t.Id;
            row.Code = t.Code;
            row.Name = t.Name;
            row.MinimumRate = t.MinimumRate;
            return row;
        }).ToList();
        model.CurrencyCode = roomTypes.FirstOrDefault()?.CurrencyCode ?? model.CurrencyCode;
        model.ParentOptions = RateLookups.Options(plans.Where(p => p.Id != model.Id && p.ParentCode is null && p.Type != RatePlanType.Package),
            p => p.Id, p => $"{p.Code} · {p.Name}", p => p.IsActive, model.ParentRatePlanId, "— Own prices —");
        model.ChannelOptions = RateLookups.Options(channels, c => c.Id, c => c.Name, c => c.IsActive, model.ChannelId, "— None —");
        model.DepositOptions = RateLookups.Options(deposits, p => p.Id, p => $"{p.Name} ({p.Summary})", p => p.IsActive, model.DepositPolicyId, "— No deposit —");
        model.CancellationOptions = RateLookups.Options(cancellations, p => p.Id, p => $"{p.Name} ({p.Summary})", p => p.IsActive, model.CancellationPolicyId, "— None —");
        return model;
    }
}

// ---------- Rate calendar: room type × date, overrides and restrictions ----------

[Area("Rates")]
public sealed class CalendarController(RatesApiClient rates, RoomTypesApiClient types, WebSession session, TimeProvider clock) : Controller
{
    private RateLookups Lookups => new(rates, types);

    [HttpGet]
    public async Task<IActionResult> Index(Guid? ratePlanId, DateOnly? from, int days = 14, CancellationToken ct = default)
    {
        days = Math.Clamp(days, 7, 31);
        var start = from ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var plans = (await Lookups.PlansAsync(ct)).Where(p => p.IsActive).ToList();
        ratePlanId ??= plans.FirstOrDefault()?.Id;
        var options = plans.Select(p => new SelectListItem($"{p.Code} · {p.Name}", p.Id.ToString(), p.Id == ratePlanId)).ToList();
        var canUpdate = await session.HasPermissionAsync(Permissions.Rates.Update);
        if (ratePlanId is not { } planId)
            return View(new RateCalendarViewModel(null, start, days, options, null, "", false, [], [], canUpdate));

        var cal = (await rates.CalendarAsync(planId, start, days, ct)).Value;
        var rows = cal.Rows.Select(r => new CalendarRowViewModel(r.RoomTypeId, r.RoomTypeCode, r.RoomTypeName, RateFormat.Amount(r.MinimumRate),
            r.Cells.Select(c =>
            {
                var badges = new List<string>();
                if (c.MinStay is { } min) badges.Add($"Min {min}");
                if (c.MaxStay is { } max) badges.Add($"Max {max}");
                if (c.ClosedToArrival) badges.Add("CTA");
                if (c.ClosedToDeparture) badges.Add("CTD");
                if (c.StopSell) badges.Add("Stop");
                var title = string.Join(" · ", new[]
                {
                    c.IsOverride ? $"Override: {c.OverrideReason}" : null, c.SeasonName is null ? null : $"Season: {c.SeasonName}",
                    c.HasDynamicAdjustment ? "Dynamic adjustment" : null, c.FloorApplied ? "Raised to the minimum rate" : null,
                }.Where(s => s is not null));
                return new CalendarCellViewModel(c.Date, RateFormat.Amount(c.Price), c.IsOverride, title, c.FloorApplied, c.HasDynamicAdjustment,
                    c.SeasonName, badges, c.StopSell);
            }).ToList())).ToList();
        return View(new RateCalendarViewModel(planId, start, days, options, cal.RatePlanCode, cal.CurrencyCode, cal.IsDerived, cal.Dates, rows, canUpdate));
    }

    [HttpGet]
    public async Task<IActionResult> Override(Guid ratePlanId, Guid? roomTypeId, DateOnly date, CancellationToken ct)
    {
        var model = new OverrideFormViewModel
        {
            RatePlanId = ratePlanId, From = date, To = date, RoomTypeIds = roomTypeId is { } id ? [id] : [],
        };
        if (roomTypeId is not null)
        {
            var cal = (await rates.CalendarAsync(ratePlanId, date, 1, ct)).Value;
            var cell = cal.Rows.FirstOrDefault(r => r.RoomTypeId == roomTypeId)?.Cells.FirstOrDefault();
            if (cell is not null)
            {
                model.CurrentPrice = RateFormat.Money(cell.Price, cal.CurrencyCode);
                model.CurrentReason = cell.OverrideReason;
                model.Price = cell.IsOverride ? cell.Price : null;
            }
        }
        return PartialView("_OverrideForm", await WithOptions(model, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Override(OverrideFormViewModel model, CancellationToken ct)
    {
        if (!model.Remove && model.Price is null) ModelState.AddModelError(nameof(model.Price), "Enter a price, or tick remove.");
        if (!ModelState.IsValid) return this.InvalidModalForm("_OverrideForm", await WithOptions(model, ct));
        var result = await rates.SetOverridesAsync(model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_OverrideForm", await WithOptions(model, ct));
        return this.ModalSaved(model.Remove ? $"{result.Value.Changed} override(s) removed." : $"{result.Value.Changed} override(s) saved.");
    }

    [HttpGet]
    public async Task<IActionResult> Restrictions(Guid ratePlanId, Guid? roomTypeId, DateOnly date, CancellationToken ct)
    {
        var model = new RestrictionsFormViewModel { RatePlanId = ratePlanId, From = date, To = date, RoomTypeIds = roomTypeId is { } id ? [id] : [] };
        if (roomTypeId is not null)
        {
            var cell = (await rates.CalendarAsync(ratePlanId, date, 1, ct)).Value.Rows.FirstOrDefault(r => r.RoomTypeId == roomTypeId)?.Cells.FirstOrDefault();
            if (cell is not null)
            {
                model.MinStay = cell.MinStay; model.MaxStay = cell.MaxStay;
                model.ClosedToArrival = cell.ClosedToArrival; model.ClosedToDeparture = cell.ClosedToDeparture; model.StopSell = cell.StopSell;
            }
        }
        return PartialView("_RestrictionsForm", await WithOptions(model, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Restrictions(RestrictionsFormViewModel model, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_RestrictionsForm", await WithOptions(model, ct));
        var result = await rates.SetRestrictionsAsync(model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_RestrictionsForm", await WithOptions(model, ct));
        return this.ModalSaved($"Restrictions saved for {result.Value.Changed} day(s).");
    }

    private async Task<OverrideFormViewModel> WithOptions(OverrideFormViewModel model, CancellationToken ct)
    {
        var plan = (await rates.PlanAsync(model.RatePlanId, ct)).Value;
        var linked = plan.RoomTypes.Select(r => r.RoomTypeId).ToHashSet();
        model.RatePlanCode = plan.Code;
        model.CurrencyCode = plan.CurrencyCode;
        model.RoomTypeOptions = RateLookups.MultiOptions((await Lookups.RoomTypesAsync(ct)).Where(t => linked.Contains(t.Id)), model.RoomTypeIds);
        return model;
    }

    private async Task<RestrictionsFormViewModel> WithOptions(RestrictionsFormViewModel model, CancellationToken ct)
    {
        if (model.RatePlanId is { } id) model.RatePlanCode = (await rates.PlanAsync(id, ct)).Value.Code;
        model.RoomTypeOptions = RateLookups.MultiOptions(await Lookups.RoomTypesAsync(ct), model.RoomTypeIds);
        return model;
    }
}

// ---------- Seasons ----------

[Area("Rates")]
public sealed class SeasonsController(RatesApiClient rates, RoomTypesApiClient types, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RatesListQuery query, CancellationToken ct)
    {
        var page = (await rates.SeasonsAsync(query, ct)).Value;
        var model = new SeasonsIndexViewModel(Paged.Of(page, SeasonRowViewModel.From, query, new Dictionary<string, object?> { ["isActive"] = query.IsActive }),
            query.IsActive, await Rights.RatesAsync(session));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    [HttpGet]
    public IActionResult Create() => PartialView("_SeasonForm", new SeasonFormViewModel());

    [HttpPost]
    public async Task<IActionResult> Create(SeasonFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_SeasonForm", model);
        var result = await rates.CreateSeasonAsync(model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_SeasonForm", model);
        return this.ModalSaved($"Season {model.Name} created. Now set its prices.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var s = (await rates.SeasonAsync(id, ct)).Value;
        return PartialView("_SeasonForm", new SeasonFormViewModel
        {
            Id = s.Id, Version = s.Version, Name = s.Name, Priority = s.Priority, IsActive = s.IsActive,
            Ranges = s.Ranges.Select(r => new DateRangeRow { From = r.From, To = r.To }).ToList(),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, SeasonFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_SeasonForm", model);
        var result = await rates.UpdateSeasonAsync(id, model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_SeasonForm", model);
        return this.ModalSaved($"Season {model.Name} saved.");
    }

    [HttpGet]
    public async Task<IActionResult> Prices(Guid id, CancellationToken ct)
    {
        var s = (await rates.SeasonAsync(id, ct)).Value;
        var model = new SeasonPricesFormViewModel
        {
            Id = s.Id, Version = s.Version, Name = s.Name,
            Cells = s.Prices.Select(p => new SeasonPriceCell { RatePlanId = p.RatePlanId, RoomTypeId = p.RoomTypeId, Price = p.Price }).ToList(),
        };
        return PartialView("_PricesForm", await WithCells(model, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Prices(Guid id, SeasonPricesFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_PricesForm", await WithCells(model, ct));
        var request = new SeasonPricesRequest(
            model.Cells.Where(c => c.Price is not null).Select(c => new SeasonPriceDto(c.RatePlanId, c.RoomTypeId, c.Price!.Value)).ToList(), model.Version);
        var result = await rates.SetSeasonPricesAsync(id, request, ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_PricesForm", await WithCells(model, ct));
        return this.ModalSaved($"Prices for {model.Name} saved.");
    }

    /// <summary>One cell per (own-price plan × its room type). Derived plans follow their parent and get none.</summary>
    private async Task<SeasonPricesFormViewModel> WithCells(SeasonPricesFormViewModel model, CancellationToken ct)
    {
        var lookups = new RateLookups(rates, types);
        var roomTypes = await lookups.RoomTypesAsync(ct);
        var posted = model.Cells.ToDictionary(c => (c.RatePlanId, c.RoomTypeId));
        var cells = new List<SeasonPriceCell>();
        foreach (var plan in (await lookups.PlansAsync(ct)).Where(p => p.ParentCode is null && (p.IsActive || posted.Keys.Any(k => k.RatePlanId == p.Id))))
        {
            var detail = (await rates.PlanAsync(plan.Id, ct)).Value;
            foreach (var link in detail.RoomTypes)
            {
                var type = roomTypes.FirstOrDefault(t => t.Id == link.RoomTypeId);
                if (type is null) continue;
                cells.Add(new SeasonPriceCell
                {
                    RatePlanId = plan.Id, RoomTypeId = type.Id, PlanCode = plan.Code, RoomTypeCode = type.Code,
                    BasePrice = RateFormat.Amount(link.BasePrice), Price = posted.GetValueOrDefault((plan.Id, type.Id))?.Price,
                });
            }
            model.CurrencyCode = detail.CurrencyCode;
        }
        model.Cells = cells;
        return model;
    }
}

// ---------- Dynamic pricing rules ----------

[Area("Rates")]
public sealed class DynamicRulesController(RatesApiClient rates, RoomTypesApiClient types, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RatesListQuery query, DynamicRuleKind? kind, CancellationToken ct)
    {
        var page = (await rates.RulesAsync(query, kind, ct)).Value;
        var model = new DynamicRulesIndexViewModel(
            Paged.Of(page, DynamicRuleRowViewModel.From, query, new Dictionary<string, object?> { ["isActive"] = query.IsActive, ["kind"] = kind }),
            query.IsActive, kind, await Rights.RatesAsync(session));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct) => PartialView("_RuleForm", await WithOptions(new DynamicRuleFormViewModel(), ct));

    [HttpPost]
    public async Task<IActionResult> Create(DynamicRuleFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_RuleForm", await WithOptions(model, ct));
        var result = await rates.CreateRuleAsync(model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_RuleForm", await WithOptions(model, ct));
        return this.ModalSaved($"Rule {model.Name} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) =>
        PartialView("_RuleForm", await WithOptions(DynamicRuleFormViewModel.From((await rates.RuleAsync(id, ct)).Value), ct));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, DynamicRuleFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_RuleForm", await WithOptions(model, ct));
        var result = await rates.UpdateRuleAsync(id, model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_RuleForm", await WithOptions(model, ct));
        return this.ModalSaved($"Rule {model.Name} saved.");
    }

    private async Task<DynamicRuleFormViewModel> WithOptions(DynamicRuleFormViewModel model, CancellationToken ct)
    {
        var lookups = new RateLookups(rates, types);
        model.PlanOptions = RateLookups.Options(await lookups.PlansAsync(ct), p => p.Id, p => $"{p.Code} · {p.Name}", p => p.IsActive, model.RatePlanId,
            "All plans that use dynamic pricing");
        model.RoomTypeOptions = RateLookups.Options(await lookups.RoomTypesAsync(ct), t => t.Id, t => $"{t.Code} · {t.Name}", t => t.IsActive, model.RoomTypeId,
            "All room types");
        return model;
    }
}

// ---------- Deposit policies, cancellation policies, channels ----------

[Area("Rates")]
public sealed class DepositPoliciesController(RatesApiClient rates, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RatesListQuery query, CancellationToken ct)
    {
        var page = (await rates.DepositPoliciesAsync(query, ct)).Value;
        var rights = await Rights.RatesAsync(session);
        var model = new SimpleIndexViewModel("Deposit policies", "bi-piggy-bank", "deposit-policies-list", "DepositPolicies", "New deposit policy",
            Paged.Of(page, p => new SimpleRowViewModel(p.Id, p.Code, p.Name, [p.Summary], p.IsActive), query,
                new Dictionary<string, object?> { ["isActive"] = query.IsActive }),
            query.IsActive, rights.CanCreate, rights.CanUpdate, ["Deposit"], "Linked to rate plans; the quote shows the amount and its due date.");
        return Request.IsAjax() ? PartialView("_SimpleList", model) : View("SimpleIndex", model);
    }

    [HttpGet] public IActionResult Create() => PartialView("_DepositPolicyForm", new DepositPolicyFormViewModel());

    [HttpPost]
    public async Task<IActionResult> Create(DepositPolicyFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_DepositPolicyForm", model);
        var result = await rates.CreateDepositPolicyAsync(model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_DepositPolicyForm", model);
        return this.ModalSaved($"Deposit policy {model.Name} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) =>
        PartialView("_DepositPolicyForm", DepositPolicyFormViewModel.From((await rates.DepositPolicyAsync(id, ct)).Value));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, DepositPolicyFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_DepositPolicyForm", model);
        var result = await rates.UpdateDepositPolicyAsync(id, model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_DepositPolicyForm", model);
        return this.ModalSaved($"Deposit policy {model.Name} saved.");
    }
}

[Area("Rates")]
public sealed class CancellationPoliciesController(RatesApiClient rates, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RatesListQuery query, CancellationToken ct)
    {
        var page = (await rates.CancellationPoliciesAsync(query, ct)).Value;
        var rights = await Rights.RatesAsync(session);
        var model = new SimpleIndexViewModel("Cancellation policies", "bi-calendar-x", "cancellation-policies-list", "CancellationPolicies",
            "New cancellation policy",
            Paged.Of(page, p => new SimpleRowViewModel(p.Id, p.Code, p.Name, [p.Summary], p.IsActive), query,
                new Dictionary<string, object?> { ["isActive"] = query.IsActive }),
            query.IsActive, rights.CanCreate, rights.CanUpdate, ["Terms"],
            "The free-cancellation window counts back from the check-in time on the arrival date, in property time.");
        return Request.IsAjax() ? PartialView("_SimpleList", model) : View("SimpleIndex", model);
    }

    [HttpGet] public IActionResult Create() => PartialView("_CancellationPolicyForm", new CancellationPolicyFormViewModel());

    [HttpPost]
    public async Task<IActionResult> Create(CancellationPolicyFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_CancellationPolicyForm", model);
        var result = await rates.CreateCancellationPolicyAsync(model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_CancellationPolicyForm", model);
        return this.ModalSaved($"Cancellation policy {model.Name} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) =>
        PartialView("_CancellationPolicyForm", CancellationPolicyFormViewModel.From((await rates.CancellationPolicyAsync(id, ct)).Value));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, CancellationPolicyFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_CancellationPolicyForm", model);
        var result = await rates.UpdateCancellationPolicyAsync(id, model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_CancellationPolicyForm", model);
        return this.ModalSaved($"Cancellation policy {model.Name} saved.");
    }
}

[Area("Rates")]
public sealed class ChannelsController(RatesApiClient rates, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RatesListQuery query, CancellationToken ct)
    {
        var page = (await rates.ChannelsAsync(query, ct)).Value;
        var rights = await Rights.RatesAsync(session);
        var model = new SimpleIndexViewModel("Channels", "bi-broadcast", "channels-list", "Channels", "New channel",
            Paged.Of(page, c => new SimpleRowViewModel(c.Id, c.Code, c.Name, [RateFormat.Label(c.Type), c.RatePlanCount.ToString()], c.IsActive), query,
                new Dictionary<string, object?> { ["isActive"] = query.IsActive }),
            query.IsActive, rights.CanCreate, rights.CanUpdate, ["Type", "Rate plans"], "OTA rate plans name their channel; connectivity comes in a later phase.");
        return Request.IsAjax() ? PartialView("_SimpleList", model) : View("SimpleIndex", model);
    }

    [HttpGet] public IActionResult Create() => PartialView("_ChannelForm", new ChannelFormViewModel());

    [HttpPost]
    public async Task<IActionResult> Create(ChannelFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_ChannelForm", model);
        var result = await rates.CreateChannelAsync(new ChannelRequest(model.Code.Trim(), model.Name.Trim(), model.Type, FreeSell: model.FreeSell), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ChannelForm", model);
        return this.ModalSaved($"Channel {model.Name} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var c = (await rates.ChannelAsync(id, ct)).Value;
        return PartialView("_ChannelForm", new ChannelFormViewModel { Id = c.Id, Version = c.Version, Code = c.Code, Name = c.Name, Type = c.Type, IsActive = c.IsActive, FreeSell = c.FreeSell });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, ChannelFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_ChannelForm", model);
        var result = await rates.UpdateChannelAsync(id, new ChannelRequest(model.Code.Trim(), model.Name.Trim(), model.Type, model.IsActive, model.Version, model.FreeSell), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ChannelForm", model);
        return this.ModalSaved($"Channel {model.Name} saved.");
    }
}

// ---------- Taxes and charges (doc 4(b)) ----------

[Area("Rates")]
public sealed class TaxesController(RatesApiClient rates, WebSession session, TimeProvider clock) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] TaxListQuery query, CancellationToken ct)
    {
        var page = (await rates.TaxesAsync(query, ct)).Value;
        var canManage = await session.HasPermissionAsync(Permissions.Taxes.Manage);
        var model = new SimpleIndexViewModel("Taxes and charges", "bi-percent", "taxes-list", "Taxes", "New tax or rate",
            Paged.Of(page, t => new SimpleRowViewModel(t.Id, t.Code, t.Name,
                [
                    t.CalculationOrder.ToString(),
                    t.Type == TaxType.Percentage ? $"{RateFormat.Number(t.Rate ?? 0)}%{(t.CompoundOnPriorTaxes ? " (compound)" : "")}"
                        : $"{RateFormat.Money(t.Amount ?? 0, t.CurrencyCode)} {RateFormat.Label(t.Type).Replace("Fixed ", "")}",
                    string.Join(", ", t.AppliesTo.Select(c => RateFormat.Label(c))),
                    RateFormat.Range(t.EffectiveFrom, t.EffectiveTo) + (t.InForceToday ? " · in force" : ""),
                    (t.IsInclusive ? "Backed out of inclusive prices" : "Always added on top")
                        + (t.ExemptionKind == TaxExemptionKind.None ? "" : $" · {RateFormat.Label(t.ExemptionKind)} {string.Join(", ", t.ExemptionCountries)}"),
                ], t.IsActive), query, new Dictionary<string, object?> { ["isActive"] = query.IsActive }),
            query.IsActive, canManage, canManage, ["Order", "Rate", "Applies to", "Effective", "Rules"],
            "Applied per night in calculation order. To change a rate, end the current row and add a new one with the same code from the change date.");
        return Request.IsAjax() ? PartialView("_SimpleList", model) : View("SimpleIndex", model);
    }

    [HttpGet]
    public IActionResult Create() => PartialView("_TaxForm", new TaxFormViewModel { EffectiveFrom = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime) });

    [HttpPost]
    public async Task<IActionResult> Create(TaxFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_TaxForm", model);
        var result = await rates.CreateTaxAsync(model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_TaxForm", model);
        return this.ModalSaved($"Tax {model.Code.ToUpperInvariant()} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) => PartialView("_TaxForm", TaxFormViewModel.From((await rates.TaxAsync(id, ct)).Value));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, TaxFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_TaxForm", model);
        var result = await rates.UpdateTaxAsync(id, model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_TaxForm", model);
        return this.ModalSaved($"Tax {model.Code.ToUpperInvariant()} saved.");
    }
}

// ---------- Quote tester ----------

[Area("Rates")]
public sealed class QuoteController(RatesApiClient rates, RoomTypesApiClient types) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] QuoteFormViewModel form, CancellationToken ct)
    {
        var lookups = new RateLookups(rates, types);
        var plans = await lookups.PlansAsync(ct);
        var roomTypes = await lookups.RoomTypesAsync(ct);
        var planOptions = RateLookups.Options(plans, p => p.Id, p => $"{p.Code} · {p.Name}", p => p.IsActive, form.RatePlanId);
        var typeOptions = RateLookups.Options(roomTypes, t => t.Id, t => $"{t.Code} · {t.Name}", t => t.IsActive, form.RoomTypeId);

        QuoteResultViewModel? result = null;
        var errors = new List<string>();
        if (form is { RatePlanId: { } planId, RoomTypeId: { } typeId, Arrival: { } arrival, Departure: { } departure })
        {
            var quote = await rates.QuoteAsync(new RateQuoteRequest
            {
                RatePlanId = planId, RoomTypeId = typeId, Arrival = arrival, Departure = departure, Adults = form.Adults, Children = form.Children,
                Nationality = form.Nationality,
            }, ct);
            if (quote.IsSuccess) result = QuoteResultViewModel.From(quote.Value);
            else if (quote.Problem is { Status: 400 or 404 or 409 or 422 } p)
                errors.AddRange(p.Errors?.SelectMany(e => e.Value) is { } list && list.Any() ? list : [p.Detail ?? p.Title ?? "The stay could not be quoted."]);
            else _ = quote.Value; // throws: ApiExceptionFilter handles 401/403/5xx
        }
        return View(new QuotePageViewModel(form, planOptions, typeOptions, result, errors));
    }
}
