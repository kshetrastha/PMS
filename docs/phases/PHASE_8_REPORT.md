# Phase 8 report: night audit, KPIs, reports and exports (doc 6(a)–(j), 8(i))

Built to [PHASE_8_PLAN.md](PHASE_8_PLAN.md) with the approved defaults. Stopped here for review.

## Brief checklist

| Brief item | Where |
|---|---|
| 1. A real business date per property, advanced only by the audit | `business_dates` (`BusinessDay`); `StoredBusinessDateProvider` reads it (memoised per request) and falls back to the property's local date until the first audit creates the row. `BusinessDay.Advance` refuses to move from any date but the one being closed (`business_date_moved`). |
| 2. Night audit, scheduled at the cut-off and manual with a permission | `NightAuditEngine` with seven logged steps (`audit_runs`, `audit_run_steps`). Scheduled: the `night-audit` job (every 5 min, per property, advisory lock) closes one day per run once the cut-off on D+1 has passed. Manual: `POST /api/v1/night-audit/runs` (`nightaudit.run`) from 18:00 on D, run by `NightAuditWorker` under the same lock. |
| a. Pre-checks with warnings and an override reason | Arrivals not checked in, departures not checked out, open shifts, checked-out folios with a balance. A manual start with warnings needs a reason (400 without); a scheduled run stops in `WaitingForOverride` until a user gives one. |
| b. No-shows | `MarkNoShowsForAuditAsync`: every Confirmed booking arriving on or before D, with the Phase 5 penalty rules. |
| c. Room charges, taxes and packages, idempotent | The Phase 6 `RoomChargePoster` (posting key `night:{line}:{date}`). |
| d. End-of-day revenue and ledger close | `daily_revenue_summaries` (code × segment × source × channel) and `ledger_closes`, insert-only. |
| e. Daily statistics | `daily_statistics` and `daily_segment_statistics` (room type, segment, source, geography, channel, rate plan), insert-only. |
| f. Advance the business date | Steps d, e and f each commit their work and their step status in one transaction. |
| g. PDF audit pack | Manager's flash, revenue summary, ledger close, arrivals, departures, no-shows, in-house, rate and housekeeping discrepancies, pre-check warnings; stored in the document store. |
| Logged, resumable, never double-posts | Each step records attempts, timings, message and result. Resume restarts at the failed step; completed steps never run again. A failed step rolls back completely. A duplicate run for a closed day stops at the pre-checks. |
| 3. KPIs with comparable periods | `GET /api/v1/kpis` (by day, week or month) and `/kpis/dashboard`; last year = the same dates − 364 days. |
| 4. Operational reports | Arrivals, departures, extensions, in-house, no-shows, cancellations, group pickup, waitlist, lost demand, and revenue by source, segment, geography, channel and room type. 21 reports in the catalogue. |
| 5. Shift handovers | `cashier_shifts` and notes: open with a float, running totals, close with a count, variance reason, handover notes, hand-to, acknowledge, supervisor sign-off. |
| 6. Rate discrepancy report | Causes: posted differs from the booked price, manual price (with reason and who), not the plan's price, calendar override, mid-stay change, correction (void or adjustment). |
| 7. Housekeeping discrepancy report and room count | `housekeeping_room_counts`: skip, sleep, persons and not counted, against front-office occupancy. |
| 8. CSV and PDF exports | `GET /api/v1/reports/{name}/export?format=Csv\|Pdf` (`reports.export` plus the report's own permission). Pms.Web streams the file. |
| 9. UI | Reports area: dashboard (Chart.js), night audit wizard (polls an MVC JSON action), reports centre (generic Razor table with server paging and CSV/PDF), shifts and sign-offs. Front desk: My shift. Housekeeping: Room count. Rate plans: Room use. |

### Night audit steps

| # | Step | What it does | Transaction |
|---|---|---|---|
| a | pre-checks | Checks the run is for the stored business date and the day is not closed; gathers warnings; waits for an override when needed | read only |
| b | no-shows | Marks Confirmed bookings arriving on or before D, with penalties | per booking (Phase 5) |
| c | room-charges | Posts D's nights, taxes and package components for in-house stays | idempotent per night (Phase 6) |
| d | revenue | Revenue summary and ledger close for D | one transaction with the step's status |
| e | statistics | Daily and segment statistics for D | one transaction with the step's status |
| f | advance | Business date D → D+1 | one transaction with the step's status |
| g | pack | Builds and stores the PDF audit pack | after the close; a failure can be resumed |

### KPI formulas (plan section 4)

- **Rooms available** = physical rooms − out-of-order rooms (when the property excludes them; out-of-service rooms stay available).
- **Rooms sold** = occupied rooms − complimentary − house use (from the rate plan's `RoomUse`).
- **Occupancy** = rooms sold ÷ rooms available × 100. **Occupancy incl. comp** uses occupied rooms.
- **ADR** = room revenue ÷ rooms sold. **RevPAR** = room revenue ÷ rooms available.
- Room revenue = the day's Room-category postings, without no-show and cancellation charges (1010, 1020); those count in total revenue.
- Periods sum first and divide once. 2 decimal places, half away from zero; 0 when dividing by 0; no variance when last year is 0.

## STEP 3 verification

- **Build:** `dotnet build Pms.slnx` succeeded with 0 warnings.
- **Tests:** `dotnet test --solution Pms.slnx` passed 442 of 442: 249 unit and 193 integration, against PostgreSQL through `PMS_TEST_POSTGRES`. After that run I changed only the PDF column spacing; the affected classes passed again: unit 249, night audit 12, Web reports 3, billing 15.

| Brief check | Test |
|---|---|
| KPI unit tests | `ReportingRulesTests`: formulas, out-of-order basis, sum-then-divide, zero divisors, rounding, comparable weekday, CSV escaping, shift, discrepancy and timing rules, audit run state machine |
| Audit run twice posts nothing extra | `Running_the_audit_again_for_a_closed_day_posts_nothing_and_moves_nothing`: entry count and sum, date and statistics unchanged; the room-charge step posts 0 |
| Resume after a failed step | `A_failed_step_rolls_back_and_resume_completes_without_posting_twice`: a test hook fails the revenue step before commit; nothing of it is saved and the date does not move; resume completes; the revenue step's attempts = 2, room charges' = 1, no extra postings |
| Business date advances once | `Two_audits_at_once_start_one_run_and_the_date_moves_once` (one 202, one 409), the BusinessDay unit test, and the duplicate-run test |
| Exports open | API tests: CSV has a BOM, parses back, and escapes a formula cell; PDF starts with `%PDF-`, has `/Count 1`, "Page 1 of 1" and `%%EOF`; every report in the catalogue exports. I also generated the arrivals and manager's flash PDFs and opened them: tables, headers and page footers render correctly. |
| Web | `WebReportsTests`: wizard start, JSON polling to Completed, audit pack download, dashboard with chart data, report page, AJAX table, CSV/PDF through Pms.Web, shift open/close with a refused difference, room count, sidebar by permission |

Other tests:
- the scheduled run waits for an override, then catches up one day per run;
- permissions (FrontOffice cannot run the audit or read financial reports);
- rate discrepancies (manual price, correction, posted differs);
- housekeeping skip, sleep and not counted;
- shift expected cash and sign-off;
- a complimentary stay is occupied but not sold;
- the demo seeder runs once.

The catch-up test works out the expected date from property time and the cut-off. During verification I ran it both before and after the 03:00 cut-off, and both paths passed.

## Deviations from the plan

- **No "audit due" badge in the layout.** The night audit page shows whether the audit is due. The layout badge would have added an API call to every page.
- **Demo data:** two demo days, one shift and one room count are seeded. The two demo days are recorded statistics, revenue summary and ledger rows under completed runs marked "Demo day", not real postings. The planned manual-price night is not seeded; booking a manual price needs the reservation flow, so the rate discrepancy report is empty in the demo until someone books one.
- **Untested items:**
  - The overstay rule (default 14: in house, flagged, no charge for D) is implemented in the pre-checks and room charges, but no test covers it.
  - The rate discrepancy causes "not the plan's price", "calendar override" and "mid-stay change" are implemented but untested.
- **Not checked in a real browser.** The dashboard charts and the wizard's polling ran through tests only, which check the chart JSON and the polling action. Signing in needs the admin password, which I don't type.

## API

- **`/api/v1/night-audit`:**
  - `GET status` (`nightaudit.run`);
  - `POST runs` (202);
  - `GET runs` (`reports.financial`), `GET runs/{id}`;
  - `POST runs/{id}/resume`, `POST runs/{id}/override`;
  - `GET runs/{id}/pack` (`reports.financial`);
  - `GET|PUT settings` (PUT needs `admin.property.manage`).
- **`/api/v1/kpis`:** `GET` and `GET dashboard` (`reports.financial`).
- **`/api/v1/reports`:** `GET` (the catalogue, filtered by permission), `GET {name}`, `GET {name}/export?format=` (`reports.export`).
- **`/api/v1/shifts`:**
  - `current`, `colleagues`, `open`, `{id}/close`, `{id}/acknowledge`, `{id}/notes`, `{id}` (`shifts.operate`);
  - `GET` and `{id}/sign-off` (`reports.financial`).
- **`/api/v1/housekeeping/room-counts`:** `GET` (`housekeeping.read`), `POST` (`housekeeping.update`).
- **Rate plans:** now carry `roomUse` (`Revenue`, `Complimentary`, `HouseUse`).
- **New permission:** `shifts.operate` (FrontOffice, Accounting; Admin has all).

**Error codes:**
- `audit_too_early` (422);
- `audit_day_closed` and `audit_active` (409);
- `audit_not_failed` and `audit_not_waiting`;
- `business_date_moved`;
- `export_too_large` (422);
- `variance_reason_required` (422);
- `shift_already_open` (409);
- `self_sign_off`;
- `not_your_handover`.

## Data

**Migration `NightAudit`.** New tables:
- `business_dates`, backfilled with each property's local date;
- `audit_runs` and `audit_run_steps`;
- `daily_revenue_summaries`, `ledger_closes`, `daily_statistics`, `daily_segment_statistics`;
- `cashier_shifts` and `cashier_shift_notes`;
- `housekeeping_room_counts` and `housekeeping_room_count_lines`.

New columns:
- property audit settings (`occupancy_excludes_out_of_order`, `earliest_manual_audit_time`, `shift_variance_threshold`);
- `rate_plans.room_use`.

**Insert-only** (`MakeInsertOnly`): revenue summaries, ledger closes, both statistics tables, shift notes and room count lines.

**Partial unique indexes:**
- one completed run per day;
- one unfinished run per property;
- one open shift per user.

**No Hangfire** (LGPL). The audit uses the existing job runner, a per-property advisory lock and an in-process queue. At start-up, runs a stopped server left running are marked failed so they can be resumed, and pending runs are picked up again.

## Screens

- **Reports › Dashboard:** last closed day, month to date and year to date against last year; a 30-day trend and 14 days on the books (Chart.js 4.6.3, MIT, already in libman).
- **Reports › Night audit:**
  - status, pre-checks and the start form;
  - the run page with live steps, override, resume and the pack download;
  - settings modal.
- **Reports › Reports centre:** grouped catalogue; each report has filters, sortable columns, server paging, totals, notes, and CSV/PDF downloads that follow the filters.
- **Shifts:** My shift (open, totals, notes, close and hand over, acknowledge handovers); all shifts with sign-off.
- **Housekeeping › Room count.**
- **Rate plan form:** Room use.

## Limitations

- **Race window during steps d–f.** A posting dated D made while these steps run may miss D's summary. Postings made after the date moves are dated D+1.
- **Departures and cancellations** are counted between the previous audit and this one.
- **Computed reports** (KPIs, discrepancies, the flash) page in memory over bounded date ranges.
- **Manual runs execute as System.** `StartedBy` records the user who started them.
- **Manual-price attribution** names the user from the reservation's first audit log entry.
- **PDF output** is A4 landscape from the in-house `SimplePdf`, with Helvetica only. Characters outside Latin-1 are replaced.
- **Exports** are capped at 50,000 CSV rows and 5,000 PDF rows (`export_too_large` above that).

## Open questions (the defaults apply until answered)

1. Out-of-order rooms in occupancy: exclude them from rooms available (default), or count them as available?
2. Comp and house use: exclude them from rooms sold (default), or count comp rooms in ADR at zero revenue?
3. Unattended audit: should a scheduled run override warnings by itself ("automatic") instead of waiting for a person?
4. Late check-out and early check-in fees: room revenue (default), or reported apart?
5. Should cash payments be refused without an open shift?
6. Revenue reports for the open business date (live), or closed dates only (default)?
