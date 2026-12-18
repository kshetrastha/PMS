using System.Globalization;
using Pms.Contracts.Common;
using Pms.Contracts.Reporting;

namespace Pms.Web.ApiClients;

// Night audit, KPIs, reports, exports, shift handovers and the housekeeping room count (Phase 8). Every figure, rule and file is the API's;
// this client only calls it.

public sealed class ReportingApiClient(HttpClient http) : ApiClientBase(http)
{
    private const string Audit = "api/v1/night-audit";
    private static string? Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ---------- Night audit ----------
    public Task<ApiResult<NightAuditStatus>> AuditStatusAsync(CancellationToken ct) => GetAsync<NightAuditStatus>($"{Audit}/status", ct);
    public Task<ApiResult<AuditRunSummary>> StartAuditAsync(string? overrideReason, CancellationToken ct) =>
        PostAsync<AuditRunSummary>($"{Audit}/runs", new StartAuditRequest(overrideReason), ct);
    public Task<ApiResult<AuditRunDetails>> AuditRunAsync(Guid id, CancellationToken ct) => GetAsync<AuditRunDetails>($"{Audit}/runs/{id}", ct);
    public Task<ApiResult<AuditRunSummary>> ResumeAuditAsync(Guid id, CancellationToken ct) => PostAsync<AuditRunSummary>($"{Audit}/runs/{id}/resume", null, ct);
    public Task<ApiResult<AuditRunSummary>> OverrideAuditAsync(Guid id, string reason, CancellationToken ct) =>
        PostAsync<AuditRunSummary>($"{Audit}/runs/{id}/override", new OverrideAuditRequest(reason), ct);
    public Task<ApiResult<ApiFile>> AuditPackAsync(Guid id, CancellationToken ct) => GetFileAsync($"{Audit}/runs/{id}/pack", ct);
    public Task<ApiResult<PagedResponse<AuditRunSummary>>> AuditRunsAsync(AuditRunListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<AuditRunSummary>>(WithQuery($"{Audit}/runs", [("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy),
            ("sortDir", q.SortDir), ("from", Iso(q.From)), ("to", Iso(q.To)), ("status", q.Status)]), ct);
    public Task<ApiResult<AuditSettings>> AuditSettingsAsync(CancellationToken ct) => GetAsync<AuditSettings>($"{Audit}/settings", ct);
    public Task<ApiResult<AuditSettings>> UpdateAuditSettingsAsync(AuditSettings s, CancellationToken ct) => PutAsync<AuditSettings>($"{Audit}/settings", s, ct);

    // ---------- KPIs ----------
    public Task<ApiResult<KpiDashboard>> DashboardAsync(CancellationToken ct) => GetAsync<KpiDashboard>("api/v1/kpis/dashboard", ct);
    public Task<ApiResult<KpiReport>> KpisAsync(KpiQuery q, CancellationToken ct) =>
        GetAsync<KpiReport>(WithQuery("api/v1/kpis", [("from", Iso(q.From)), ("to", Iso(q.To)), ("groupBy", q.GroupBy), ("compare", q.Compare)]), ct);

    // ---------- Reports ----------
    public Task<ApiResult<IReadOnlyList<ReportInfo>>> CatalogAsync(CancellationToken ct) => GetAsync<IReadOnlyList<ReportInfo>>("api/v1/reports", ct);
    public Task<ApiResult<ReportResult>> ReportAsync(string name, ReportQuery q, CancellationToken ct) => GetAsync<ReportResult>(ReportUrl(name, q, null), ct);
    public Task<ApiResult<ApiFile>> ExportAsync(string name, ReportQuery q, ExportFormat format, CancellationToken ct) => GetFileAsync(ReportUrl(name, q, format), ct);

    private static string ReportUrl(string name, ReportQuery q, ExportFormat? format) =>
        WithQuery($"api/v1/reports/{Uri.EscapeDataString(name)}" + (format is null ? "" : "/export"),
        [
            ("format", format), ("page", format is null ? q.Page : null), ("pageSize", format is null ? q.PageSize : null), ("sortBy", q.SortBy),
            ("sortDir", q.SortDir), ("search", q.Search), ("from", Iso(q.From)), ("to", Iso(q.To)), ("date", Iso(q.Date)), ("roomTypeId", q.RoomTypeId),
            ("status", q.Status), ("groupBy", q.GroupBy),
        ]);

    // ---------- Shifts ----------
    public Task<ApiResult<CurrentShift>> CurrentShiftAsync(CancellationToken ct) => GetAsync<CurrentShift>("api/v1/shifts/current", ct);
    public Task<ApiResult<IReadOnlyList<OptionDto>>> ColleaguesAsync(CancellationToken ct) => GetAsync<IReadOnlyList<OptionDto>>("api/v1/shifts/colleagues", ct);
    public Task<ApiResult<ShiftDetails>> OpenShiftAsync(OpenShiftRequest r, CancellationToken ct) => PostAsync<ShiftDetails>("api/v1/shifts/open", r, ct);
    public Task<ApiResult<ShiftDetails>> CloseShiftAsync(Guid id, CloseShiftRequest r, CancellationToken ct) => PostAsync<ShiftDetails>($"api/v1/shifts/{id}/close", r, ct);
    public Task<ApiResult<ShiftDetails>> SignOffShiftAsync(Guid id, CancellationToken ct) => PostAsync<ShiftDetails>($"api/v1/shifts/{id}/sign-off", null, ct);
    public Task<ApiResult<ShiftDetails>> AcknowledgeShiftAsync(Guid id, CancellationToken ct) => PostAsync<ShiftDetails>($"api/v1/shifts/{id}/acknowledge", null, ct);
    public Task<ApiResult<ShiftDetails>> ShiftNoteAsync(Guid id, string note, CancellationToken ct) =>
        PostAsync<ShiftDetails>($"api/v1/shifts/{id}/notes", new ShiftNoteRequest(note), ct);
    public Task<ApiResult<ShiftDetails>> ShiftAsync(Guid id, CancellationToken ct) => GetAsync<ShiftDetails>($"api/v1/shifts/{id}", ct);
    public Task<ApiResult<PagedResponse<ShiftDto>>> ShiftsAsync(ShiftListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<ShiftDto>>(WithQuery("api/v1/shifts", [("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir),
            ("search", q.Search), ("from", Iso(q.From)), ("to", Iso(q.To)), ("status", q.Status)]), ct);

    // ---------- Housekeeping room count ----------
    public Task<ApiResult<RoomCountSheet>> RoomCountAsync(CancellationToken ct) => GetAsync<RoomCountSheet>("api/v1/housekeeping/room-counts", ct);
    public Task<ApiResult<RoomCountSheet>> SubmitRoomCountAsync(RoomCountRequest r, CancellationToken ct) => PostAsync<RoomCountSheet>("api/v1/housekeeping/room-counts", r, ct);
}
