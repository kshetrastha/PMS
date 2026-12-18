# Phase 4 plan: reservations and inventory (doc 2(a)–(d), 2(g), 8(e), 8(f))

Status: **approved 2026-12-16 (all defaults in section 7).** Built 2026-12-17 and approved; see [PHASE_4_REPORT.md](PHASE_4_REPORT.md).

This plan replaces [PHASE_2B_PLAN.md](PHASE_2B_PLAN.md), which covered the same ground before the Phase 4 brief arrived. Decisions from that plan are carried over where the brief agrees.

**Out of scope here:**

| Item | Phase |
|---|---|
| Check-in and check-out endpoints, room assignment | 6 (the transitions and guards are built now) |
| Folios, collecting deposits, posting cancellation penalties | 5 |
| Room moves, extensions, split-rate stays | 7 |
| Automatic no-shows at night audit | 8 |
| The real channel-manager adapter, emails and SMS | 9 |

## 1. What gets built

### Reservations (8(e))

- **Reservation (header):**
  - confirmation number;
  - booker guest (a Phase 3 guest);
  - company or travel agent;
  - source of business, channel, business segment, geographic segment;
  - arrival and departure dates (shared by all rooms), ETA (time of day);
  - special requests;
  - guarantee type: None, Deposit, Company, Travel agent, Card on file. No card data is ever stored; "card on file" is only a flag;
  - status, status reason, option expiry (for OnHold);
  - group link;
  - OTA or external reference;
  - deposit due (amount and date) and cancellation terms, snapshotted.
- **ReservationRoom (one or more per reservation):**
  - room type, assigned room (null until Phase 6), rate plan;
  - adults and children;
  - the guests staying in the room (link rows, one marked primary).
- **ReservationNight (one per room per night): the price snapshot** taken from `IRateQuoteService` when booking.
  - It stores the date, price, room revenue, taxes and total, plus the quote breakdown as JSON.
  - Rates changed later never change a booked night.
- **Status history** (insert-only): from, to, reason, who, when. The detail page shows it as a timeline; the audit log records the change as well.
- **Defaults for new bookings:**
  - The geographic segment comes from the booker's nationality, through the segment countries set up in Phase 3.
  - The source and business segment come from the company's defaults. The user can change all of them.

### Individual bookings (2(a))

- **Create:**
  1. Quote every room through `IRateQuoteService`.
  2. Check restrictions: the quote's violations (min or max stay, CTA, CTD, stop sell) block the booking.
  3. Check availability under inventory locks (section 3).
  4. Snapshot the nights, the deposit requirement and the cancellation terms.
- **Modify:** change dates, rooms, room type, rate plan, occupancy, guests or header fields. A reason is required when prices or dates change.
  - Nights whose room type, rate plan and occupancy are unchanged keep their stored price.
  - New or changed nights are quoted again.
- **Cancel:** a reason is required. The penalty is worked out from the snapshotted terms (free until a given time, then the policy amount) and stored on the reservation for Phase 5 to post.

### Groups (2(b))

- **Group / block master:**
  - code, name, organiser (guest or company);
  - dates, rate plan, cut-off date, status;
  - master billing flag (used by Phase 5).
- **Block lines:** a number of rooms per room type per date.
- **Pickup:** the group's reservations count against the block. The block manager shows blocked against picked up for each type and date.
- **Rooming list import (CSV):**
  1. Upload the file.
  2. Preview each row with validation and duplicate-guest warnings.
  3. Commit: guests are created or matched by email, and reservations are created in the group.
  - The import is all-or-nothing.
- **Release at cut-off:** after the cut-off date, unpicked rooms stop being held back. A job records the release and audits it.

### Availability engine

- **`IAvailabilityService`:** availability per room type per date, with each term of the formula visible (section 2).
- **`IOccupancyProvider`** replaces the Phase 2 stub. This turns on the "high occupancy" dynamic rule.

### Holds (2(c), 8(f)(1))

- A hold blocks rooms temporarily: room type, dates, count, expiry time, reason, and optionally a guest, company or group.
- It can be converted into a reservation, or released by hand.
- A job releases expired holds.

### Waitlist (2(c), 8(f)(2))

- **Waitlist entries:** requested dates, room type, rooms, adults, guest or contact name, phone or email, channel and notes.
  - Status: Waiting → Available → Booked / Expired / Cancelled.
- **Lost demand:** a denial (we had no room) or a regret (the guest declined, with a reason code such as price, dates or room type).
  - It can be recorded from the booking wizard when a search fails, or from the waitlist page.
- **Notification when rooms open up:** releases (cancellation, hold expiry, cut-off, allocation release) and a periodic job mark matching entries as **Available**.
  - The waitlist page and the dashboard badge show them.
  - Nothing is sent automatically. Emails and SMS come in Phase 9; staff contact the guest and log it in the Phase 3 communication log.

### Channel allocations (2(g))

- **Allocation:** per channel, room type and date, with:
  - a count;
  - a mode: **hard** (rooms set aside for the channel) or **soft** (a cap on what the channel can sell, nothing set aside);
  - a release period in days before arrival.
- **Free sell:** a flag on the channel. The channel sells from general availability with no cap.
- **Set in bulk** from a grid: date range, days of the week, count.
- **`IChannelInventoryPublisher`** with a no-op implementation.
  - Every inventory change writes a row to an outbox table in the same transaction, and a job hands the rows to the publisher.
  - Phase 9 swaps in the real adapter without losing changes.

### Guest stay history

- The Phase 3 `IGuestStayHistoryProvider` is filled from reservations: every reservation where the guest is the booker or stays in a room, newest first, with status.
- A reservations `IGuestMergeParticipant` moves bookers and room guests when guests are merged.

### Screens (Reservations area)

- **Availability calendar:** room type × date, 14 or 30 days.
  - Each cell shows available, and on hover sold, out of order, held, blocked and allocated.
  - Colour shows how full it is. Clicking a cell starts a booking.
- **Booking wizard:**
  1. Dates and occupancy.
  2. Room types with rate quotes (price, taxes, restrictions, availability).
  3. Guest search or create, using the Phase 3 search with its duplicate warning.
  4. Rooms, room guests, source, segments, ETA, requests.
  5. Deposit and guarantee summary.
  6. Confirm. The quote is run again; if the price changed, the wizard says so and asks again.
- **Reservation detail:** header, rooms and nights with their stored prices, deposit and cancellation terms, status timeline, and actions (modify, cancel, confirm, no-show, reinstate).
- **Reservation list:** filters for status, dates (arrival, departure, booked on), source, segment, channel, group and guest; server-side paging as in earlier phases.
- **Group block manager:** block grid with pickup, rooming list import, release.
- **Holds list**, **waitlist page** (entries, lost demand, Available matches), and the **channel allocation grid**.

## 2. Availability algorithm

For room type **t** on night **d** (a night belongs to the stay when arrival ≤ d < departure):

```
physical(t)     = active, non-deleted rooms of type t
outOfOrder(t,d) = distinct rooms of type t with an OutOfOrder period covering d (Phase 1; out of service stays sellable)
sold(t,d)       = reservation rooms of type t, night d, status in {Tentative, OnHold, Confirmed, CheckedIn}
held(t,d)       = Σ count of active holds for t covering d, not released and expiry > now
blockRest(t,d)  = Σ over group blocks of max(0, blocked(g,t,d) − picked(g,t,d)),
                  only while the group is not released and businessDate ≤ cutOff(g)
allocRest(t,d)  = Σ over HARD allocations of max(0, allocated(c,t,d) − picked(c,t,d)),
                  only while businessDate < d − releaseDays(c)

available(t,d)  = physical − outOfOrder − sold − held − blockRest − allocRest
```

- **Picked** is the group's (or channel's) own reservations, which are already inside `sold`. The unpicked remainder is what stays set aside, so nothing is counted twice.
- **Selling through a group or channel.** A booking for group g can also use its own remainder: `available + max(0, blocked − picked)`. A channel with a hard allocation can use `available + its remainder`. A soft allocation caps the channel at `min(available, allocated − picked)`. Free sell uses `available`.
- **A stay is available** when every night has at least the requested rooms. The service returns each night's terms, so the screens can show why a night is short.
- **Correctness never waits for a job.** Expired holds, passed cut-offs and released allocations stop counting the moment their time passes. The jobs only record the release (status change and audit), notify the waitlist and publish to channels.
- **Queries.** One grouped query per term over the date range (rooms, periods, reservation nights, holds, blocks, allocations), joined in memory per type and date. That is about six queries for any range, filtered in the database.
- **Occupancy (for pricing)** = (sold + blockRest) ÷ (physical − outOfOrder) per date. Holds are left out.

## 3. Concurrency: preventing double booking

**Choice: row-level locks on a per-day inventory table.** Every operation that **takes** inventory runs in one transaction that locks the affected nights first. That covers creating, modifying or reinstating a booking, creating or enlarging a hold, enlarging a group block, and raising a hard allocation.

1. `BEGIN` (Read Committed).
2. Make sure the lock rows exist: `INSERT INTO inventory_days (property_id, room_type_id, date) … ON CONFLICT DO NOTHING` for every type and night touched. A concurrent insert of the same key waits for the first and then does nothing.
3. `SELECT … FROM inventory_days WHERE … ORDER BY room_type_id, date FOR UPDATE`. Locks are always taken in this order, so two bookings cannot deadlock.
4. Compute availability (section 2). Under Read Committed each statement sees everything committed by whoever held the lock before.
5. Validate, write the reservation, then `SaveChanges`; the audit interceptor writes the audit rows in the same transaction.
6. `COMMIT` releases the locks.

**Notes:**
- **Granularity is one room type on one night.** Bookings for different dates or types never wait for each other. Two bookings for the last room on the same night queue for a few milliseconds; the second then sees zero and is refused (409, `errorCode: no_availability`).
- **Releasing needs no lock** (cancel, expiry, release): it only gives rooms back.
- **Out-of-order periods** (Phase 1) do not take locks. Putting a room out of order on a sold-out night shows as overbooked, which reflects reality.
- **Overbooking** is refused unless the user has `reservations.overbook` and gives a reason. It is stored and audited.
- **Retries.** A transient failure (deadlock `40P01`, serialisation failure) is retried up to 3 times by the execution strategy. A stale `Version` on modify returns 409.
- **The `inventory_days` table** holds keys only, with no business data. Its rows are inserted with raw SQL and are not audited. **This is a narrow exception to global rule 2 and needs your approval** (default 5).

**Alternatives considered:**
- **Optimistic counters per day** (sold or held numbers with xmin): every booking rewrites many counter rows, which floods the audit log, and the counters can drift from the real rows.
- **A PostgreSQL advisory lock per room type:** simpler, but it blocks bookings for unrelated dates of the same type.
- **Serializable isolation:** correct, but retries under load are hard to predict.

The integration test fires two parallel bookings at the last room and expects exactly one success. It runs the race several times.

## 4. Reservation status state machine

```mermaid
stateDiagram-v2
    [*] --> Tentative : create (tentative)
    [*] --> OnHold : create (option until)
    [*] --> Confirmed : create
    Tentative --> Confirmed : confirm
    OnHold --> Confirmed : confirm
    Tentative --> Cancelled : cancel (reason)
    OnHold --> Cancelled : cancel (reason) / option expired (job)
    Confirmed --> Cancelled : cancel (reason, penalty)
    Confirmed --> NoShow : no-show (reason, on/after arrival)
    Confirmed --> CheckedIn : check-in (Phase 6 action)
    CheckedIn --> CheckedOut : check-out (Phase 6 action)
    Cancelled --> Confirmed : reinstate (before arrival, availability)
    CheckedOut --> [*]
    NoShow --> [*]
```

| From → To | Guard |
|---|---|
| Tentative / OnHold → Confirmed | Availability still holds; the guarantee type is set |
| Tentative / OnHold → Cancelled | Reason required. No penalty for Tentative or OnHold |
| OnHold → Cancelled (job) | Option expiry has passed. Reason "Option expired"; actor System |
| Confirmed → Cancelled | Reason required. Business date ≤ arrival. The penalty is computed from the snapshotted terms |
| Confirmed → NoShow | Reason required. Business date ≥ arrival. The no-show penalty is snapshotted |
| Confirmed → CheckedIn | Business date = arrival (early arrival is Phase 7). Every room assigned and vacant (enforced once assignment exists in Phase 6) |
| CheckedIn → CheckedOut | Business date ≥ arrival. Balance rules come in Phase 5 |
| Cancelled → Confirmed (reinstate) | Before arrival. Inventory is re-checked under locks; the stored prices are kept |

- **Anything else is refused** with 422 `invalid_status_transition`, naming the allowed transitions.
- **Every transition** writes a status-history row (with reason and actor) and an audit row.
- **Inventory.** Tentative, OnHold, Confirmed and CheckedIn take inventory. Cancelled, NoShow and CheckedOut do not.
- **Where it lives.** The transitions are domain methods on `Reservation`, unit-tested in full. Check-in and check-out get API endpoints in Phase 6.

## 5. API (all need `X-Property-Id`)

| Area | Endpoints |
|---|---|
| Availability | `GET /api/v1/availability?from&to&roomTypeId&channelId&groupId`; `POST /api/v1/availability/search` (stay, occupancy → room types × rate plans with quotes and availability) |
| Reservations | list (filters: status, arrival/departure/created range, source, segment, channel, group, guest, search); get; create; `PUT` modify; `POST {id}/confirm`, `cancel`, `no-show`, `reinstate`; `GET {id}/history`; `POST {id}/cancellation-quote` (penalty preview) |
| Groups | list, get, create, update; `PUT {id}/blocks` (grid); `GET {id}/pickup`; `POST {id}/rooming-list/preview` (CSV) and `/commit`; `POST {id}/release` |
| Holds | list, create, `POST {id}/release`, `POST {id}/convert` |
| Waitlist | list, create, update status; lost demand: list and create (denial or regret) |
| Channel allocations | `GET /api/v1/channel-allocations?channelId&from&to`; `PUT` (bulk: range, weekdays, count, mode, release days) |

**Permissions:**
- Existing: `reservations.read`, `create`, `update`, `cancel`, `groups`, `holds`, and `channels.allocate`.
- New: `reservations.overbook` (Admin, Manager) and `reservations.noshow` (Admin, Manager, Front Office).
- `rates.override` is now used to book through a restriction or change a night's price.

## 6. Background jobs (Hangfire licence problem)

**The brief asks for Hangfire. Hangfire.Core is licensed LGPL-3.0, and global rule 13 allows only MIT, Apache or BSD packages. So the plan does not use it.**

| Job | Every | Does |
|---|---|---|
| Hold expiry | 5 min | Releases holds past their expiry; audit as System |
| Option expiry | 5 min | Cancels OnHold reservations past their option date ("Option expired") |
| Group cut-off release | 1 h | Releases unpicked block rooms of groups past cut-off (by property business date) |
| Allocation release | 1 h | Records released hard allocations |
| Waitlist matcher | 15 min, and after each release | Marks waiting entries Available when their stay fits |
| Channel outbox | 1 min | Hands inventory changes to `IChannelInventoryPublisher` (no-op now) |

Each job:
- runs per property as the System actor;
- is idempotent;
- takes a PostgreSQL advisory lock, so only one API instance runs it at a time;
- can be triggered directly in tests.

## 7. Defaults to approve

1. **Job runner (replaces Hangfire):** a small built-in scheduler (`BackgroundService` plus PostgreSQL advisory locks), with no new package. Alternative: **Quartz.NET** (Apache-2.0) with its PostgreSQL job store, if you want persistent schedules and a dashboard. Hangfire itself would need an exception to rule 13.
2. **Overbooking** is refused unless the user has `reservations.overbook` and gives a reason.
3. **Restriction violations block a booking.** A user with `rates.override` can book anyway with a reason.
4. **All rooms in a reservation share its dates** (the brief puts dates on the reservation). Different dates mean separate reservations or a group.
5. **The `inventory_days` lock table** is technical, inserted with raw SQL and not audited (section 3). So is the channel outbox. Both are narrow exceptions to rule 2.
6. **Extra transitions beyond the brief:** Tentative/OnHold → Cancelled, OnHold expiry → Cancelled, and reinstate (Cancelled → Confirmed before arrival). Without them stale tentative bookings could never be cleared.
7. **New bookings default to Confirmed.** Tentative and OnHold must be chosen; OnHold needs an option date (default 48 hours, at most 14 days). All three take inventory.
8. **Confirmation numbers** are `<PROPERTYCODE>-<6 digits>`, numbered per property, from a counter row with an optimistic retry.
9. **Arrival dates** cannot be before the business date. A stay can be up to 90 nights, up to 10 rooms per reservation, and up to 2 years ahead.
10. **Modifying a booking:**
    - Unchanged nights keep their stored price.
    - Changed nights are quoted again, with lead time counted from the original booking date (answers Phase 2 open question 4).
    - Changing one night's price by hand needs `rates.override` and a reason.
11. **Cancellation and deposit terms are snapshotted** at booking: free until (UTC), penalty, no-show penalty, deposit amount and due date. Later policy changes do not affect existing bookings.
    - Removing one room from a multi-room booking computes a penalty for that room the same way.
12. **Group cut-off** defaults to 21 days before arrival. Unpicked rooms count as released once the business date passes cut-off.
    - The rooming list import is all-or-nothing, matches guests by email (exact, normalised) and otherwise creates them.
13. **Hold expiry** defaults to 24 hours, up to 14 days.
14. **Channel allocations:**
    - The default release period is 7 days.
    - Hard allocations set rooms aside, soft ones only cap, and free sell ignores allocations.
    - A channel booking takes its own remainder first.
15. **The waitlist is matched automatically but contacted by hand.** "Available" is a status and a badge; nothing is sent automatically.
16. **Stay history** lists every reservation of the guest (booker or room guest) with its status, including upcoming and cancelled ones, newest first.
17. **Guest nationality** is optional when booking. Tourism tax stays "conditional" as in Phase 2, and check-in (Phase 6) will require it.
18. **Demo data** in the main property, relative to the business date:
    - about 40 reservations across all statuses and the next 60 days, so the calendar and the high-occupancy rule show;
    - one group with a block, partly picked up;
    - two holds, three waitlist entries and some lost demand;
    - hard allocations for the BOOKING channel.

## 8. Tests (STEP 3)

**Unit tests:**
- the availability formula: out of order, sold, holds, blocks before and after cut-off, hard, soft and free-sell allocations, group and channel remainders;
- every allowed and refused status transition, with its guards;
- the cancellation penalty window and the no-show penalty;
- stored prices on modify;
- CSV rooming list parsing and validation;
- occupancy.

**Integration tests (PostgreSQL):**
- **Two parallel bookings for the last room: exactly one succeeds.** The race repeats, and parallel holds against a booking are covered too.
- Overbooking needs the permission.
- A restriction violation blocks the booking; the override needs `rates.override`.
- Group cut-off release, and a passed cut-off counts as released even before the job.
- Hold expiry (the job is triggered directly, with the clock moved).
- Option expiry.
- Invalid status transitions return 422.
- Each transition is audited with its reason.
- Price snapshot: a rate changed after booking does not change the reservation.
- Occupancy feeds the high-occupancy rule.
- Stay history, and a guest merge moving reservations.
- Property isolation.
- The outbox receives inventory changes.

**Web tests:** every Reservations screen renders, the wizard books end to end, and the list filters work.

## 9. Open questions (defaults above apply if not answered)

1. **Overbooking allowance:** should a fixed allowance per room type (say +2) be sellable without the permission, as many hotels do?
2. **Deposit deadline:** should an unpaid deposit after its due date auto-cancel the booking (once Phase 5 can see payments), or only warn?
3. **Multi-room cancellation penalty:** per room as built, or capped per reservation?
4. **Rooming list matching:** match existing guests by email only, or also by name + date of birth?
5. **Phase numbering:** the briefs now put guest profiles at 3, reservations at 4, billing at 5, front desk at 6 and channel interfaces at 9. Once this plan is approved I will update the build plan's table to match.
