using Pms.Contracts.Common;
using Pms.Contracts.Rates;

namespace Pms.Web.ApiClients;

// Rates and taxes clients (doc 2(e), 2(f), 4(b), 8(c)). All calls carry X-Property-Id through BearerTokenHandler.

public sealed class RatesApiClient(HttpClient http) : ApiClientBase(http)
{
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static string List(string path, RatesListQuery q, params (string, object?)[] extra) =>
        WithQuery(path, [("page", q.Page), ("pageSize", q.PageSize), ("sortBy", q.SortBy), ("sortDir", q.SortDir), ("search", q.Search), ("isActive", q.IsActive), .. extra]);

    // Taxes
    public Task<ApiResult<PagedResponse<TaxItem>>> TaxesAsync(TaxListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<TaxItem>>(List("api/v1/taxes", q, ("onDate", q.OnDate is { } d ? Iso(d) : null)), ct);
    public Task<ApiResult<TaxItem>> TaxAsync(Guid id, CancellationToken ct) => GetAsync<TaxItem>($"api/v1/taxes/{id}", ct);
    public Task<ApiResult<TaxItem>> CreateTaxAsync(TaxRequest r, CancellationToken ct) => PostAsync<TaxItem>("api/v1/taxes", r, ct);
    public Task<ApiResult<NoContent>> UpdateTaxAsync(Guid id, TaxRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/taxes/{id}", r, ct);

    // Rate plans
    public Task<ApiResult<PagedResponse<RatePlanListItem>>> PlansAsync(RatePlanListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<RatePlanListItem>>(List("api/v1/rate-plans", q, ("type", q.Type), ("roomTypeId", q.RoomTypeId)), ct);
    public Task<ApiResult<RatePlanDetail>> PlanAsync(Guid id, CancellationToken ct) => GetAsync<RatePlanDetail>($"api/v1/rate-plans/{id}", ct);
    public Task<ApiResult<RatePlanDetail>> CreatePlanAsync(CreateRatePlanRequest r, CancellationToken ct) => PostAsync<RatePlanDetail>("api/v1/rate-plans", r, ct);
    public Task<ApiResult<NoContent>> UpdatePlanAsync(Guid id, UpdateRatePlanRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/rate-plans/{id}", r, ct);

    // Seasons
    public Task<ApiResult<PagedResponse<SeasonItem>>> SeasonsAsync(RatesListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<SeasonItem>>(List("api/v1/seasons", q), ct);
    public Task<ApiResult<SeasonDetail>> SeasonAsync(Guid id, CancellationToken ct) => GetAsync<SeasonDetail>($"api/v1/seasons/{id}", ct);
    public Task<ApiResult<SeasonDetail>> CreateSeasonAsync(SeasonRequest r, CancellationToken ct) => PostAsync<SeasonDetail>("api/v1/seasons", r, ct);
    public Task<ApiResult<NoContent>> UpdateSeasonAsync(Guid id, SeasonRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/seasons/{id}", r, ct);
    public Task<ApiResult<NoContent>> SetSeasonPricesAsync(Guid id, SeasonPricesRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/seasons/{id}/prices", r, ct);

    // Dynamic rules
    public Task<ApiResult<PagedResponse<DynamicRuleItem>>> RulesAsync(RatesListQuery q, DynamicRuleKind? kind, CancellationToken ct) =>
        GetAsync<PagedResponse<DynamicRuleItem>>(List("api/v1/dynamic-rules", q, ("kind", kind)), ct);
    public Task<ApiResult<DynamicRuleItem>> RuleAsync(Guid id, CancellationToken ct) => GetAsync<DynamicRuleItem>($"api/v1/dynamic-rules/{id}", ct);
    public Task<ApiResult<DynamicRuleItem>> CreateRuleAsync(DynamicRuleRequest r, CancellationToken ct) => PostAsync<DynamicRuleItem>("api/v1/dynamic-rules", r, ct);
    public Task<ApiResult<NoContent>> UpdateRuleAsync(Guid id, DynamicRuleRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/dynamic-rules/{id}", r, ct);

    // Policies and channels
    public Task<ApiResult<PagedResponse<DepositPolicyItem>>> DepositPoliciesAsync(RatesListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<DepositPolicyItem>>(List("api/v1/deposit-policies", q), ct);
    public Task<ApiResult<DepositPolicyItem>> DepositPolicyAsync(Guid id, CancellationToken ct) => GetAsync<DepositPolicyItem>($"api/v1/deposit-policies/{id}", ct);
    public Task<ApiResult<DepositPolicyItem>> CreateDepositPolicyAsync(DepositPolicyRequest r, CancellationToken ct) => PostAsync<DepositPolicyItem>("api/v1/deposit-policies", r, ct);
    public Task<ApiResult<NoContent>> UpdateDepositPolicyAsync(Guid id, DepositPolicyRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/deposit-policies/{id}", r, ct);

    public Task<ApiResult<PagedResponse<CancellationPolicyItem>>> CancellationPoliciesAsync(RatesListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<CancellationPolicyItem>>(List("api/v1/cancellation-policies", q), ct);
    public Task<ApiResult<CancellationPolicyItem>> CancellationPolicyAsync(Guid id, CancellationToken ct) => GetAsync<CancellationPolicyItem>($"api/v1/cancellation-policies/{id}", ct);
    public Task<ApiResult<CancellationPolicyItem>> CreateCancellationPolicyAsync(CancellationPolicyRequest r, CancellationToken ct) => PostAsync<CancellationPolicyItem>("api/v1/cancellation-policies", r, ct);
    public Task<ApiResult<NoContent>> UpdateCancellationPolicyAsync(Guid id, CancellationPolicyRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/cancellation-policies/{id}", r, ct);

    public Task<ApiResult<PagedResponse<ChannelItem>>> ChannelsAsync(RatesListQuery q, CancellationToken ct) =>
        GetAsync<PagedResponse<ChannelItem>>(List("api/v1/channels", q), ct);
    public Task<ApiResult<ChannelItem>> ChannelAsync(Guid id, CancellationToken ct) => GetAsync<ChannelItem>($"api/v1/channels/{id}", ct);
    public Task<ApiResult<ChannelItem>> CreateChannelAsync(ChannelRequest r, CancellationToken ct) => PostAsync<ChannelItem>("api/v1/channels", r, ct);
    public Task<ApiResult<NoContent>> UpdateChannelAsync(Guid id, ChannelRequest r, CancellationToken ct) => PutAsync<NoContent>($"api/v1/channels/{id}", r, ct);

    // Calendar, overrides, restrictions, quote, package breakdown
    public Task<ApiResult<RateCalendarResponse>> CalendarAsync(Guid ratePlanId, DateOnly from, int days, CancellationToken ct) =>
        GetAsync<RateCalendarResponse>(WithQuery("api/v1/rates/calendar", ("ratePlanId", ratePlanId), ("from", Iso(from)), ("days", days)), ct);
    public Task<ApiResult<BulkChangeResponse>> SetOverridesAsync(SetRateOverridesRequest r, CancellationToken ct) => PostAsync<BulkChangeResponse>("api/v1/rates/overrides", r, ct);
    public Task<ApiResult<BulkChangeResponse>> SetRestrictionsAsync(SetRestrictionsRequest r, CancellationToken ct) => PostAsync<BulkChangeResponse>("api/v1/rates/restrictions", r, ct);
    public Task<ApiResult<RateQuoteResponse>> QuoteAsync(RateQuoteRequest r, CancellationToken ct) => PostAsync<RateQuoteResponse>("api/v1/rates/quote", r, ct);
    public Task<ApiResult<PackageBreakdownResponse>> PackageBreakdownAsync(PackageBreakdownRequest r, CancellationToken ct) =>
        PostAsync<PackageBreakdownResponse>("api/v1/rates/package-breakdown", r, ct);
}
