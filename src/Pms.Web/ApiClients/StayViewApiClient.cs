using System.Globalization;
using Pms.Contracts.Billing;
using Pms.Contracts.StayView;

namespace Pms.Web.ApiClients;

/// <summary>Stay View: the room calendar, one booking's panel, and creating or changing a stay. Rules and prices are the API's.</summary>
public sealed class StayViewApiClient(HttpClient http) : ApiClientBase(http)
{
    private const string Base = "api/v1/stay-view";
    private static string? Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public Task<ApiResult<StayViewResponse>> GridAsync(StayViewQuery q, CancellationToken ct) =>
        GetAsync<StayViewResponse>(WithQuery(Base, ("from", Iso(q.From)), ("days", q.Days), ("roomTypeId", q.RoomTypeId), ("floor", q.Floor),
            ("status", q.Status), ("sourceOfBusinessId", q.SourceOfBusinessId)), ct);
    public Task<ApiResult<List<StaySearchResult>>> SearchAsync(string? term, CancellationToken ct) =>
        GetAsync<List<StaySearchResult>>(WithQuery($"{Base}/search", ("term", term)), ct);
    public Task<ApiResult<UnassignedStaysResponse>> UnassignedAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
        GetAsync<UnassignedStaysResponse>(WithQuery($"{Base}/unassigned", ("from", Iso(from)), ("to", Iso(to))), ct);
    public Task<ApiResult<StayDetailResponse>> DetailAsync(Guid id, CancellationToken ct) => GetAsync<StayDetailResponse>($"{Base}/bookings/{id}", ct);

    public Task<ApiResult<List<StayRateOption>>> RatesAsync(StayRatesRequest r, CancellationToken ct) => PostAsync<List<StayRateOption>>($"{Base}/rates", r, ct);
    public Task<ApiResult<StayBookingResponse>> CreateAsync(StayBookingRequest r, CancellationToken ct) => PostAsync<StayBookingResponse>($"{Base}/bookings", r, ct);
    public Task<ApiResult<StayChangeResult>> PreviewAsync(Guid id, StayChangeRequest r, CancellationToken ct) =>
        PostAsync<StayChangeResult>($"{Base}/bookings/{id}/change/preview", r, ct);
    public Task<ApiResult<StayChangeResult>> ChangeAsync(Guid id, StayChangeRequest r, CancellationToken ct) =>
        PostAsync<StayChangeResult>($"{Base}/bookings/{id}/change", r, ct);
    public Task<ApiResult<PostingResponse>> AddServiceAsync(Guid id, AddServiceRequest r, CancellationToken ct) =>
        PostAsync<PostingResponse>($"{Base}/bookings/{id}/services", r, ct);
    public Task<ApiResult<NoContent>> AddPaymentAsync(Guid id, AddPaymentRequest r, CancellationToken ct) =>
        PostAsync<NoContent>($"{Base}/bookings/{id}/payments", r, ct);
}
