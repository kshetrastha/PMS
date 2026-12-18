using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Billing;
using Pms.Contracts.Integrations;
using Pms.Contracts.Reservations;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.FrontDesk.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.FrontDesk.Controllers;

/// <summary>Concierge requests (doc 9(f)). The API applies the workflow and posts to the folio; this controller only calls it.</summary>
[Area("FrontDesk")]
public sealed class ConciergeController(InterfacesApiClient api, ReservationsApiClient reservations, BillingApiClient billing, PropertiesApiClient properties, WebSession session)
    : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] ConciergeListQuery query, CancellationToken ct)
    {
        var page = (await api.RequestsAsync(query, ct)).Value;
        var list = new PagedViewModel<ConciergeRequestDto>(page, query, new Dictionary<string, object?>
        {
            ["status"] = query.Status, ["from"] = query.From?.ToString("yyyy-MM-dd"), ["to"] = query.To?.ToString("yyyy-MM-dd"), ["reservationId"] = query.ReservationId,
        });
        var model = new ConciergeIndexViewModel(list, query.Status, query.From, query.To, await session.HasPermissionAsync(Permissions.Concierge.Manage));
        return Request.IsAjax() ? PartialView("_ConciergeList", model) : View(model);
    }

    /// <summary>Select2 source: reservations by confirmation number or guest.</summary>
    [HttpGet]
    public async Task<IActionResult> Lookup(string? term, int page = 1, CancellationToken ct = default)
    {
        var result = (await reservations.ListAsync(new ReservationListQuery { Search = term, Page = page, PageSize = 20 }, ct)).Value;
        return Json(new
        {
            results = result.Items.Where(r => r.Status is ReservationStatus.Confirmed or ReservationStatus.CheckedIn or ReservationStatus.Tentative)
                .Select(r => new { id = r.Id, text = $"{r.ConfirmationNumber} · {r.BookerName} · {r.Arrival:d MMM}–{r.Departure:d MMM} · {r.Status}" }),
            pagination = new { more = result.Page < result.TotalPages },
        });
    }

    private async Task<ConciergeFormViewModel> WithOptions(ConciergeFormViewModel m, CancellationToken ct)
    {
        m.TypeOptions = ConciergeFormat.Options<ConciergeServiceType>(m.Type, null);
        m.VendorOptions = (await api.VendorsAsync(false, ct)).Value.Select(v => new SelectListItem($"{v.Name} ({v.Type})", v.Id.ToString(), v.Id == m.VendorId)).ToList();
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Create(Guid? reservationId, CancellationToken ct) =>
        PartialView("_RequestForm", await WithOptions(new ConciergeFormViewModel { ReservationId = reservationId, ServiceAtLocal = (await properties.GetCurrentAsync(ct)).Value.BusinessDate.AddDays(1).ToDateTime(new TimeOnly(9, 0)) }, ct));

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var r = (await api.RequestAsync(id, ct)).Value;
        return PartialView("_RequestForm", await WithOptions(new ConciergeFormViewModel
        {
            Id = r.Id, Version = r.Version, ReservationId = r.ReservationId, ReservationText = $"{r.ConfirmationNumber} · {r.GuestName}", Type = r.Type,
            VendorId = r.VendorId, ServiceAtLocal = r.ServiceAtLocal, Persons = r.Persons, Details = r.Details, Price = r.Price, PostToFolio = r.PostToFolio,
        }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Save(ConciergeFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_RequestForm", await WithOptions(m, ct));
        var request = new ConciergeRequestRequest(m.ReservationId!.Value, m.Type, m.VendorId, DateTime.SpecifyKind(m.ServiceAtLocal!.Value, DateTimeKind.Unspecified),
            m.Persons, m.Details.Trim(), m.Price, m.PostToFolio, m.Version);
        var result = m.Id is { } id ? await api.UpdateRequestAsync(id, request, ct) : await api.CreateRequestAsync(request, ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_RequestForm", await WithOptions(m, ct));
        return this.ModalSaved("Request saved.");
    }

    [HttpGet]
    public IActionResult Confirm(Guid id) => PartialView("_ActionForm", new ConciergeActionViewModel { Id = id, Action = nameof(Confirm), Title = "Confirm with the vendor" });

    [HttpPost]
    public async Task<IActionResult> Confirm(ConciergeActionViewModel m, CancellationToken ct)
    {
        var result = await api.ConfirmRequestAsync(m.Id, string.IsNullOrWhiteSpace(m.VendorConfirmation) ? null : m.VendorConfirmation.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ActionForm", m);
        return this.ModalSaved("Request confirmed.");
    }

    [HttpGet]
    public IActionResult Cancel(Guid id) => PartialView("_ActionForm", new ConciergeActionViewModel { Id = id, Action = nameof(Cancel), Title = "Cancel the request" });

    [HttpPost]
    public async Task<IActionResult> Cancel(ConciergeActionViewModel m, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(m.Reason)) ModelState.AddModelError(nameof(m.Reason), "Give a reason.");
        if (!ModelState.IsValid) return this.InvalidModalForm("_ActionForm", m);
        var result = await api.CancelRequestAsync(m.Id, m.Reason!.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ActionForm", m);
        return this.ModalSaved("Request cancelled.");
    }

    [HttpPost]
    public async Task<IActionResult> Complete(Guid id, CancellationToken ct)
    {
        var result = await api.CompleteRequestAsync(id, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 400 or 409 or 422) this.Flash(result.Problem!.Message);
        else this.Flash(result.Value.FolioEntryId is null ? "Request completed." : "Request completed and charged to the room folio.");
        return RedirectToAction(nameof(Index));
    }

    // ---------- Vendors ----------

    [HttpGet]
    public async Task<IActionResult> Vendors(CancellationToken ct) =>
        View(new VendorsViewModel((await api.VendorsAsync(true, ct)).Value, await session.HasPermissionAsync(Permissions.Concierge.Manage)));

    private async Task<VendorFormViewModel> WithOptions(VendorFormViewModel m, CancellationToken ct)
    {
        m.TypeOptions = ConciergeFormat.Options<ConciergeServiceType>(m.Type, null);
        m.CodeOptions = (await billing.CodesAsync(new TransactionCodeListQuery { PageSize = 100 }, ct)).Value.Items.Where(c => c.Side == EntrySide.Debit)
            .Select(c => new SelectListItem($"{c.Code} – {c.Name}", c.Id.ToString(), c.Id == m.TransactionCodeId)).ToList();
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> CreateVendor(CancellationToken ct) => PartialView("_VendorForm", await WithOptions(new VendorFormViewModel(), ct));

    [HttpGet]
    public async Task<IActionResult> EditVendor(Guid id, CancellationToken ct)
    {
        var v = (await api.VendorsAsync(true, ct)).Value.FirstOrDefault(x => x.Id == id);
        if (v is null) return NotFound();
        return PartialView("_VendorForm", await WithOptions(new VendorFormViewModel
        {
            Id = v.Id, Version = v.Version, Name = v.Name, Type = v.Type, Contact = v.Contact, TransactionCodeId = v.TransactionCodeId, Notes = v.Notes, IsActive = v.IsActive,
        }, ct));
    }

    [HttpPost]
    public async Task<IActionResult> SaveVendor(VendorFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_VendorForm", await WithOptions(m, ct));
        var request = new ConciergeVendorRequest(m.Name.Trim(), m.Type, m.Contact, m.TransactionCodeId, m.Notes, m.IsActive, m.Version);
        var result = m.Id is { } id ? await api.UpdateVendorAsync(id, request, ct) : await api.CreateVendorAsync(request, ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_VendorForm", await WithOptions(m, ct));
        return this.ModalSaved($"Vendor {m.Name} saved.");
    }
}
