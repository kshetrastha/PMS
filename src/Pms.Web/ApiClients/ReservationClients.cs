using System.Globalization;
using System.Net.Http.Headers;
using Pms.Contracts.Common;
using Pms.Contracts.Reservations;

namespace Pms.Web.ApiClients;

// Reservations and inventory (doc 2(a)–(d), 2(g), 8(e), 8(f)). All calls carry X-Property-Id through BearerTokenHandler.

public sealed class ReservationsApiClient(HttpClient http) : ApiClientBase(http)
{
    private static string? Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string List(string path, ListQuery q, params (string, object?)[] extra) =>
        WithQuery(path, [("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search), .. extra]);

    // Availability
    public Task<ApiResult<AvailabilityResponse>> AvailabilityAsync(AvailabilityQuery q, CancellationToken ct) =>
        GetAsync<AvailabilityResponse>(WithQuery("api/v1/availability", ("from", Iso(q.From)), ("to", Iso(q.To)), ("roomTypeId", q.RoomTypeId),
            ("channelId", q.ChannelId), ("groupId", q.GroupId)), ct);
    public Task<ApiResult<AvailabilitySearchResponse>> SearchAsync(AvailabilitySearchRequest r, CancellationToken ct) =>
        PostAsync<AvailabilitySearchResponse>("api/v1/availability/search", r, ct);

    // Reservations
    public Task<ApiResult<PagedResponse<ReservationListItem>>> ListAsync(ReservationListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<ReservationListItem>>(List("api/v1/reservations", q, ("status", q.Status),
            ("arrivalFrom", Iso(q.ArrivalFrom)), ("arrivalTo", Iso(q.ArrivalTo)), ("departureFrom", Iso(q.DepartureFrom)), ("departureTo", Iso(q.DepartureTo)),
            ("bookedFrom", Iso(q.BookedFrom)), ("bookedTo", Iso(q.BookedTo)), ("sourceOfBusinessId", q.SourceOfBusinessId),
            ("businessSegmentId", q.BusinessSegmentId), ("channelId", q.ChannelId), ("groupId", q.GroupId), ("guestId", q.GuestId)), ct);
    public Task<ApiResult<ReservationResponse>> GetAsync(Guid id, CancellationToken ct) => GetAsync<ReservationResponse>($"api/v1/reservations/{id}", ct);
    public Task<ApiResult<CreateReservationResponse>> CreateAsync(CreateReservationRequest r, CancellationToken ct) =>
        PostAsync<CreateReservationResponse>("api/v1/reservations", r, ct);
    public Task<ApiResult<NoContent>> UpdateAsync(Guid id, UpdateReservationRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/reservations/{id}", r, ct);
    public Task<ApiResult<NoContent>> ConfirmAsync(Guid id, string? reason, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/reservations/{id}/confirm", new ConfirmReservationRequest(reason), ct);
    public Task<ApiResult<CancellationQuoteResponse>> CancelAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<CancellationQuoteResponse>($"api/v1/reservations/{id}/cancel", new ReasonRequest(reason), ct);
    public Task<ApiResult<NoContent>> NoShowAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/reservations/{id}/no-show", new ReasonRequest(reason), ct);
    public Task<ApiResult<NoContent>> ReinstateAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/reservations/{id}/reinstate", new ReasonRequest(reason), ct);
    public Task<ApiResult<CancellationQuoteResponse>> CancellationQuoteAsync(Guid id, CancellationToken ct) =>
        PostAsync<CancellationQuoteResponse>($"api/v1/reservations/{id}/cancellation-quote", null, ct);

    // Groups
    public Task<ApiResult<PagedResponse<GroupListItem>>> GroupsAsync(GroupListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<GroupListItem>>(List("api/v1/groups", q, ("status", q.Status), ("arrivalFrom", Iso(q.ArrivalFrom)), ("arrivalTo", Iso(q.ArrivalTo))), ct);
    public Task<ApiResult<GroupResponse>> GroupAsync(Guid id, CancellationToken ct) => GetAsync<GroupResponse>($"api/v1/groups/{id}", ct);
    public Task<ApiResult<GroupResponse>> CreateGroupAsync(GroupRequest r, CancellationToken ct) => PostAsync<GroupResponse>("api/v1/groups", r, ct);
    public Task<ApiResult<NoContent>> UpdateGroupAsync(Guid id, GroupRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/groups/{id}", r, ct);
    public Task<ApiResult<GroupPickupResponse>> SetBlocksAsync(Guid id, GroupBlocksRequest r, CancellationToken ct) =>
        PutAsync<GroupPickupResponse>($"api/v1/groups/{id}/blocks", r, ct);
    public Task<ApiResult<GroupPickupResponse>> PickupAsync(Guid id, CancellationToken ct) => GetAsync<GroupPickupResponse>($"api/v1/groups/{id}/pickup", ct);
    public Task<ApiResult<RoomingListPreviewResponse>> PreviewRoomingListAsync(Guid id, byte[] csv, string fileName, CancellationToken ct) =>
        SendFormAsync<RoomingListPreviewResponse>(HttpMethod.Post, $"api/v1/groups/{id}/rooming-list/preview", Csv(csv, fileName), ct);
    public Task<ApiResult<RoomingListCommitResponse>> CommitRoomingListAsync(Guid id, byte[] csv, string fileName, CancellationToken ct) =>
        SendFormAsync<RoomingListCommitResponse>(HttpMethod.Post, $"api/v1/groups/{id}/rooming-list/commit", Csv(csv, fileName), ct);
    public Task<ApiResult<NoContent>> ReleaseGroupAsync(Guid id, CancellationToken ct) => PostAsync<NoContent>($"api/v1/groups/{id}/release", null, ct);
    public Task<ApiResult<NoContent>> CancelGroupAsync(Guid id, CancellationToken ct) => PostAsync<NoContent>($"api/v1/groups/{id}/cancel", null, ct);

    private static MultipartFormDataContent Csv(byte[] csv, string fileName)
    {
        var file = new ByteArrayContent(csv);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        return new MultipartFormDataContent { { file, "File", string.IsNullOrWhiteSpace(fileName) ? "rooming-list.csv" : Path.GetFileName(fileName) } };
    }

    // Holds
    public Task<ApiResult<PagedResponse<HoldListItem>>> HoldsAsync(HoldListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<HoldListItem>>(List("api/v1/holds", q, ("status", q.Status), ("roomTypeId", q.RoomTypeId), ("from", Iso(q.From)), ("to", Iso(q.To))), ct);
    public Task<ApiResult<IdResponse>> CreateHoldAsync(HoldRequest r, CancellationToken ct) => PostAsync<IdResponse>("api/v1/holds", r, ct);
    public Task<ApiResult<NoContent>> ReleaseHoldAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/holds/{id}/release", new ReasonRequest(reason), ct);

    // Waitlist and lost demand
    public Task<ApiResult<PagedResponse<WaitlistItem>>> WaitlistAsync(WaitlistListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<WaitlistItem>>(List("api/v1/waitlist", q, ("status", q.Status), ("roomTypeId", q.RoomTypeId), ("from", Iso(q.From)), ("to", Iso(q.To))), ct);
    public Task<ApiResult<IdResponse>> CreateWaitlistAsync(WaitlistRequest r, CancellationToken ct) => PostAsync<IdResponse>("api/v1/waitlist", r, ct);
    public Task<ApiResult<NoContent>> SetWaitlistStatusAsync(Guid id, WaitlistStatusRequest r, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/waitlist/{id}/status", r, ct);
    public Task<ApiResult<PagedResponse<LostDemandItem>>> LostDemandAsync(LostDemandListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<LostDemandItem>>(List("api/v1/lost-demand", q, ("kind", q.Kind), ("reason", q.Reason), ("from", Iso(q.From)), ("to", Iso(q.To))), ct);
    public Task<ApiResult<IdResponse>> RecordLostDemandAsync(LostDemandRequest r, CancellationToken ct) => PostAsync<IdResponse>("api/v1/lost-demand", r, ct);

    // Channel allocations
    public Task<ApiResult<ChannelAllocationGridResponse>> AllocationsAsync(ChannelAllocationQuery q, CancellationToken ct) =>
        GetAsync<ChannelAllocationGridResponse>(WithQuery("api/v1/channel-allocations", ("channelId", q.ChannelId), ("from", Iso(q.From)), ("to", Iso(q.To))), ct);
    public Task<ApiResult<SetChannelAllocationsResponse>> SetAllocationsAsync(SetChannelAllocationsRequest r, CancellationToken ct) =>
        PutAsync<SetChannelAllocationsResponse>("api/v1/channel-allocations", r, ct);
}

/// <summary>The <c>{ id }</c> body of a 201 from the holds, waitlist and lost-demand endpoints.</summary>
public sealed record IdResponse(Guid Id);
