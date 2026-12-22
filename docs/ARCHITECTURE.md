# PMS architecture

**Status:** Phase 0 implemented, API-first, 2026-12-16.

This document replaces two earlier designs:
- the 2026-12-14 proposal (Blazor, multi-tenant row-level security);
- the first Phase 0 build, in which Pms.Web called MediatR in-process.

All business logic, validation, data access and authorization live in **Pms.Api**. **Pms.Web** is a UI that talks to the API only.

## 1. Solution

```
Pms.Domain          entities, Money, marker interfaces                       (no dependencies)
Pms.Contracts       wire DTOs + constants: Permissions, headers, claims,     (no dependencies)
                    ListQuery / PagedResponse
Pms.Application     MediatR requests/handlers, validators, behaviours,       -> Domain, Contracts
                    paging (PagedQuery, SortMap, ToPagedResultAsync), token issuing, SystemRoles,
                    ports (ICurrentUser, IPmsDbContext, IAccessTokenFactory, ...)
Pms.Infrastructure  EF Core/Npgsql, interceptor, migrations, seeding,         -> Application
                    security services, shared ASP.NET pieces (Web/)
Pms.Api             THE backend: /api/v1, JWT + refresh + X-Api-Key, Swagger -> Application, Infrastructure (composition root)
Pms.Web             MVC UI over the API: typed HttpClients, Razor, jQuery     -> Contracts ONLY
```

Architecture tests (NetArchTest plus a csproj check) enforce:
- the direction of dependencies;
- Pms.Web references only Pms.Contracts;
- Pms.Contracts has no dependencies;
- API controllers never touch the DbContext;
- every API action declares `[HasPermission]`, `[Authorize]` or `[AllowAnonymous]`.

## 2. Request flow

```
Browser --cookie--> Pms.Web controller --typed ApiClient--> BearerTokenHandler --HTTPS + Bearer + X-Property-Id + X-Correlation-Id-->
        (jQuery AJAX only to same-origin MVC actions)                                                                          |
Ext. system --JWT / X-Api-Key--------------------------------------------------------------------------------------------------+
                                                                                                                               v
Pms.Api: authentication (JWT + stamp check | API key) -> [HasPermission] -> PropertyHeaderFilter (X-Property-Id)
         -> controller -> MediatR: AuthorizationBehavior -> ValidationBehavior -> handler -> PmsDbContext -> PostgreSQL
                                                                                         (AuditSaveChangesInterceptor)
```

**Authorization.**
- The API checks authorization twice: `[HasPermission]` on the action and `IRequirePermission` on the command.
- Permissions come from the database (cached for 60 s per actor), not from token claims.
- Authorization runs before validation, so callers without access learn nothing from validation errors.

**Errors.** Errors become RFC 9457 ProblemDetails through `GlobalExceptionHandler`, with `errorCode`, `traceId` and `correlationId`.
- Validation errors carry `errors: { field: [messages] }`, both from FluentValidation and from model binding.
- Pms.Web maps them back into `ModelState`.

| Exception | Status |
|---|---|
| ValidationException (incl. unknown sortBy) | 400 |
| PropertyRequiredException (no X-Property-Id) | 400 |
| Unauthenticated | 401 |
| ForbiddenAccessException, property not accessible | 403 |
| NotFound | 404 |
| ImmutableFinancialEntity, Conflict, concurrency | 409 |
| DomainException | 422 |
| anything else | 500 |

## 3. Identity, tokens and RBAC (doc 8(i))

- **Tables:** `users`, `roles`, `permissions` (key = name), `role_permissions`, `user_roles`, `user_property_access`, `api_clients` and `refresh_tokens`.
- **Roles** are global per user. Property access is a separate list, plus `users.has_all_properties` for Admin.
- **Seeded roles:** FrontOffice, Housekeeping, Manager, Accounting, Admin. The matrix is in `SystemRoles`, and the seeder re-syncs system roles on every start.
- **Permissions** are 50 `module.action` strings in `Pms.Contracts.Security.Permissions`, so Web can use the same names to hide UI.
- **Passwords** are hashed with ASP.NET Core Identity's `PasswordHasher<T>` (PBKDF2), without the rest of Identity. Lockout is 5 failures for 15 minutes.

**Access token.**
- JWT HS256, lasting 15 minutes (`Jwt:AccessTokenMinutes`).
- Claims: `sub`, `name`, `display_name`, `pms:actor`, `pms:stamp`, and the repeated claims `perm` (permissions) and `prop` (allowed property ids).
- Every request re-checks that the user is active and that the security stamp matches. A password change, role or property change, or deactivation rotates the stamp, which kills existing access tokens immediately.

**Refresh token.**
- 48 random bytes, sent as base64url and stored as a SHA-256 hash.
- Single use: each refresh revokes the token (`Rotated`, `replaced_by_token_id`) and issues a successor in the same `family_id`.
- The family keeps the absolute expiry set at login (`Jwt:RefreshTokenHours`, 12 h); rotation never extends a sign-in.
- Presenting an already-rotated token revokes the whole family, which detects token theft.
- Logout revokes the family. A password change, an admin password reset or a deactivation revokes all the user's tokens.

**Auth endpoints.**

| Endpoint | Access |
|---|---|
| `POST /api/v1/auth/login` | anonymous |
| `POST /api/v1/auth/refresh` | anonymous; holding the token is the credential |
| `POST /api/v1/auth/logout` | anonymous; works with an expired access token |
| `POST /api/v1/auth/change-password` | authenticated; returns a fresh token pair |

**API key.** External systems send the header `X-Api-Key: pms_{prefix}_{secret}`. The database stores the prefix and a SHA-256 hash. The client has a role and an optional single property.

**Policies.** `HasPermissionAttribute`, `PermissionPolicyProvider` and `PermissionAuthorizationHandler` (in Infrastructure/Web) are registered by `AddPmsAuthorization()`.

## 4. Property scoping

**Selected property.** The selected property is sent on every API call as the `X-Property-Id` header. `PropertyHeaderFilter` runs after authorization:

| Header | Result |
|---|---|
| Malformed | 400 `invalid_property_header` |
| A property the caller cannot access, or an inactive or unknown property | 403 `property_access_denied` |
| A property the caller can access | becomes `ICurrentUser.PropertyId` |
| Missing | No property selected. Property-scoped queries return nothing, and operations that need a property return 400 `property_required`. |

**Reads.** `IPropertyScoped` entities get the EF named query filter `"Property"`: `PropertyId == CurrentPropertyId`.

**Writes.**
- The interceptor stamps `PropertyId` on insert and throws `ForbiddenAccessException` for writes to any other property.
- `PropertyId` can never change.
- The System actor (seeding, future jobs) may write with an explicit `PropertyId`.

**In Pms.Web.**
- The selection is a claim in the session cookie. `/Account/SwitchProperty` checks it against the token's `prop` claims (for the user's convenience) and the API validates it again on every call.
- If the API rejects the selected property, `LayoutDataFilter` switches to the first accessible one.

## 5. Audit and financial integrity (doc 10 g/h/i)

`AuditSaveChangesInterceptor` runs before every `SaveChanges`:

1. **Guards:**
   - `AuditLog` rows can only be added.
   - `IImmutableFinancialEntity` rows can never be modified or deleted; the interceptor throws `ImmutableFinancialEntityException`.
   - `BaseEntity` rows are never hard-deleted.
   - The property-scope rules from section 4 are enforced.
2. **Stamps:**
   - Created and Updated At/By on `BaseEntity` rows.
   - DeactivatedAt/By when `IsActive` goes false, cleared again on reactivation.
3. **Audit rows,** added to the same SaveChanges and therefore the same transaction:
   - Columns: EntityName, EntityId (composite keys joined with `:`), Action, OldValues/NewValues (jsonb, changed columns only for updates), UserId, ActorType, PropertyId, TimestampUtc, CorrelationId, IpAddress.
   - Action is Create, Update, StatusChange (`Status` or `IsActive` changed), Delete (link rows only), or what an `IAuditActionSource` row declares (Void, Adjust).
   - `[AuditIgnore]` columns are never written: password hash, security stamp, API key hash, refresh-token hash, login counters.
   - Refresh-token issue and revocation are audited too.

**Database enforcement.** `MigrationBuilder.MakeInsertOnly(table)` adds BEFORE UPDATE/DELETE and BEFORE TRUNCATE triggers that raise for every role, and revokes UPDATE, DELETE and TRUNCATE from `pms_app`. It is applied to `audit_logs` now and must be applied to every financial table from Phase 4. Financial entities have no update or delete endpoint.

**Known gap.** `ExecuteUpdate`, `ExecuteDelete` and raw SQL bypass the interceptor. They are banned on business tables by the rules in CLAUDE.md; the triggers cover audit and financial tables.

## 6. Data conventions and paging

- **Keys.** UUID v7 generated in code (`Guid.CreateVersion7()`).
- **Naming.** `snake_case` (EFCore.NamingConventions). The migrations history table is `__ef_migrations_history`.
- **Concurrency.** `xmin` is the concurrency token (`BaseEntity.Version`), carried in update DTOs.
- **Types.** Enums are stored as text. Times are `timestamptz` in UTC. Money is `numeric(18,2)` plus `char(3)`.
- **Deletes.** `ON DELETE RESTRICT` everywhere.
- **Queries.** Split queries by default, so multiple Includes don't cause a cartesian explosion.
- **Paging (every list endpoint):**
  - Query: `page` (1-based), `pageSize` (default 20, silently capped at 100), `sortBy` (per-endpoint `SortMap<T>` whitelist; unknown values return 400), `sortDir` (`asc`|`desc`), `search`, plus filters.
  - Response: `{ items, totalCount, page, pageSize, totalPages }`.
  - `SortMap.Apply` and `ToPagedResultAsync` run COUNT and ORDER BY/OFFSET/LIMIT in PostgreSQL.
  - A non-default sort adds the default key as a tiebreaker, so pages are stable.
- **Database roles** (docker init script):
  - `pms_owner` owns the schema and runs migrations. Pms.Api uses it in Development because it migrates on startup.
  - `pms_app` is the runtime role in deployed environments, with DML only.

## 7. Time and business date

- `IDateTimeProvider` wraps `TimeProvider`.
- `IBusinessDateProvider` is a **Phase 0 stub**: today's date in the property's IANA time zone. Phase 8 replaces it with a stored business date that only the night audit advances.

## 8. Web (Pms.Web)

**Session (`Auth/WebSession`).**
- Login posts to `POST /api/v1/auth/login`.
- The access token, refresh token and both expiries are stored in the encrypted cookie auth ticket (`pms.auth`: HttpOnly, Secure, SameSite=Lax). Browser JS cannot read them.
- The cookie principal holds only `sub`, `name`, `display_name` and the selected property.
- Permissions and allowed properties are read from the access token's claims, only to hide UI.
- The cookie has a 60-minute sliding idle timeout and ends when the refresh token expires.

**`BearerTokenHandler`** (a DelegatingHandler on every authenticated typed client):
- Adds `Authorization`, `X-Property-Id` and `X-Correlation-Id`.
- On a 401 it refreshes once and retries. If the refresh fails, it signs the user out; the page then goes to login, or AJAX gets a 401 that site.js turns into a redirect.
- `TokenRefreshCoordinator` makes concurrent requests share one refresh, because a second use of the same refresh token would revoke the session.

**API calls before rendering.** Controllers make the API calls, and `LayoutDataFilter` loads the property list and current business date before the view renders. That way a refreshed token pair can still be written to the cookie. View components only read `HttpContext.Items`.

**Typed clients (`ApiClients/`).**
- `AuthApiClient` (anonymous), `AccountApiClient`, `PropertiesApiClient` and `UsersApiClient`, registered with IHttpClientFactory. The base address comes from `Api:BaseUrl`.
- Polly comes through `AddStandardResilienceHandler`: retries for transient errors on GET only, a circuit breaker and timeouts.
- Calls return `ApiResult<T>`, holding the data or the API's `ApiProblem`.
- `ApiExceptionFilter` renders unhandled failures. `ModelState.TryAddFormErrors` maps validation ProblemDetails onto form fields.

**Lists.** Lists are Razor-rendered Bootstrap tables with server-side paging, and no grid plugin.
- Each list has a full view (filter bar and container) and a `_List` partial (rows, empty state and the shared `_Pager`).
- `PagedViewModel<T>` holds the rows and list state. The sortable-header tag helper `th[pms-sort]` toggles the sort.
- All state is in the query string.
- site.js intercepts pager, sort and filter actions, loads `_List` by AJAX (`X-Requested-With`), debounces search by 400 ms, shows a loading overlay, and uses `history.pushState` and popstate.
- Without JS, everything works as plain GETs.

**Select2.** Large lookups use `data-pms-select2-url` and an MVC action backed by an API paged endpoint, for example `Admin/Users/Lookup`.

**Layout.** The `_Layout` has:
- a Bootstrap 5 sidebar from the `Sidebar` view component, filtered by the token's permissions;
- a top bar with the property switcher, business date and user menu (change password, sign out);
- a shared `#pms-modal`;
- the antiforgery token and login URL in meta tags.

**Client libraries** come from LibMan (jsDelivr, exact versions) into `wwwroot/lib`:
- jQuery 3.8, jQuery Validation and unobtrusive, Bootstrap 5.3, Bootstrap Icons
- Select2 4.2 with the BS5 theme, flatpickr 4.6 (dates and times), Chart.js 4.6, SweetAlert2 11, and the SignalR client 10.0

**Areas.**
- FrontDesk, Reservations, Rates, Guests, Billing, Housekeeping and Reports are placeholders.
- Admin has Users: list, filter, sort, page, create and edit modals, and a Select2 lookup. It is the reference implementation.

## 9. Operations

- `docker compose up -d` starts PostgreSQL 18 on host port 5433 and runs `docker/postgres/init/01-roles.sql`.
- **Migrations:** Pms.Api in Development runs `Database:MigrateOnStartup=true` and seeds. Elsewhere, run migrations as `pms_owner` in a deploy step. Pms.Web has no database access.
- **Health:** the API has `/health/live` (process) and `/health/ready` (database). Web has `/health/live`.
- **Logs:** Serilog compact JSON to the console, enriched with CorrelationId. The correlation ID comes from the `X-Correlation-Id` header (Web creates it and forwards it to the API) and is echoed in responses.

## 10. Deferred

Multi-tenancy and row-level security, the outbox, Quartz, file storage, two-factor authentication and idempotency keys are not in Phase 0. Revisit them in the phase that needs each one: Phase 8 for jobs, Phase 9 for idempotency and webhooks.
