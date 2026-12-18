# Phase 0 report: foundation (API-first)

**Date:** 2026-12-16
**Status:** Complete. Waiting for review; Phase 1 has not been started.

This is the second Phase 0 build. The first version had Pms.Web call MediatR in-process. The revised brief made the system **API-first**, so the following changed:
- Pms.Web was rebuilt as a client of Pms.Api, through `Pms.Contracts` and typed HttpClients.
- The API gained refresh tokens, `X-Property-Id` and the standard paging contract.
- DataTables was replaced by server-paged Razor lists.

## 1. Brief checklist

| Brief item | Status | Where |
|---|---|---|
| Projects: Domain, Application, Infrastructure, Api, **Contracts**, Web, UnitTests, IntegrationTests | Done | `Pms.slnx` |
| Pms.Web references only Pms.Contracts and uses typed HttpClients | Done; architecture test | `src/Pms.Web/Pms.Web.csproj`, `ApiClients/` |
| `/api/v1/...` routes, ProblemDetails, validation errors as field → messages | Done | `GlobalExceptionHandler`, `InvalidModelStateResponseFactory` |
| Paged envelope `{ items, totalCount, page, pageSize, totalPages }`; `page`, `pageSize` (20, max 100), `sortBy` (whitelisted), `sortDir`, `search` | Done | `Contracts/Common/Paging.cs`, `Application/Common/Paging/Paging.cs` |
| Paging, sorting and filtering in the database; reusable `PagedQuery` + `ToPagedResultAsync` | Done | `SortMap<T>.Apply` → `ToPagedResultAsync` (COUNT + OFFSET/LIMIT) |
| docker-compose with PostgreSQL | Done (not run here: Docker unavailable) | `docker-compose.yml` |
| Global exception middleware, Serilog, Swagger with JWT | Done | `Pms.Api/Program.cs` |
| BaseEntity, IPropertyScoped + query filter, Money, ICurrentUser, IDateTimeProvider, IBusinessDateProvider stub | Done | `Pms.Domain`, `Pms.Application` |
| Soft delete only; no delete path for financial entities | Done | interceptor guards + `MakeInsertOnly` triggers |
| Users, Roles, Permissions, RolePermissions, UserRoles, UserPropertyAccess | Done | migration `InitialIdentityAndAudit` |
| Login, refresh, logout, change-password | Done | `AuthController` |
| Short JWT + refresh token stored hashed, rotated and revocable; permissions and properties in claims | Done | `Features/Auth`, `JwtTokenService`, migration `RefreshTokens` |
| API-key auth for external systems | Done | `ApiKeyAuthenticationHandler` |
| Login posts to the API; tokens kept inside the encrypted cookie ticket; cookie auth for pages | Done | `Auth/WebSession.cs`, `AccountController` |
| BearerTokenHandler attaches the token, refreshes once on 401, then signs out | Done | `Auth/BearerTokenHandler.cs` |
| `X-Property-Id` on every call, validated against UserPropertyAccess | Done | `BearerTokenHandler`, `PropertyHeaderFilter` |
| Five seeded roles; permission policies; `[HasPermission]` on every API endpoint | Done; architecture test checks every action | `SystemRoles`, `Permissions`, API controllers |
| Web reads permissions from token claims only to hide UI | Done | `WebSession`, `PermissionTagHelper`, `SidebarViewComponent` |
| AuditLogs, interceptor, immutable-financial guard, insert-only audit (trigger + REVOKE) | Done | `AuditSaveChangesInterceptor`, `MakeInsertOnly` |
| `_Layout` with sidebar from permissions, property switcher, business date | Done | `Views/Shared` |
| LibMan: jQuery, Validation + unobtrusive, Bootstrap 5, Select2, Chart.js, SweetAlert2, SignalR | Done (DataTables removed) | `libman.json` |
| Typed client per API module, IHttpClientFactory, base address from config, Polly retry, `ApiResult<T>` | Done | `Program.AddApiClients`, `ApiClients/` |
| API validation errors mapped into ModelState | Done | `ModelState.TryAddFormErrors` / `AddApiErrors` |
| site.js: antiforgery header, toasts, 401 → login, 403 → message | Done | `wwwroot/js/site.js` |
| Razor list + `_List` partial + shared `_Pager` + `PagedViewModel<T>` + sortable header tag helper | Done | `Admin/Users`, `Views/Shared/_Pager.cshtml`, `Infrastructure/Paging.cs`, `TagHelpers.cs` |
| Query-string state, AJAX partial, pushState, back button, works without JS, 400 ms search debounce, empty and loading states | Done | `site.js` (`Pms.list`), `_List.cshtml`, `site.css` |
| Select2 backed by API paged endpoints | Done (generic `data-pms-select2-url`; example `Admin/Users/Lookup`) | |
| Modal create/edit partials; page JS in `wwwroot/js/pages`; no inline scripts | Done | `_UserForm`, `_ChangePasswordForm` |
| Areas: FrontDesk, Reservations, Rates, Guests, Billing, Housekeeping, Reports, Admin | Done (7 placeholders + Admin/Users) | |
| CLAUDE.md with global rules and commands | Done | `CLAUDE.md` |

## 2. Endpoints

### Pms.Api (https://localhost:7201, Swagger at `/swagger` in Development)

| Route | Access |
|---|---|
| `POST /api/v1/auth/login` | Anonymous. Returns `TokenResponse` (access token, refresh token, both expiries). 401 `invalid_credentials`, or lockout. |
| `POST /api/v1/auth/refresh` | Anonymous; the refresh token is the credential. Rotates the pair. 401 `invalid_refresh_token`. |
| `POST /api/v1/auth/logout` | Anonymous; revokes the sign-in. 204. |
| `POST /api/v1/auth/change-password` | Authenticated. Revokes all sessions and returns a new pair. |
| `GET /api/v1/me` | Authenticated: identity, permissions, properties |
| `GET /api/v1/properties` | Authenticated: accessible properties |
| `GET /api/v1/properties/current` | Authenticated. Needs `X-Property-Id`. Returns the property, time zone, currency and business date. |
| `GET /api/v1/properties/all` | `users.manage` |
| `GET /api/v1/users?page&pageSize&sortBy&sortDir&search&isActive` | `users.manage`. sortBy is one of: userName, displayName, email, lastLoginAtUtc. |
| `GET /api/v1/users/{id}`, `POST /api/v1/users`, `PUT /api/v1/users/{id}` | `users.manage` (PUT uses `version` for optimistic concurrency) |
| `GET /api/v1/roles` | `users.manage` |
| `/health/live`, `/health/ready` | Anonymous |

Every authenticated call accepts `X-Property-Id`:
- malformed → 400 `invalid_property_header`
- no access → 403 `property_access_denied`
- missing where required → 400 `property_required`

### Pms.Web (https://localhost:7101)

| Route | Notes |
|---|---|
| `GET/POST /Account/Login` | Posts to the API, then stores the tokens in the cookie |
| `POST /Account/Logout` | Revokes the refresh token in the API, then clears the cookie |
| `POST /Account/SwitchProperty` | Changes the selected property (`X-Property-Id`) |
| `GET/POST /Account/ChangePassword` | Modal form |
| `GET /Account/AccessDenied` | Returns 403 |
| `GET /` | Dashboard: property and business date from the API |
| `GET /{FrontDesk,Reservations,Rates,Guests,Billing,Housekeeping,Reports}` | Placeholders, hidden in the menu without permission |
| `GET /Admin/Users` (full page or `_List` for AJAX), `GET /Admin/Users/Lookup`, `GET/POST /Admin/Users/Create`, `GET/POST /Admin/Users/Edit/{id}` | API enforces `users.manage` |
| `/health/live` | Anonymous |

## 3. Tables

| Migration | Tables |
|---|---|
| `InitialIdentityAndAudit` | `properties`, `users`, `roles`, `permissions`, `role_permissions`, `user_roles`, `user_property_access`, `api_clients`, `audit_logs` (jsonb old/new values, insert-only triggers) |
| `RefreshTokens` | `refresh_tokens`: hash (unique), family, user, expiry, revoked at, reason, replaced by, creator IP |

Plus `__ef_migrations_history`.

## 4. How to run

```powershell
docker compose up -d     # or point the API's ConnectionStrings:Pms at any PostgreSQL 16+
dotnet user-secrets set "Seed:AdminPassword" "<at least 12 chars>" --project src/Pms.Api
dotnet run --project src/Pms.Api      # https://localhost:7201/swagger; migrates + seeds in Development
dotnet run --project src/Pms.Web      # https://localhost:7101; sign in as "admin"
```

**API first.** Pms.Web needs the API running (`Api:BaseUrl`, default `https://localhost:7201/`). In Development the API applies migrations and seeds:
- permissions and roles;
- property MAIN (Asia/Kuala_Lumpur, MYR);
- an `admin` user, created only when there are no users.

**Swagger.**
1. Call `POST /api/v1/auth/login`.
2. Click **Authorize** and paste the access token.
3. Fill `X-Property-Id` on calls that need a property.

## 5. Test results (2026-12-16)

`dotnet build Pms.slnx`: **0 warnings, 0 errors.**

`dotnet test --solution Pms.slnx`: **59 / 59 passed.** There are 27 unit tests. The 32 integration tests run against local PostgreSQL 19 through `PMS_TEST_POSTGRES`; Testcontainers was not used because Docker is unavailable. Web tests run Web → API → PostgreSQL in memory.

| Required check | Test(s) | Result |
|---|---|---|
| Login + refresh works | `ApiAuthTests.Login_returns_access_token_with_permission_and_property_claims`, `Refresh_rotates_tokens_and_reuse_of_an_old_refresh_token_revokes_the_session`, `Logout_revokes_the_refresh_token`, `Change_password_invalidates_old_tokens_and_returns_new_ones`, `Deactivated_user_tokens_stop_working` | Pass |
| Permission denied returns 403 | `ApiAuthTests.Missing_permission_returns_403`, `WebAuthTests.Missing_permission_is_enforced_by_the_api_and_the_menu_hides_it`, `AuthorizationBehaviorTests` | Pass |
| Wrong X-Property-Id rejected | `ApiAuthTests.Property_header_is_validated_against_property_access` (no access, nonexistent, malformed, missing), plus the API-key property restriction | Pass |
| Audit row created on update | `AuditAndIntegrityTests.Updating_an_entity_writes_an_audit_row_with_old_and_new_values` and the create/deactivate audit test | Pass |
| Modifying an immutable financial entity throws | `Posted_financial_entity_cannot_be_modified_or_deleted_only_reversed` | Pass |
| Property query filter isolates data | `Property_query_filter_isolates_data_between_properties`, `Cannot_write_into_another_property` | Pass |
| ToPagedResultAsync totalCount and pages | `PagingTests.ToPagedResultAsync_counts_and_pages_in_the_database` (23 rows, page 3 of 3, descending sort, page beyond the end) | Pass |
| pageSize capped at 100 | same test, plus `Users_endpoint_pages_sorts_and_filters` (`pageSize=500` returns 100) | Pass |
| Unknown sortBy rejected (400) | `PagingTests.Unknown_sort_field_is_rejected_with_400` (also checks a bad sortDir and `errors.SortBy`) | Pass |
| Pms.Web has no reference to Domain, Application or Infrastructure | `ArchitectureTests.Web_references_only_Contracts`: compiled references, type dependencies and the csproj `ProjectReference` | Pass |
| Login → dashboard through the API, with automatic token refresh | `WebAuthTests.Login_then_dashboard_shows_property_and_business_date_from_the_api`, `Expired_access_token_is_refreshed_automatically` (2-second tokens, two refresh cycles, cookie re-issued, rotation recorded), `When_refresh_fails_the_user_is_signed_out`, `Logout_revokes_the_session_in_the_api` | Pass |
| Extra checks | Razor list paging, sorting and search with the AJAX partial and empty state; modal create with API validation errors in the form and no password echo; every API action declares its authorization; Contracts has no dependencies; antiforgery; API key; insert-only audit; Money; permission catalogue | Pass |

**Manual check.** Both hosts ran in Development against the local `pms` database. The API migrated it, adding `refresh_tokens`. Checked in the browser:
- Sign-in through the API led to the dashboard (Main Hotel, business date, Asia/Kuala_Lumpur · MYR).
- On Admin → Users, a sort header click reloaded only the list and updated the URL.
- Typing in search reloaded the list after the debounce and kept the sort. This exposed a bug, now fixed in `site.js`.
- The back button restored the previous list.
- The New user modal loaded roles and properties from the API.
- There were no console errors.
- Swagger lists all 11 `/api/v1` paths.

## 6. Notes and known limitations

- **Two authorization sources.** The API authorizes from the database (60 s per-actor cache, invalidated on user edits), not from token claims. The `perm`/`prop` claims are for clients' UI. After an admin changes a user's roles, the user's menu updates at the next token refresh (≤ 15 min), but the API enforces the change immediately because the stamp is rotated.
- **Cookie size.** The session cookie holds a JWT with about 50 permission claims, so ASP.NET chunks it into two cookies. That is fine for Phase 0. If it grows, move the token store server-side (for example `ITicketStore` over Redis or the database).
- **Refresh concurrency** is coordinated per Web instance. With several Web instances behind a load balancer, two parallel refreshes from different nodes could trip the reuse detection and end the session. Use sticky sessions or a short reuse grace window when scaling out.
- **Retries** apply only to safe methods (GET/HEAD) through `AddStandardResilienceHandler`. POST, PUT and DELETE are never replayed.
- **Test-only entities.** Phase 0 has no real property-scoped or financial entity. The tests use `TestNote` and `TestFolioLine` in a derived context with the real interceptor and filters.
- **Interceptor bypass.** `ExecuteUpdate`, `ExecuteDelete` and raw SQL bypass the interceptor. Triggers protect audit and financial tables.
- **Business date.** The business date is the stub until Phase 8.

## 7. Open questions

1. **Build plan.** `docs/PMS_BUILD_PLAN.md` was missing, so I drafted it and have now updated it for API-first. Please confirm or replace it.
2. **Credentials in tracked files.** `src/Pms.Api/appsettings.json` and `appsettings.Development.json` hold your local PostgreSQL password, and the Development file now also holds the dev admin password (moved from Pms.Web). Git tracks both files. Should they become user-secrets? Pms.Web's settings no longer contain any secret.
3. **Docker.** WSL is still broken (`REGDB_E_CLASSNOTREG`), so neither `docker compose` nor Testcontainers has been verified on this machine.
4. **Refresh-token lifetime.** Each sign-in lasts at most 12 hours, with no sliding renewal. Is a different shift length wanted, or a "remember me" option?
5. **Housekeeping inspections.** The Housekeeping role includes `housekeeping.inspect`. Is a separate supervisor role wanted?
