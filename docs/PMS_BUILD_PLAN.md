# PMS build plan

**Status:** Draft written in Phase 0 (2026-12-16), from *Property Management System Outline.pdf* and the Phase 0 brief. The original `PMS_BUILD_PLAN.md` was not in the repository. Review the phase split and the global rules, then correct anything that is wrong.

References such as "doc 8(i)" point to the numbered sections of the outline PDF.

## Stack

- .NET 10 LTS, Clean Architecture: `Pms.Domain`, `Pms.Application`, `Pms.Infrastructure`, `Pms.Api`, `Pms.Contracts` (shared DTOs), `Pms.Web`.
- MediatR 12.5 (Apache-2.0), FluentValidation, EF Core 10 with Npgsql on PostgreSQL.
- `Pms.Web` is ASP.NET Core MVC with Razor, jQuery and Bootstrap 5. Client libraries come from LibMan; there is no npm and no SPA.
- **API-first.** All business logic, validation, data access and authorization live in `Pms.Api`. `Pms.Web` references only `Pms.Contracts` and calls the API through typed HttpClients; jQuery calls MVC actions on the same origin, which forward to the API. The API is fully usable without the MVC site (Swagger).
- Tests use xUnit v3, Shouldly, NSubstitute, Testcontainers and WebApplicationFactory.

## Global rules

These are copied into `CLAUDE.md`, and every phase must follow them.

1. **Never delete posted financial data.** Posted charges, payments, refunds, invoices and deposits implement `IImmutableFinancialEntity`. They are corrected only by new void or adjustment rows that reference the original. There are no update or delete paths in code, and database triggers block UPDATE and DELETE (doc 10 g/h).
2. **Every change is attributable.** Each write records the user (or API client), a UTC timestamp, the correlation ID and the IP address in `audit_logs` in the same transaction. `audit_logs` is insert-only (doc 8(i), 10(i)).
3. **No hard deletes of business entities.** Reference data is deactivated (`IsActive`, `DeactivatedAtUtc`, `DeactivatedBy`). Only link rows, such as role and property assignments, may be deleted, and those deletes are audited.
4. **Property isolation by default.** Every property-owned entity implements `IPropertyScoped`. The EF query filter limits reads to the selected property, and the save interceptor refuses writes to any other property. Cross-property reads must name the filter explicitly (`IgnoreQueryFilters(["Property"])`) and need a reason in review.
5. **Authorization is server-side and permission-based.**
   - The API is the security boundary.
   - Every API action has `[HasPermission("module.action")]`. The exceptions are `[Authorize]` for self-service and `[AllowAnonymous]` for login, refresh and logout.
   - Every command that changes state implements `IRequirePermission`.
   - The selected property is sent as `X-Property-Id`, and the API validates it against the caller's property access.
   - Pms.Web never makes security decisions. Hiding UI with `asp-permission`, from the token's claims, is cosmetic only.
   - New permissions go into `Permissions.All` (Pms.Contracts) and the role matrix in `SystemRoles`.
6. **Money is `Money`.** Store it as `numeric(18,2)` with an ISO 4217 code, round half away from zero, and never mix currencies. Never use `double` or `float` for money.
7. **Time.** Store UTC in `timestamptz`. Get the time from `IDateTimeProvider`, never from `DateTime.Now` or `UtcNow`. Posting and reporting dates come from `IBusinessDateProvider` (the property business date), never from the calendar date.
8. **Thin hosts.** API controllers map requests to MediatR commands and queries and return Contracts DTOs. Web controllers call a typed API client and map DTOs to view models. Business rules belong in Domain and Application, and data access belongs in handlers. Paging, sorting and filtering always run in the database query.
9. **Validation.** FluentValidation in Application is authoritative. DataAnnotations on view models only provide client-side hints.
10. **Errors.** The API and AJAX calls return RFC 9457 ProblemDetails with `errorCode`, `traceId` and `correlationId`. Responses never include stack traces or personal data.
11. **Secrets.** Secrets never go in `appsettings*.json` or git. Use user-secrets locally and environment variables or a vault elsewhere.
12. **Logs.** Serilog writes structured JSON. Logs never contain passwords, tokens, card data or identity-document data.
13. **Tests.** Every phase adds unit tests for domain rules and integration tests against real PostgreSQL for persistence, authorization and integrity rules. `dotnet build` and `dotnet test` must pass before a phase is reported done.
14. **One phase at a time.** Each phase ends with `docs/phases/PHASE_<n>_REPORT.md` and then stops for review.

## Web conventions (Pms.Web)

- Each view has one view model. Never pass Contracts DTOs straight to a view.
- Controllers have no business logic. They call an ApiClient (`ApiClients/`, one per API module, which return `ApiResult<T>`) and map DTOs to view models.
- No DataTables or other grid plugin is used.
  - List pages are Razor-rendered Bootstrap tables with server-side paging.
  - Each list has a full view (filter bar and container) and a `_List` partial (rows and the shared `_Pager`).
  - Sortable headers use a tag helper.
  - State lives in the query string.
  - jQuery loads `_List` by AJAX, uses `pushState`, and debounces search by 400 ms.
  - Without JS, the links still work.
- Select2 for large lists uses API paged endpoints.
- Create and edit forms are Bootstrap modals, loaded as partial views over AJAX with `data-pms-modal`. A 422 response re-renders the form; success returns `{ success, message }`.
- API validation ProblemDetails are mapped into ModelState with `ModelState.TryAddFormErrors(result)` and shown inline.
- Page scripts live in `wwwroot/js/pages/<area>/<page>.js`. There are no inline `<script>` blocks. Values reach scripts through `data-*` attributes.
- The areas are FrontDesk, Reservations, Rates, Guests, Billing, Housekeeping, Reports and Admin.

## Phases

Phase numbers follow the briefs: 2 rates and taxes, 3 guest profiles, 4 reservations, 5 billing, 6 front desk, 9 interfaces. The others keep the outline's order and get their numbers from their briefs.

| Phase | Scope | Outline refs |
|---|---|---|
| **0 Foundation** | Solution, auth and RBAC, audit, financial-immutability guard, property scoping, Money, MVC shell, API host | 8(i), 10 |
| **1 Property setup** | Room types (capacity, base rate, amenities), rooms (number, floor, type, attributes, operational status), property settings | 7, 8(a), 8(b) |
| **2 Rates & taxes** | Rate plans (seasonal, dynamic, min/max stay, packages with F&B/minibar/service/SST/tourism-tax breakdown, OTA rates, required deposits), cancellation and deposit rules, taxes and charges | 2, 4(b), 8(c) |
| **3 Guest profiles** | Contact details, identity, stay history, preferences, loyalty notes, duplicate merging, source of business, business and geographic segments, communication log | 5, 8(d) |
| **4 Reservations** | Individual and group bookings, booking status, holds and waitlist, OTA and channel allocations | 2, 8(e), 8(f) |
| **5 Billing & folios** | Ledger folios: nightly room charges, SST, tourism tax, service charge, deposits, ancillary postings (F&B, merchandise, minibar, misc), split folios, refunds, invoices, void and adjust | 4, 8(g), 10 |
| **6 Front desk** | Check-in, check-out, room assignment, ID capture, walk-ins, no-shows | 1 |
| **Housekeeping** | Live room status (vacant, occupied, clean, dirty, OOO, OOS), cleaning task queues, inspection sign-offs, maintenance tickets, real-time updates over SignalR | 3(a), 8(h) |
| **Mid-stay changes** | Room moves, early check-ins, extensions, split-rate stays, time zones and cut-offs | 3(b), 3(c) |
| **Night audit & reports** | Stored business date and roll-over, end-of-day revenue postings, occupancy, ADR, RevPAR, arrivals, departures, extensions, shift handovers, rate and housekeeping discrepancy reports, CSV and PDF export | 6 |
| **9 Interfaces** | API-key clients for POS, accounting, channel manager, IBE, payment gateway and concierge; idempotency and webhooks | 9 |
