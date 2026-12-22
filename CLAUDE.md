# CLAUDE.md: PMS (hotel property management system)

The full plan is in `docs/PMS_BUILD_PLAN.md` and the architecture in `docs/ARCHITECTURE.md`. Each phase ends with `docs/phases/PHASE_<n>_REPORT.md`; stop after it for review.

**API-first.** All business logic, validation, data access and authorization live in **Pms.Api**. **Pms.Web** is a UI over the API:
- It references only `Pms.Contracts`.
- It calls the API through typed HttpClients.
- The API must be fully usable without Pms.Web (Swagger).

## Build, run, test

```powershell
dotnet build Pms.slnx                       # also restores wwwroot/lib via LibMan (needs network once)
dotnet test --solution Pms.slnx             # Microsoft.Testing.Platform runner (see global.json)
dotnet test --project tests/Pms.UnitTests   # unit tests only (no database)
dotnet test --project tests/Pms.E2ETests    # Stay View in a real browser (installed Edge; PMS_E2E_CHANNEL=chrome for Chrome)
docker compose up -d                        # PostgreSQL 18 on localhost:5433 (roles pms_owner / pms_app)
dotnet user-secrets set "Seed:AdminPassword" "<min 12 chars>" --project src/Pms.Api
dotnet run --project src/Pms.Api            # https://localhost:7201/swagger; migrates and seeds in Development
dotnet run --project src/Pms.Web            # https://localhost:7101; needs the API running (Api:BaseUrl)
dotnet ef migrations add <Name> -p src/Pms.Infrastructure -s src/Pms.Infrastructure -o Persistence/Migrations
```

**Release:** `docker/Dockerfile.api`, `docker/Dockerfile.web`, `docker-compose.prod.yml` and `.github/workflows/ci.yml`. Configuration keys, deployment, and backup and restore are in `docs/operations/`; role user guides are in `docs/guides/`. A new configuration key goes into `docs/operations/CONFIGURATION.md`.

**Integration tests** need PostgreSQL:
- By default they start a Testcontainers container, which needs Docker.
- Without Docker, set `PMS_TEST_POSTGRES` to a server connection string for a role that can `CREATE DATABASE`. Use an environment variable, or the `PMS_TEST_POSTGRES` key in `tests/Pms.IntegrationTests/testsettings.json` (git-ignored).
- The tests create `pms_it_*` databases and drop them afterwards.
- Web tests run Web → API → PostgreSQL in memory: the Web factory's HttpClients use the API test server as their handler.

**Secrets** go in user-secrets locally and in environment variables elsewhere, never in appsettings:
- `ConnectionStrings:Pms` and `Seed:AdminPassword` belong to the API.
- `Jwt:SigningKey` belongs to the API and must be at least 32 bytes. Development has a dev-only key.
- Pms.Web has no database and no secrets.

## Global rules (from docs/PMS_BUILD_PLAN.md)

1. **Never delete posted financial data.**
   - Posted charges, payments, refunds, invoices and deposits implement `IImmutableFinancialEntity`.
   - They are corrected only by new void or adjustment rows that reference the original, with no delete endpoint.
   - Add `migrationBuilder.MakeInsertOnly("<table>")` to every financial table.
2. **Every change is attributable.**
   - `AuditSaveChangesInterceptor` writes `audit_logs` in the same transaction as the change.
   - Don't bypass it with `ExecuteUpdate`/`ExecuteDelete` or raw SQL on business tables.
   - `audit_logs` is insert-only, enforced by a trigger and by revoked privileges.
3. **No hard deletes of entities.** Implement `ISoftDeletable` and deactivate. Only link rows may be deleted.
4. **Property isolation.**
   - Property-owned entities implement `IPropertyScoped`.
   - The selected property arrives as `X-Property-Id`, which `PropertyHeaderFilter` checks against the caller's access: a malformed id returns 400, no access returns 403. It then drives the EF filter.
   - Never set `PropertyId` to another property.
   - A cross-property read must use `IgnoreQueryFilters([PmsDbContext.PropertyFilter])` and needs a reason.
5. **The API is the security boundary.**
   - Every API action gets `[HasPermission(Permissions.X.Y)]`, or `[Authorize]` for self-service (me, change-password, own properties).
   - `[AllowAnonymous]` is only for login, refresh and logout. An architecture test checks that every action declares one of these.
   - Every state-changing command also implements `IRequirePermission`.
   - New permissions go into `Permissions.All` (in Pms.Contracts) and `SystemRoles.Matrix`.
   - Pms.Web only hides UI using the token's `perm` claims and makes no security decisions.
6. **Money** is the `Money` value object: `numeric(18,2)`, ISO 4217, half away from zero, no mixing currencies. Never use `double` or `float` for money.
7. **Time.** Store UTC with `IDateTimeProvider`; never use `DateTime.Now` or `UtcNow`. Business dates come from `IBusinessDateProvider`.
8. **Thin hosts.**
   - API controllers send MediatR requests and never touch `PmsDbContext`.
   - Web controllers call an ApiClient and map DTOs to view models.
   - Architecture tests enforce this. Pms.Web may reference only Pms.Contracts.
9. **Validation.** FluentValidation in Application is authoritative. DataAnnotations on Web view models are client hints only.
10. **Errors** are ProblemDetails with `errorCode`, `traceId` and `correlationId`.
    - Validation errors are `errors: { field: [messages] }`.
    - Errors go through `GlobalExceptionHandler`.
    - No stack traces or personal data in responses.
11. **No secrets** in config files or git. **No personal data, tokens or card data** in logs.
12. **Tests.** Unit tests cover domain rules. Integration tests against real PostgreSQL cover persistence, authorization and integrity. `dotnet build` and `dotnet test` must pass.
13. **Licences.** Only use MIT, Apache or BSD packages. MediatR stays on 12.5.x, the last Apache-2.0 release. AutoMapper and FluentAssertions are not allowed.

## Room occupancy (Stay View)

- `room_occupancies` is filled by database triggers from `reservation_rooms`, `reservations` and `room_status_periods`. Never write to it. Its exclusion constraint is the final guard against double bookings, and `GlobalExceptionHandler` turns a violation into a 409.
- A stay's dates are half-open: the departure day is free. Only live bookings with a room, and out-of-order periods, occupy a room.
- Bookings are made by `BookingService`, and dates or rooms are changed by `StayChanger`. Every caller (Stay View, front desk, channel) uses these.
- `frontdesk.override` (managers) is needed, with a reason, to check in to a dirty room or to check out with a balance.

## API conventions (Pms.Api)

- **Routes** are `/api/v1/<module>`. Request and response DTOs live in `Pms.Contracts`, never Domain types.
- **Lists:**
  - Query: `page` (1-based), `pageSize` (default 20, capped at 100), `sortBy`, `sortDir` (`asc`|`desc`), `search`, plus endpoint filters. The contract is a `ListQuery` subclass.
  - Response: `PagedResponse<T> { items, totalCount, page, pageSize, totalPages }`.
  - The Application query is a `PagedQuery`. It declares a `SortMap<T>` whitelist; an unknown `sortBy` or `sortDir` returns 400.
  - Filter, sort and page inside the database (`IQueryable` → `SortMap.Apply` → `ToPagedResultAsync`), never in memory.
- **Auth:**
  - `POST /api/v1/auth/login|refresh|logout|change-password` return a JWT access token (15 min) and a refresh token.
  - The refresh token is opaque, stored as a SHA-256 hash, single use (rotated), and revocable. Reusing a rotated token revokes the whole sign-in.
  - Access tokens carry `perm` and `prop` claims and are re-checked against the user's security stamp on every request.
- **External systems** use `X-Api-Key`.

## Pms.Web conventions

- **No business logic.** A controller calls a typed client in `ApiClients/` and maps the DTO to a view model.
- **API clients:**
  - Calls return `ApiResult<T>`: data, or the API's `ApiProblem`.
  - `.Value` throws `ApiException`, which `ApiExceptionFilter` renders: 401 sends the user to login, 403 to access denied, 404 or 5xx to the error page, and AJAX gets the ProblemDetails.
  - Clients are registered in `Program.AddApiClients` with `BearerTokenHandler` and the standard resilience handler. Retries are off for POST, PUT and DELETE.
- **Session:**
  - `WebSession` keeps the API's access and refresh tokens inside the encrypted HttpOnly cookie ticket. They are never exposed to JS.
  - One exception (Phase 7): `POST /Realtime/Token` (antiforgery, `no-store`) hands the short-lived access token to `realtime.js` so the SignalR client can connect to the API hub `/hubs/rooms`. The refresh token never leaves the cookie. CORS on the API allows only the Web origin (`Cors:AllowedOrigins`), and only for the hub. Set `Api:PublicUrl` when the browser reaches the API at another address than `Api:BaseUrl`.
  - `BearerTokenHandler` adds `Authorization`, `X-Property-Id` and `X-Correlation-Id`. On a 401 it refreshes once and retries; if the refresh fails, it signs the user out.
  - `TokenRefreshCoordinator` makes parallel requests share one refresh.
- **API calls happen before views render.** Controllers make them, and `LayoutDataFilter` loads the layout's data first, so a token refresh can still update the cookie. View components only read `HttpContext.Items`.
- **View models.** Each view has one view model (`Models/` or `Areas/<Area>/Models/`). Never pass Contracts DTOs to a view.
- **List pages** are Razor-rendered Bootstrap tables with server-side paging. Do not use DataTables or any other grid plugin.
  - Each list has a full view, `Index.cshtml`, containing a filter bar `<form method="get" data-pms-list-filter="#x">` and a container `<div id="x" data-pms-list>`. It also has a `_List.cshtml` partial with the rows, empty state and `<partial name="_Pager" model="PagerViewModel.From(list)" />`.
  - The action takes the `ListQuery` from the query string, calls the API, and builds a `PagedViewModel<TRow>`. It returns `PartialView("_List")` when `Request.IsAjax()`, otherwise `View()`.
  - Sortable headers use `<th pms-sort="field" pms-sort-by=… pms-sort-dir=… pms-route=…>`.
  - site.js loads `_List` by AJAX for pager, sort and filter changes. It also debounces search by 400 ms, shows a loading state, calls `history.pushState`, and handles back/forward. Without JS, the links and filter form still work as plain GETs.
  - For Select2 over large lists, use `data-pms-select2-url` pointing at an MVC action that calls an API paged endpoint and returns `{ results, pagination: { more } }`. See `Admin/Users/Lookup`.
- **Responsive.** Every page fits 320px to 4K without the page scrolling sideways. The rules are in the "Responsive" section of `site.css`:
  - Wrap every table in `.table-responsive`. Below 992px, site.js and `.pms-stack` show tables of five or more columns as cards, labelled from the `<thead>`.
  - Add `.pms-scroll-table` to a table that must stay a grid (reports, calendars): it scrolls with its first column fixed.
  - The sidebar is a drawer below 1200px.
- **Create and edit forms** are partial views (`_XForm.cshtml`) loaded into the shared `#pms-modal`:
  - Open one with `data-pms-modal="url"`, optionally with `data-pms-reload="#list"`.
  - The form has `data-pms-modal-form`.
  - An invalid form returns `this.InvalidModalForm(view, model)` (HTTP 422, re-rendered).
  - On success, return `this.ModalSaved("message")`.
  - A full-page form posts, then redirects with `this.Flash("message")`, which shows as a toast on the next page.
- **API validation errors** go into `ModelState` with `ModelState.TryAddFormErrors(result)`, which handles 400, 409 and 422 and throws for anything else. The lower-level helper is `ModelState.AddApiErrors(problem)`.
- **Scripts.** Page JS goes in `wwwroot/js/pages/<area>/<page>.js` and is included from `@section Scripts`. There are no inline `<script>` blocks; pass values with `data-*` attributes. jQuery only calls MVC actions on the same origin.
- **site.js** handles:
  - the antiforgery header
  - 401 (redirect to login) and 403 (toast)
  - ProblemDetails toasts
  - `Pms.toast`/`Pms.confirm` (SweetAlert2)
  - Select2
  - date and time pickers (flatpickr): use a plain `<input type="date|time|datetime-local">`. site.js turns it into a hidden input that keeps the name and ISO value, plus a text box `#<id>-picker`. After setting a value from script, call `_flatpickr.setDate` on it.
  - paged lists
  - events for page scripts: `pms:modalLoaded`, `pms:modalSaved` (with the JSON result), `pms:listLoading`, `pms:listLoaded`, `pms:listFailed`
- **Razor writes `data-*` attributes even when the value is null** (as `data-x=""`). Select on the value, `[data-x="true"]`, never on `[data-x]`.
- **Antiforgery** is validated on every POST (global filter). Forms get the token from tag helpers, and AJAX gets it from the `request-verification-token` meta tag.
- **Areas:** FrontDesk, Reservations, Rates, Guests, Billing, Housekeeping, Reports, Admin. The sidebar is `Navigation/Menu.cs`, filtered by the token's permissions.
- **Client libraries:** add them to `libman.json` (jsDelivr) with exact versions. `wwwroot/lib` is git-ignored and restored on build.

## Layout

```
src/Pms.Domain          entities, value objects (Money), marker interfaces (IPropertyScoped, ISoftDeletable, IImmutableFinancialEntity)
src/Pms.Contracts       wire DTOs + constants shared by Api and Web (Permissions, headers, claims, paging). No logic.
src/Pms.Application     MediatR features (Features/<Module>), behaviours (authorization -> validation), paging (PagedQuery, SortMap,
                        ToPagedResultAsync), token issuing, SystemRoles
src/Pms.Infrastructure  PmsDbContext, configurations, migrations, AuditSaveChangesInterceptor, security services,
                        shared ASP.NET pieces (Web/: HasPermission, policy provider, current user, ProblemDetails, correlation id)
src/Pms.Api             THE backend: /api/v1/..., JWT + refresh tokens + X-Api-Key, X-Property-Id, Swagger
src/Pms.Web             MVC UI over the API: ApiClients/, Auth/ (WebSession, BearerTokenHandler), Areas, Razor paging, wwwroot
tests/Pms.UnitTests     domain, catalogue, behaviours, architecture rules
tests/Pms.IntegrationTests  real PostgreSQL + WebApplicationFactory (API tests; Web => API end to end)
tests/Pms.E2ETests      Playwright: Stay View in a real browser, on the integration tests' fixture
```
