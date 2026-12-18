using System.Globalization;
using Pms.Contracts.Common;
using Pms.Contracts.FrontDesk;
using Pms.Contracts.Reservations;

namespace Pms.Web.ApiClients;

// Front desk (doc 1(a)–(f)). Pre-checks, settlement rules and room choices are the API's; this client only calls it.

public sealed class FrontDeskApiClient(HttpClient http) : ApiClientBase(http)
{
    private const string Base = "api/v1/front-desk";
    private static string? Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public Task<ApiResult<FrontDeskDashboard>> DashboardAsync(CancellationToken ct) => GetAsync<FrontDeskDashboard>($"{Base}/dashboard", ct);

    public Task<ApiResult<PagedResponse<FrontDeskRow>>> ListAsync(FrontDeskListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<FrontDeskRow>>(WithQuery($"{Base}/lists", [("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy),
            ("sortDir", q.SortDir), ("search", q.Search), ("kind", q.Kind), ("date", Iso(q.Date)), ("unassigned", q.Unassigned), ("vip", q.Vip),
            ("groupId", q.GroupId), ("pending", q.Pending)]), ct);

    public Task<ApiResult<FrontDeskSettings>> SettingsAsync(CancellationToken ct) => GetAsync<FrontDeskSettings>($"{Base}/settings", ct);
    public Task<ApiResult<FrontDeskSettings>> UpdateSettingsAsync(UpdateFrontDeskSettingsRequest r, CancellationToken ct) =>
        PutAsync<FrontDeskSettings>($"{Base}/settings", r, ct);

    public Task<ApiResult<RoomSuggestionsResponse>> SuggestionsAsync(Guid reservationId, Guid lineId, bool includeUpgrades, CancellationToken ct) =>
        GetAsync<RoomSuggestionsResponse>($"{Base}/reservations/{reservationId}/rooms/{lineId}/suggestions?includeUpgrades={(includeUpgrades ? "true" : "false")}", ct);
    public Task<ApiResult<AssignRoomResponse>> AssignAsync(Guid reservationId, Guid lineId, AssignRoomRequest r, CancellationToken ct) =>
        PostAsync<AssignRoomResponse>($"{Base}/reservations/{reservationId}/rooms/{lineId}/assign", r, ct);
    public Task<ApiResult<NoContent>> UnassignAsync(Guid reservationId, Guid lineId, CancellationToken ct) =>
        PostAsync<NoContent>($"{Base}/reservations/{reservationId}/rooms/{lineId}/unassign", null, ct);
    public Task<ApiResult<AutoAssignResponse>> AutoAssignAsync(DateOnly? date, CancellationToken ct) =>
        PostAsync<AutoAssignResponse>($"{Base}/auto-assign", new AutoAssignRequest(date), ct);

    public Task<ApiResult<CheckInReport>> CheckInReportAsync(Guid id, CancellationToken ct) => GetAsync<CheckInReport>($"{Base}/reservations/{id}/check-in", ct);
    public Task<ApiResult<CheckInResponse>> CheckInAsync(Guid id, CheckInRequest r, CancellationToken ct) =>
        PostAsync<CheckInResponse>($"{Base}/reservations/{id}/check-in", r, ct);
    public Task<ApiResult<ApiFile>> RegistrationCardAsync(Guid id, CancellationToken ct) => GetFileAsync($"{Base}/reservations/{id}/registration-card", ct);

    public Task<ApiResult<CheckOutSummary>> CheckOutSummaryAsync(Guid id, CancellationToken ct) => GetAsync<CheckOutSummary>($"{Base}/reservations/{id}/check-out", ct);
    public Task<ApiResult<CheckOutResponse>> CheckOutAsync(Guid id, CheckOutRequest r, CancellationToken ct) =>
        PostAsync<CheckOutResponse>($"{Base}/reservations/{id}/check-out", r, ct);
    public Task<ApiResult<CheckOutResponse>> ExpressCheckOutAsync(Guid id, ExpressCheckOutRequest r, CancellationToken ct) =>
        PostAsync<CheckOutResponse>($"{Base}/reservations/{id}/express-check-out", r, ct);

    public Task<ApiResult<WalkInResponse>> WalkInAsync(WalkInRequest r, CancellationToken ct) => PostAsync<WalkInResponse>($"{Base}/walk-ins", r, ct);
    public Task<ApiResult<NoContent>> UndoNoShowAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<NoContent>($"{Base}/no-shows/{id}/undo", new ReasonRequest(reason), ct);

    public Task<ApiResult<NoContent>> SetHousekeepingStateAsync(Guid roomId, HousekeepingState state, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/rooms/{roomId}/housekeeping-state", new SetHousekeepingStateRequest(state), ct);
}
