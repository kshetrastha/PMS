# Progress

Last updated: 2026-12-22

## Availability calendar redesign. Done 2026-12-22, waiting for review

- Reservations › Availability has a day grid (7, 14 or 30 nights) and a month page of the whole house.
- Each night shows rooms left, how full it is, and the price and restrictions of a chosen rate plan. A room type opens to show what takes its rooms.
- Dragging or two clicks choose a stay to book or hold, with a warning for full nights and restrictions.
- Holds, group blocks and channel allocations now also send `staysChanged`, so open calendars and Stay View follow them.
- No new endpoints, permissions or migrations. Browser tests: `tests/Pms.E2ETests/AvailabilityTests.cs`.

## Phase 11: Stay View. Done, waiting for review

- A room calendar at **Front desk › Stay View**, in both the API (`/api/v1/stay-view`) and the UI: side panel, booking forms, dragging, search, filters and the unassigned list.
- PostgreSQL now refuses overlapping stays and blocks in one room (migration `StayView`).
- New permissions `stayview.read` and `frontdesk.override`; new browser test project `tests/Pms.E2ETests`; new [README](../README.md).
- Report: [phases/PHASE_11_REPORT.md](phases/PHASE_11_REPORT.md). Its four rules were confirmed on 2026-12-22.

## Phase 10: Hardening and release. Done, waiting for review

- Report: [phases/PHASE_10_REPORT.md](phases/PHASE_10_REPORT.md), with the final requirement traceability matrix.
- Step 1 (audit): [phases/PHASE_10_AUDIT.md](phases/PHASE_10_AUDIT.md). It covers financial integrity, the full requirement trace (outline sections 1–10), OWASP Top 10, performance on a 300-room property with 2 years of history, and time zones. It lists 18 findings and the proposed fixes.
- Step 2: all 18 findings fixed, as approved:
  - database roles and the runtime role check;
  - insert-only coverage test;
  - audit-log API and the Admin › Audit log screen;
  - early check-in test;
  - Web and API security headers;
  - persisted Data Protection keys;
  - auth rate limits and forwarded headers;
  - outbound address guard;
  - DST-safe `LocalTime` and loud time-zone errors;
  - Web dates from the business date;
  - discrepancy report, trigram search and night-audit room-charge speed-ups.
- Release: Dockerfiles, `docker-compose.prod.yml` (db, migrate job, api, web, Caddy proxy, nightly backup), GitHub Actions CI, health checks, a backup and restore runbook, the configuration reference and deployment guide ([operations/](operations/)), and role guides ([guides/](guides/)).
- Not run here: the Docker images and compose (no Docker on this machine) and the CI workflow (no remote yet).
- A front desk and admin manual test guide is in [testing/FRONT_DESK_AND_ADMIN_TEST_GUIDE.md](testing/FRONT_DESK_AND_ADMIN_TEST_GUIDE.md), with a Word copy alongside.

## Phase 9: Interfaces. Done, approved 2026-12-17

- Built in both the API and the UI, with vendor-neutral adapters (no vendors named yet):
  - common infrastructure: interface configurations with encrypted credentials, an outbox with backoff and dead letters, an idempotent inbox, redacted call logs, alerts, interface API keys with HMAC signatures, and signed vendor webhooks
  - POS lookup, charges and voids with an Idempotency-Key and outlet-to-code mapping; a daily balanced GL journal (CSV, versioned, insert-only)
  - channel manager ARI publishing and OTA booking, modification and cancellation; the public booking engine API with CORS and rate limits
  - a payment gateway adapter with cards on file (token, brand, last 4 and expiry only) and dispute webhooks; concierge requests and vendors with an optional folio charge
  - Admin › Interfaces (configuration, keys, monitor with retry and discard, channel mapping), Billing outlets, accounting export and cards on file, and Front desk › Concierge
- Report: [phases/PHASE_9_REPORT.md](phases/PHASE_9_REPORT.md). Build: 0 warnings, 0 errors. Tests: 474 of 474 pass (268 unit, 206 integration).

## Phase 7: Room status, housekeeping and mid-stay changes. Done, approved 2026-12-17

- Built in both the API and the Housekeeping UI:
  - live room status (occupancy derived, housekeeping stored with history, operational from status periods) pushed through a SignalR hub after each commit
  - daily cleaning tasks with arrival priority, a drag-and-drop task board, the attendant view and inspections (no self-inspection; a fail sends a re-clean back)
  - maintenance tickets with photos that take rooms out of order or service and return them Dirty when closed
  - late check-out and early check-in fees in the property's time zone, waivable with folio.adjust and a reason
  - room moves, extensions with a quote and deposit top-up, and split-rate stays posted night by night, from dialogs on the reservation page
- Report: [phases/PHASE_7_REPORT.md](phases/PHASE_7_REPORT.md). 398 of 398 tests pass.

## Phase 6: Front desk. Done, approved 2026-12-17

- Built in both the API and the Front Desk UI:
  - room assignment with ranked suggestions, upgrades with a reason, a row lock against double booking, and nightly auto-assign for tomorrow
  - check-in with every pre-check reported at once, ID verification, folios, deposits applied, a card pre-authorisation and a registration card PDF
  - check-out with settlement per window (payment, hold capture or city ledger), automatic invoices, closed folios and rooms set Dirty; express check-out
  - walk-ins in one transaction; a no-show job at each property's cut-off in its own time zone, with undo
  - the Today dashboard, Arrivals / In house / Departures / No-shows lists, and front desk buttons on the reservation page
- The report has the checklist, verification, deviations, limitations and open questions: [phases/PHASE_6_REPORT.md](phases/PHASE_6_REPORT.md).
- Build: 0 warnings, 0 errors. Tests: 365 of 365 pass (201 unit, 164 integration).

## Phase 5: Billing and folios. Done, approved 2026-12-17

- Built in both the API and the Billing UI:
  - transaction codes; folios with up to 8 windows; an insert-only ledger with voids, adjustments, transfers and refunds
  - idempotent nightly room charges with tax and service-charge child lines; manual and POS postings
  - deposits held on the reservation and applied to the folio; penalties posted on cancel and no-show
  - routing rules and split windows; fake card gateway (token, brand and last 4 only)
  - gap-free invoices and credit notes with PDFs from a small in-house writer (PDFsharp turned out to be AGPL)
- The report has the checklist, verification, deviations, limitations and open questions: [phases/PHASE_5_REPORT.md](phases/PHASE_5_REPORT.md).
- Build: 0 warnings, 0 errors. Tests: 315 of 315 pass (169 unit, 146 integration).

## Phase 4: Reservations and inventory. Done, approved 2026-12-17

- Built in both the API and the Reservations UI:
  - reservations with rooms, per-night price snapshots, stored deposit and cancellation terms, and the status machine with reasons and history
  - availability engine (`IAvailabilityService`) with row locks on `inventory_days`; the last-room race lets exactly one booking through
  - groups with blocks, cut-off, pickup and CSV rooming-list import; holds; waitlist and lost demand; hard and soft channel allocations with free sell
  - background jobs without Hangfire (built-in runner with advisory locks), a channel outbox with a no-op publisher
  - occupancy for dynamic pricing and guest stay history from real bookings; guest merge moves bookings
  - a demo seed of 40 reservations, a group, holds, waitlist and allocations
- The report has the availability formula, concurrency, status machine, jobs, deviations, limitations and open questions: [phases/PHASE_4_REPORT.md](phases/PHASE_4_REPORT.md).
- Build: 0 warnings, 0 errors. Tests: 284 of 284 pass (156 unit, 128 integration).

## Phase 3: Guest profiles. Done, approved 2026-12-16

- Built in both the API and the Guests UI:
  - guest profiles with phones, address, VIP, company link and marketing consent
  - identity documents with AES-256-GCM encrypted numbers and scans, masked in every list, audited reveal
  - preferences, communication log, loyalty and notes, stay-history endpoint (empty until reservations)
  - companies and travel agents; per-property sources of business, business and geographic segments
  - scored duplicate detection, a review queue and an audited merge wizard
  - a demo seed of 38 guests including 3 deliberate duplicate pairs
- The report has the encryption design, key setup, duplicate rules, deviations, limitations and open questions: [phases/PHASE_3_REPORT.md](phases/PHASE_3_REPORT.md).
- Build: 0 warnings, 0 errors. Tests: 223 of 223 pass (120 unit, 103 integration).

## Phase 2: Rates and tax configuration. Done, approved 2026-12-16

- Built in both the API and the Rates UI:
  - effective-dated taxes and charges with exemptions
  - rate plans (BAR, corporate, packages, OTA derived with parity)
  - seasons, dynamic rules, overrides and restrictions
  - deposit and cancellation policies, channels
  - the quote service, now the single source of truth for prices
  - a demo seed of Malaysian taxes and four plans
- The report has the precedence rules, limitations and open questions: [phases/PHASE_2_REPORT.md](phases/PHASE_2_REPORT.md).
- Build: 0 warnings, 0 errors. Tests: 149 of 149 pass (71 unit, 78 integration).

## Phase 1: Property module. Done

- Built in both the API and the Admin UI:
  - property settings
  - room types with amenities
  - room attributes and rooms
  - out-of-order and out-of-service periods
  - bulk room creation
  - a demo seed of 3 room types and 30 rooms
- The report has the details, the MinimumRate assumption, known limitations and open questions: [phases/PHASE_1_REPORT.md](phases/PHASE_1_REPORT.md).
- Build: 0 warnings, 0 errors. Tests: 97 of 97 pass (49 unit, 48 integration).

## Phase 0: Foundation (API-first). Done

- The report has what was built, the brief checklist, endpoints, tables, test results and open questions: [phases/PHASE_0_REPORT.md](phases/PHASE_0_REPORT.md).
- Rebuilt to the API-first brief: Pms.Web now references only Pms.Contracts and calls Pms.Api through typed HttpClients.

## Known issues

- No working container engine: WSL fails with `REGDB_E_CLASSNOTREG`. Integration tests use `PMS_TEST_POSTGRES` from the git-ignored `tests/Pms.IntegrationTests/testsettings.json`.
- The project targets .NET 10, but only the .NET 11 SDK is installed. `global.json` rolls forward.

## Next

- Phase 2 approved 2026-12-16. Its report's 5 open questions are still unanswered; they keep the built defaults until changed.
- Phase 3 approved 2026-12-16. Its report's 4 open questions are still unanswered; they keep the built defaults until changed.
- Phase 4 approved 2026-12-17. Its report's 5 open questions are still unanswered; they keep the built defaults until changed.
- Phase 5 approved 2026-12-17. Its report's 5 open questions are still unanswered; they keep the built defaults until changed.
- Phase 6 approved 2026-12-17. Its report's 5 open questions are still unanswered; they keep the built defaults until changed.
- Phase 7 approved 2026-12-17. Its report's 6 open questions are still unanswered; they keep the built defaults until changed.
- Phase 8 (night audit, KPIs, reports, exports, shifts) plan approved with its defaults and built 2026-12-17: [phases/PHASE_8_PLAN.md](phases/PHASE_8_PLAN.md), report [phases/PHASE_8_REPORT.md](phases/PHASE_8_REPORT.md). 442 of 442 tests pass. Approved 2026-12-17; its 6 open questions are still unanswered and keep the built defaults until changed.
- Phase 9 (interfaces) plan approved with its defaults and built 2026-12-17: [phases/PHASE_9_PLAN.md](phases/PHASE_9_PLAN.md), report [phases/PHASE_9_REPORT.md](phases/PHASE_9_REPORT.md). 474 of 474 tests pass. Approved 2026-12-17; the vendor questions and 6 other open questions are still unanswered and keep the built defaults until changed.
