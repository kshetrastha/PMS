using System.Globalization;
using System.Net.Http.Headers;
using Pms.Contracts.Common;
using Pms.Contracts.Housekeeping;

namespace Pms.Web.ApiClients;

// Rooms status, housekeeping tasks, inspections and maintenance (doc 3(a)). Status rules live in the API; this client only calls it.

public sealed class HousekeepingApiClient(HttpClient http) : ApiClientBase(http)
{
    private const string Base = "api/v1/housekeeping";
    private static string? Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public Task<ApiResult<RoomBoardResponse>> RoomsAsync(RoomBoardQuery q, CancellationToken ct) =>
        GetAsync<RoomBoardResponse>(WithQuery($"{Base}/rooms", [("floor", q.Floor), ("roomTypeId", q.RoomTypeId), ("occupancy", q.Occupancy),
            ("housekeeping", q.Housekeeping), ("operational", q.Operational), ("flag", q.Flag)]), ct);

    public Task<ApiResult<PagedResponse<RoomStatusEventDto>>> HistoryAsync(Guid roomId, ListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<RoomStatusEventDto>>(WithQuery($"{Base}/rooms/{roomId}/history", [("page", q.Page), ("pageSize", q.PageSize)]), ct);

    public Task<ApiResult<TaskBoardResponse>> BoardAsync(DateOnly? date, CancellationToken ct) => GetAsync<TaskBoardResponse>(WithQuery($"{Base}/board", [("date", Iso(date))]), ct);
    public Task<ApiResult<IReadOnlyList<HousekeepingTaskDto>>> MyTasksAsync(CancellationToken ct) => GetAsync<IReadOnlyList<HousekeepingTaskDto>>($"{Base}/my-tasks", ct);
    public Task<ApiResult<GenerateTasksResponse>> GenerateAsync(CancellationToken ct) => PostAsync<GenerateTasksResponse>($"{Base}/tasks/generate", null, ct);
    public Task<ApiResult<NoContent>> CreateTaskAsync(CreateTaskRequest r, CancellationToken ct) => PostAsync<NoContent>($"{Base}/tasks", r, ct);
    public Task<ApiResult<NoContent>> AssignAsync(Guid taskId, AssignTaskRequest r, CancellationToken ct) => PutAsync<NoContent>($"{Base}/tasks/{taskId}/assign", r, ct);
    public Task<ApiResult<NoContent>> PriorityAsync(Guid taskId, TaskPriority p, CancellationToken ct) =>
        PutAsync<NoContent>($"{Base}/tasks/{taskId}/priority", new SetTaskPriorityRequest(p), ct);
    public Task<ApiResult<NoContent>> CancelTaskAsync(Guid taskId, CancellationToken ct) => PostAsync<NoContent>($"{Base}/tasks/{taskId}/cancel", null, ct);
    public Task<ApiResult<HousekeepingTaskDto>> StartAsync(Guid taskId, CancellationToken ct) => PostAsync<HousekeepingTaskDto>($"{Base}/tasks/{taskId}/start", null, ct);
    public Task<ApiResult<HousekeepingTaskDto>> FinishAsync(Guid taskId, string? notes, CancellationToken ct) =>
        PostAsync<HousekeepingTaskDto>($"{Base}/tasks/{taskId}/finish", new TaskNoteRequest(notes), ct);
    public Task<ApiResult<HousekeepingTaskDto>> DndAsync(Guid taskId, string? notes, CancellationToken ct) =>
        PostAsync<HousekeepingTaskDto>($"{Base}/tasks/{taskId}/dnd", new TaskNoteRequest(notes), ct);
    public Task<ApiResult<HousekeepingTaskDto>> SkipAsync(Guid taskId, string reason, CancellationToken ct) =>
        PostAsync<HousekeepingTaskDto>($"{Base}/tasks/{taskId}/skip", new TaskReasonRequest(reason), ct);
    public Task<ApiResult<IReadOnlyList<AttendantDto>>> AttendantsAsync(CancellationToken ct) => GetAsync<IReadOnlyList<AttendantDto>>($"{Base}/attendants", ct);

    public Task<ApiResult<IReadOnlyList<InspectionQueueItem>>> InspectionsAsync(CancellationToken ct) => GetAsync<IReadOnlyList<InspectionQueueItem>>($"{Base}/inspections", ct);
    public Task<ApiResult<InspectResponse>> InspectAsync(InspectRequest r, CancellationToken ct) => PostAsync<InspectResponse>($"{Base}/inspections", r, ct);

    public Task<ApiResult<PagedResponse<MaintenanceTicketRow>>> TicketsAsync(MaintenanceListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<MaintenanceTicketRow>>(WithQuery($"{Base}/maintenance", [("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy),
            ("sortDir", q.SortDir), ("search", q.Search), ("status", q.Status), ("openOnly", q.OpenOnly), ("priority", q.Priority), ("category", q.Category),
            ("roomId", q.RoomId), ("assignedToUserId", q.AssignedToUserId)]), ct);
    public Task<ApiResult<MaintenanceTicketDetail>> TicketAsync(Guid id, CancellationToken ct) => GetAsync<MaintenanceTicketDetail>($"{Base}/maintenance/{id}", ct);
    public Task<ApiResult<MaintenanceCreatedResponse>> CreateTicketAsync(CreateMaintenanceRequest r, CancellationToken ct) =>
        PostAsync<MaintenanceCreatedResponse>($"{Base}/maintenance", r, ct);
    public Task<ApiResult<NoContent>> UpdateTicketAsync(Guid id, UpdateMaintenanceRequest r, CancellationToken ct) => PutAsync<NoContent>($"{Base}/maintenance/{id}", r, ct);
    public Task<ApiResult<NoContent>> AssignTicketAsync(Guid id, AssignMaintenanceRequest r, CancellationToken ct) => PutAsync<NoContent>($"{Base}/maintenance/{id}/assign", r, ct);
    public Task<ApiResult<NoContent>> TicketStatusAsync(Guid id, MaintenanceStatusRequest r, CancellationToken ct) => PutAsync<NoContent>($"{Base}/maintenance/{id}/status", r, ct);
    public Task<ApiResult<NoContent>> ResolveAsync(Guid id, string resolution, CancellationToken ct) =>
        PostAsync<NoContent>($"{Base}/maintenance/{id}/resolve", new ResolveMaintenanceRequest(resolution), ct);
    public Task<ApiResult<NoContent>> CloseAsync(Guid id, string? note, CancellationToken ct) => PostAsync<NoContent>($"{Base}/maintenance/{id}/close", new TaskNoteRequest(note), ct);
    public Task<ApiResult<NoContent>> CancelTicketAsync(Guid id, string? note, CancellationToken ct) => PostAsync<NoContent>($"{Base}/maintenance/{id}/cancel", new TaskNoteRequest(note), ct);
    public Task<ApiResult<NoContent>> BlockAsync(Guid id, BlockRoomRequest r, CancellationToken ct) => PostAsync<NoContent>($"{Base}/maintenance/{id}/block", r, ct);
    public Task<ApiResult<NoContent>> UnblockAsync(Guid id, string? note, CancellationToken ct) => PostAsync<NoContent>($"{Base}/maintenance/{id}/unblock", new TaskNoteRequest(note), ct);

    public Task<ApiResult<NoContent>> AddPhotoAsync(Guid id, byte[] content, string fileName, string? contentType, CancellationToken ct)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
        form.Add(file, "photo", string.IsNullOrWhiteSpace(fileName) ? "photo" : Path.GetFileName(fileName));
        return SendFormAsync<NoContent>(HttpMethod.Post, $"{Base}/maintenance/{id}/photos", form, ct);
    }

    public Task<ApiResult<ApiFile>> PhotoAsync(Guid id, Guid photoId, CancellationToken ct) => GetFileAsync($"{Base}/maintenance/{id}/photos/{photoId}", ct);

    public Task<ApiResult<NoContent>> SetStateAsync(Guid roomId, Contracts.FrontDesk.HousekeepingState state, CancellationToken ct) =>
        PostAsync<NoContent>($"api/v1/rooms/{roomId}/housekeeping-state", new Contracts.FrontDesk.SetHousekeepingStateRequest(state), ct);

    public Task<ApiResult<HousekeepingSettings>> SettingsAsync(CancellationToken ct) => GetAsync<HousekeepingSettings>($"{Base}/settings", ct);
    public Task<ApiResult<HousekeepingSettings>> UpdateSettingsAsync(UpdateHousekeepingSettingsRequest r, CancellationToken ct) =>
        PutAsync<HousekeepingSettings>($"{Base}/settings", r, ct);
}

/// <summary>Mid-stay changes on a reservation (doc 3(c)): front desk moves, extensions and late check-outs; split rates and the change log.</summary>
public sealed class StayChangesApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<MoveRoomResponse>> MoveAsync(Guid id, Guid lineId, MoveRoomRequest r, CancellationToken ct) =>
        PostAsync<MoveRoomResponse>($"api/v1/front-desk/reservations/{id}/rooms/{lineId}/move", r, ct);
    public Task<ApiResult<ExtensionQuote>> ExtensionQuoteAsync(Guid id, DateOnly newDeparture, Guid? ratePlanId, CancellationToken ct) =>
        GetAsync<ExtensionQuote>(WithQuery($"api/v1/front-desk/reservations/{id}/extend/quote",
            [("newDeparture", newDeparture.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("ratePlanId", ratePlanId)]), ct);
    public Task<ApiResult<ExtendStayResponse>> ExtendAsync(Guid id, ExtendStayRequest r, CancellationToken ct) =>
        PostAsync<ExtendStayResponse>($"api/v1/front-desk/reservations/{id}/extend", r, ct);
    public Task<ApiResult<LateCheckOutResponse>> LateCheckOutAsync(Guid id, LateCheckOutRequest r, CancellationToken ct) =>
        PutAsync<LateCheckOutResponse>($"api/v1/front-desk/reservations/{id}/late-check-out", r, ct);
    public Task<ApiResult<ChangeNightRatesResponse>> ChangeRatesAsync(Guid id, Guid lineId, ChangeNightRatesRequest r, CancellationToken ct) =>
        PutAsync<ChangeNightRatesResponse>($"api/v1/reservations/{id}/rooms/{lineId}/rates", r, ct);
    public Task<ApiResult<IReadOnlyList<NightRateSegmentDto>>> RateSegmentsAsync(Guid id, CancellationToken ct) =>
        GetAsync<IReadOnlyList<NightRateSegmentDto>>($"api/v1/reservations/{id}/rate-segments", ct);
    public Task<ApiResult<IReadOnlyList<StayChangeDto>>> StayChangesAsync(Guid id, CancellationToken ct) =>
        GetAsync<IReadOnlyList<StayChangeDto>>($"api/v1/reservations/{id}/stay-changes", ct);
}
