using System.Globalization;
using System.Net.Http.Headers;
using Pms.Contracts.Common;
using Pms.Contracts.Guests;

namespace Pms.Web.ApiClients;

// Guest profiles (doc 5(a)–(h), 8(d)). All calls carry X-Property-Id through BearerTokenHandler.

public sealed class GuestsApiClient(HttpClient http) : ApiClientBase(http)
{
    private static string ListUrl(string path, ListQuery q, params (string, object?)[] extra) =>
        WithQuery(path, [("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search), .. extra]);

    // Guests
    public Task<ApiResult<PagedResponse<GuestListItem>>> ListAsync(GuestListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<GuestListItem>>(ListUrl("api/v1/guests", q, ("companyId", q.CompanyId), ("vipLevel", q.VipLevel), ("isActive", q.IsActive)), ct);
    /// <summary>A POST so the document number never appears in a URL.</summary>
    public Task<ApiResult<IReadOnlyList<GuestListItem>>> FindByDocumentAsync(string number, CancellationToken ct) =>
        PostAsync<IReadOnlyList<GuestListItem>>("api/v1/guests/find-by-document", new FindByDocumentRequest(number), ct);
    public Task<ApiResult<GuestDetail>> GetAsync(Guid id, CancellationToken ct) => GetAsync<GuestDetail>($"api/v1/guests/{id}", ct);
    public Task<ApiResult<GuestSaveResult>> CreateAsync(GuestRequest r, CancellationToken ct) => PostAsync<GuestSaveResult>("api/v1/guests", r, ct);
    public Task<ApiResult<GuestSaveResult>> UpdateAsync(Guid id, GuestRequest r, CancellationToken ct) => PutAsync<GuestSaveResult>($"api/v1/guests/{id}", r, ct);
    public Task<ApiResult<IReadOnlyList<PossibleDuplicate>>> DuplicateCheckAsync(Guid? id, GuestRequest r, CancellationToken ct) =>
        PostAsync<IReadOnlyList<PossibleDuplicate>>(WithQuery("api/v1/guests/duplicate-check", ("id", id)), r, ct);

    // Identity documents
    public Task<ApiResult<IReadOnlyList<IdentityDocumentItem>>> DocumentsAsync(Guid guestId, bool includeInactive, CancellationToken ct) =>
        GetAsync<IReadOnlyList<IdentityDocumentItem>>(WithQuery($"api/v1/guests/{guestId}/documents", ("includeInactive", includeInactive)), ct);
    public Task<ApiResult<IdentityDocumentItem>> AddDocumentAsync(Guid guestId, IdentityDocumentRequest r, UploadedScan? scan, CancellationToken ct) =>
        SendFormAsync<IdentityDocumentItem>(HttpMethod.Post, $"api/v1/guests/{guestId}/documents", Form(r, scan), ct);
    public Task<ApiResult<NoContent>> UpdateDocumentAsync(Guid guestId, Guid docId, IdentityDocumentRequest r, UploadedScan? scan, CancellationToken ct) =>
        SendFormAsync<NoContent>(HttpMethod.Put, $"api/v1/guests/{guestId}/documents/{docId}", Form(r, scan), ct);
    public Task<ApiResult<NoContent>> DeactivateDocumentAsync(Guid guestId, Guid docId, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/guests/{guestId}/documents/{docId}/deactivate", null, ct);
    public Task<ApiResult<RevealedDocumentNumber>> RevealNumberAsync(Guid guestId, Guid docId, CancellationToken ct) =>
        GetAsync<RevealedDocumentNumber>($"api/v1/guests/{guestId}/documents/{docId}/number", ct);
    public Task<ApiResult<ApiFile>> DocumentImageAsync(Guid guestId, Guid docId, bool download, CancellationToken ct) =>
        GetFileAsync(WithQuery($"api/v1/guests/{guestId}/documents/{docId}/image", ("download", download)), ct);

    // Preferences, communication, loyalty, stays
    public Task<ApiResult<IReadOnlyList<PreferenceItem>>> PreferencesAsync(Guid guestId, CancellationToken ct) =>
        GetAsync<IReadOnlyList<PreferenceItem>>($"api/v1/guests/{guestId}/preferences", ct);
    public Task<ApiResult<NoContent>> AddPreferenceAsync(Guid guestId, PreferenceRequest r, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/guests/{guestId}/preferences", r, ct);
    public Task<ApiResult<NoContent>> DeactivatePreferenceAsync(Guid guestId, Guid prefId, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/guests/{guestId}/preferences/{prefId}/deactivate", null, ct);
    public Task<ApiResult<PagedResponse<CommunicationItem>>> CommunicationsAsync(Guid guestId, ListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<CommunicationItem>>(ListUrl($"api/v1/guests/{guestId}/communications", q), ct);
    public Task<ApiResult<NoContent>> AddCommunicationAsync(Guid guestId, CommunicationRequest r, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/guests/{guestId}/communications", r, ct);
    public Task<ApiResult<NoContent>> UpdateLoyaltyAsync(Guid guestId, LoyaltyRequest r, CancellationToken ct) =>
        PutAsync<NoContent>($"api/v1/guests/{guestId}/loyalty", r, ct);
    public Task<ApiResult<IReadOnlyList<LoyaltyNoteItem>>> LoyaltyNotesAsync(Guid guestId, CancellationToken ct) =>
        GetAsync<IReadOnlyList<LoyaltyNoteItem>>($"api/v1/guests/{guestId}/loyalty-notes", ct);
    public Task<ApiResult<NoContent>> AddLoyaltyNoteAsync(Guid guestId, LoyaltyNoteRequest r, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/guests/{guestId}/loyalty-notes", r, ct);
    public Task<ApiResult<NoContent>> DeactivateLoyaltyNoteAsync(Guid guestId, Guid noteId, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/guests/{guestId}/loyalty-notes/{noteId}/deactivate", null, ct);
    public Task<ApiResult<PagedResponse<GuestStayItem>>> StaysAsync(Guid guestId, ListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<GuestStayItem>>(ListUrl($"api/v1/guests/{guestId}/stays", q), ct);

    // Duplicates and merge
    public Task<ApiResult<PagedResponse<DuplicatePairItem>>> DuplicatesAsync(DuplicateListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<DuplicatePairItem>>(ListUrl("api/v1/guests/duplicates", q, ("minScore", q.MinScore)), ct);
    public Task<ApiResult<NoContent>> DismissAsync(DismissDuplicateRequest r, CancellationToken ct) => PostAsync<NoContent>("api/v1/guests/duplicates/dismiss", r, ct);
    public Task<ApiResult<MergeGuestsResult>> MergeAsync(Guid survivorId, MergeGuestsRequest r, CancellationToken ct) =>
        PostAsync<MergeGuestsResult>($"api/v1/guests/{survivorId}/merge", r, ct);

    // Setup
    public Task<ApiResult<PagedResponse<LookupItem>>> LookupsAsync(string path, GuestSetupListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<LookupItem>>(ListUrl($"api/v1/{path}", q, ("isActive", q.IsActive)), ct);
    public Task<ApiResult<LookupItem>> LookupAsync(string path, Guid id, CancellationToken ct) => GetAsync<LookupItem>($"api/v1/{path}/{id}", ct);
    public Task<ApiResult<LookupItem>> CreateLookupAsync(string path, LookupRequest r, CancellationToken ct) => PostAsync<LookupItem>($"api/v1/{path}", r, ct);
    public Task<ApiResult<NoContent>> UpdateLookupAsync(string path, Guid id, LookupRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/{path}/{id}", r, ct);

    public Task<ApiResult<PagedResponse<GeographicalSegmentItem>>> GeoSegmentsAsync(GuestSetupListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<GeographicalSegmentItem>>(ListUrl("api/v1/geographical-segments", q, ("isActive", q.IsActive)), ct);
    public Task<ApiResult<GeographicalSegmentItem>> GeoSegmentAsync(Guid id, CancellationToken ct) => GetAsync<GeographicalSegmentItem>($"api/v1/geographical-segments/{id}", ct);
    public Task<ApiResult<GeographicalSegmentItem>> CreateGeoSegmentAsync(GeographicalSegmentRequest r, CancellationToken ct) =>
        PostAsync<GeographicalSegmentItem>("api/v1/geographical-segments", r, ct);
    public Task<ApiResult<NoContent>> UpdateGeoSegmentAsync(Guid id, GeographicalSegmentRequest r, CancellationToken ct) =>
        PutAsync<NoContent>($"api/v1/geographical-segments/{id}", r, ct);

    public Task<ApiResult<PagedResponse<CompanyItem>>> CompaniesAsync(CompanyListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<CompanyItem>>(ListUrl("api/v1/companies", q, ("type", q.Type), ("isActive", q.IsActive)), ct);
    public Task<ApiResult<CompanyDetail>> CompanyAsync(Guid id, CancellationToken ct) => GetAsync<CompanyDetail>($"api/v1/companies/{id}", ct);
    public Task<ApiResult<CompanyDetail>> CreateCompanyAsync(CompanyRequest r, CancellationToken ct) => PostAsync<CompanyDetail>("api/v1/companies", r, ct);
    public Task<ApiResult<NoContent>> UpdateCompanyAsync(Guid id, CompanyRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/companies/{id}", r, ct);

    private static MultipartFormDataContent Form(IdentityDocumentRequest r, UploadedScan? scan)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(r.Type.ToString()), "Type" },
            { new StringContent(r.IssuingCountryCode), "IssuingCountryCode" },
            { new StringContent(r.Version.ToString(CultureInfo.InvariantCulture)), "Version" },
        };
        if (r.ExpiryDate is { } expiry) form.Add(new StringContent(expiry.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), "ExpiryDate");
        if (!string.IsNullOrWhiteSpace(r.Number)) form.Add(new StringContent(r.Number), "Number");
        if (scan is not null)
        {
            var file = new ByteArrayContent(scan.Content);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(file, "Image", "scan");
        }
        return form;
    }
}

/// <summary>A scan received by the Web site and forwarded to the API without being stored.</summary>
public sealed record UploadedScan(byte[] Content);
