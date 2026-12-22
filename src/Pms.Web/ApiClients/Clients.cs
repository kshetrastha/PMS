using Pms.Contracts.Auth;
using Pms.Contracts.Common;
using Pms.Contracts.Properties;
using Pms.Contracts.Users;

namespace Pms.Web.ApiClients;

// One typed client per API module. Registered with IHttpClientFactory in Program (base address from Api:BaseUrl,
// BearerTokenHandler + standard resilience pipeline). Controllers use these and never call HttpClient directly.

/// <summary>Anonymous auth endpoints (no bearer token, no refresh-on-401).</summary>
public sealed class AuthApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<TokenResponse>> LoginAsync(LoginRequest request, CancellationToken ct) => PostAsync<TokenResponse>("api/v1/auth/login", request, ct);
    public Task<ApiResult<TokenResponse>> RefreshAsync(string refreshToken, CancellationToken ct) => PostAsync<TokenResponse>("api/v1/auth/refresh", new RefreshRequest(refreshToken), ct);
    public Task<ApiResult<NoContent>> LogoutAsync(string refreshToken, CancellationToken ct) => PostAsync<NoContent>("api/v1/auth/logout", new LogoutRequest(refreshToken), ct);

    /// <summary>Used right after login, before the session cookie exists.</summary>
    public Task<ApiResult<List<PropertySummary>>> GetPropertiesAsync(string accessToken, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/properties");
        request.Headers.Authorization = new("Bearer", accessToken);
        return SendAsync<List<PropertySummary>>(request, ct);
    }
}

public sealed class AccountApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<TokenResponse>> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct) =>
        PostAsync<TokenResponse>("api/v1/auth/change-password", request, ct);

    public Task<ApiResult<MeResponse>> MeAsync(CancellationToken ct) => GetAsync<MeResponse>("api/v1/me", ct);
}

public sealed class PropertiesApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<List<PropertySummary>>> GetAccessibleAsync(CancellationToken ct) => GetAsync<List<PropertySummary>>("api/v1/properties", ct);
    public Task<ApiResult<CurrentPropertyResponse>> GetCurrentAsync(CancellationToken ct) => GetAsync<CurrentPropertyResponse>("api/v1/properties/current", ct);
    public Task<ApiResult<List<PropertySummary>>> GetAllAsync(CancellationToken ct) => GetAsync<List<PropertySummary>>("api/v1/properties/all", ct);
    public Task<ApiResult<List<TimeZoneOption>>> GetTimeZonesAsync(CancellationToken ct) => GetAsync<List<TimeZoneOption>>("api/v1/properties/time-zones", ct);
    public Task<ApiResult<List<CountryOption>>> GetCountriesAsync(CancellationToken ct) => GetAsync<List<CountryOption>>("api/v1/properties/countries", ct);
    public Task<ApiResult<PropertyDetail>> GetAsync(Guid id, CancellationToken ct) => GetAsync<PropertyDetail>($"api/v1/properties/{id}", ct);
    public Task<ApiResult<NoContent>> UpdateAsync(Guid id, UpdatePropertyRequest request, CancellationToken ct) => PutAsync<NoContent>($"api/v1/properties/{id}", request, ct);
    public Task<ApiResult<PropertySummary>> CreateAsync(CreatePropertyRequest request, CancellationToken ct) => PostAsync<PropertySummary>("api/v1/properties", request, ct);
}

public sealed class UsersApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<PagedResponse<UserListItem>>> ListAsync(UserListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<UserListItem>>(WithQuery("api/v1/users",
            ("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search), ("isActive", q.IsActive),
            ("roleId", q.RoleId)), ct);

    public Task<ApiResult<UserDetail>> GetAsync(Guid id, CancellationToken ct) => GetAsync<UserDetail>($"api/v1/users/{id}", ct);
    public Task<ApiResult<UserDetail>> CreateAsync(CreateUserRequest request, CancellationToken ct) => PostAsync<UserDetail>("api/v1/users", request, ct);
    public Task<ApiResult<NoContent>> UpdateAsync(Guid id, UpdateUserRequest request, CancellationToken ct) => PutAsync<NoContent>($"api/v1/users/{id}", request, ct);
    public Task<ApiResult<List<OptionDto>>> GetRolesAsync(CancellationToken ct) => GetAsync<List<OptionDto>>("api/v1/roles/options", ct);
}

/// <summary>Roles and the permission catalogue (roles.manage).</summary>
public sealed class RolesApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<PagedResponse<RoleListItem>>> ListAsync(RoleListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<RoleListItem>>(WithQuery("api/v1/roles",
            ("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search), ("isSystem", q.IsSystem)), ct);

    public Task<ApiResult<RoleDetail>> GetAsync(Guid id, CancellationToken ct) => GetAsync<RoleDetail>($"api/v1/roles/{id}", ct);
    public Task<ApiResult<RoleDetail>> CreateAsync(CreateRoleRequest request, CancellationToken ct) => PostAsync<RoleDetail>("api/v1/roles", request, ct);
    public Task<ApiResult<NoContent>> UpdateAsync(Guid id, UpdateRoleRequest request, CancellationToken ct) => PutAsync<NoContent>($"api/v1/roles/{id}", request, ct);
    public Task<ApiResult<PermissionMatrix>> MatrixAsync(CancellationToken ct) => GetAsync<PermissionMatrix>("api/v1/permissions", ct);
}

/// <summary>The audit trail (read only, audit.read).</summary>
public sealed class AuditLogsApiClient(HttpClient http) : ApiClientBase(http)
{
    public Task<ApiResult<PagedResponse<Pms.Contracts.Auditing.AuditLogItem>>> ListAsync(Pms.Contracts.Auditing.AuditLogListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<Pms.Contracts.Auditing.AuditLogItem>>(WithQuery("api/v1/audit-logs",
            ("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search),
            ("entity", q.Entity), ("entityId", q.EntityId), ("userId", q.UserId), ("action", q.Action),
            ("fromUtc", q.FromUtc?.ToString("O")), ("toUtc", q.ToUtc?.ToString("O")), ("fromDate", q.FromDate?.ToString("yyyy-MM-dd")),
            ("toDate", q.ToDate?.ToString("yyyy-MM-dd")), ("system", q.System ? "true" : null)), ct);

    public Task<ApiResult<Pms.Contracts.Auditing.AuditLogDetail>> GetAsync(Guid id, CancellationToken ct) =>
        GetAsync<Pms.Contracts.Auditing.AuditLogDetail>($"api/v1/audit-logs/{id}", ct);

    public Task<ApiResult<Pms.Contracts.Auditing.AuditLogEntityTypes>> EntitiesAsync(bool system, CancellationToken ct) =>
        GetAsync<Pms.Contracts.Auditing.AuditLogEntityTypes>($"api/v1/audit-logs/entities?system={(system ? "true" : "false")}", ct);
}
