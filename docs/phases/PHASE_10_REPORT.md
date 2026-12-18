# Phase 10 report: hardening and release

Phase 10 added no new features. Step 1 audited the system ([PHASE_10_AUDIT.md](PHASE_10_AUDIT.md)) and found 18 issues. You approved all the fixes ("Approve all fixes"), including F3, the one item that adds a screen. Step 2 fixed every finding and delivered the release items. This report closes Phase 10. The complete requirement traceability matrix is in **Appendix A**.

## Results

| Check | Result |
|---|---|
| `dotnet build` | 0 errors, 0 warnings, down from 2 warnings in the audit (S7) |
| Unit tests | **295 passed**, 0 failed |
| Integration tests (PostgreSQL, API and Web end to end) | **217 run: 216 passed, 1 skipped** (the performance harness, which runs only with `PMS_PERF=1`), 0 failed |
| Migrations | `dotnet ef migrations has-pending-model-changes`: no changes. One new migration, `SearchIndexes`. |
| Performance harness | rerun after the fixes: discrepancy report 2.4× faster, reservation search 2× faster, night audit 37% fewer SQL commands (same time); see **Performance** |

## Findings and what was done

| # | Severity | Fix | Evidence |
|---|---|---|---|
| F1 | High | **Two database roles.** Migrations run as the owner through `ConnectionStrings:PmsMigrations` (`--migrate` or `MigrateOnStartup`); the API runs as `pms_app`. At start-up the API checks its role. It refuses to start as a superuser or table owner when `Database:RequireRestrictedRole=true` (set in production); otherwise it logs a warning outside Development. Production compose creates both roles (`docker/postgres/prod-init/01-roles.sh`). | `DependencyInjection.MigrateAndSeedAsync`, `RuntimeRoleProblemAsync`; `Program.Main` |
| F2 | Medium | A test finds every table mapped to an `IImmutableFinancialEntity`, plus `audit_logs`, and checks both triggers and the missing UPDATE, DELETE and TRUNCATE grants for `pms_app`. A new financial table without `MakeInsertOnly` now fails the build. | I `InsertOnlyCoverageTests.Every_financial_table_and_the_audit_log_is_insert_only` |
| F3 | Medium | **Audit log read API and screen.** `GET /api/v1/audit-logs` (paged; filters for entity, record, user, action, UTC or property-local dates, and search by record id or correlation id), `GET /api/v1/audit-logs/{id}` (before and after values) and `GET /api/v1/audit-logs/entities`. It needs `audit.read` (Accounting, Manager, Admin). Rows of the selected property only; rows with no property (users, roles, properties) also need `users.manage`. Read-only. The screen is **Administration › Audit log**: a paged list with tabs, and a details dialog. | I `AuditLogApiTests` (3); W `The_admin_screen_lists_entries_with_an_ajax_partial_and_a_details_modal` |
| F4 | Low | API test for an early check-in: the fee is posted with code 1040 and stored on the check-in record. Front office cannot lower it (403). A manager must give a reason (400 without one), and the reason is stored. | I `HousekeepingApiTests.An_early_check_in_posts_its_fee_and_waiving_it_needs_folio_adjust_and_a_reason` |
| S1 | High | **Pms.Web security headers.** CSP `default-src 'self'; script-src 'self'` (no inline script), `connect-src` limited to the API origin for the hub, `frame-ancestors 'none'`, `object-src 'none'`, `form-action 'self'`; plus nosniff, `X-Frame-Options: DENY`, a strict referrer policy, Permissions-Policy and COOP. The API sends its own strict set, and `Cache-Control: no-store` on `/api/v1/auth`. | `HostHardening.UsePmsSecurityHeaders`, `ApiHardening.UsePmsApiSecurityHeaders`; I `HardeningTests.The_web_sends_a_strict_content_security_policy`, `The_api_sends_hardening_headers_and_never_caches_tokens` |
| S2 | High | Data Protection keys are kept in `DataProtection:KeysPath` (the `web-keys` volume in Docker) under the application name `Pms.Web`. Sign-ins survive restarts and work across instances. The keys are in the backups. | `HostHardening.AddPmsDataProtection` |
| S3 | Medium | Per-client rate limits on login (10 a minute), refresh (60) and change-password (5), all configurable. Over the limit: 429 with an `errorCode: rate_limited` ProblemDetails and `Retry-After`. The Web shows "Too many sign-in attempts…". | `ApiHardening.AddPmsAuthLimits`; I `HardeningTests.The_api_limits_sign_in_attempts_per_client_with_a_problem_response` |
| S4 | Medium | Forwarded headers in both hosts, trusted only from `ForwardedHeaders:KnownProxies` and `KnownNetworks`. The Web forwards the browser's address to the API (`X-Forwarded-For`), so rate limits, the IBE limiter and the audit log's IP address see the real client. | `AddPmsForwardedHeaders` (both hosts), `BearerTokenHandler.ForwardClientAddress` |
| S5 | Low | Outbound interface calls go through a connect-time guard. It resolves the host and refuses loopback, private, link-local (including `169.254.169.254`), CGNAT, multicast, reserved and IPv4-mapped forms of these addresses. Redirects are not followed. `Integrations:AllowPrivateTargets` is on in Development only. | `OutboundAddressGuard`; U `OutboundAddressGuardTests` |
| S6 | High (release) | Production takes every secret from environment variables (`.env`, git-ignored). The API image replaces `appsettings.json` with a file that holds no secret, and `.dockerignore` keeps the development settings out of the build context. The documentation says the development passwords must never be reused. As you decided, the tracked development files are unchanged. | `docker/appsettings.api.json`, `.dockerignore`, [CONFIGURATION.md](../operations/CONFIGURATION.md) |
| S7 | Low | Removed the two unread constructor parameters. | build: 0 warnings |
| T1 | Medium | One helper, `LocalTime`, now does every local-to-UTC conversion. A skipped (DST gap) time moves forward by the gap; a repeated time takes its first occurrence. It replaced every direct conversion: the property clock, the housekeeping ETA, concierge (3), quotes, the night-audit window, report windows, the no-show cut-off, the rate cancellation deadline and the business-date service. | U `LocalTimeTests` (6 tests on Europe/London 2026: gap, repeated hour, 23- and 25-hour days, a cut-off inside the gap, round trip) |
| T2 | High (images) | An unknown time zone now throws `MissingTimeZoneException`, returned as a 500 with `time_zone_missing`, instead of silently using UTC. Both images are Debian-based, and the API image installs `tzdata`. | U `LocalTimeTests.An_unknown_time_zone_is_an_error_not_utc`; `docker/Dockerfile.api` |
| T3 | Low | The accounting export's suggested date is the property's business date minus one day. A new concierge request defaults to the business date plus one day at 09:00. A new architecture test forbids `DateTime.Now`, `DateTime.Today`, `DateTimeOffset.Now` and `TimeZoneInfo.Local` in Pms.Web code and views. | U `ArchitectureTests.Web_never_uses_the_server_calendar_day` |
| P1 | High | Rate discrepancy report: the per-night list scans are replaced by lookups built once (charges by posting key, corrections by original entry, overrides and stay changes by reservation). The audit-log query runs only for reservations with a manual price. | I `NightAuditApiTests.The_rate_discrepancy_report_finds_manual_prices_and_corrections`; harness |
| P2 | Medium | Name and reference search now uses `LIKE` with escaped wildcards (`SearchPatterns.Contains`) instead of `strpos`, so `pg_trgm` GIN indexes can serve it. Migration `SearchIndexes` adds the indexes on: the guests' name keys and both "first last" and "last first" forms, email and phone keys; the reservations' lower-case confirmation number and channel reference; and the audit log's record id and correlation id. | I `GuestsApiTests`, `ReservationsApiTests`; harness |
| P3 | Low | Night-audit room charges still run one transaction per stay. The posted-key check is now one query per run, and the rate plan's tax flag is cached. Tax definitions, transaction codes and the posting context were already cached per request, and codes are cleared only after a failed stay. | I `BillingApiTests.Room_charges_post_rate_and_taxes_once_however_often_the_run_repeats`, `NightAuditApiTests`; harness |

### Test fixes found during the full run

- `BillingApiTests.Folio_entries_cannot_be_updated_or_deleted_through_EF_or_SQL` passed only when an earlier test had left rows in the deposit and invoice tables, because a row trigger does not fire on an empty table. The test now runs UPDATE and DELETE wherever rows exist, and always on `folio_entries`. Trigger coverage of every table is F2's test.
- `RoomsApiTests` created a property named "Beach Resort". This sorts before "Main Hotel", and Web sign-in selects the first property by name, so Web tests that ran after it opened the wrong hotel. The new test classes changed the run order and exposed this. The test property is now "Riverside Resort".
- The manual test guide had two corrections. FD-05 step 3: a check-in into a room that is not clean can be forced, with a reason, by users with the room-assign right. A8 now tests the audit-log screen.

## Performance

Same harness and data as the audit: 300 rooms, 2 years of history, 2.7 million audit rows, 714k folio entries.

| Operation | Audit (median ms / SQL) | After fixes (median ms / SQL) | Change |
|---|---:|---:|---|
| Report: rate discrepancies, one month (P1) | 495 / 9 | **204 / 7** | 2.4× faster |
| Reservations list, search by name (P2) | 245 / 4 | **122 / 4** | 2× faster |
| Guest search by last name (P2) | 44 / 3 | 44 / 3 | unchanged |
| Night audit, 225 in house + 20 no-shows (P3) | 11.8 s / 6,123 | **11.9 s / 3,873** | 37% fewer SQL commands; same time |
| Night audit step: room charges | 10,325 ms | 10,279 ms | unchanged |
| All other operations (availability, quotes, dashboards, lists, KPIs, other reports) | 2–54 ms | 3–68 ms | within run-to-run noise |

What this shows:

- **P1 is fixed where it mattered.** The per-night scans that made the report quadratic are gone; the work now grows linearly with the date range. Only the one-month case was measured (not a full year). The 204 ms left is mostly the report's database queries.
- **P2 helped reservations but not guests.** Reservation search halved. The guest search did not change. Its single condition ORs four name patterns, email and a phone sub-query (`EXISTS`), which probably stops PostgreSQL from combining the trigram indexes; at 55k guests a scan costs only 44 ms. Not confirmed with EXPLAIN. A follow-up can check the plan and, if needed, split the condition so each part uses its index.
- **P3 cut SQL commands but not time.** The run sends 2,250 fewer commands, but room charges still take about 46 ms a room, so the time goes on each stay's own transaction (row locks, the save with its audit rows, the commit), not on the shared lookups. A full 300-room house stays at about 14 s, which the audit already rated acceptable for a nightly batch (Low). Batching stays into fewer transactions would change the "one bad stay does not stop the others" design, so it was not done.

## Release deliverables

| Item | Files |
|---|---|
| Dockerfiles | `docker/Dockerfile.api` and `docker/Dockerfile.web`: multi-stage SDK → ASP.NET 10 runtime on Debian; non-root `app` user; port 8080; tzdata (API); volumes `/data/blobs` and `/data/keys`; `HEALTHCHECK` through `dotnet <app>.dll --healthcheck`, so no curl is needed. `.dockerignore`. |
| Production compose | `docker-compose.prod.yml`: `db` (PostgreSQL 18, role script); a `migrate` release job (owner role, then exits); `api` (as `pms_app`, `RequireRestrictedRole=true`); `web`; `proxy` (Caddy with automatic TLS, `docker/caddy/Caddyfile`, exposing only the IBE, interfaces, webhooks and hub paths of the API); and `backup`. A pinned internal network trusted for forwarded headers. `.env.example`. |
| CI | `.github/workflows/ci.yml`: restore; build with `-warnaserror`; unit tests; integration tests against a `postgres:18` service; `has-pending-model-changes`; an idempotent migration script artifact; a licence check (no AutoMapper, FluentAssertions, Hangfire, QuestPDF or PdfSharp; MediatR below 13); and both Docker images built. |
| Health checks | API `/health/live` and `/health/ready` (database). Web `/health/live` and `/health/ready`; the latter calls the API's ready endpoint (`ApiReadyHealthCheck`). I `HardeningTests.The_web_is_ready_only_when_the_api_is`. |
| Backups | `docker/backup/backup.sh`: a daily `pg_dump -Fc` that is verified, the blob store and the Web keys, with SHA-256 sums, 14 daily and 8 weekly copies, and a manual `now` mode. Runbook with a full and a single-table restore, and a quarterly restore drill: [BACKUP_AND_RESTORE.md](../operations/BACKUP_AND_RESTORE.md). |
| Configuration docs | [CONFIGURATION.md](../operations/CONFIGURATION.md) lists every key of both hosts, with its host, default and whether it is a secret, plus the container variables and health endpoints. [DEPLOYMENT.md](../operations/DEPLOYMENT.md) covers first installation, upgrades, rollback, CI and the post-deployment checks. |
| User guides | [Front office](../guides/FRONT_OFFICE.md), [Housekeeping](../guides/HOUSEKEEPING.md), [Manager](../guides/MANAGER.md), [Accounting](../guides/ACCOUNTING.md). |

## Not verified here

- **Docker images and compose were not built or run on this machine.** No Docker engine is available here. The CI workflow builds both images on every push, so the first CI run is their first real test, and the first `docker compose -f docker-compose.prod.yml up` should be watched.
- **The CI workflow has not run yet.** The repository has no commits and no remote.
- **The restore drill** has to be done once on the target server before go-live, as the runbook says.

## Open notes

- The tracked `src/Pms.Api/appsettings.json` and `appsettings.Development.json` still hold the local database and development admin passwords, as you decided. Before the first commit or push, consider that anyone with the repository can read them.
- The Word copy of the test guide (`docs/testing/FRONT_DESK_AND_ADMIN_TEST_GUIDE.docx`) was regenerated after the two corrections above.

---

## Appendix A: requirement traceability matrix (final)

Every outline item now has an endpoint, a screen where one applies, and at least one test. The two gaps from the audit are closed: F4 (early check-in) and F3 (audit-log read side). F1 and F2 harden 10(g). The time-zone fixes (T1–T3) strengthen 3(b).

| Section | Items | Covered | Gaps |
|---|---:|---:|---|
| 1 Front desk | 6 | 6 | none |
| 2 Reservations and inventory | 17 | 17 | none |
| 3 Room status and housekeeping | 15 | 15 | none (F4 closed) |
| 4 Billing and folios | 14 | 14 | none |
| 5 Guest profiles | 12 | 12 | none |
| 6 Reporting and night audit | 10 | 10 | none |
| 7 Property module | 7 | 7 | none |
| 8 Database | 34 | 34 | none (F3 closed) |
| 9 Interfaces | 6 | 6 | vendor-neutral adapters only (Phase 9 decision) |
| 10 Financial integrity | 3 | 3 | none |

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
| 3(b) Time zones and cut-offs | property time zone, `front-desk/settings` (no-show cut-off), `night-audit/settings` | Admin › Property settings; Front desk / Night audit settings | U `The_cut_off_is_property_local_time_on_the_arrival_date`, `A_cut_off_before_check_in_time_means_the_next_morning`, `A_cut_off_in_the_hour_skipped_by_daylight_saving_moves_forward_an_hour`, `A_manual_audit_waits_for_the_earliest_time…`; I `The_scheduled_audit_waits_for_an_override_and_closes_one_day_per_run` ; U `LocalTimeTests` (DST gap, repeated hour, 23/25-hour days, unknown zone) (T1, T2) |
| 3(c)(1) Room moves | `front-desk/reservations/{id}/rooms/{line}/move`, `reservations/{id}/stay-changes` | Reservation details (move dialog) | I `A_move_leaves_the_old_room_vacant_dirty_keeps_the_folio…`, `An_upgrade_move_can_reprice_the_remaining_nights`, `Two_parallel_moves_into_one_room…`; W `The_reservation_page_moves_extends_and_reprices_a_stay…` |
| 3(c)(2) Early check-ins | check-in (early check-in fee, `AllowEarlyCheckIn`, a lower `EarlyCheckInFee` needs `folio.adjust` and `FeeWaiverReason`) | Check-in (fee line) | U `Early_check_in_is_free_from_grace_half_before_and_a_full_night_before_dawn`; I `HousekeepingApiTests.An_early_check_in_posts_its_fee_and_waiving_it_needs_folio_adjust_and_a_reason` (F4) |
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
| 8(i) Audit logs | `audit_logs` (insert-only); `GET audit-logs`, `audit-logs/{id}`, `audit-logs/entities` (`audit.read`; rows without a property also need `users.manage`); Admin › Audit log | `AuditAndIntegrityTests`; I `AuditLogApiTests.A_change_shows_who_made_it_with_its_values_and_only_in_its_own_property`, `Reading_needs_audit_read_and_rows_without_a_property_need_users_manage`, `Filters_are_validated_and_there_is_no_way_to_change_a_row`; W `The_admin_screen_lists_entries_with_an_ajax_partial_and_a_details_modal` (F3) |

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
| 10(g) Never delete posted charges | `IImmutableFinancialEntity` guard, insert-only triggers, revoked privileges, no delete endpoints | `Posted_financial_entity_cannot_be_modified_or_deleted_only_reversed`, `Folio_entries_cannot_be_updated_or_deleted_through_EF_or_SQL`, `There_is_no_update_or_delete_endpoint_for_entries_deposits_or_invoices` (hardened by F1 and F2), `InsertOnlyCoverageTests.Every_financial_table_and_the_audit_log_is_insert_only` (F2); runtime role check at start-up (F1) |
| 10(h) Void / adjustment on entries | `folio-entries/{id}/void|adjust|transfer|refund`, `deposits/{id}/void`, credit notes | `Void_reverses_the_charge_and_its_taxes_exactly_once_and_needs_folio_void`, `Parallel_voids_of_one_entry_post_one_reversal`, `Adjustment_is_a_new_entry_with_a_reason_and_scales_the_tax_lines`, `Voids_are_allowed_only_on_the_posting_business_date_and_once` |
| 10(i) User id for all changes with timestamps | `AuditSaveChangesInterceptor`, `CreatedBy`/`UpdatedBy` stamps | `Updating_an_entity_writes_an_audit_row_with_old_and_new_values`, `Creating_and_deactivating_are_audited_and_secrets_never_logged`, `Audit_log_is_insert_only_in_the_database` ; `AuditLogApiTests` (read side, F3); the audit row's IP is the real client behind the proxy (S4) |
