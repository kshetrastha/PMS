using Pms.Contracts.Common;
using Pms.Contracts.Rooms;

namespace Pms.Web.ApiClients;

// Property module clients (doc 7, 8(a)(b)). All calls carry X-Property-Id through BearerTokenHandler.

public sealed class RoomTypesApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<PagedResponse<RoomTypeListItem>>> ListAsync(RoomTypeListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<RoomTypeListItem>>(WithQuery("api/v1/room-types",
            ("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search), ("isActive", q.IsActive)), ct);

    public Task<ApiResult<RoomTypeDetail>> GetAsync(Guid id, CancellationToken ct) => GetAsync<RoomTypeDetail>($"api/v1/room-types/{id}", ct);
    public Task<ApiResult<RoomTypeDetail>> CreateAsync(CreateRoomTypeRequest request, CancellationToken ct) => PostAsync<RoomTypeDetail>("api/v1/room-types", request, ct);
    public Task<ApiResult<NoContent>> UpdateAsync(Guid id, UpdateRoomTypeRequest request, CancellationToken ct) => PutAsync<NoContent>($"api/v1/room-types/{id}", request, ct);
}

public sealed class AmenitiesApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<PagedResponse<AmenityItem>>> ListAsync(MasterListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<AmenityItem>>(WithQuery("api/v1/amenities",
            ("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search), ("isActive", q.IsActive)), ct);

    public Task<ApiResult<AmenityItem>> GetAsync(Guid id, CancellationToken ct) => GetAsync<AmenityItem>($"api/v1/amenities/{id}", ct);
    public Task<ApiResult<AmenityItem>> CreateAsync(AmenityRequest request, CancellationToken ct) => PostAsync<AmenityItem>("api/v1/amenities", request, ct);
    public Task<ApiResult<NoContent>> UpdateAsync(Guid id, AmenityRequest request, CancellationToken ct) => PutAsync<NoContent>($"api/v1/amenities/{id}", request, ct);
}

public sealed class RoomAttributesApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<PagedResponse<RoomAttributeItem>>> ListAsync(MasterListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<RoomAttributeItem>>(WithQuery("api/v1/room-attributes",
            ("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search), ("isActive", q.IsActive)), ct);

    public Task<ApiResult<RoomAttributeItem>> GetAsync(Guid id, CancellationToken ct) => GetAsync<RoomAttributeItem>($"api/v1/room-attributes/{id}", ct);
    public Task<ApiResult<RoomAttributeItem>> CreateAsync(RoomAttributeRequest request, CancellationToken ct) => PostAsync<RoomAttributeItem>("api/v1/room-attributes", request, ct);
    public Task<ApiResult<NoContent>> UpdateAsync(Guid id, RoomAttributeRequest request, CancellationToken ct) => PutAsync<NoContent>($"api/v1/room-attributes/{id}", request, ct);
}

public sealed class RoomsApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<PagedResponse<RoomListItem>>> ListAsync(RoomListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<RoomListItem>>(WithQuery("api/v1/rooms",
            ("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search),
            ("floor", q.Floor), ("roomTypeId", q.RoomTypeId), ("status", q.Status), ("attributeId", q.AttributeId), ("isActive", q.IsActive)), ct);

    public Task<ApiResult<RoomDetail>> GetAsync(Guid id, CancellationToken ct) => GetAsync<RoomDetail>($"api/v1/rooms/{id}", ct);
    public Task<ApiResult<RoomDetail>> CreateAsync(CreateRoomRequest request, CancellationToken ct) => PostAsync<RoomDetail>("api/v1/rooms", request, ct);
    public Task<ApiResult<NoContent>> UpdateAsync(Guid id, UpdateRoomRequest request, CancellationToken ct) => PutAsync<NoContent>($"api/v1/rooms/{id}", request, ct);
    public Task<ApiResult<BulkCreateRoomsResponse>> BulkCreateAsync(BulkCreateRoomsRequest request, CancellationToken ct) =>
        PostAsync<BulkCreateRoomsResponse>("api/v1/rooms/bulk", request, ct);

    public Task<ApiResult<List<RoomStatusPeriodDto>>> GetStatusPeriodsAsync(Guid roomId, CancellationToken ct) =>
        GetAsync<List<RoomStatusPeriodDto>>($"api/v1/rooms/{roomId}/status-periods", ct);
    public Task<ApiResult<NoContent>> SetStatusAsync(Guid roomId, SetRoomStatusRequest request, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/rooms/{roomId}/status-periods", request, ct);
    public Task<ApiResult<NoContent>> ReleaseStatusAsync(Guid roomId, Guid periodId, string? note, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/rooms/{roomId}/status-periods/{periodId}/release", new ReleaseRoomStatusRequest(note), ct);
}
