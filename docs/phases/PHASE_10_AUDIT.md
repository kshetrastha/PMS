# Phase 10, step 1: audit findings

Audit of the system as built through Phase 9, made on 2026-12-18 before any Phase 10 change. Nothing has been fixed yet: the fix list at the end is waiting for approval. No new features are proposed; each fix closes a gap against the outline, the global rules or a release need.

Sources: `docs/PMS_BUILD_PLAN.md`, the outline PDF (sections 1–10), the Phase 0–9 reports, the code, and two measurements: the full test suite and a new performance harness (`tests/Pms.IntegrationTests/Performance/PerformanceAuditTests.cs`, skipped unless `PMS_PERF=1`).

Severity: **High** must be fixed before release. **Medium** should be fixed in Phase 10. **Low** is a note or a later improvement.

## Summary

| # | Area | Finding | Severity |
|---|---|---|---|
| F1 | Financial integrity | Every runtime connection string uses the `postgres` superuser. The `REVOKE UPDATE, DELETE, TRUNCATE` on the insert-only tables applies only to `pms_app`, and a superuser can turn off triggers (`session_replication_role`). The triggers still block ordinary updates and deletes. | High |
| F2 | Financial integrity | Database-level tests cover 6 of the 18 insert-only tables. No test checks that every `IImmutableFinancialEntity` table has its triggers, so a new financial table without `MakeInsertOnly` would pass unnoticed. | Medium |
| F3 | Requirement trace | Audit logs (8(i), 10(i)) are written for every change, but nothing reads them except the reservation and room histories. There is no audit-log endpoint or screen. | Medium |
| F4 | Requirement trace | Early check-in (3(c)(2)): the fee rule has unit tests, but no API test posts an early check-in fee. | Low |
| S1 | Security | Pms.Web sends no security headers: no Content-Security-Policy, X-Frame-Options/`frame-ancestors`, X-Content-Type-Options or Referrer-Policy. | High |
| S2 | Security | Pms.Web's Data Protection keys are not persisted. In a container, every restart or a second instance makes all sign-in cookies (which carry the API tokens) and antiforgery tokens unreadable. | High |
| S3 | Security | No rate limit on `POST /api/v1/auth/login`, `refresh` or `change-password`. Per-account lockout exists, but there is no per-IP throttle against password spraying. | Medium |
| S4 | Security | No forwarded-headers handling. Behind a reverse proxy, the IBE rate limiter, the audit log's IP address and HTTPS detection all see the proxy, not the client. | Medium (High once deployed behind a proxy) |
| S5 | Security | Outbound interface URLs (generic-json adapter) must be https but may point at private or link-local addresses such as cloud metadata at `169.254.169.254` (SSRF). Only `interfaces.manage` users can set them. | Low |
| S6 | Secrets | The tracked `src/Pms.Api/appsettings.json` and `appsettings.Development.json` hold a real database password and the dev admin seed password. This is your choice for local development, but a release must take every secret from environment variables, and those values must be changed wherever they were used. | High (for release) |
| S7 | Hygiene | Two compiler warnings (CS9113, unread parameter) in `MidStay.cs:30` and `PaymentFeatures.cs:297`. | Low |
| P1 | Performance | The rate discrepancy report is quadratic in the date range: 0.5 s for a month, an estimated 60–70 s for a year. | High |
| P2 | Performance | Reservation and guest search by name scan whole tables: 245 ms at 55k reservations, growing linearly. | Medium |
| P3 | Performance | The night audit posts room charges with about 27 queries per room: 11.8 s for 225 in-house rooms. Acceptable, and could be halved. | Low |
| T1 | Time zones | `TimeZoneInfo.ConvertTimeToUtc` is called without a daylight-saving gap check in four places. In a zone with DST, a local time inside the skipped hour throws `ArgumentException`, so the request fails with a 500. Malaysia has no DST, so the demo property is not affected. | Medium |
| T2 | Time zones | If a property's time zone is not found, the business date silently falls back to UTC. Alpine-based container images ship without time-zone data, which would shift every business date by the UTC offset. | High (for the Docker images) |
| T3 | Time zones | Two Web screens default a date from the server clock (`DateTime.Today`), not the property's date: the accounting export's suggested date and a new concierge request's time. In a UTC container these defaults can be a day off for Malaysia. | Low |

## 1. Financial integrity (doc 10)

**Posted rows are never updated or deleted in code.**

- These posted-financial entities implement `IImmutableFinancialEntity`: `FolioEntry`, `AdvanceDepositEntry`, `Invoice`, `InvoiceLine`, `InvoiceTaxLine`, `AccountingExport`, `DailyRevenueSummary` and `LedgerClose`. `AuditSaveChangesInterceptor` throws `ImmutableFinancialEntityException` for any Modified or Deleted state on them, and refuses hard deletes of every `BaseEntity`.
- A search of `src` for `ExecuteUpdate`, `ExecuteDelete`, `ExecuteSql` and `SqlQuery` finds:
  - row locks (`SELECT … FOR UPDATE`) and advisory locks;
  - the inventory and confirmation counters, which are technical rows;
  - one `ExecuteDeleteAsync`, the integration-log purge, on a technical table.
  None of them touches a financial table.
- `.Remove(` is used only on link rows: geographic segment countries, channel mappings and outlet item mappings. Stored cards are deactivated, not removed.
- There is no update or delete endpoint for entries, deposits or invoices. This is asserted by `BillingApiTests.There_is_no_update_or_delete_endpoint_for_entries_deposits_or_invoices`.

**Corrections are new rows that carry a reason, a user and a time.**

| Correction | How |
|---|---|
| Folio void | `FolioEntry.VoidOf` mirrors the entry and its child tax lines with the opposite sign. It needs a reason (`RequireReason`, at most 500 characters), is allowed once (unique partial index on `void_of_entry_id`) and only on the posting business date. |
| Adjustment, transfer, refund | `AdjustmentOf`, `TransferOut`/`TransferIn` and refunds are new entries that reference the original and need a reason. |
| Deposit void | `AdvanceDepositEntry.VoidOf` needs a reason; one void per receipt (unique partial index). |
| Invoice | Invoices are never changed. `Invoice.CreditNoteFor` issues a credit note with a reason, at most one per invoice (unique `credited_invoice_id`). |
| User and time | Every row gets `CreatedBy` and `CreatedAtUtc` from the interceptor. The audit row adds the actor type, correlation id and IP address. |

**Audit log coverage.**

- Every Added, Modified or Deleted entry in one SaveChanges gets an `audit_logs` row in the same transaction: entity, id, action, old and new values, user, actor type, property, UTC time, correlation id and IP address.
- Secrets and document numbers are excluded.
- The exceptions are the `ITechnicalRecord` types. These are the inventory day and confirmation counters, document sequences, the channel change queue, and the integration outbox, inbox and log. They carry no business data, and this was approved in Phase 4.
- Tests:
  - `AuditAndIntegrityTests` (update, create, deactivate, insert-only, no hard delete, void audited as Void);
  - `GuestsApiTests.Revealing_a_number_needs_identity_read_and_is_audited_as_a_sensitive_read`.

**Database protections.**

- 18 tables are insert-only through `MakeInsertOnly`:
  - `folio_entries`, `advance_deposit_entries`, `invoices`, `invoice_lines`, `invoice_tax_lines`, `accounting_exports`;
  - `daily_revenue_summaries`, `daily_statistics`, `daily_segment_statistics`, `ledger_closes`;
  - `audit_logs`, `reservation_status_changes`, `stay_changes`, `room_status_events`;
  - `housekeeping_inspections`, `housekeeping_room_count_lines`, `maintenance_ticket_events`, `cashier_shift_notes`.
- Each gets a BEFORE UPDATE OR DELETE trigger, a BEFORE TRUNCATE trigger, and `REVOKE UPDATE, DELETE, TRUNCATE … FROM pms_app`.
- Tests prove the triggers stop UPDATE, DELETE and TRUNCATE on 6 of these tables: the 5 billing tables, `audit_logs`, and the reservation timeline.

Gaps:
- **F1.** The app connects as `postgres`, not `pms_app`, so the REVOKE has no effect.
- **F2.** The trigger coverage is not tested table by table.

## 2. Requirement trace (outline sections 1–10)

Every outline item maps to at least one endpoint, one screen and one test. The full matrix (item → API → screen → tests) is in **Appendix A**.

| Section | Items | Covered | Gaps |
|---|---:|---:|---|
| 1 Front desk | 6 | 6 | none |
| 2 Reservations and inventory | 17 | 17 | none |
| 3 Rooms status and housekeeping | 15 | 15 | F4: the early check-in fee has no API test |
| 4 Billing and folios | 14 | 14 | none |
| 5 Guest profiles | 12 | 12 | none |
| 6 Reporting and night audit | 10 | 10 | none |
| 7 Property module | 7 | 7 | none |
| 8 Database | 34 | 33 | F3: audit logs cannot be read (8(i)) |
| 9 Interfaces | 6 | 6 | vendor-neutral adapters only (Phase 9 decision) |
| 10 Financial integrity | 3 | 3 | F1 and F2 harden 10(g) |

**Interpretations** (flag any you disagree with):
- 7(b)(1) "Minimum Viable Product" under Base Rate is read as the room type's **minimum rate**, the floor that no dynamic rule or override can go below.
- 8(i) "Rates – Create, Read, Update, Delete" maps to the permissions `rates.create`, `rates.read`, `rates.update` and `rates.delete`. Following global rule 3, "delete" retires a plan rather than removing the row.
- 8(f)(2) "Demand capture" is the lost-demand log plus the waitlist.

## 3. Security (OWASP Top 10, 2021)

| OWASP | Status | Evidence / finding |
|---|---|---|
| **A01 Broken access control** | Good | `[HasPermission]` on every API action, checked by `ArchitectureTests.Every_api_action_declares_its_authorization`. `IRequirePermission` on every command runs in the MediatR pipeline, so permissions are checked twice. `X-Property-Id` is checked against the caller's access (400/403), and the EF property filter plus the save guard isolate data, with tests for every module. The SignalR hub is `[Authorize]` with property groups. Interface keys are bound to one property. |
| **A02 Cryptographic failures** | Good | Passwords use ASP.NET Core Identity's `PasswordHasher` (PBKDF2). Identity-document numbers and scans use AES-256-GCM, with the record id as associated data, key rotation, and an HMAC for search. Keys are validated at startup, and development keys are refused outside Development. Refresh tokens are stored as SHA-256 hashes. Card tokens are encrypted, and the PAN and CVV are never stored. HSTS is on outside Development. |
| **A03 Injection** | Good | All raw SQL is parameterised (5 sites, all locks or counters). Razor encodes output. CSV exports defuse formulas (`=`, `+`, `-`, `@`), which is tested. |
| **A04 Insecure design** | Good | Idempotency keys, optimistic concurrency (`xmin`), advisory locks for the audit and invoice numbers, all-or-nothing transactions, and server-side recalculation of every price. |
| **A05 Security misconfiguration** | **S1, S2, S4** | Swagger only in Development. ProblemDetails with no stack traces. Missing: security headers in Pms.Web, persisted Data Protection keys, forwarded headers. `AllowedHosts=*` should be narrowed per deployment. |
| **A06 Vulnerable components** | Good | `dotnet list package --vulnerable --include-transitive`: no vulnerable packages. Only MIT, Apache or BSD licences. |
| **A07 Identification and authentication failures** | **S3** | Lockout after failed attempts. 15-minute access tokens. Refresh tokens are rotated, single-use, and reuse revokes the family. The security stamp is re-checked on every request. Missing: a per-IP throttle on the auth endpoints. |
| **A08 Software and data integrity** | Good | Webhooks are HMAC-signed with a ±5 min window and secret rotation. Inbox deduplication, body-hash checks, and insert-only financial tables. |
| **A09 Logging and monitoring failures** | Good | Serilog JSON with correlation ids. Audit rows with the IP address. Redacted integration logs. Tokens, passwords, card data and document numbers are kept out of logs. Request logging records the path without the query string, so the SignalR `access_token` query parameter is not logged. |
| **A10 SSRF** | **S5** | Outbound URLs must be absolute https, but private ranges are not blocked. |

**Other checks:**
- **No business logic or database access in Pms.Web.**
  - `ArchitectureTests.Web_references_only_Contracts` passes.
  - `Pms.Web.csproj` references only Contracts, Serilog, resilience, LibMan and JsonWebTokens, which is used to read the claims of the token the API issued.
  - There is no EF Core or Npgsql reference.
- **Token storage and refresh flow.**
  - Both tokens live in the encrypted HttpOnly, Secure, SameSite=Lax cookie ticket.
  - The access token reaches JavaScript only through the `no-store`, antiforgery-protected `/Realtime/Token`.
  - `BearerTokenHandler` refreshes once on a 401, and `TokenRefreshCoordinator` makes parallel requests share one refresh. A failed refresh signs the user out.
  - Covered by `WebAuthTests.Expired_access_token_is_refreshed_automatically` and `When_refresh_fails_the_user_is_signed_out`.
  - S2 breaks this flow across restarts.
- **PII encryption.**
  - Identity documents are encrypted at rest: number and scan. They are never in lists or audit rows, and revealing one needs `identity.read`, which is audited.
  - Scans are stored outside wwwroot under random names. In a container, the `Storage:IdDocumentsPath` folder must be a volume, or the scans are lost.
- **Secrets.**
  - The JWT signing key, encryption keys and seed password come from configuration and fail at startup if missing, apart from the dev-only defaults.
  - See S6 for the tracked files.
- **Rate limiting.**
  - The IBE has 60 reads and 10 writes per minute per key and IP.
  - The POS, channel and webhook APIs have no limit, but they are authenticated by key and signature.
  - Login has none (S3).
- **Uploads.**
  - Document scans, maintenance photos and rooming lists have request size limits and content sniffing (JPEG, PNG or PDF by magic bytes).

## 4. Performance

**How it was measured.** The harness is `PerformanceAuditTests`, run with `PMS_PERF=1`. It runs against PostgreSQL 19 on this machine, through the real API in process.

- **The property:** 300 rooms in 4 types on 10 floors, with service charge, SST and tourism tax.
- **History:** one stay was booked, assigned, checked in, audited for three nights and checked out through the API. Its rows were then copied in SQL 54,900 times across 745 days, at about 75% occupancy: new ids, shifted dates, all 300 rooms, and every audit-log row.
- **Past days:** the first audit's day rows (run, steps, statistics, revenue summary, ledger close) were copied for 740 days.
- **The current day,** through the API: 225 stays in house, 20 arrivals that do not show, and 600 future bookings.
- **Timing:** each operation was warmed up once, then timed 5 times. "SQL commands" counts the database round trips for one request, which is how an N+1 shows.

Rows after seeding (top 15):

| Table | Rows |
|---|---:|
| audit_logs | 2,693,000 |
| invoice_lines | 713,713 |
| folio_entries | 713,713 |
| invoice_tax_lines | 164,703 |
| reservation_nights | 164,703 |
| reservation_status_changes | 164,703 |
| room_status_events | 164,703 |
| guests | 54,939 |
| check_out_records | 54,901 |
| reservations | 54,901 |
| reservation_rooms | 54,901 |
| folios | 54,901 |
| folio_windows | 54,901 |
| invoices | 54,901 |
| housekeeping_tasks | 54,901 |


Timings:

| Operation | Median ms | Max ms | SQL commands |
|---|---:|---:|---:|
| Availability search, 1 night, all room types | 22 | 24 | 29 |
| Availability search, 7 nights, all room types | 22 | 25 | 29 |
| Availability grid, 31 nights, all room types | 10 | 12 | 9 |
| Rate quote, 3 nights | 12 | 17 | 22 |
| Front desk dashboard | 19 | 26 | 22 |
| In-house list, page 1 | 51 | 57 | 9 |
| Arrivals list, page 1 | 54 | 61 | 9 |
| Reservations list, search by name | 245 | 285 | 4 |
| Reservations list, arrivals in one past month | 4 | 8 | 4 |
| Guest search by last name | 44 | 47 | 3 |
| Housekeeping board | 2 | 5 | 4 |
| Rooms list, page 1 | 4 | 5 | 5 |
| KPI dashboard | 12 | 14 | 8 |
| KPIs for one year by month | 6 | 12 | 5 |
| Report: manager flash | 4 | 8 | 4 |
| Report: revenue by source, one year | 4 | 5 | 7 |
| Report: arrivals, one day | 10 | 10 | 5 |
| Report: rate discrepancies, one month | 495 | 566 | 9 |
| Report: arrivals CSV export, one month | 37 | 45 | 4 |


Night audit closing the current day (225 in house, 20 no-shows): **Completed in 11.8 s**, with 6,123 SQL commands.

| Step | ms |
|---|---:|
| Pre-checks | 368 |
| No-shows | 308 |
| Room charges, taxes and packages | 10,325 |
| End-of-day revenue and ledger close | 168 |
| Daily statistics | 177 |
| Advance the business date | 3 |
| Audit report pack | 63 |


**Findings:**

| # | Finding | Evidence | Severity |
|---|---|---|---|
| P1 | **The rate discrepancy report is quadratic.** For each night in the range it scans the whole charge list twice (`charges.FirstOrDefault` / `charges.Where` inside the loop, `Discrepancies.cs:112-113`). It also matches audit rows with one entity id per reservation in the range. | 495 ms for one month. A one-year range is about 144 times the work, an estimated 60–70 s. | High |
| P2 | **Reservation search by name scans the table.** `lower(name) LIKE '%term%'` on reservations, guests and confirmation numbers cannot use a B-tree index. | 245 ms with 55k reservations, growing linearly. The guest search is 44 ms for the same reason. | Medium |
| P3 | **Night audit room charges are N+1 by design.** One transaction per stay, so one bad stay does not stop the others, at about 27 queries per room: posting-key check, reservation load, plan, folio, nationality, taxes, codes, window lock and save. | 10.3 s of the 11.8 s audit for 225 rooms, about 46 ms per room. A full 300-room house is about 14 s. Acceptable for a nightly batch. | Low |
| P4 | Availability, quotes, dashboards, front desk lists, KPIs over a year and the other reports are all under 60 ms with a fixed number of queries, so there is no N+1. | Table above | — |
| P5 | **Index review.** The access paths in use are all indexed: arrival and departure dates, status, business date, posting key, assigned room, folio window sequence, the outbox's next attempt, and the audit log by entity and by property and time. Missing: trigram indexes for substring search (P2). No unused or duplicate indexes were found among the hot tables. | `PmsDbContextModelSnapshot` | — |

**Fixes:**
- **P1:** index charges by posting key and corrections by original id (dictionaries), and group the audit rows once. Expected: linear time, under 100 ms a month.
- **P2:** a `pg_trgm` extension (trusted, so the database owner can create it) and GIN trigram indexes on `lower(last_name)`, `lower(first_name)` and `lower(email)` for guests, plus `lower(confirmation_number)` and `lower(external_reference)` for reservations.
- **P3:** keep one transaction per stay, but load what every stay shares once per run: posted keys, tax definitions, transaction codes and the posting context. Expected: about half the commands.
- The harness stays in the repository, skipped by default, so the measurement can be repeated after the fixes.

## 5. Time zones and the business date

**What holds:**
- All times are stored in UTC (`timestamptz`) through `IDateTimeProvider`. The architecture test `Domain_and_Application_never_read_the_server_clock_or_zone` covers Domain and Application.
- Business dates come from the stored `business_days` row. It moves only when the night audit closes the day, so it never follows the calendar at midnight. A guest who arrives at 00:30 is checked in on the open business date.
- Room charges, taxes, no-show penalties and statistics post against the business date, not the calendar date.
- The no-show cut-off is property-local and can fall after midnight ("a cut-off before check-in time means the next morning"). A cut-off inside a skipped DST hour moves forward an hour. Both are tested in `FrontDeskRulesTests`.
- The manual audit waits for the earliest audit time; the scheduled audit waits for the next day's cut-off. Tested in `ReportingRulesTests`.
- Tax rates change per night by effective date (`Tax_rate_change_mid_stay_uses_each_nights_rate`).

**Gaps:**
- **T1.** These conversions skip the DST-gap check:
  - `RateCalculator.cs:358`: the cancellation deadline, check-in time minus N hours, in local wall time;
  - `ConciergeFeatures.cs:233`: the service time a user types;
  - `ConciergeFeatures.cs:173-174`, `Reports.cs:50` and `NightAudit.cs:437`: local midnight, which is invalid only in zones that switch at midnight, such as America/Santiago.

  `RoomBoard` and `NoShowCutoff` already handle the gap. The same helper should be used everywhere: move a skipped time forward an hour, and take the standard-time reading of an ambiguous one.

  A related point: the cancellation deadline subtracts hours in wall time, so "24 hours before" is 23 or 25 real hours across a DST change. That is the usual hotel reading, so it should stay, but be documented.
- **T2.** The UTC fallback for a missing time zone should fail loudly, and the container images must include time-zone data.
- **T3.** Web date defaults use the server clock.

## Proposed fixes (step 2, after approval)

These do not add features. Each one closes a gap from this audit or delivers what the brief lists for step 2.

1. **F1:** in production, migrations run as `pms_owner` and the API runs as `pms_app` (two connection strings: `ConnectionStrings:Pms` and `ConnectionStrings:PmsMigrations`). Production compose and the documentation use the two roles.
2. **F2:** an integration test that every table mapped to an `IImmutableFinancialEntity` (and `audit_logs`) has both triggers and no UPDATE or DELETE grant for `pms_app`.
3. **F3:** a read-only audit-log API (`GET /api/v1/audit-logs`, paged and filtered by entity, user and date, new permission `audit.read` for Manager and Admin) and an Admin › Audit log screen. *This is the one item that adds a screen. Say if you would rather leave it out.*
4. **F4:** an API test for an early check-in that posts its fee.
5. **S1:** security headers middleware in Pms.Web: CSP with no inline script (already the convention), `frame-ancestors 'none'`, `nosniff`, a strict referrer policy, and a permissions policy.
6. **S2:** persist Pms.Web Data Protection keys to a configurable folder (a volume in Docker), with an application name set.
7. **S3:** fixed-window limit on `auth/login`, `auth/refresh` and `auth/change-password`, per IP, configurable.
8. **S4:** `UseForwardedHeaders` in both hosts, with known proxies and networks from configuration.
9. **S5:** refuse loopback, private and link-local targets for outbound adapters outside Development.
10. **S6:** production configuration only from environment variables, documented. The tracked development files are left as you decided; the release documentation says to change those passwords.
11. **S7:** remove the two unread parameters.
12. **T1:** one `PropertyClock.ToUtc` helper that handles gaps and ambiguous times, used at all sites, with unit tests for a DST zone.
13. **T2:** an unknown time zone fails with a clear error instead of falling back to UTC. Debian-based images with time-zone data.
14. **T3:** the Web defaults come from the property's business date, which the API already returns.
15. **P1–P3:** the performance fixes listed in section 4, then rerun the harness.
16. **Release items from the brief:**
    - Dockerfiles for Pms.Api and Pms.Web (non-root, Debian-based, health checks), and a production `docker-compose.prod.yml` with the database, a migration job, the API and the Web. The Web talks to the API over the internal network. Only `/api/v1/public/ibe`, `/api/v1/interfaces`, `/api/v1/webhooks` and the SignalR hub need to be reachable from outside, through the reverse proxy.
    - A CI pipeline (GitHub Actions): restore, build with warnings as errors, unit tests, integration tests against a PostgreSQL service, and a migration check with `dotnet ef migrations has-pending-model-changes` plus an idempotent script artifact.
    - Health checks (live/ready on the API, plus a Web health check that includes the API's ready endpoint).
    - A backup script and runbook (`pg_dump` custom format with a retention policy, plus a restore drill). The ID-document volume and Data Protection keys are included.
    - Environment configuration documentation (every key, which host, secret or not).
    - User guides in `docs/guides/`: Front Office, Housekeeping, Manager, Accounting.

## Appendix A: requirement traceability matrix

API paths are under `/api/v1`. Screens are `Area › page`. Tests are `Class.Method` (I = integration test against PostgreSQL, U = unit test, W = Web end-to-end through the API).

### 1. Front desk operations

| Item | API | Screen | Tests |
|---|---|---|---|
| 1(a) Check-in | `GET/POST front-desk/reservations/{id}/check-in`, `…/registration-card` | Front desk › Check-in | I `FrontDeskApiTests.Check_in_reports_every_failed_pre_check_at_once`, `Check_in_opens_folios_applies_deposits_holds_the_card_and_prints_a_registration_card`, `A_declined_pre_authorisation_leaves_the_booking_untouched`; W `WebFrontDeskTests.The_check_in_page_shows_the_failed_checks_then_checks_in_and_the_check_out_page_settles` |
| 1(b) Check-out | `GET/POST front-desk/reservations/{id}/check-out`, `…/express-check-out` | Front desk › Check-out | I `Check_out_needs_zero_balances_then_invoices_closes_the_folio_and_leaves_the_room_dirty`, `Express_check_out_captures_the_pre_authorisation_and_releases_the_rest`, `City_ledger_needs_its_permission_and_a_company_payee`; W same as 1(a) |
| 1(c) Room assignment | `GET …/rooms/{line}/suggestions`, `POST …/assign`, `…/unassign`, `POST front-desk/auto-assign` | Front desk › Home / Lists (assign dialog) | I `Suggestions_rank_same_type_ready_rooms_first…`, `Two_parallel_assignments_of_one_room_give_it_to_only_one_booking`, `Out_of_order_rooms_are_refused…`, `An_upgrade_needs_a_reason…`, `Auto_assign_gives_same_type_rooms_only…`; U `FrontDeskRulesTests.Ready_same_type_rooms_come_first…`; W `Dashboard_and_lists_render_and_a_room_is_assigned_through_the_modal` |
| 1(d) ID capture | `guests/{id}/documents` (+ `image`, `number`, `find-by-document`), ID requirement at check-in | Guests › profile documents; Check-in | I `GuestsApiTests.Document_numbers_and_scans_are_encrypted_at_rest…`, `Lists_never_carry_document_numbers…`, `Revealing_a_number_needs_identity_read…`, `A_scan_that_is_not_a_jpeg_png_or_pdf_is_rejected`; U `FrontDeskRulesTests.Id_requirements_name_who_must_show_a_document`; W `WebGuestsTests.Find_by_document_number_is_a_post…`, `Revealing_a_number_through_the_web…` |
| 1(e) Walk-ins | `POST front-desk/walk-ins` | Front desk › Walk-in | I `A_walk_in_books_captures_id_assigns_pays_and_checks_in_in_one_call`, `A_walk_in_that_fails_a_step_leaves_nothing_behind`; W `A_walk_in_from_the_web_form_ends_checked_in` |
| 1(f) No-show handling | `POST reservations/{id}/no-show`, `POST front-desk/no-shows/{id}/undo`, no-show job, audit step | Front desk › Lists (No-shows) | I `The_no_show_job_charges_guaranteed_bookings_once_frees_inventory_and_undo_reverses_the_penalty`, `NightAuditApiTests.The_audit_marks_no_shows…`; U `A_non_guaranteed_no_show_carries_no_penalty…`, `The_cut_off_is_property_local_time_on_the_arrival_date` |

### 2. Reservations and inventory

| Item | API | Screen | Tests |
|---|---|---|---|
| 2(a) Individual bookings | `reservations` (list, get, POST, PUT, confirm), `availability/search` | Reservations › New (wizard), Edit, Details, list | I `Booking_stores_a_price_snapshot…`, `Expected_total_that_no_longer_matches_returns_price_changed`, `Two_parallel_bookings_for_the_last_room_only_one_succeeds`, `Search_returns_room_types_with_availability_and_quotes`; W `The_wizard_books_with_a_new_guest_and_reports_a_changed_price` |
| 2(b) Group bookings | `groups` (+ `blocks`, `pickup`, `rooming-list/preview|commit`, `release`, `cancel`), group master folio | Reservations › Groups | I `Group_blocks_set_rooms_aside_until_cut_off_and_the_job_releases_them`, `Rooming_list_previews_then_imports_all_or_nothing`; U `Groups_hold_inventory_until_cut_off…`, `Rooming_list_parser_…`; W `Group_block_and_rooming_list_work_through_the_web` |
| 2(c) Holds and waitlist | `holds` (+ `release`, `convert`), `waitlist` (+ `status`), `lost-demand` | Reservations › Holds, Waitlist, Lost demand | I `Expired_holds_stop_counting_at_once…`, `Converting_a_hold_books_its_rooms…`, `Option_expiry_cancels_the_on_hold_booking_as_system`, `Waitlist_entries_become_available_when_rooms_open_up`; U `Holds_are_live_until_they_expire_or_are_released` |
| 2(d)(1–4) Status: checked in, checked out, confirmed, cancelled | `reservations/{id}/confirm|cancel|no-show|reinstate`, check-in/out, `reservations/{id}/history` | Reservation details (status timeline) | I `Invalid_status_transitions_are_rejected_and_every_transition_is_recorded`, `Non_refundable_cancellation_returns_the_penalty…`; U `Invalid_transitions_throw_with_their_code…`, `A_reason_is_required_for_cancel_no_show_and_reinstate`, `Only_live_statuses_take_inventory…` |
| 2(e)(1) Dynamic rates | `dynamic-rules`, `rates/quote` | Rates › Dynamic rules, Quote | I `Demo_bar_quote_applies_dynamic_rules_and_taxes_in_order…`, `Occupancy_from_bookings_feeds_the_high_occupancy_rule`; U `Dynamic_rules_apply_on_top_of_the_season…`, `Lead_time_rules_use_days_between_business_date_and_arrival` |
| 2(e)(2) Packaged rates, breakdown: F&B, minibar, service charge, SST, tourism tax | `rate-plans` (components), `rates/package-breakdown` | Rates › Rate plan form (package builder) | I `Ota_plan_follows_bar_with_its_markup_and_package_parts_sum_to_the_package_price`, `Package_breakdown_endpoint_sums_exactly_for_unsaved_components`; U `Package_breakdown_sums_exactly_to_the_package_price`; W `Package_builder_returns_a_live_breakdown_whose_parts_add_up` |
| 2(e)(3) OTA rates | `rate-plans` (type OTA, parent, markup), `channels` | Rates › Rate plans | I `Ota_parity_below_bar_and_same_priority_overlapping_seasons_are_rejected`; U `Ota_plan_applies_its_markup_to_the_parent_price_and_keeps_parity` |
| 2(f) Cancellation and deposit rules | `cancellation-policies`, `deposit-policies`, `reservations/{id}/cancellation-quote`, `reservations/{id}/deposits` | Rates › Cancellation / Deposit policies; reservation billing panel | I `Non_refundable_cancellation_returns_the_penalty…`, `BillingApiTests.Cancelling_a_non_refundable_booking_posts_the_penalty_and_applies_the_deposit`, `Deposit_is_held_before_the_folio_and_applied_at_check_in`; U `Deposit_and_cancellation_terms_are_computed_from_the_policies`, `Cancellation_is_free_until_the_policy_time…` |
| 2(g) Allocations to OTAs and channels | `channel-allocations`, ARI publishing (9c) | Reservations › Allocations; Admin › Interfaces › Channel mapping | I `Hard_allocations_set_rooms_aside_for_their_channel_and_soft_ones_only_cap`, `Inventory_changes_go_to_the_channel_outbox…`; U `A_soft_allocation_caps_its_channel…` |

### 3. Room status and housekeeping

| Item | API | Screen | Tests |
|---|---|---|---|
| 3(a)(1–4) Vacant / occupied / clean / dirty | `housekeeping/rooms`, `housekeeping/board`, `rooms/{id}/housekeeping-state`, hub `/hubs/rooms` | Housekeeping › Board; Admin › Rooms grid | I `Check_out_leaves_the_room_vacant_dirty_and_the_clean_and_inspection_flow_returns_it_to_sale`, `The_hub_pushes_status_changes_to_the_property_group…`; U `A_room_is_ready_when_vacant_clean_and_not_out_of_order…` |
| 3(a)(5–6) Out of order / out of service | `rooms/{id}/status-periods` (+ `release`), `maintenance/{id}/block|unblock` | Admin › Rooms (out-of-order dialog) | I `Out_of_order_change_needs_a_reason_and_dates…`, `An_out_of_order_ticket_takes_the_room_out_of_availability…`; U `Needs_a_reason_dates_in_order…`; W `Out_of_order_dialog_requires_a_reason…` |
| 3(a)(7) Cleaning task queues | `housekeeping/tasks` (+ `generate`, `assign`, `priority`, `start`, `finish`, `dnd`, `skip`), `my-tasks` | Housekeeping › Tasks, My tasks | I `Generation_gives_dirty_rooms_a_task_first_for_arrivals_and_runs_once`, `A_departure_clean_cannot_start_while_the_guest_is_in_the_room…`; U `Arrivals_come_first…`, `A_task_is_started_finished_and_inspected_in_order`; W `Housekeeping_screens_render_and_tasks_are_dragged_to_an_attendant…` |
| 3(a)(8) Inspection sign-offs | `housekeeping/inspections` | Housekeeping › Inspections | I `Check_out_leaves_the_room_vacant_dirty_and_the_clean_and_inspection_flow…`; U `A_room_is_ready_when_vacant_clean…inspected_when_the_property_requires_it` |
| 3(a)(9) Maintenance tickets | `housekeeping/maintenance` (+ assign, status, resolve, close, cancel, block, photos) | Housekeeping › Maintenance | I `An_out_of_order_ticket_takes_the_room_out_of_availability_and_closing_it_returns_the_room_dirty`; U `A_ticket_is_resolved_then_closed…`; W ticket through the modal |
| 3(b) Time zones and cut-offs | property time zone, `front-desk/settings` (no-show cut-off), `night-audit/settings` | Admin › Property settings; Front desk / Night audit settings | U `The_cut_off_is_property_local_time_on_the_arrival_date`, `A_cut_off_before_check_in_time_means_the_next_morning`, `A_cut_off_in_the_hour_skipped_by_daylight_saving_moves_forward_an_hour`, `A_manual_audit_waits_for_the_earliest_time…`; I `The_scheduled_audit_waits_for_an_override_and_closes_one_day_per_run` |
| 3(c)(1) Room moves | `front-desk/reservations/{id}/rooms/{line}/move`, `reservations/{id}/stay-changes` | Reservation details (move dialog) | I `A_move_leaves_the_old_room_vacant_dirty_keeps_the_folio…`, `An_upgrade_move_can_reprice_the_remaining_nights`, `Two_parallel_moves_into_one_room…`; W `The_reservation_page_moves_extends_and_reprices_a_stay…` |
| 3(c)(2) Early check-ins | check-in (early check-in fee, `AllowEarlyCheckIn`) | Check-in (fee line) | U `Early_check_in_is_free_from_grace_half_before_and_a_full_night_before_dawn`; **F4: no API test** |
| 3(c)(3) Extensions | `…/extend/quote`, `…/extend`, `…/late-check-out` | Reservation details (extend dialog) | I `An_extension_is_quoted_then_blocked_when_a_night_is_sold_out…`, `An_agreed_late_check_out_posts_its_fee…`; U `Extensions_must_move_the_departure_later…`, `Late_check_out_is_free_within_grace…` |
| 3(c)(4) Split-rate stays | `PUT reservations/{id}/rooms/{line}/rates`, `reservations/{id}/rate-segments` | Reservation details (rate dialog) | I `A_night_moved_to_another_plan_is_posted_at_that_plan_and_a_posted_night_cannot_change`; U `A_rate_range_lies_inside_the_stay…` |

### 4. Billing and folios

| Item | API | Screen | Tests |
|---|---|---|---|
| 4(a) Nightly room charges | `billing/room-charges`, night audit step | Billing › Room charges; Reports › Night audit | I `Room_charges_post_rate_and_taxes_once_however_often_the_run_repeats`, `NightAuditApiTests.The_audit_marks_no_shows_posts_the_night…` |
| 4(b)(1–3) SST, tourism tax, service charge | `taxes`; child tax lines on every charge | Rates › Taxes | I `Charges_get_tax_and_service_charge_lines_as_children_rounded_half_away_from_zero`, `Tax_rate_change_mid_stay_uses_each_nights_rate…`; U `Taxes_are_applied_in_calculation_order_with_sst_compounding_on_the_service_charge`, `Tourism_tax_is_exempt_for_malaysians…`, `Inclusive_prices_are_split_into_net_and_taxes…` |
| 4(c) Deposits | `reservations/{id}/deposits` (+ `apply`, `refund`, `void`) | Reservation billing panel | I `Deposit_is_held_before_the_folio_and_applied_at_check_in`; W `A_deposit_is_taken_on_the_reservation_and_an_invoice_is_issued_and_downloaded` |
| 4(d)(1–4) Ancillary: F&B, merchandise, minibar, misc | `folios/{id}/charges`, `billing/postings`, `transaction-codes` (categories), POS (9a) | Billing › Folio (charge dialog), Transaction codes | I `Pos_posting_finds_the_in_house_room_and_is_idempotent_by_key`; U `Charges_post_in_the_code_column_rounded…`; W `A_charge_and_a_payment_post_through_the_modals` |
| 4(e) Split folios | `folios/{id}/windows` (+ `payee`, `close`, `reopen`), `routing-rules`, `balance-transfers`, `folio-entries/{id}/transfer` | Billing › Folio details | I `Company_booking_routes_room_to_the_company_and_incidentals_to_the_guest`; U `A_window_closes_only_at_zero…`, `Routing_rules_match_by_category_or_code…`, `A_transfer_cancels_at_the_source…` |
| 4(f) Refunds | `folio-entries/{id}/refund`, `deposits/{id}/refund` | Billing › Folio (refund dialog) | I `Card_payments_use_a_token_and_refunds_cannot_exceed_the_refundable_amount`; U `Refundable_is_the_payment_less_refunds_and_zero_after_a_void`, `PermissionCatalogueTests.Front_office_cannot_void_or_refund` |
| 4(g) Invoices | `invoices`, `invoices/{id}/pdf`, `invoices/{id}/credit-note`, `folios/{id}/windows/{w}/print` | Billing › Invoices | I `Invoice_numbers_are_gap_free_under_concurrency…`, `Issued_invoice_is_immutable_and_corrected_by_a_credit_note`; U `Invoice_and_credit_note_numbers_have_the_property_type_year_and_six_digits`; W invoice issued and downloaded |

### 5. Guest profiles

| Item | API | Screen | Tests |
|---|---|---|---|
| 5(a) Contact details | `guests` (CRUD), `companies` | Guests › list, form, profile | I `A_guest_needs_contact_details_unless_flagged…`, `Guests_are_isolated_by_property`; W `Creating_a_guest_redirects_to_the_profile…`, `Invalid_input_re_renders_the_form…` |
| 5(b) Stay history | `guests/{id}/stays` | Guest profile (stays tab) | I `Stay_history_is_an_empty_page_until_reservations_exist`, `ReservationsApiTests.Stay_history_lists_bookings_and_a_guest_merge_moves_them` |
| 5(c) Preferences | `guests/{id}/preferences` (+ deactivate) | Guest profile | I `Merging_moves_every_child_record_and_is_audited` (creates and moves preferences); U `Preferences_and_requested_attributes_add_points…` (used in room suggestions) |
| 5(d) Loyalty notes | `guests/{id}/loyalty`, `guests/{id}/loyalty-notes` | Guest profile | I `Merging_moves_every_child_record_and_is_audited` |
| 5(e) Duplicate / profile merging | `guests/duplicate-check`, duplicates queue, dismiss, merge | Guests › Duplicates, Merge wizard | I `The_duplicate_queue_finds_the_seeded_pairs…`, `A_dismissed_pair_leaves_the_queue…`, `Merging_moves_every_child_record_and_is_audited`, `A_guest_from_another_property_cannot_be_merged`; U `GuestTests` (scoring); W `The_merge_wizard_preselects_blanks_and_merges` |
| 5(f)(1–5) Source of business: IBE, OTA, direct, affiliates, associations | `sources-of-business` (seeded IBE, OTA, DIRECT, AFFILIATE, ASSOCIATION) | Guests › Setup › Sources | I `Each_property_gets_the_default_sources_and_codes_are_unique` |
| 5(g) Business segments | `business-segments` | Guests › Setup › Segments | W `Setup_forms_save_through_the_api` |
| 5(h) Geographical segments | `geographical-segments` | Guests › Setup › Geographic segments | I `A_country_can_belong_to_one_geographic_segment_only` |

### 6. Reporting and night audit

| Item | API | Screen | Tests |
|---|---|---|---|
| 6(a–c) Occupancy, ADR, RevPAR | `kpis`, `kpis/dashboard`, `reports/kpis`, `reports/manager-flash` | Reports › Dashboard, Report centre | U `Occupancy_adr_and_revpar_follow_the_plan_formulas`, `A_period_sums_first_and_divides_once`, `Out_of_order_rooms_count_as_available_when_the_property_says_so`; I `A_complimentary_stay_is_occupied_but_not_sold`; W `The_night_audit_wizard_runs_the_audit_and_the_dashboard_and_reports_show_the_closed_day` |
| 6(d–f) Arrivals, departures, extensions | `reports/arrivals|departures|extensions`, `front-desk/lists`, `front-desk/dashboard` | Report centre; Front desk › Lists | I `The_dashboard_and_lists_count_the_days_movements`, `Exports_are_csv_with_escaped_formulas_and_pdf_documents` |
| 6(g) Shift handovers | `shifts` (open, close, sign-off, acknowledge, notes) | Reports › Shifts | I `A_shift_counts_its_cash_and_a_large_variance_needs_a_supervisor`; U `Only_the_named_colleague_acknowledges_a_handover`, `Closing_a_shift_needs_a_reason…`; W `A_cashier_opens_and_closes_a_shift…` |
| 6(h) End-of-day revenue postings | `night-audit/runs` (+ resume, override, pack), `night-audit/status` | Reports › Night audit wizard | I `The_audit_marks_no_shows_posts_the_night_records_the_day_advances_the_date_and_stores_the_pack`, `Running_the_audit_again_for_a_closed_day_posts_nothing…`, `A_failed_step_rolls_back_and_resume_completes…`, `Two_audits_at_once_start_one_run…` |
| 6(i) Rate discrepancy report | `reports/rate-discrepancies` | Report centre | I `The_rate_discrepancy_report_finds_manual_prices_and_corrections` |
| 6(j) Housekeeping discrepancy report | `reports/housekeeping-discrepancies`, `housekeeping/room-counts` | Housekeeping › Room count; Report centre | I `The_housekeeping_discrepancy_report_finds_skips_and_sleeps_from_the_room_count`; U `A_room_count_rejects_persons_in_a_vacant_room` |

### 7. Property module

| Item | API | Screen | Tests |
|---|---|---|---|
| 7(a) Capacity | `room-types` | Admin › Room types | I `Room_type_rules_are_validated`; U `A_valid_capacity_passes` |
| 7(b) Base rate; 7(b)(1) minimum rate | `room-types` (base rate, minimum rate) | Admin › Room types | U `Minimum_rate_cannot_exceed_base_rate`, `Price_never_goes_below_the_room_type_minimum_rate_even_with_an_override` |
| 7(c) Amenities | `amenities` | Admin › Amenities | I/W `Amenities_and_attributes_are_managed_per_property`, `Amenities_and_attributes_pages_render…` |
| 7(d) Room attributes | `room-attributes` | Admin › Room attributes | as 7(c) |
| 7(e) Room numbers and floors | `rooms`, `rooms/bulk` | Admin › Rooms (grid by floor, bulk create) | I `Room_numbers_are_unique_per_property…`, `Bulk_create_previews_creates_all_or_nothing…`; W `Rooms_grid_is_grouped_by_floor…`, `Bulk_create_previews_first_then_creates_all_rooms` |
| 7(f) Operational status | `rooms/{id}/status-periods`, `housekeeping-state` | Admin › Rooms | see 3(a)(5–6) |

### 8. Database

| Item | Tables | Tests (beyond sections 1–7) |
|---|---|---|
| 8(a)(1–3) Property and room types: capacity, base rate, amenities | `properties`, `room_types`, `amenities`, `room_type_amenities` | `RoomsApiTests` |
| 8(b)(1–4) Rooms: number, floor, room type id, operational status | `rooms`, `room_status_periods`, `room_status_events` | `RoomsApiTests`, `HousekeepingApiTests` |
| 8(c)(1–5) Rate plans and overrides: seasonal, dynamic, min/max stay, packages, required minimum deposit | `rate_plans`, `rate_plan_room_types`, `seasons`, `season_prices`, `dynamic_pricing_rules`, `rate_overrides`, `rate_restrictions`, `deposit_policies` | `RatesApiTests`, `RateCalculatorTests` (`Season_beats_base…`, `Closed_to_arrival_departure_stop_sell_and_max_stay…`, `Min_stay_on_the_arrival_date…`) |
| 8(d)(1–3) Guests: identity, preferences, communication log | `guests`, `guest_identity_documents`, `guest_preferences`, `communication_log_entries` (`guests/{id}/communications`) | `GuestsApiTests` |
| 8(e)(1–6) Reservations and reservation rooms: date ranges, adults/children, source/channel, business source, geographical source, status | `reservations`, `reservation_rooms`, `reservation_nights`, `reservation_status_changes` | `ReservationsApiTests`, `ReservationRulesTests` (`Stays_are_limited_in_length_and_dates_must_be_in_order`, `Occupancy_and_past_arrival_are_violations`) |
| 8(f)(1) Temporary blocks | `inventory_holds`, group blocks | see 2(b), 2(c) |
| 8(f)(2) Demand capture | `lost_demand`, `waitlist_entries` | see 2(c) |
| 8(g) Folios, items, payments: ledger debits and credits, immutable trail | `folios`, `folio_windows`, `folio_entries` (debit and credit columns), `advance_deposit_entries`, `payment_authorizations`, `invoices` | `Folio_entries_cannot_be_updated_or_deleted_through_EF_or_SQL`, `A_void_mirrors_the_entry_with_the_opposite_sign_and_keeps_the_balance_formula` |
| 8(h) Housekeeping tasks and maintenance tickets | `housekeeping_tasks`, `housekeeping_inspections`, `maintenance_tickets`, `maintenance_ticket_events` | `HousekeepingApiTests` |
| 8(i)(1) RBAC: Front Office, Housekeeping, Manager, Accounting | `roles`, `role_permissions`, `user_roles`, `user_property_access`; `users`, `roles` APIs; Admin › Users | U `PermissionCatalogueTests.Seeded_roles_match_the_brief…`, `Front_office_cannot_void_or_refund`, `AuthorizationBehaviorTests`; I `Missing_permission_returns_403`, `Only_auditors_run_the_audit_and_read_financial_reports`; W `Missing_permission_is_enforced_by_the_api_and_the_menu_hides_it`, `Housekeeping_sees_no_reservations_menu_and_is_refused` |
| 8(i)(1) Rates: create, read, update, delete | `rates.create|read|update|delete` | I `Rates_and_taxes_are_gated_by_permission_and_isolated_by_property`; W `Rates_screens_follow_permissions` |
| 8(i)(1) Export to CSV / PDF | `reports/{name}/export?format=csv|pdf`, `invoices/{id}/pdf`, `night-audit/runs/{id}/pack` | I `Exports_are_csv_with_escaped_formulas_and_pdf_documents`; U `Csv_has_a_bom_quotes_fields_and_defuses_formulas_in_text_only` |
| 8(i) Audit logs | `audit_logs` (insert-only) | `AuditAndIntegrityTests`; **F3: no read API or screen** |

### 9. Interfaces / API connections

| Item | API | Screen | Tests |
|---|---|---|---|
| 9(a) Point of sale | `interfaces/pos/guests/lookup`, `charges`, `charges/{check}/void`; `outlets` | Billing › POS outlets | I `A_replayed_pos_charge_posts_once_and_a_void_reverses_it`, `Pos_posting_finds_the_in_house_room…`; W `Outlets_are_saved_through_the_modal_form` |
| 9(b) Accounting system | `accounting/exports` (+ file, run, gl-check) | Billing › Accounting export | I `The_gl_export_of_a_closed_day_balances_and_each_run_is_a_new_version`; U `A_journal_must_balance` |
| 9(c) Channel manager | `interfaces/channel/bookings`, `webhooks/{config}`, `integrations/channel/mappings|sync` | Admin › Interfaces › Channel mapping | I `A_channel_booking_creates_the_right_reservation_once_then_modifies_and_cancels_it`, `Card_numbers_are_refused_and_never_stored` |
| 9(d) Internet booking engine | `public/ibe/availability|quote|bookings|bookings/lookup|bookings/cancel` | Rates › Rate plan (sell on the website); Admin › Interfaces | I `The_booking_engine_quotes_books_once_and_cancels_with_the_manage_token`; U `Booking_engine_quotes_are_signed…` |
| 9(e) Payment gateway | `payments/card-session|test-tokens|cards`, `webhooks/{config}`, `integrations/payments/disputes` | Billing › Cards on file | I `Gateway_webhooks_must_be_signed_and_a_replayed_event_is_processed_once`; W `A_card_is_added_with_the_test_gateway…` |
| 9(f) Concierge | `concierge/vendors|requests` (+ confirm, complete, cancel), `interfaces/concierge/requests` | Front desk › Concierge | I `A_completed_concierge_request_posts_to_the_room_folio_and_a_cancel_voids_it`; U `Concierge_requests_follow_their_workflow` |
| Common: keys, HMAC, outbox, inbox, logs, dead letters | `integrations/*` | Admin › Interfaces (config, keys, outgoing, incoming, call log, alerts) | I `Signed_keys_need_a_valid_fresh_signature`, `The_outbox_retries_failed_sends_and_dead_letters_rejected_ones`; U `InterfaceRulesTests`; W `Every_interface_screen_renders`, `A_new_api_key_is_shown_once…` |

### 10. Auditable and financial integrity

| Item | Mechanism | Tests |
|---|---|---|
| 10(g) Never delete posted charges | `IImmutableFinancialEntity` guard, insert-only triggers, revoked privileges, no delete endpoints | `Posted_financial_entity_cannot_be_modified_or_deleted_only_reversed`, `Folio_entries_cannot_be_updated_or_deleted_through_EF_or_SQL`, `There_is_no_update_or_delete_endpoint_for_entries_deposits_or_invoices` (hardened by F1 and F2) |
| 10(h) Void / adjustment on entries | `folio-entries/{id}/void|adjust|transfer|refund`, `deposits/{id}/void`, credit notes | `Void_reverses_the_charge_and_its_taxes_exactly_once_and_needs_folio_void`, `Parallel_voids_of_one_entry_post_one_reversal`, `Adjustment_is_a_new_entry_with_a_reason_and_scales_the_tax_lines`, `Voids_are_allowed_only_on_the_posting_business_date_and_once` |
| 10(i) User id for all changes with timestamps | `AuditSaveChangesInterceptor`, `CreatedBy`/`UpdatedBy` stamps | `Updating_an_entity_writes_an_audit_row_with_old_and_new_values`, `Creating_and_deactivating_are_audited_and_secrets_never_logged`, `Audit_log_is_insert_only_in_the_database` |
