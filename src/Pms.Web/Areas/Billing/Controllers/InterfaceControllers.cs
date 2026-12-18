using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Billing;
using Pms.Contracts.Integrations;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Billing.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Billing.Controllers;

/// <summary>POS outlets and the transaction code each item category posts to (doc 9(a)).</summary>
[Area("Billing")]
public sealed class OutletsController(InterfacesApiClient api, BillingApiClient billing, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var outlets = (await api.OutletsAsync(ct)).Value;
        var codes = await CodesAsync(ct);
        string Name(Guid id) => codes.FirstOrDefault(c => c.Id == id)?.Code ?? "?";
        var rows = outlets.Select(o => new OutletRowViewModel(o.Id, o.Code, o.Name, o.DefaultTransactionCode, o.AmountsIncludeTax,
            string.Join(", ", o.Mappings.OrderBy(m => m.Key).Select(m => $"{m.Key} → {Name(m.Value)}")), o.IsActive)).ToList();
        return View(new OutletsIndexViewModel(rows, await session.HasPermissionAsync(Permissions.Billing.Setup)));
    }

    private async Task<IReadOnlyList<TransactionCodeDto>> CodesAsync(CancellationToken ct) =>
        (await billing.CodesAsync(new TransactionCodeListQuery { PageSize = 100 }, ct)).Value.Items.Where(c => c.Side == EntrySide.Debit).ToList();

    private async Task<OutletFormViewModel> WithOptions(OutletFormViewModel m, CancellationToken ct)
    {
        m.CodeOptions = (await CodesAsync(ct)).Select(c => new SelectListItem($"{c.Code} – {c.Name}{(c.PriceIncludesTax ? " (tax included)" : "")}",
            c.Id.ToString())).ToList();
        m.EnsureCategories();
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken ct) => PartialView("_OutletForm", await WithOptions(new OutletFormViewModel(), ct));

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var o = (await api.OutletsAsync(ct)).Value.FirstOrDefault(x => x.Id == id);
        if (o is null) return NotFound();
        return PartialView("_OutletForm", await WithOptions(new OutletFormViewModel
        {
            Id = o.Id, Version = o.Version, Code = o.Code, Name = o.Name, DefaultTransactionCodeId = o.DefaultTransactionCodeId,
            AmountsIncludeTax = o.AmountsIncludeTax, IsActive = o.IsActive,
            Mappings = o.Mappings.Select(m => new OutletCategoryCode { Category = m.Key, TransactionCodeId = m.Value }).ToList(),
        }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Save(OutletFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_OutletForm", await WithOptions(m, ct));
        var request = new OutletRequest(m.Code.Trim(), m.Name.Trim(), m.DefaultTransactionCodeId!.Value, m.AmountsIncludeTax,
            m.Mappings.Where(x => x.TransactionCodeId is not null).ToDictionary(x => x.Category, x => x.TransactionCodeId!.Value), m.IsActive, m.Version);
        var result = m.Id is { } id ? await api.UpdateOutletAsync(id, request, ct) : await api.CreateOutletAsync(request, ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_OutletForm", await WithOptions(m, ct));
        return this.ModalSaved($"Outlet {m.Code} saved.");
    }
}

/// <summary>The daily journal for the accounting system (doc 9(b)): one export per closed business date, new versions on re-run.</summary>
[Area("Billing")]
public sealed class AccountingExportsController(InterfacesApiClient api, PropertiesApiClient properties) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] AccountingExportQuery query, CancellationToken ct)
    {
        var page = (await api.ExportsAsync(query, ct)).Value;
        var list = new PagedViewModel<AccountingExportRow>(page, query, new Dictionary<string, object?>
        {
            ["from"] = query.From?.ToString("yyyy-MM-dd"), ["to"] = query.To?.ToString("yyyy-MM-dd"),
        });
        if (Request.IsAjax()) return PartialView("_List", new ExportsIndexViewModel(list, query.From, query.To, [], default));
        var issues = (await api.GlCheckAsync(ct)).Value;
        var suggested = page.Items.Count > 0 ? page.Items.Max(x => x.BusinessDate) : (await properties.GetCurrentAsync(ct)).Value.BusinessDate.AddDays(-1); // the property's day, not the server's
        return View(new ExportsIndexViewModel(list, query.From, query.To, issues, suggested));
    }

    [HttpGet]
    public async Task<IActionResult> File(Guid id, CancellationToken ct)
    {
        var file = (await api.ExportFileAsync(id, ct)).Value;
        return File(file.Content, file.ContentType, file.FileName ?? "journal.csv");
    }

    [HttpPost]
    public async Task<IActionResult> Run(DateOnly businessDate, CancellationToken ct)
    {
        var result = await api.RunExportAsync(businessDate, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 400 or 409 or 422) this.Flash(result.Problem!.Message);
        else
        {
            var r = result.Value;
            this.Flash($"Journal for {businessDate:d MMM yyyy} exported as version {r.ExportVersion} ({r.Lines} lines"
                       + (r.UnmappedLines > 0 ? $", {r.UnmappedLines} without a GL account" : "") + ").");
        }
        return RedirectToAction(nameof(Index));
    }
}

/// <summary>Cards on file: only the gateway's token reference, brand, last 4 digits and expiry are ever stored (doc 9(e)).</summary>
[Area("Billing")]
public sealed class CardsController(InterfacesApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(Guid? reservationId, Guid? guestId, CancellationToken ct)
    {
        if (reservationId is null && guestId is null) return BadRequest();
        var cards = (await api.CardsAsync(guestId, reservationId, ct)).Value;
        var model = new CardsViewModel(reservationId, guestId, cards, await session.HasPermissionAsync(Permissions.Billing.PaymentsPost));
        return Request.IsAjax() ? PartialView("_Cards", model) : View(model);
    }

    private async Task<AddCardFormViewModel> WithOptions(AddCardFormViewModel m, CancellationToken ct)
    {
        var s = (await api.CardSessionAsync(ct)).Value;
        m.Mode = s.Mode;
        m.ScenarioOptions = s.TestScenarios.Select(x => new SelectListItem(x, x, x == m.Scenario)).ToList();
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Add(Guid? reservationId, Guid? guestId, CancellationToken ct) =>
        PartialView("_AddCardForm", await WithOptions(new AddCardFormViewModel { ReservationId = reservationId, GuestId = guestId }, ct));

    [HttpPost]
    public async Task<IActionResult> Add(AddCardFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_AddCardForm", await WithOptions(m, ct));
        // The test gateway issues a token for a scenario; a real gateway's hosted fields would return the token from the browser instead.
        var token = await api.TestTokenAsync(m.Scenario, ct);
        if (ModelState.TryAddFormErrors(token)) return this.InvalidModalForm("_AddCardForm", await WithOptions(m, ct));
        var t = token.Value;
        var added = await api.AddCardAsync(new AddStoredCardRequest(m.GuestId, m.ReservationId, t.Token, t.Brand, t.Last4, t.ExpMonth, t.ExpYear,
            string.IsNullOrWhiteSpace(m.HolderName) ? null : m.HolderName.Trim(), m.ReservationId is not null && m.UseAsGuarantee), ct);
        if (ModelState.TryAddFormErrors(added)) return this.InvalidModalForm("_AddCardForm", await WithOptions(m, ct));
        return this.ModalSaved($"{added.Value.Brand} ending {added.Value.Last4} added.");
    }

    [HttpPost]
    public async Task<IActionResult> Remove(Guid id, Guid? reservationId, Guid? guestId, CancellationToken ct)
    {
        var result = await api.RemoveCardAsync(id, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 409 or 422) this.Flash(result.Problem!.Message);
        else { _ = result.Value; this.Flash("Card removed."); }
        return RedirectToAction(nameof(Index), new { reservationId, guestId });
    }
}
