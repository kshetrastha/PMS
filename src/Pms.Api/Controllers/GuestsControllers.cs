using MediatR;
using Microsoft.AspNetCore.Mvc;
using Pms.Application.Features.Guests;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;
using Pms.Contracts.Security;
using Pms.Infrastructure.Web.Authorization;

namespace Pms.Api.Controllers;

// Guest profiles (doc 5(a)–(h), 8(d)). Every endpoint works on the property selected with X-Property-Id.
// Identity-document numbers never appear in these responses except through /number, which needs guests.identity.read and is logged.

/// <summary>Multipart form for adding or updating an identity document (the scan is optional).</summary>
public sealed class IdentityDocumentForm
{
    public IdentityDocumentType Type { get; set; }
    public string IssuingCountryCode { get; set; } = string.Empty;
    public DateOnly? ExpiryDate { get; set; }
    /// <summary>Required when adding. On update, leave empty to keep the stored number.</summary>
    public string? Number { get; set; }
    public uint Version { get; set; }
    /// <summary>JPEG, PNG or PDF, at most 5 MB. Checked by content, not by name.</summary>
    public IFormFile? Image { get; set; }

    public IdentityDocumentRequest ToRequest() => new()
    {
        Type = Type, IssuingCountryCode = IssuingCountryCode, ExpiryDate = ExpiryDate, Number = Number, Version = Version,
    };

    public async Task<UploadedFile?> ReadImageAsync(CancellationToken ct)
    {
        if (Image is null || Image.Length == 0) return null;
        await using var stream = Image.OpenReadStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return new UploadedFile(buffer.ToArray());
    }
}

[ApiController]
[Route("api/v1/guests")]
public sealed class GuestsController(ISender sender) : ControllerBase
{
    private const long UploadLimit = IdentityDocumentLimits.MaxImageBytes + 512 * 1024;

    /// <summary>Paged guest search. search: name, email or phone. sortBy: lastName (default), firstName, createdAt, vipLevel.</summary>
    [HttpGet]
    [HasPermission(Permissions.Guests.Read)]
    public Task<PagedResponse<GuestListItem>> List([FromQuery] GuestListQuery q, CancellationToken ct) =>
        sender.Send(new GetGuestsQuery
        {
            Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search,
            CompanyId = q.CompanyId, VipLevel = q.VipLevel, IsActive = q.IsActive,
        }, ct);

    /// <summary>Guests holding a document with this exact number. A POST so the number never appears in a URL or access log.</summary>
    [HttpPost("find-by-document")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<IReadOnlyList<GuestListItem>> FindByDocument([FromBody] FindByDocumentRequest r, CancellationToken ct) =>
        sender.Send(new FindGuestsByDocumentQuery(r.Number), ct);

    /// <summary>A guest profile. A merged profile still resolves and names its survivor in mergedIntoGuestId.</summary>
    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<GuestDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetGuestQuery(id), ct);

    /// <summary>Creates a guest. Never blocked by duplicates: likely matches come back in possibleDuplicates.</summary>
    [HttpPost]
    [HasPermission(Permissions.Guests.Create)]
    [ProducesResponseType<GuestSaveResult>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] GuestRequest r, CancellationToken ct)
    {
        var result = await sender.Send(new SaveGuestCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Guests.Update)]
    public Task<GuestSaveResult> Update(Guid id, [FromBody] GuestRequest r, CancellationToken ct) => sender.Send(new SaveGuestCommand(id, r), ct);

    /// <summary>Scores a guest form against existing profiles before saving. id (optional) is the profile being edited.</summary>
    [HttpPost("duplicate-check")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<IReadOnlyList<PossibleDuplicate>> DuplicateCheck([FromBody] GuestRequest r, [FromQuery] Guid? id, CancellationToken ct) =>
        sender.Send(new CheckGuestDuplicatesQuery(id, r), ct);

    // ---------- Identity documents ----------

    /// <summary>Documents with masked numbers only.</summary>
    [HttpGet("{id:guid}/documents")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<IReadOnlyList<IdentityDocumentItem>> Documents(Guid id, [FromQuery] bool includeInactive, CancellationToken ct) =>
        sender.Send(new GetIdentityDocumentsQuery(id, includeInactive), ct);

    [HttpPost("{id:guid}/documents")]
    [HasPermission(Permissions.Guests.Update)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(UploadLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimit)]
    [ProducesResponseType<IdentityDocumentItem>(StatusCodes.Status201Created)]
    public async Task<IActionResult> AddDocument(Guid id, [FromForm] IdentityDocumentForm form, CancellationToken ct)
    {
        var docId = await sender.Send(new SaveIdentityDocumentCommand(id, null, form.ToRequest(), await form.ReadImageAsync(ct)), ct);
        var docs = await sender.Send(new GetIdentityDocumentsQuery(id), ct);
        return CreatedAtAction(nameof(Documents), new { id }, docs.Single(d => d.Id == docId));
    }

    [HttpPut("{id:guid}/documents/{documentId:guid}")]
    [HasPermission(Permissions.Guests.Update)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(UploadLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimit)]
    public async Task<IActionResult> UpdateDocument(Guid id, Guid documentId, [FromForm] IdentityDocumentForm form, CancellationToken ct)
    {
        await sender.Send(new SaveIdentityDocumentCommand(id, documentId, form.ToRequest(), await form.ReadImageAsync(ct)), ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/documents/{documentId:guid}/deactivate")]
    [HasPermission(Permissions.Guests.Update)]
    public async Task<IActionResult> DeactivateDocument(Guid id, Guid documentId, CancellationToken ct)
    {
        await sender.Send(new DeactivateIdentityDocumentCommand(id, documentId), ct);
        return NoContent();
    }

    /// <summary>The full document number. Needs guests.identity.read; every call writes a SensitiveRead audit row.</summary>
    [HttpGet("{id:guid}/documents/{documentId:guid}/number")]
    [HasPermission(Permissions.Guests.IdentityRead)]
    public async Task<RevealedDocumentNumber> RevealNumber(Guid id, Guid documentId, CancellationToken ct)
    {
        NoStore();
        return await sender.Send(new RevealIdentityDocumentNumberCommand(id, documentId), ct);
    }

    /// <summary>The decrypted scan. Needs guests.identity.read; every call writes a SensitiveRead audit row. Never cached.</summary>
    [HttpGet("{id:guid}/documents/{documentId:guid}/image")]
    [HasPermission(Permissions.Guests.IdentityRead)]
    public async Task<IActionResult> Image(Guid id, Guid documentId, [FromQuery] bool download, CancellationToken ct)
    {
        var image = await sender.Send(new GetIdentityDocumentImageCommand(id, documentId, download), ct);
        NoStore();
        Response.Headers.XContentTypeOptions = "nosniff";
        return download ? File(image.Content, image.ContentType, image.FileName) : File(image.Content, image.ContentType);
    }

    private void NoStore()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";
    }

    // ---------- Preferences ----------

    [HttpGet("{id:guid}/preferences")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<IReadOnlyList<PreferenceItem>> Preferences(Guid id, [FromQuery] bool includeInactive, CancellationToken ct) =>
        sender.Send(new GetPreferencesQuery(id, includeInactive), ct);

    [HttpPost("{id:guid}/preferences")]
    [HasPermission(Permissions.Guests.Update)]
    public async Task<IActionResult> AddPreference(Guid id, [FromBody] PreferenceRequest r, CancellationToken ct)
    {
        var prefId = await sender.Send(new AddPreferenceCommand(id, r), ct);
        return CreatedAtAction(nameof(Preferences), new { id }, new { id = prefId });
    }

    [HttpPost("{id:guid}/preferences/{preferenceId:guid}/deactivate")]
    [HasPermission(Permissions.Guests.Update)]
    public async Task<IActionResult> DeactivatePreference(Guid id, Guid preferenceId, CancellationToken ct)
    {
        await sender.Send(new DeactivatePreferenceCommand(id, preferenceId), ct);
        return NoContent();
    }

    // ---------- Communication log (append-only) ----------

    /// <summary>Newest first. search: subject or body.</summary>
    [HttpGet("{id:guid}/communications")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<PagedResponse<CommunicationItem>> Communications(Guid id, [FromQuery] ListQuery q, CancellationToken ct) =>
        sender.Send(new GetCommunicationsQuery { GuestId = id, Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search }, ct);

    [HttpPost("{id:guid}/communications")]
    [HasPermission(Permissions.Guests.Update)]
    public async Task<IActionResult> AddCommunication(Guid id, [FromBody] CommunicationRequest r, CancellationToken ct)
    {
        var entryId = await sender.Send(new AddCommunicationCommand(id, r), ct);
        return CreatedAtAction(nameof(Communications), new { id }, new { id = entryId });
    }

    // ---------- Loyalty ----------

    [HttpPut("{id:guid}/loyalty")]
    [HasPermission(Permissions.Guests.Update)]
    public async Task<IActionResult> UpdateLoyalty(Guid id, [FromBody] LoyaltyRequest r, CancellationToken ct)
    {
        await sender.Send(new UpdateLoyaltyCommand(id, r), ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/loyalty-notes")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<IReadOnlyList<LoyaltyNoteItem>> LoyaltyNotes(Guid id, [FromQuery] bool includeInactive, CancellationToken ct) =>
        sender.Send(new GetLoyaltyNotesQuery(id, includeInactive), ct);

    [HttpPost("{id:guid}/loyalty-notes")]
    [HasPermission(Permissions.Guests.Update)]
    public async Task<IActionResult> AddLoyaltyNote(Guid id, [FromBody] LoyaltyNoteRequest r, CancellationToken ct)
    {
        var noteId = await sender.Send(new AddLoyaltyNoteCommand(id, r), ct);
        return CreatedAtAction(nameof(LoyaltyNotes), new { id }, new { id = noteId });
    }

    [HttpPost("{id:guid}/loyalty-notes/{noteId:guid}/deactivate")]
    [HasPermission(Permissions.Guests.Update)]
    public async Task<IActionResult> DeactivateLoyaltyNote(Guid id, Guid noteId, CancellationToken ct)
    {
        await sender.Send(new DeactivateLoyaltyNoteCommand(id, noteId), ct);
        return NoContent();
    }

    // ---------- Stay history ----------

    /// <summary>Stay history (doc 5(b)). Empty until the reservations module is built; the response shape is final.</summary>
    [HttpGet("{id:guid}/stays")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<PagedResponse<GuestStayItem>> Stays(Guid id, [FromQuery] ListQuery q, CancellationToken ct) =>
        sender.Send(new GetGuestStaysQuery { GuestId = id, Page = q.Page, PageSize = q.PageSize }, ct);

    // ---------- Duplicates and merge ----------

    /// <summary>Pairs of active guests that look like duplicates, highest score first. minScore defaults to 40.</summary>
    [HttpGet("duplicates")]
    [HasPermission(Permissions.Guests.Merge)]
    public Task<PagedResponse<DuplicatePairItem>> Duplicates([FromQuery] DuplicateListQuery q, CancellationToken ct) =>
        sender.Send(new GetDuplicatePairsQuery { Page = q.Page, PageSize = q.PageSize, MinScore = q.MinScore }, ct);

    /// <summary>Marks a pair as "not a duplicate"; it no longer appears in the queue.</summary>
    [HttpPost("duplicates/dismiss")]
    [HasPermission(Permissions.Guests.Merge)]
    public async Task<IActionResult> Dismiss([FromBody] DismissDuplicateRequest r, CancellationToken ct)
    {
        await sender.Send(new DismissDuplicateCommand(r.GuestAId, r.GuestBId), ct);
        return NoContent();
    }

    /// <summary>Merges mergedGuestId into this guest (the survivor) in one audited transaction. There is no un-merge.</summary>
    [HttpPost("{id:guid}/merge")]
    [HasPermission(Permissions.Guests.Merge)]
    public Task<MergeGuestsResult> Merge(Guid id, [FromBody] MergeGuestsRequest r, CancellationToken ct) =>
        sender.Send(new MergeGuestsCommand(id, r), ct);
}

// ---------- Setup ----------

public abstract class LookupControllerBase(ISender sender, LookupKind kind) : ControllerBase
{
    /// <summary>Paged. sortBy: sortOrder (default), code, name. Filters: search, isActive.</summary>
    [HttpGet]
    [HasPermission(Permissions.Guests.Read)]
    public Task<PagedResponse<LookupItem>> List([FromQuery] GuestSetupListQuery q, CancellationToken ct) =>
        sender.Send(new GetLookupsQuery(kind) { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<LookupItem> Get(Guid id, CancellationToken ct) => sender.Send(new GetLookupQuery(kind, id), ct);

    [HttpPost]
    [HasPermission(Permissions.Guests.Setup)]
    [ProducesResponseType<LookupItem>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] LookupRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveLookupCommand(kind, null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetLookupQuery(kind, id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Guests.Setup)]
    public async Task<IActionResult> Update(Guid id, [FromBody] LookupRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveLookupCommand(kind, id, r), ct);
        return NoContent();
    }
}

/// <summary>Sources of business (doc 5(f)). Seeded with IBE, OTA, DIRECT, AFFILIATE and ASSOCIATION on first use.</summary>
[ApiController]
[Route("api/v1/sources-of-business")]
public sealed class SourcesOfBusinessController(ISender sender) : LookupControllerBase(sender, LookupKind.SourceOfBusiness);

/// <summary>Business segments (doc 5(g)). Seeded with Transient, Corporate, Group, Government and Leisure on first use.</summary>
[ApiController]
[Route("api/v1/business-segments")]
public sealed class BusinessSegmentsController(ISender sender) : LookupControllerBase(sender, LookupKind.BusinessSegment);

/// <summary>Geographic segments (doc 5(h)): named groups of countries; a country is in at most one segment.</summary>
[ApiController]
[Route("api/v1/geographical-segments")]
public sealed class GeographicalSegmentsController(ISender sender) : ControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.Guests.Read)]
    public Task<PagedResponse<GeographicalSegmentItem>> List([FromQuery] GuestSetupListQuery q, CancellationToken ct) =>
        sender.Send(new GetGeographicalSegmentsQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, IsActive = q.IsActive }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<GeographicalSegmentItem> Get(Guid id, CancellationToken ct) => sender.Send(new GetGeographicalSegmentQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Guests.Setup)]
    [ProducesResponseType<GeographicalSegmentItem>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] GeographicalSegmentRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveGeographicalSegmentCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetGeographicalSegmentQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Guests.Setup)]
    public async Task<IActionResult> Update(Guid id, [FromBody] GeographicalSegmentRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveGeographicalSegmentCommand(id, r), ct);
        return NoContent();
    }
}

/// <summary>Company and travel-agent profiles. Reading needs guests.read (the guest form links them); changes need guests.setup.</summary>
[ApiController]
[Route("api/v1/companies")]
public sealed class CompaniesController(ISender sender) : ControllerBase
{
    /// <summary>Paged. sortBy: name (default), code, type. Filters: search (code, name, contact, IATA), type, isActive.</summary>
    [HttpGet]
    [HasPermission(Permissions.Guests.Read)]
    public Task<PagedResponse<CompanyItem>> List([FromQuery] CompanyListQuery q, CancellationToken ct) =>
        sender.Send(new GetCompaniesQuery { Page = q.Page, PageSize = q.PageSize, SortBy = q.SortBy, SortDir = q.SortDir, Search = q.Search, Type = q.Type, IsActive = q.IsActive }, ct);

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Guests.Read)]
    public Task<CompanyDetail> Get(Guid id, CancellationToken ct) => sender.Send(new GetCompanyQuery(id), ct);

    [HttpPost]
    [HasPermission(Permissions.Guests.Setup)]
    [ProducesResponseType<CompanyDetail>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CompanyRequest r, CancellationToken ct)
    {
        var id = await sender.Send(new SaveCompanyCommand(null, r), ct);
        return CreatedAtAction(nameof(Get), new { id }, await sender.Send(new GetCompanyQuery(id), ct));
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Guests.Setup)]
    public async Task<IActionResult> Update(Guid id, [FromBody] CompanyRequest r, CancellationToken ct)
    {
        await sender.Send(new SaveCompanyCommand(id, r), ct);
        return NoContent();
    }
}
