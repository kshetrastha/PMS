using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Contracts.Security;
using Pms.Web.ApiClients;
using Pms.Web.Areas.Guests.Models;
using Pms.Web.Auth;
using Pms.Web.Infrastructure;

namespace Pms.Web.Areas.Guests.Controllers;

// Guest profiles (doc 5(a)–(h)). Controllers call GuestsApiClient and map DTOs to view models; the API decides everything.

internal static class GuestRightsLoader
{
    public static async Task<GuestRights> LoadAsync(WebSession session) => new(
        await session.HasPermissionAsync(Permissions.Guests.Update), await session.HasPermissionAsync(Permissions.Guests.IdentityRead),
        await session.HasPermissionAsync(Permissions.Guests.Merge));
}

[Area("Guests")]
public sealed class HomeController : Controller
{
    [HttpGet] public IActionResult Index() => RedirectToAction("Index", "Guests");
}

[Area("Guests")]
public sealed class GuestsController(GuestsApiClient guests, WebSession session, TimeProvider time) : Controller
{
    private const string FormView = "Form";

    // ---------- Search ----------

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] GuestListQuery query, CancellationToken ct)
    {
        query.IsActive ??= Request.Query.ContainsKey("isActive") ? null : true;
        var page = (await guests.ListAsync(query, ct)).Value;
        var model = await IndexModel(query, page);
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    /// <summary>Exact document-number search. A POST so the number never lands in a URL, the browser history or an access log.</summary>
    [HttpPost]
    public async Task<IActionResult> FindByDocument(string? number, CancellationToken ct)
    {
        var query = new GuestListQuery { IsActive = true };
        var page = (await guests.ListAsync(query, ct)).Value;
        IReadOnlyList<GuestRowViewModel> matches = [];
        string message;
        if (string.IsNullOrWhiteSpace(number)) message = "Enter a document number.";
        else
        {
            var result = await guests.FindByDocumentAsync(number, ct);
            if (result.IsSuccess)
            {
                matches = result.Value.Select(GuestRowViewModel.From).ToList();
                message = matches.Count == 0 ? "No guest holds a document with that number." : $"{matches.Count} guest(s) hold a document with that number.";
            }
            else if ((int)result.StatusCode == 400) message = result.Problem!.Errors?.Values.SelectMany(v => v).FirstOrDefault() ?? result.Problem.Message;
            else { _ = result.Value; return new EmptyResult(); }
        }
        return View("Index", (await IndexModel(query, page)) with { DocumentMatches = matches, DocumentMessage = message });
    }

    private async Task<GuestIndexViewModel> IndexModel(GuestListQuery query, PagedResponse<GuestListItem> page) => new(
        Paged.Of(page, GuestRowViewModel.From, query,
            new Dictionary<string, object?> { ["isActive"] = query.IsActive, ["vipLevel"] = query.VipLevel, ["companyId"] = query.CompanyId }),
        query.IsActive, query.VipLevel, await session.HasPermissionAsync(Permissions.Guests.Create),
        await session.HasPermissionAsync(Permissions.Guests.Merge));

    /// <summary>Select2 source for the company / travel agent picker.</summary>
    [HttpGet]
    public async Task<IActionResult> CompanyLookup(string? term, int page = 1, CancellationToken ct = default)
    {
        var result = (await guests.CompaniesAsync(new CompanyListQuery { Search = term, Page = page, PageSize = 20, IsActive = true, SortBy = "name" }, ct)).Value;
        return Json(new
        {
            results = result.Items.Select(c => new { id = c.Id, text = $"{c.Name} ({c.Code}){(c.Type == CompanyType.TravelAgent ? " · agent" : "")}" }),
            pagination = new { more = result.Page < result.TotalPages },
        });
    }

    // ---------- Create / edit (full page) ----------

    [HttpGet]
    public IActionResult Create() => View(FormView, new GuestFormViewModel { Phones = [new PhoneRowViewModel { Type = PhoneType.Mobile, IsPrimary = true }] });

    [HttpPost]
    public async Task<IActionResult> Create(GuestFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return View(FormView, Padded(model));
        var result = await guests.CreateAsync(model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return View(FormView, Padded(model));
        this.Flash(Saved($"Guest {model.FirstName} {model.LastName} created.", result.Value));
        return RedirectToAction(nameof(Details), new { id = result.Value.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) => View(FormView, Padded(GuestFormViewModel.From((await guests.GetAsync(id, ct)).Value)));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, GuestFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return View(FormView, Padded(model));
        var result = await guests.UpdateAsync(id, model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return View(FormView, Padded(model));
        this.Flash(Saved($"Guest {model.FirstName} {model.LastName} saved.", result.Value));
        return RedirectToAction(nameof(Details), new { id });
    }

    /// <summary>AJAX from the form: possible duplicates of what has been typed so far. A warning only; saving is never blocked.</summary>
    [HttpPost]
    public async Task<IActionResult> DuplicateCheck(Guid? id, GuestFormViewModel model, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(model.FirstName) || string.IsNullOrWhiteSpace(model.LastName)) return PartialView("_DuplicateWarning", new DuplicateCheckViewModel([]));
        var result = await guests.DuplicateCheckAsync(id, model.ToRequest(), ct);
        var matches = result.IsSuccess ? result.Value.Select(DuplicateMatchViewModel.From).ToList() : [];
        return PartialView("_DuplicateWarning", new DuplicateCheckViewModel(matches));
    }

    private static string Saved(string message, GuestSaveResult result) => result.PossibleDuplicates.Count == 0
        ? message
        : $"{message} {result.PossibleDuplicates.Count} possible duplicate(s) found; see Duplicate review.";

    private static GuestFormViewModel Padded(GuestFormViewModel model)
    {
        while (model.Phones.Count < 3) model.Phones.Add(new PhoneRowViewModel { Type = model.Phones.Count == 0 ? PhoneType.Mobile : PhoneType.Home, IsPrimary = model.Phones.Count == 0 });
        return model;
    }

    // ---------- Profile ----------

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, [FromQuery] ListQuery comms, string? tab, CancellationToken ct)
    {
        var guestTask = guests.GetAsync(id, ct);
        var rights = await GuestRightsLoader.LoadAsync(session);
        var guest = (await guestTask).Value;
        var docs = (await guests.DocumentsAsync(id, includeInactive: false, ct)).Value;
        var prefs = (await guests.PreferencesAsync(id, ct)).Value;
        var notes = (await guests.LoyaltyNotesAsync(id, ct)).Value;
        var stayQuery = new ListQuery { PageSize = 10 };
        var stays = (await guests.StaysAsync(id, stayQuery, ct)).Value;
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

        var model = new GuestProfileViewModel(
            GuestSummaryViewModel.From(guest),
            docs.Select(d => DocumentRowViewModel.From(d, today)).ToList(),
            prefs.Where(p => p.IsActive).OrderBy(p => p.Category).ThenBy(p => p.Value)
                .Select(p => new PreferenceRowViewModel(p.Id, GuestFormat.Label(p.Category), p.Value)).ToList(),
            await CommunicationsModel(id, comms, ct),
            notes.Where(n => n.IsActive).Select(n => new NoteRowViewModel(n.Id, n.Text, GuestFormat.DateTime(n.CreatedAtUtc), n.CreatedBy)).ToList(),
            Paged.Of(stays, s => new StayRowViewModel(s.ConfirmationNumber, $"{GuestFormat.Date(s.Arrival)} – {GuestFormat.Date(s.Departure)}", s.Nights,
                s.RoomType, s.RoomNumber, s.RatePlan, $"{s.CurrencyCode} {s.Total:#,##0.00}", s.Status), stayQuery, new Dictionary<string, object?>()),
            rights);
        ViewData["Tab"] = tab ?? "details";
        return View(model);
    }

    /// <summary>The paged communication log (AJAX pager inside the Communication tab).</summary>
    [HttpGet]
    public async Task<IActionResult> Communications(Guid id, [FromQuery] ListQuery query, CancellationToken ct)
    {
        var model = await CommunicationsModel(id, query, ct);
        return Request.IsAjax() ? PartialView("_Communications", model) : RedirectToAction(nameof(Details), new { id, tab = "communication" });
    }

    private async Task<CommunicationsListViewModel> CommunicationsModel(Guid id, ListQuery query, CancellationToken ct)
    {
        query.PageSize = query.PageSize is 20 ? 10 : query.PageSize;
        var page = (await guests.CommunicationsAsync(id, query, ct)).Value;
        return new CommunicationsListViewModel(id, Paged.Of(page, CommunicationRowViewModel.From, query, new Dictionary<string, object?>()));
    }

    // ---------- Identity documents ----------

    [HttpGet]
    public IActionResult AddDocument(Guid id) => PartialView("_DocumentForm", new DocumentFormViewModel { GuestId = id });

    [HttpPost]
    [RequestSizeLimit(IdentityDocumentLimits.MaxImageBytes + 512 * 1024)]
    public async Task<IActionResult> AddDocument(Guid id, DocumentFormViewModel model, CancellationToken ct)
    {
        model.GuestId = id; model.Id = null;
        if (string.IsNullOrWhiteSpace(model.Number)) ModelState.AddModelError(nameof(model.Number), "Enter the document number.");
        var scan = await ReadScanAsync(model);
        if (!ModelState.IsValid) return this.InvalidModalForm("_DocumentForm", model);
        var result = await guests.AddDocumentAsync(id, model.ToRequest(), scan, ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_DocumentForm", Cleared(model));
        return this.ModalSaved("Document added.");
    }

    [HttpGet]
    public async Task<IActionResult> EditDocument(Guid id, Guid docId, CancellationToken ct)
    {
        var d = (await guests.DocumentsAsync(id, includeInactive: false, ct)).Value.FirstOrDefault(x => x.Id == docId);
        if (d is null) return NotFound();
        return PartialView("_DocumentForm", new DocumentFormViewModel
        {
            GuestId = id, Id = d.Id, Version = d.Version, Type = d.Type, IssuingCountryCode = d.IssuingCountryCode, ExpiryDate = d.ExpiryDate,
            MaskedNumber = d.MaskedNumber, HasImage = d.HasImage,
        });
    }

    [HttpPost]
    [RequestSizeLimit(IdentityDocumentLimits.MaxImageBytes + 512 * 1024)]
    public async Task<IActionResult> EditDocument(Guid id, Guid docId, DocumentFormViewModel model, CancellationToken ct)
    {
        model.GuestId = id; model.Id = docId;
        var scan = await ReadScanAsync(model);
        if (!ModelState.IsValid) return this.InvalidModalForm("_DocumentForm", Cleared(model));
        var result = await guests.UpdateDocumentAsync(id, docId, model.ToRequest(), scan, ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_DocumentForm", Cleared(model));
        return this.ModalSaved("Document saved.");
    }

    [HttpPost]
    public async Task<IActionResult> DeactivateDocument(Guid id, Guid docId, CancellationToken ct)
    {
        _ = (await guests.DeactivateDocumentAsync(id, docId, ct)).Value;
        this.Flash("Document removed from the profile.");
        return RedirectToAction(nameof(Details), new { id, tab = "documents" });
    }

    /// <summary>AJAX POST: the full number, once, for someone with guests.identity.read. The API writes a SensitiveRead audit row.</summary>
    [HttpPost]
    public async Task<IActionResult> RevealNumber(Guid id, Guid docId, CancellationToken ct)
    {
        var revealed = (await guests.RevealNumberAsync(id, docId, ct)).Value;
        Response.Headers.CacheControl = "no-store";
        return Json(new { number = revealed.Number });
    }

    /// <summary>Streams the decrypted scan from the API. Nothing is cached or written to disk here; the API logs each access.</summary>
    [HttpGet]
    public async Task<IActionResult> DocumentImage(Guid id, Guid docId, bool download, CancellationToken ct)
    {
        var file = (await guests.DocumentImageAsync(id, docId, download, ct)).Value;
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return download ? File(file.Content, file.ContentType, file.FileName ?? "id-document") : File(file.Content, file.ContentType);
    }

    private async Task<UploadedScan?> ReadScanAsync(DocumentFormViewModel model)
    {
        if (model.Image is not { Length: > 0 } image) return null;
        if (image.Length > IdentityDocumentLimits.MaxImageBytes)
        {
            ModelState.AddModelError(nameof(model.Image), "The scan is larger than 5 MB.");
            return null;
        }
        using var ms = new MemoryStream();
        await image.CopyToAsync(ms);
        return new UploadedScan(ms.ToArray());
    }

    /// <summary>Never send a typed document number back to the browser in a re-rendered form.</summary>
    private static DocumentFormViewModel Cleared(DocumentFormViewModel model) { model.Number = null; return model; }

    // ---------- Preferences ----------

    [HttpGet] public IActionResult AddPreference(Guid id) => PartialView("_PreferenceForm", new PreferenceFormViewModel { GuestId = id });

    [HttpPost]
    public async Task<IActionResult> AddPreference(Guid id, PreferenceFormViewModel model, CancellationToken ct)
    {
        model.GuestId = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_PreferenceForm", model);
        var result = await guests.AddPreferenceAsync(id, new PreferenceRequest(model.Category, model.Value.Trim()), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_PreferenceForm", model);
        return this.ModalSaved("Preference added.");
    }

    [HttpPost]
    public async Task<IActionResult> DeactivatePreference(Guid id, Guid prefId, CancellationToken ct)
    {
        _ = (await guests.DeactivatePreferenceAsync(id, prefId, ct)).Value;
        this.Flash("Preference removed.");
        return RedirectToAction(nameof(Details), new { id, tab = "preferences" });
    }

    // ---------- Communication ----------

    [HttpGet] public IActionResult AddCommunication(Guid id) => PartialView("_CommunicationForm", new CommunicationFormViewModel { GuestId = id });

    [HttpPost]
    public async Task<IActionResult> AddCommunication(Guid id, CommunicationFormViewModel model, CancellationToken ct)
    {
        model.GuestId = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_CommunicationForm", model);
        var result = await guests.AddCommunicationAsync(id, new CommunicationRequest(model.Channel, model.Direction, model.Subject.Trim(), model.Body), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_CommunicationForm", model);
        return this.ModalSaved("Communication logged.");
    }

    // ---------- Loyalty ----------

    [HttpGet]
    public async Task<IActionResult> EditLoyalty(Guid id, CancellationToken ct)
    {
        var g = (await guests.GetAsync(id, ct)).Value;
        return PartialView("_LoyaltyForm", new LoyaltyFormViewModel { GuestId = id, Version = g.Version, Tier = g.LoyaltyTier, Number = g.LoyaltyNumber, Points = g.LoyaltyPoints });
    }

    [HttpPost]
    public async Task<IActionResult> EditLoyalty(Guid id, LoyaltyFormViewModel model, CancellationToken ct)
    {
        model.GuestId = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_LoyaltyForm", model);
        var result = await guests.UpdateLoyaltyAsync(id, new LoyaltyRequest(model.Tier, model.Number, model.Points, model.Version), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_LoyaltyForm", model);
        return this.ModalSaved("Loyalty saved.");
    }

    [HttpGet] public IActionResult AddLoyaltyNote(Guid id) => PartialView("_LoyaltyNoteForm", new LoyaltyNoteFormViewModel { GuestId = id });

    [HttpPost]
    public async Task<IActionResult> AddLoyaltyNote(Guid id, LoyaltyNoteFormViewModel model, CancellationToken ct)
    {
        model.GuestId = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_LoyaltyNoteForm", model);
        var result = await guests.AddLoyaltyNoteAsync(id, new LoyaltyNoteRequest(model.Text.Trim()), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_LoyaltyNoteForm", model);
        return this.ModalSaved("Note added.");
    }

    [HttpPost]
    public async Task<IActionResult> DeactivateLoyaltyNote(Guid id, Guid noteId, CancellationToken ct)
    {
        _ = (await guests.DeactivateLoyaltyNoteAsync(id, noteId, ct)).Value;
        this.Flash("Note removed.");
        return RedirectToAction(nameof(Details), new { id, tab = "loyalty" });
    }
}

// ---------- Duplicate review and merge (doc 5(h)) ----------

[Area("Guests")]
public sealed class DuplicatesController(GuestsApiClient guests) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] DuplicateListQuery query, CancellationToken ct)
    {
        var page = (await guests.DuplicatesAsync(query, ct)).Value;
        var model = new DuplicatesIndexViewModel(
            Paged.Of(page, DuplicatePairRowViewModel.From, query, new Dictionary<string, object?> { ["minScore"] = query.MinScore }), query.MinScore ?? 40);
        return Request.IsAjax() ? PartialView("_List", model) : View(model);
    }

    [HttpPost]
    public async Task<IActionResult> Dismiss(Guid guestAId, Guid guestBId, CancellationToken ct)
    {
        _ = (await guests.DismissAsync(new DismissDuplicateRequest(guestAId, guestBId), ct)).Value;
        if (Request.IsAjax()) return Json(new { success = true, message = "Marked as not a duplicate." });
        this.Flash("Marked as not a duplicate.");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Merge wizard: <paramref name="survivorId"/> keeps its record; <paramref name="mergedId"/> is folded into it.</summary>
    [HttpGet]
    public async Task<IActionResult> Merge(Guid survivorId, Guid mergedId, CancellationToken ct)
    {
        if (survivorId == mergedId) return BadRequest();
        return View(await MergeModel(survivorId, mergedId, null, ct));
    }

    [HttpPost]
    public async Task<IActionResult> Merge(MergePostModel post, CancellationToken ct)
    {
        // One radio group per field ("pick-Name" = "" keeps the survivor's value, = "Name" takes the merged one's).
        foreach (var (key, value) in Request.Form)
            if (key.StartsWith("pick-", StringComparison.Ordinal) && Enum.TryParse<MergeField>(value.ToString(), out var field) && key == $"pick-{field}")
                post.TakeFromMerged.Add(field);
        var result = await guests.MergeAsync(post.SurvivorId, new MergeGuestsRequest(post.MergedId, post.TakeFromMerged.Distinct().ToList(), post.SurvivorVersion, post.MergedVersion), ct);
        if (result.IsSuccess)
        {
            var r = result.Value;
            this.Flash($"Profiles merged: {r.DocumentsMoved} document(s), {r.PreferencesMoved} preference(s), {r.CommunicationsMoved} communication(s) and {r.LoyaltyNotesMoved} note(s) moved.");
            return RedirectToAction("Details", "Guests", new { id = post.SurvivorId });
        }
        if ((int)result.StatusCode is not (400 or 409 or 422)) { _ = result.Value; }
        ModelState.AddModelError(string.Empty, result.Problem!.Errors?.Values.SelectMany(v => v).FirstOrDefault() ?? result.Problem.Message);
        return View(await MergeModel(post.SurvivorId, post.MergedId, post.TakeFromMerged, ct));
    }

    private async Task<MergeViewModel> MergeModel(Guid survivorId, Guid mergedId, IReadOnlyList<MergeField>? picked, CancellationToken ct)
    {
        var s = (await guests.GetAsync(survivorId, ct)).Value;
        var m = (await guests.GetAsync(mergedId, ct)).Value;
        var sDocs = (await guests.DocumentsAsync(survivorId, false, ct)).Value.Count;
        var mDocs = (await guests.DocumentsAsync(mergedId, false, ct)).Value.Count;
        var fields = MergeViewModel.BuildFields(s, m);
        if (picked is not null) fields = fields.Select(f => f with { TakeMerged = picked.Contains(f.Field) }).ToList();
        return new MergeViewModel(MergeSideViewModel.From(s, sDocs), MergeSideViewModel.From(m, mDocs), fields);
    }
}

// ---------- Setup: sources of business, business segments, geographic segments (doc 5(f)) ----------

public abstract class GuestLookupControllerBase(GuestsApiClient guests, WebSession session) : Controller
{
    protected abstract string ApiPath { get; }
    protected abstract string Title { get; }
    protected abstract string Icon { get; }
    protected abstract string Noun { get; }
    protected abstract string Intro { get; }

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] GuestSetupListQuery query, CancellationToken ct)
    {
        query.SortBy ??= "sortOrder";
        var page = (await guests.LookupsAsync(ApiPath, query, ct)).Value;
        var model = new SetupIndexViewModel(Title, Icon, "lookup-list", $"New {Noun}",
            Paged.Of(page, l => new SetupRowViewModel(l.Id, l.Code, l.Name, [l.Description ?? "", l.SortOrder.ToString()], l.IsActive), query,
                new Dictionary<string, object?> { ["isActive"] = query.IsActive }),
            query.IsActive, await session.HasPermissionAsync(Permissions.Guests.Setup), ["Description", "Order"], Intro);
        return Request.IsAjax() ? PartialView("_SetupList", model) : View("SetupIndex", model);
    }

    [HttpGet] public IActionResult Create() => PartialView("_LookupForm", new LookupFormViewModel { Noun = Noun });

    [HttpPost]
    public async Task<IActionResult> Create(LookupFormViewModel model, CancellationToken ct)
    {
        model.Id = null; model.Noun = Noun;
        if (!ModelState.IsValid) return this.InvalidModalForm("_LookupForm", model);
        var result = await guests.CreateLookupAsync(ApiPath, new LookupRequest(model.Code.Trim(), model.Name.Trim(), model.Description, model.SortOrder), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_LookupForm", model);
        return this.ModalSaved($"{model.Name} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var l = (await guests.LookupAsync(ApiPath, id, ct)).Value;
        return PartialView("_LookupForm", new LookupFormViewModel
        {
            Id = l.Id, Version = l.Version, Noun = Noun, Code = l.Code, Name = l.Name, Description = l.Description, SortOrder = l.SortOrder, IsActive = l.IsActive,
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, LookupFormViewModel model, CancellationToken ct)
    {
        model.Id = id; model.Noun = Noun;
        if (!ModelState.IsValid) return this.InvalidModalForm("_LookupForm", model);
        var result = await guests.UpdateLookupAsync(ApiPath, id,
            new LookupRequest(model.Code.Trim(), model.Name.Trim(), model.Description, model.SortOrder, model.IsActive, model.Version), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_LookupForm", model);
        return this.ModalSaved($"{model.Name} saved.");
    }
}

[Area("Guests")]
public sealed class SourcesController(GuestsApiClient guests, WebSession session) : GuestLookupControllerBase(guests, session)
{
    protected override string ApiPath => "sources-of-business";
    protected override string Title => "Sources of business";
    protected override string Icon => "bi-diagram-3";
    protected override string Noun => "source";
    protected override string Intro => "Where a booking came from (IBE, OTA, direct…). Reservations pick one from this list.";
}

[Area("Guests")]
public sealed class SegmentsController(GuestsApiClient guests, WebSession session) : GuestLookupControllerBase(guests, session)
{
    protected override string ApiPath => "business-segments";
    protected override string Title => "Business segments";
    protected override string Icon => "bi-pie-chart";
    protected override string Noun => "segment";
    protected override string Intro => "Market segments for reporting (corporate, leisure, groups…).";
}

[Area("Guests")]
public sealed class RegionsController(GuestsApiClient guests, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] GuestSetupListQuery query, CancellationToken ct)
    {
        query.SortBy ??= "sortOrder";
        var page = (await guests.GeoSegmentsAsync(query, ct)).Value;
        var model = new SetupIndexViewModel("Geographic segments", "bi-globe2", "lookup-list", "New geographic segment",
            Paged.Of(page, g => new SetupRowViewModel(g.Id, g.Code, g.Name,
                    [g.Countries.Count == 0 ? "—" : string.Join(", ", g.Countries.Take(12)) + (g.Countries.Count > 12 ? $" +{g.Countries.Count - 12}" : ""), g.SortOrder.ToString()], g.IsActive),
                query, new Dictionary<string, object?> { ["isActive"] = query.IsActive }),
            query.IsActive, await session.HasPermissionAsync(Permissions.Guests.Setup), ["Countries", "Order"],
            "Guests are grouped by nationality into these regions for reports. A country belongs to one segment at most.");
        return Request.IsAjax() ? PartialView("_SetupList", model) : View("SetupIndex", model);
    }

    [HttpGet] public IActionResult Create() => PartialView("_LookupForm", new LookupFormViewModel { Noun = "geographic segment", HasCountries = true });

    [HttpPost]
    public async Task<IActionResult> Create(LookupFormViewModel model, CancellationToken ct)
    {
        model.Id = null; model.Noun = "geographic segment"; model.HasCountries = true;
        if (!ModelState.IsValid) return this.InvalidModalForm("_LookupForm", model);
        var result = await guests.CreateGeoSegmentAsync(new GeographicalSegmentRequest(model.Code.Trim(), model.Name.Trim(), model.Description, model.SortOrder, model.Countries), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_LookupForm", model);
        return this.ModalSaved($"{model.Name} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var g = (await guests.GeoSegmentAsync(id, ct)).Value;
        return PartialView("_LookupForm", new LookupFormViewModel
        {
            Id = g.Id, Version = g.Version, Noun = "geographic segment", HasCountries = true, Code = g.Code, Name = g.Name, Description = g.Description,
            SortOrder = g.SortOrder, IsActive = g.IsActive, Countries = g.Countries.ToList(),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, LookupFormViewModel model, CancellationToken ct)
    {
        model.Id = id; model.Noun = "geographic segment"; model.HasCountries = true;
        if (!ModelState.IsValid) return this.InvalidModalForm("_LookupForm", model);
        var result = await guests.UpdateGeoSegmentAsync(id,
            new GeographicalSegmentRequest(model.Code.Trim(), model.Name.Trim(), model.Description, model.SortOrder, model.Countries, model.IsActive, model.Version), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_LookupForm", model);
        return this.ModalSaved($"{model.Name} saved.");
    }
}

// ---------- Companies and travel agents (doc 5(e)) ----------

[Area("Guests")]
public sealed class CompaniesController(GuestsApiClient guests, WebSession session) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] CompanyListQuery query, CancellationToken ct)
    {
        query.SortBy ??= "name";
        var page = (await guests.CompaniesAsync(query, ct)).Value;
        var model = new SetupIndexViewModel("Companies and travel agents", "bi-briefcase", "companies-list", "New company or agent",
            Paged.Of(page, c => new SetupRowViewModel(c.Id, c.Code, c.Name,
                    [GuestFormat.Label(c.Type), c.ContactName ?? "", c.ContactEmail ?? "", c.CountryCode ?? "", c.GuestCount.ToString()], c.IsActive),
                query, new Dictionary<string, object?> { ["isActive"] = query.IsActive, ["type"] = query.Type }),
            query.IsActive, await session.HasPermissionAsync(Permissions.Guests.Setup), ["Type", "Contact", "Email", "Country", "Guests"],
            "Corporate accounts and travel agents that guests and reservations can be linked to.");
        ViewData["Type"] = query.Type;
        return Request.IsAjax() ? PartialView("_SetupList", model) : View("SetupIndex", model);
    }

    [HttpGet] public async Task<IActionResult> Create(CancellationToken ct) => PartialView("_CompanyForm", await WithOptions(new CompanyFormViewModel(), ct));

    [HttpPost]
    public async Task<IActionResult> Create(CompanyFormViewModel model, CancellationToken ct)
    {
        model.Id = null;
        if (!ModelState.IsValid) return this.InvalidModalForm("_CompanyForm", await WithOptions(model, ct));
        var result = await guests.CreateCompanyAsync(model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_CompanyForm", await WithOptions(model, ct));
        return this.ModalSaved($"{model.Name} created.");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct) =>
        PartialView("_CompanyForm", await WithOptions(CompanyFormViewModel.From((await guests.CompanyAsync(id, ct)).Value), ct));

    [HttpPost]
    public async Task<IActionResult> Edit(Guid id, CompanyFormViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid) return this.InvalidModalForm("_CompanyForm", await WithOptions(model, ct));
        var result = await guests.UpdateCompanyAsync(id, model.ToRequest(), ct);
        if (ModelState.TryAddFormErrors(result)) return this.InvalidModalForm("_CompanyForm", await WithOptions(model, ct));
        return this.ModalSaved($"{model.Name} saved.");
    }

    private async Task<CompanyFormViewModel> WithOptions(CompanyFormViewModel model, CancellationToken ct)
    {
        var q = new GuestSetupListQuery { PageSize = 100, IsActive = true, SortBy = "sortOrder" };
        var sources = (await guests.LookupsAsync("sources-of-business", q, ct)).Value.Items;
        var segments = (await guests.LookupsAsync("business-segments", q, ct)).Value.Items;
        model.SourceOptions = [new SelectListItem("—", ""), .. sources.Select(s => new SelectListItem($"{s.Name} ({s.Code})", s.Id.ToString(), s.Id == model.DefaultSourceOfBusinessId))];
        model.SegmentOptions = [new SelectListItem("—", ""), .. segments.Select(s => new SelectListItem($"{s.Name} ({s.Code})", s.Id.ToString(), s.Id == model.DefaultBusinessSegmentId))];
        return model;
    }
}
