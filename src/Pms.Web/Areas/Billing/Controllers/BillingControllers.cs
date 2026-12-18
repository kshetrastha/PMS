using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Billing;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Billing.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Billing.Controllers;

// Billing and folios (doc 4(a)–(g), 8(g)). Controllers call BillingApiClient and map DTOs to view models. Postings, balances, taxes,
// routing and invoice numbers are decided by the API; this layer never computes money.

internal static class BillingWeb
{
    public static async Task<BillingRights> RightsAsync(WebSession s) => new(
        await s.HasPermissionAsync(Permissions.Billing.FolioPost), await s.HasPermissionAsync(Permissions.Billing.PaymentsPost),
        await s.HasPermissionAsync(Permissions.Billing.FolioVoid), await s.HasPermissionAsync(Permissions.Billing.FolioAdjust),
        await s.HasPermissionAsync(Permissions.Billing.FolioRefund), await s.HasPermissionAsync(Permissions.Billing.FolioSplit),
        await s.HasPermissionAsync(Permissions.Billing.InvoicesIssue), await s.HasPermissionAsync(Permissions.Billing.InvoicesCredit),
        await s.HasPermissionAsync(Permissions.Billing.Setup), await s.HasPermissionAsync(Permissions.Billing.RoomCharges));

    public static List<SelectListItem> Windows(FolioDetail f, int selected, bool openOnly = true) => f.Windows.OrderBy(w => w.Number)
        .Where(w => !openOnly || w.Status == FolioStatus.Open)
        .Select(w => new SelectListItem($"Window {w.Number} · {w.PayeeName}", w.Number.ToString(), w.Number == selected)).ToList();

    /// <summary>A declined card (402) is shown on the form like a validation error.</summary>
    public static bool TryAddPaymentErrors<T>(this Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary ms, ApiResult<T> result)
    {
        if (!result.IsSuccess && result.StatusCode == HttpStatusCode.PaymentRequired)
        {
            ms.AddModelError(string.Empty, result.Problem!.Message);
            return true;
        }
        return ms.TryAddFormErrors(result);
    }
}

[Area("Billing")]
public sealed class HomeController : Controller
{
    [HttpGet] public IActionResult Index() => RedirectToAction("Index", "Folios");
}

// ---------- Folios ----------

[Area("Billing")]
public sealed class FoliosController(BillingApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] FolioListQuery query, CancellationToken ct)
    {
        var page = (await api.FoliosAsync(query, ct)).Value;
        var list = Paged.Of(page, FolioRowViewModel.From, query, new Dictionary<string, object?>
        {
            ["status"] = query.Status, ["withBalance"] = query.WithBalance, ["reservationId"] = query.ReservationId, ["groupId"] = query.GroupId,
        });
        var model = new FolioIndexViewModel(list, query.Status, query.WithBalance, BillFormat.Options(query.Status, "Any status"));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    /// <summary>Select2 source for transfer and routing targets: folios by number, confirmation or guest.</summary>
    [HttpGet]
    public async Task<IActionResult> Lookup(string? term, int page = 1, CancellationToken ct = default)
    {
        var result = (await api.FoliosAsync(new FolioListQuery { Search = term, Page = page, PageSize = 20, Status = FolioStatus.Open }, ct)).Value;
        return Json(new
        {
            results = result.Items.Select(f => new { id = f.Id, text = $"{f.Number} · {f.ConfirmationNumber ?? f.GroupCode} · {f.GuestName}{(f.RoomNumber is null ? "" : $" · room {f.RoomNumber}")}" }),
            pagination = new { more = result.Page < result.TotalPages },
        });
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, int? window, CancellationToken ct)
    {
        var folio = (await api.FolioAsync(id, ct)).Value;
        var entries = (await api.EntriesAsync(id, ct)).Value;
        var routing = (await api.RoutingRulesAsync(id, ct)).Value;
        return View(FolioDetailsViewModel.From(folio, entries, routing, window, await BillingWeb.RightsAsync(session)));
    }

    /// <summary>Opens the folios of a reservation (from the reservation page) and shows the first.</summary>
    [HttpPost]
    public async Task<IActionResult> OpenForReservation(Guid reservationId, CancellationToken ct)
    {
        var result = await api.OpenForReservationAsync(reservationId, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 409 or 422)
        {
            this.Flash(result.Problem!.Message);
            return RedirectToAction("Details", "Reservations", new { area = "Reservations", id = reservationId });
        }
        this.Flash("Folio ready.");
        return RedirectToAction(nameof(Details), new { id = result.Value.FolioIds[0] });
    }

    [HttpGet]
    public async Task<IActionResult> Print(Guid id, int window, CancellationToken ct)
    {
        var file = (await api.PrintAsync(id, window, ct)).Value;
        return File(file.Content, file.ContentType, file.FileName ?? $"folio-{window}.pdf");
    }

    // ---------- Charge ----------

    private async Task<ChargeFormViewModel> ChargeFormAsync(ChargeFormViewModel m, CancellationToken ct)
    {
        var folio = (await api.FolioAsync(m.FolioId, ct)).Value;
        var codes = (await api.CodesAsync(new TransactionCodeListQuery { ManualOnly = true, PageSize = 100, SortBy = "code" }, ct)).Value.Items
            .Where(c => c.Side == EntrySide.Debit).ToList();
        m.Codes = codes.Select(c => new SelectListItem($"{c.Code} · {c.Name}{(c.ApplicableTaxes.Count > 0 ? $" (+{string.Join(", ", c.ApplicableTaxes)})" : "")}",
            c.Id.ToString(), c.Id == m.TransactionCodeId)).ToList();
        m.Codes.Insert(0, new SelectListItem("Choose…", "", m.TransactionCodeId is null));
        m.Windows = BillingWeb.Windows(folio, m.WindowNumber);
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Charge(Guid id, int window = 1, CancellationToken ct = default) =>
        PartialView("_ChargeForm", await ChargeFormAsync(new ChargeFormViewModel { FolioId = id, WindowNumber = window }, ct));

    [HttpPost]
    public async Task<IActionResult> Charge(Guid id, ChargeFormViewModel m, CancellationToken ct)
    {
        m.FolioId = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_ChargeForm", await ChargeFormAsync(m, ct));
        var result = await api.PostChargeAsync(id, new PostChargeRequest(m.TransactionCodeId!.Value, m.Quantity, m.UnitPrice!.Value,
            m.AutoRoute ? null : m.WindowNumber, m.Description, m.Reference, m.ServiceDate), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ChargeForm", await ChargeFormAsync(m, ct));
        var r = result.Value;
        return this.ModalSaved($"Posted {BillFormat.Amount(r.Total)} to window {r.WindowNumber}{(r.FolioId != id ? " of another folio (routing)" : "")}.");
    }

    // ---------- Payment ----------

    private async Task<PaymentFormViewModel> PaymentFormAsync(PaymentFormViewModel m, CancellationToken ct)
    {
        var folio = (await api.FolioAsync(m.FolioId, ct)).Value;
        m.Methods = BillFormat.Options<PaymentMethod>(m.Method);
        m.Windows = BillingWeb.Windows(folio, m.WindowNumber);
        if (m.Amount is null) m.Amount = folio.Windows.SingleOrDefault(w => w.Number == m.WindowNumber)?.Balance is > 0m and var b ? b : null;
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Payment(Guid id, int window = 1, CancellationToken ct = default) =>
        PartialView("_PaymentForm", await PaymentFormAsync(new PaymentFormViewModel { FolioId = id, WindowNumber = window }, ct));

    [HttpPost]
    public async Task<IActionResult> Payment(Guid id, PaymentFormViewModel m, CancellationToken ct)
    {
        m.FolioId = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_PaymentForm", await PaymentFormAsync(m, ct));
        var result = await api.PostPaymentAsync(id, new PaymentRequest(m.Method, m.Amount!.Value, m.WindowNumber, m.Reference,
            string.IsNullOrWhiteSpace(m.CardToken) ? null : m.CardToken.Trim()), ct);
        if (ModelState.TryAddPaymentErrors(result)) return this.InvalidModalForm("_PaymentForm", await PaymentFormAsync(m, ct));
        return this.ModalSaved($"Payment of {BillFormat.Amount(result.Value.Total * -1)} posted.");
    }

    // ---------- Allowance ----------

    private async Task<AllowanceFormViewModel> AllowanceFormAsync(AllowanceFormViewModel m, CancellationToken ct)
    {
        m.Windows = BillingWeb.Windows((await api.FolioAsync(m.FolioId, ct)).Value, m.WindowNumber);
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Allowance(Guid id, int window = 1, CancellationToken ct = default) =>
        PartialView("_AllowanceForm", await AllowanceFormAsync(new AllowanceFormViewModel { FolioId = id, WindowNumber = window }, ct));

    [HttpPost]
    public async Task<IActionResult> Allowance(Guid id, AllowanceFormViewModel m, CancellationToken ct)
    {
        m.FolioId = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_AllowanceForm", await AllowanceFormAsync(m, ct));
        var result = await api.PostAllowanceAsync(id, new AllowanceRequest(null, m.Amount!.Value, m.WindowNumber, m.Reason.Trim()), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_AllowanceForm", await AllowanceFormAsync(m, ct));
        return this.ModalSaved("Allowance posted.");
    }

    // ---------- Windows ----------

    [HttpGet]
    public IActionResult Window(Guid id, int window = 0) => PartialView("_WindowForm", new WindowFormViewModel { FolioId = id, WindowNumber = window });

    [HttpPost]
    public async Task<IActionResult> Window(Guid id, WindowFormViewModel m, CancellationToken ct)
    {
        m.FolioId = id;
        var payee = m.PayeeType == PayeeType.Guest ? m.GuestId : m.CompanyId;
        if (payee is null)
            ModelState.AddModelError(m.PayeeType == PayeeType.Guest ? nameof(m.GuestId) : nameof(m.CompanyId), "Choose who pays this window.");
        if (!ModelState.IsValid) return this.InvalidModalForm("_WindowForm", m);
        var request = new WindowRequest(m.PayeeType, payee!.Value);
        if (m.WindowNumber == 0)
        {
            var added = await api.AddWindowAsync(id, request, ct);
            if (ModelState.TryAddFormErrors(added)) return this.InvalidModalForm("_WindowForm", m);
            return this.ModalSaved($"Window {added.Value} added.");
        }
        var changed = await api.SetPayeeAsync(id, m.WindowNumber, request, ct);
        if (ModelState.TryAddFormErrors(changed)) return this.InvalidModalForm("_WindowForm", m);
        return this.ModalSaved($"Window {m.WindowNumber} payee changed.");
    }

    [HttpPost]
    public async Task<IActionResult> CloseWindow(Guid id, int window, CancellationToken ct)
    {
        var result = await api.CloseWindowAsync(id, window, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 409 or 422) this.Flash(result.Problem!.Message);
        else { _ = result.Value; this.Flash($"Window {window} closed."); }
        return RedirectToAction(nameof(Details), new { id, window });
    }

    [HttpGet]
    public IActionResult ReopenWindow(Guid id, int window) => PartialView("_ReasonForm", new BillingReasonFormViewModel
    {
        Id = id, WindowNumber = window, Action = nameof(ReopenWindow), Title = $"Reopen window {window}",
        Info = "Reopening lets new postings in. The reason is kept in the audit log.", Button = "Reopen",
    });

    [HttpPost]
    public async Task<IActionResult> ReopenWindow(Guid id, int window, BillingReasonFormViewModel m, CancellationToken ct)
    {
        m.Id = id;
        m.WindowNumber = window;
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", m);
        var result = await api.ReopenWindowAsync(id, window, m.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", m);
        return this.ModalSaved($"Window {window} reopened.");
    }

    // ---------- Entry actions ----------

    [HttpGet]
    public IActionResult Void(Guid id, Guid folioId) => PartialView("_ReasonForm", new BillingReasonFormViewModel
    {
        Id = id, FolioId = folioId, Action = nameof(Void), Title = "Void entry", ButtonCss = "btn-danger", Button = "Void",
        Info = "A reversing entry is posted for this line and its tax lines. Only possible on the business date it was posted; later, adjust instead.",
    });

    [HttpPost]
    public async Task<IActionResult> Void(Guid id, BillingReasonFormViewModel m, CancellationToken ct)
    {
        m.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", m);
        var result = await api.VoidAsync(id, m.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", m);
        return this.ModalSaved("Entry voided.");
    }

    [HttpGet]
    public IActionResult Adjust(Guid id, Guid folioId) => PartialView("_AmountReasonForm", new AmountReasonFormViewModel
    {
        Id = id, FolioId = folioId, Action = nameof(Adjust), Title = "Adjust entry", Button = "Post adjustment", AllowNegative = true,
        Info = "Enter the change to the charge: negative reduces it (−50.00). Its tax lines are adjusted in proportion.",
    });

    [HttpPost]
    public async Task<IActionResult> Adjust(Guid id, AmountReasonFormViewModel m, CancellationToken ct)
    {
        m.Id = id;
        m.Action = nameof(Adjust);
        if (!ModelState.IsValid) return this.InvalidModalForm("_AmountReasonForm", m);
        var result = await api.AdjustAsync(id, new AdjustRequest(m.Amount!.Value, m.Reason.Trim()), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_AmountReasonForm", m);
        return this.ModalSaved($"Adjustment of {BillFormat.Amount(result.Value.Total)} posted.");
    }

    [HttpGet]
    public IActionResult Refund(Guid id, Guid folioId, string? refundable) => PartialView("_AmountReasonForm", new AmountReasonFormViewModel
    {
        Id = id, FolioId = folioId, Action = nameof(Refund), Title = "Refund payment", Button = "Refund",
        Info = refundable is null ? null : $"Up to {refundable} can be refunded. Card payments are refunded through the gateway.",
    });

    [HttpPost]
    public async Task<IActionResult> Refund(Guid id, AmountReasonFormViewModel m, CancellationToken ct)
    {
        m.Id = id;
        m.Action = nameof(Refund);
        if (!ModelState.IsValid) return this.InvalidModalForm("_AmountReasonForm", m);
        var result = await api.RefundAsync(id, new RefundRequest(m.Amount!.Value, m.Reason.Trim()), ct);
        if (ModelState.TryAddPaymentErrors(result)) return this.InvalidModalForm("_AmountReasonForm", m);
        return this.ModalSaved("Refund posted.");
    }

    [HttpGet]
    public IActionResult Transfer(Guid id, Guid folioId) => PartialView("_TransferForm", new TransferFormViewModel
    {
        Id = id, FolioId = folioId, TargetFolioId = folioId, Info = "The line and its tax lines are reversed here and posted again on the target.",
    });

    [HttpPost]
    public async Task<IActionResult> Transfer(Guid id, TransferFormViewModel m, CancellationToken ct)
    {
        m.Id = id;
        if (m.TargetFolioId is null) ModelState.AddModelError(nameof(m.TargetFolioId), "Choose the target folio.");
        if (!ModelState.IsValid) return this.InvalidModalForm("_TransferForm", m);
        var result = await api.TransferAsync(id, new TransferRequest(m.TargetFolioId!.Value, m.TargetWindowNumber, m.Reason.Trim()), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_TransferForm", m);
        return this.ModalSaved("Entry transferred.");
    }

    [HttpGet]
    public async Task<IActionResult> BalanceTransfer(Guid id, int window, CancellationToken ct)
    {
        var folio = (await api.FolioAsync(id, ct)).Value;
        var w = folio.Windows.Single(x => x.Number == window);
        return PartialView("_TransferForm", new TransferFormViewModel
        {
            Id = id, FolioId = id, FromWindowNumber = window, IsBalance = true, TargetFolioId = id, TargetWindowNumber = window == 1 ? 2 : 1,
            Amount = w.Balance > 0m ? w.Balance : null, Info = $"Moves part or all of window {window}'s balance ({BillFormat.Amount(w.Balance)}) as a paired credit and debit.",
        });
    }

    [HttpPost]
    public async Task<IActionResult> BalanceTransfer(Guid id, TransferFormViewModel m, CancellationToken ct)
    {
        m.Id = id;
        m.FolioId = id;
        m.IsBalance = true;
        if (m.TargetFolioId is null) ModelState.AddModelError(nameof(m.TargetFolioId), "Choose the target folio.");
        if (m.Amount is null) ModelState.AddModelError(nameof(m.Amount), "Enter the amount to move.");
        if (!ModelState.IsValid) return this.InvalidModalForm("_TransferForm", m);
        var result = await api.TransferBalanceAsync(id, new BalanceTransferRequest(m.FromWindowNumber ?? 1, m.TargetFolioId!.Value, m.TargetWindowNumber,
            m.Amount!.Value, m.Reason.Trim()), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_TransferForm", m);
        return this.ModalSaved("Balance transferred.");
    }

    // ---------- Routing ----------

    private static RoutingFormViewModel WithOptions(RoutingFormViewModel m)
    {
        m.CategoryOptions = Enum.GetValues<TransactionCategory>()
            .Where(c => c is not (TransactionCategory.Payment or TransactionCategory.Refund or TransactionCategory.Deposit))
            .Select(c => new SelectListItem(BillFormat.Label(c), c.ToString(), m.Categories.Contains(c))).ToList();
        return m;
    }

    [HttpGet]
    public IActionResult Routing(Guid id) => PartialView("_RoutingForm", WithOptions(new RoutingFormViewModel { FolioId = id, TargetFolioId = id, TargetWindow = 2 }));

    [HttpPost]
    public async Task<IActionResult> Routing(Guid id, RoutingFormViewModel m, CancellationToken ct)
    {
        m.FolioId = id;
        if (m.Categories.Count == 0) ModelState.AddModelError(nameof(m.Categories), "Choose at least one category.");
        if (m.TargetFolioId is null) ModelState.AddModelError(nameof(m.TargetFolioId), "Choose the target folio.");
        if (!ModelState.IsValid) return this.InvalidModalForm("_RoutingForm", WithOptions(m));
        var result = await api.AddRoutingRuleAsync(id, new RoutingRuleRequest(m.Description.Trim(), m.Categories, [], m.FromDate, m.ToDate,
            m.TargetFolioId!.Value, m.TargetWindow, m.AllRooms), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_RoutingForm", WithOptions(m));
        return this.ModalSaved("Routing rule added. It applies to postings from now on.");
    }

    [HttpPost]
    public async Task<IActionResult> DeactivateRouting(Guid id, Guid ruleId, CancellationToken ct)
    {
        _ = (await api.DeactivateRoutingRuleAsync(ruleId, ct)).Value;
        this.Flash("Routing rule switched off.");
        return RedirectToAction(nameof(Details), new { id });
    }

    // ---------- Invoice ----------

    [HttpGet]
    public async Task<IActionResult> Invoice(Guid id, int window, CancellationToken ct)
    {
        var p = (await api.PreviewInvoiceAsync(id, window, ct)).Value;
        var currency = (await api.FolioAsync(id, ct)).Value.CurrencyCode;
        return PartialView("_InvoicePreview", new InvoicePreviewViewModel(id, window, p.PayeeName, currency,
            p.Lines.Select(InvoiceDetailsViewModel.Line).ToList(), p.TaxLines.Select(t => (t.Name, BillFormat.Amount(t.Amount))).ToList(),
            BillFormat.Amount(p.Subtotal), BillFormat.Amount(p.TaxTotal), BillFormat.Money(p.Total, currency), BillFormat.Amount(p.Settled),
            BillFormat.Money(p.BalanceDue, currency), !p.Lines.Any(l => l.Kind != InvoiceLineKind.Settlement)));
    }

    [HttpPost]
    public async Task<IActionResult> IssueInvoice(Guid id, int window, CancellationToken ct)
    {
        var result = await api.IssueInvoiceAsync(id, window, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 409 or 422)
        {
            this.Flash(result.Problem!.Message);
            return RedirectToAction(nameof(Details), new { id, window });
        }
        this.Flash($"Invoice {result.Value.Number} issued.");
        return RedirectToAction("Details", "Invoices", new { id = result.Value.Id });
    }
}

// ---------- Invoices ----------

[Area("Billing")]
public sealed class InvoicesController(BillingApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] InvoiceListQuery query, CancellationToken ct)
    {
        var page = (await api.InvoicesAsync(query, ct)).Value;
        var list = Paged.Of(page, InvoiceRowViewModel.From, query, new Dictionary<string, object?>
        {
            ["type"] = query.Type, ["from"] = query.From is { } f ? BillFormat.Iso(f) : null, ["to"] = query.To is { } t ? BillFormat.Iso(t) : null,
            ["folioId"] = query.FolioId, ["reservationId"] = query.ReservationId,
        });
        var model = new InvoiceIndexViewModel(list, query.Type, query.From, query.To, BillFormat.Options(query.Type, "Invoices and credit notes"));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, CancellationToken ct)
    {
        var invoice = (await api.InvoiceAsync(id, ct)).Value;
        var canCredit = await session.HasPermissionAsync(Permissions.Billing.InvoicesCredit) && await session.HasPermissionAsync(Permissions.Billing.InvoicesIssue);
        return View(InvoiceDetailsViewModel.From(invoice, canCredit));
    }

    [HttpGet]
    public async Task<IActionResult> Pdf(Guid id, CancellationToken ct)
    {
        var file = (await api.InvoicePdfAsync(id, ct)).Value;
        return File(file.Content, file.ContentType, file.FileName ?? "invoice.pdf");
    }

    [HttpGet]
    public IActionResult CreditNote(Guid id, string number) => PartialView("_ReasonForm", new BillingReasonFormViewModel
    {
        Id = id, Controller = "Invoices", Action = nameof(CreditNote), Title = $"Credit note for {number}", ButtonCss = "btn-danger",
        Button = "Issue credit note", Info = "Cancels the whole invoice with a credit note under the next credit-note number. Its charges can then be invoiced again.",
    });

    [HttpPost]
    public async Task<IActionResult> CreditNote(Guid id, BillingReasonFormViewModel m, CancellationToken ct)
    {
        m.Id = id;
        m.Controller = "Invoices";
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", m);
        var result = await api.CreditNoteAsync(id, m.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", m);
        return this.ModalSaved($"Credit note {result.Value.Number} issued.");
    }
}

// ---------- Transaction codes ----------

[Area("Billing")]
public sealed class TransactionCodesController(BillingApiClient api, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] TransactionCodeListQuery query, CancellationToken ct)
    {
        query.PageSize = query.PageSize is 20 ? 50 : query.PageSize;
        var page = (await api.CodesAsync(query, ct)).Value;
        var list = Paged.Of(page, CodeRowViewModel.From, query, new Dictionary<string, object?>
        {
            ["category"] = query.Category, ["includeInactive"] = query.IncludeInactive ? true : null,
        });
        var model = new CodeIndexViewModel(list, query.Category, query.IncludeInactive, BillFormat.Options(query.Category, "Any category"),
            await session.HasPermissionAsync(Permissions.Billing.Setup));
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    private static CodeFormViewModel WithOptions(CodeFormViewModel m)
    {
        m.CategoryOptions = BillFormat.Options<TransactionCategory>(m.Category);
        m.SideOptions = BillFormat.Options<EntrySide>(m.Side);
        m.TaxOptions = BillFormat.Options<TaxCategory>(m.TaxCategory);
        return m;
    }

    [HttpGet]
    public IActionResult Create() => PartialView("_CodeForm", WithOptions(new CodeFormViewModel()));

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var c = (await api.CodeAsync(id, ct)).Value;
        return PartialView("_CodeForm", WithOptions(new CodeFormViewModel
        {
            Id = c.Id, IsSystem = c.SystemKey is not null, Code = c.Code, Name = c.Name, Category = c.Category, Side = c.Side, TaxCategory = c.TaxCategory,
            RevenueAccountCode = c.RevenueAccountCode, ManualPosting = c.ManualPosting, PriceIncludesTax = c.PriceIncludesTax,
        }));
    }

    [HttpPost]
    public async Task<IActionResult> Save(CodeFormViewModel m, CancellationToken ct)
    {
        if (!ModelState.IsValid) return this.InvalidModalForm("_CodeForm", WithOptions(m));
        var request = new TransactionCodeRequest(m.Code.Trim(), m.Name.Trim(), m.Category, m.Side, m.TaxCategory,
            string.IsNullOrWhiteSpace(m.RevenueAccountCode) ? null : m.RevenueAccountCode.Trim(), m.ManualPosting, m.PriceIncludesTax);
        if (m.Id is { } id)
        {
            var updated = await api.UpdateCodeAsync(id, request, ct);
            if (ModelState.TryAddFormErrors(updated)) return this.InvalidModalForm("_CodeForm", WithOptions(m));
            return this.ModalSaved($"Code {m.Code} saved.");
        }
        var created = await api.CreateCodeAsync(request, ct);
        if (ModelState.TryAddFormErrors(created)) return this.InvalidModalForm("_CodeForm", WithOptions(m));
        return this.ModalSaved($"Code {m.Code} added.");
    }

    [HttpPost]
    public async Task<IActionResult> SetActive(Guid id, bool active, CancellationToken ct)
    {
        var result = await api.SetCodeActiveAsync(id, active, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 409 or 422) this.Flash(result.Problem!.Message);
        else { _ = result.Value; this.Flash(active ? "Code activated." : "Code deactivated."); }
        return RedirectToAction(nameof(Index));
    }
}

// ---------- Room charges ----------

[Area("Billing")]
public sealed class RoomChargesController(BillingApiClient api) : Controller
{
    [HttpGet]
    public IActionResult Index() => View(new RoomChargesViewModel(null, null, null, null, []));

    [HttpPost]
    public async Task<IActionResult> Index(DateOnly? date, CancellationToken ct)
    {
        var result = await api.RunRoomChargesAsync(date, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 400 or 422)
        {
            ModelState.AddApiErrors(result.Problem!);
            return View(new RoomChargesViewModel(date, null, null, null, []));
        }
        var r = result.Value;
        return View(new RoomChargesViewModel(date, BillFormat.Date(r.BusinessDate), r.Posted, r.Skipped,
            r.Lines.Select(l => new RoomChargeLineViewModel(l.ReservationId, l.ConfirmationNumber, l.RoomNumber, BillFormat.Date(l.Night),
                BillFormat.Amount(l.Amount), l.Posted, l.Note)).ToList()));
    }
}

// ---------- Deposits (actions from the reservation page) ----------

[Area("Billing")]
public sealed class DepositsController(BillingApiClient api) : Controller
{
    private static DepositFormViewModel WithOptions(DepositFormViewModel m)
    {
        m.Methods = BillFormat.Options<PaymentMethod>(m.Method, where: p => p != PaymentMethod.CityLedger);
        return m;
    }

    [HttpGet]
    public async Task<IActionResult> Take(Guid reservationId, CancellationToken ct)
    {
        var s = (await api.DepositsAsync(reservationId, ct)).Value;
        var due = Math.Max(0m, s.Required - s.Held - s.Applied);
        return PartialView("_DepositForm", WithOptions(new DepositFormViewModel
        {
            ReservationId = reservationId, Amount = due > 0m ? due : null,
            Info = s.Required > 0m ? $"Required {BillFormat.Money(s.Required, s.CurrencyCode)}{(s.DueDate is { } d ? $" by {BillFormat.Date(d)}" : "")}; held {BillFormat.Amount(s.Held)}." : null,
        }));
    }

    [HttpPost]
    public async Task<IActionResult> Take(Guid reservationId, DepositFormViewModel m, CancellationToken ct)
    {
        m.ReservationId = reservationId;
        if (!ModelState.IsValid) return this.InvalidModalForm("_DepositForm", WithOptions(m));
        var result = await api.TakeDepositAsync(reservationId, new TakeDepositRequest(m.Method, m.Amount!.Value, m.Reference,
            string.IsNullOrWhiteSpace(m.CardToken) ? null : m.CardToken.Trim()), ct);
        if (ModelState.TryAddPaymentErrors(result)) return this.InvalidModalForm("_DepositForm", WithOptions(m));
        return this.ModalSaved("Deposit taken.");
    }

    [HttpGet]
    public IActionResult Refund(Guid reservationId, Guid entryId, string? refundable) => PartialView("_DepositRefundForm",
        new DepositRefundFormViewModel { ReservationId = reservationId, EntryId = entryId, Info = refundable is null ? null : $"Up to {refundable} can be refunded." });

    [HttpPost]
    public async Task<IActionResult> Refund(Guid reservationId, Guid entryId, DepositRefundFormViewModel m, CancellationToken ct)
    {
        m.ReservationId = reservationId;
        m.EntryId = entryId;
        if (!ModelState.IsValid) return this.InvalidModalForm("_DepositRefundForm", m);
        var result = await api.RefundDepositAsync(reservationId, entryId, new RefundRequest(m.Amount!.Value, m.Reason.Trim()), ct);
        if (ModelState.TryAddPaymentErrors(result)) return this.InvalidModalForm("_DepositRefundForm", m);
        return this.ModalSaved("Deposit refunded.");
    }

    [HttpGet]
    public IActionResult Void(Guid reservationId, Guid entryId) => PartialView("_ReasonForm", new BillingReasonFormViewModel
    {
        Id = entryId, FolioId = reservationId, Controller = "Deposits", Action = nameof(Void), Title = "Void deposit", ButtonCss = "btn-danger", Button = "Void",
        Info = "For a deposit taken by mistake, on the business date it was taken. Otherwise refund it.",
    });

    [HttpPost]
    public async Task<IActionResult> Void(Guid reservationId, Guid entryId, BillingReasonFormViewModel m, CancellationToken ct)
    {
        m.Id = entryId;
        m.FolioId = reservationId;
        m.Controller = "Deposits";
        if (!ModelState.IsValid) return this.InvalidModalForm("_ReasonForm", m);
        var result = await api.VoidDepositAsync(reservationId, entryId, m.Reason.Trim(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_ReasonForm", m);
        return this.ModalSaved("Deposit voided.");
    }

    [HttpPost]
    public async Task<IActionResult> Apply(Guid reservationId, CancellationToken ct)
    {
        var result = await api.ApplyDepositsAsync(reservationId, ct);
        if (!result.IsSuccess && (int)result.StatusCode is 409 or 422) this.Flash(result.Problem!.Message);
        else this.Flash($"Deposit of {BillFormat.Amount(result.Value)} moved to the folio.");
        return RedirectToAction("Details", "Reservations", new { area = "Reservations", id = reservationId });
    }
}
