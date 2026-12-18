# Phase 4 report: reservations and inventory (doc 2(a)–(d), 2(g), 8(e), 8(f))

**Status:** built and tested, 2026-12-17. Approved 2026-12-17.
**Plan:** [PHASE_4_PLAN.md](PHASE_4_PLAN.md). Its 18 defaults were approved as written, including the built-in job runner in place of Hangfire. The changes made while building are listed under "Deviations".
**Build:** `dotnet build Pms.slnx` gives 0 warnings and 0 errors.
**Tests:** 284 of 284 pass: 156 unit and 128 integration. Phase 3 ended at 223.
- 36 of the new tests are unit tests.
- 20 are reservation API tests against PostgreSQL.
- 5 are Web tests (Web → API → PostgreSQL).
- The reservation API tests were run four times in a row; all passed each time, including 6 rounds of the last-room race per run.

## Brief checklist

| Brief item | Status | Where |
|---|---|---|
| Reservation: confirmation number, booker, company/agent, source, channel, business and geographic segment, arrival/departure, ETA, special requests, guarantee, status, group link | Done | `Domain/Reservations/Reservation.cs`. The geographic segment is filled from the booker's nationality unless it is given |
| ReservationRoom: room type, assigned room (null until assignment), rate plan, adults/children, per-night price snapshot, guests in the room | Done | `ReservationRoom`, `ReservationNight` (price, room revenue, taxes, total, breakdown JSON) and `ReservationRoomGuest` |
| Per-night rates stored from `IRateQuoteService` at booking and never silently changed | Done | Unchanged nights keep their price on modify. Test: `Booking_stores_a_price_snapshot_that_later_rate_changes_do_not_touch` |
| Status machine with guards; invalid transitions rejected; every transition audited with a reason | Done | `ReservationStatusRules` plus domain methods. An invalid transition returns 422 `invalid_status_transition`. Each change writes a `reservation_status_changes` row (insert-only) and a StatusChange audit row |
| Check-in and check-out: transitions and guards only | Done | `CheckIn` and `CheckOut` exist with their guards. There are no endpoints yet (Phase 6) |
| Individual bookings: create, modify, cancel, with quote, restriction check, deposit from policy and cancellation penalty from policy | Done | `BookingService`, `ReservationCreator`, `UpdateReservationCommand`, `CancelReservationCommand`, and the cancellation-quote preview |
| Groups: block per room type per date, cut-off, pickup, CSV rooming list, release at cut-off, master billing flag | Done | `Group` and `GroupBlock`, `GroupFeatures.cs`, and the job `group-cutoff-release`. The master billing flag is stored for Phase 5 |
| Availability engine, `IAvailabilityService`, locking against double booking | Done | `AvailabilityCalculator` (pure) and `AvailabilityService` (6 grouped queries), plus row locks on `inventory_days` (see "Concurrency") |
| `IOccupancyProvider` for Phase 2 dynamic pricing | Done | `ReservationOccupancyProvider` replaces the Phase 2 stub. Test: `Occupancy_from_bookings_feeds_the_high_occupancy_rule` |
| Holds with expiry and an auto-release job | Done | `InventoryHold`, the job `hold-expiry`, and convert-to-booking |
| Waitlist with demand capture, denials and regrets, notify when availability opens | Done | `WaitlistEntry`, `LostDemand`, `WaitlistMatcher`. Matching runs after every release and every 15 minutes. "Notify" is a status and badge; nothing is sent (approved default 15) |
| Channel allocations: per channel, room type and date; hard or soft; free sell | Done | `ChannelAllocation`, `Channel.FreeSell` (with a switch on the Rates channel form), and the job `allocation-release` |
| `IChannelInventoryPublisher` with a no-op implementation | Done | `ChannelInventoryChange` outbox, the job `channel-outbox`, and `NoOpChannelInventoryPublisher` |
| Guest stay history filled from reservations | Done | `ReservationStayHistoryProvider`. `ReservationsMergeParticipant` moves bookings and room guests on a guest merge |
| UI: availability calendar, booking wizard, reservation detail, filtered reservation list, group block manager with pickup, waitlist page | Done | Reservations area (see "Screens"). It also has holds, lost demand and channel allocation screens |
| Verify: two parallel bookings for the last room, only one succeeds | Done | `Two_parallel_bookings_for_the_last_room_only_one_succeeds`: 6 rounds, plus a hold racing a booking |
| Verify: restriction violations block booking | Done | `Restriction_violations_block_the_booking_unless_overridden` |
| Verify: group cut-off release | Done | `Group_blocks_set_rooms_aside_until_cut_off_and_the_job_releases_them` |
| Verify: hold expiry | Done | `Expired_holds_stop_counting_at_once_and_the_job_records_the_expiry` |
| Verify: invalid status transitions rejected | Done | `Invalid_status_transitions_are_rejected_and_every_transition_is_recorded` plus 15 unit cases |
| Verify: builds and tests pass | Done | See the header |

## Availability (as built)

For room type *t* on night *d*:

```
available = physical − outOfOrder − sold − held − Σ max(0, blocked − picked) − Σ max(0, hardAllocated − picked)
```

- **sold** counts room-nights of Tentative, OnHold, Confirmed and CheckedIn bookings.
- **held** counts live holds only: active and not yet expired.
- **Blocks** count while the group is active and the business date is on or before its cut-off.
- **Hard allocations** count while the business date is before the night minus the release days.
- **Picked** rooms are already inside *sold*, so nothing is counted twice.

**Selling through a group or channel:**
- A group may also sell its own unpicked block.
- A channel may also sell its own hard remainder.
- A soft allocation caps the channel at Σ(allocated − picked) unless the channel is on free sell.
- **A channel with no allocation row for that night is not capped** (decision taken while building).

**Overbooking** shows as a negative number. **Occupancy** for pricing is (sold + unpicked blocks) ÷ (physical − out of order), across all types, per date.

**Correctness never waits for a job.** Expiry, cut-off and release are evaluated on every query. The jobs only record what happened (status, audit, waitlist, outbox).

## Concurrency (as built)

Every operation that takes inventory runs the same steps in one Read Committed transaction (`ITransactionRunner`):
1. `INSERT … ON CONFLICT DO NOTHING` the `inventory_days` key rows.
2. `SELECT … ORDER BY room_type_id, date FOR UPDATE` them.
3. Compute availability.
4. Write.
5. Commit.

These operations are: create, modify, reinstate, convert a hold, create a hold, enlarge a group block, raise a hard allocation, and the rooming-list import.

**Deadlocks:**
- Locks are always taken in the same order, so two bookings cannot deadlock each other.
- A deadlock or serialisation failure (`40P01`, `40001`) is still retried up to 3 times, with a fresh change tracker.

**Hard allocations** are written first and then checked (`Available < 0` rolls back), so the check sees the new allocation exactly as availability will.

**Releasing takes no lock:** cancel, expiry and release only give rooms back.

## Status machine (as built)

As in the plan's diagram:
- Tentative and OnHold go to Confirmed or Cancelled.
- Confirmed goes to CheckedIn, Cancelled or NoShow.
- CheckedIn goes to CheckedOut.
- Cancelled goes back to Confirmed (reinstate).

**Guards:**
- A reason is required for cancel, no-show and reinstate.
- Cancel is allowed up to the arrival date. No-show is allowed on or after it.
- Reinstate is allowed up to arrival, with availability re-checked under the locks.
- Check-in needs the arrival date and every room assigned.
- The option-expiry job cancels as System with the reason "Option expired".

**Penalties** come from the terms stored at booking:
- Tentative and OnHold cancellations are free.
- A Confirmed cancellation is free until the stored free-until time, then costs the stored penalty, per room.
- No-show uses the stored no-show penalty.
- Penalties are recorded on the reservation for Billing (Phase 5); nothing is posted yet.

## Background jobs

There is no Hangfire (LGPL-3.0, global rule 13). Instead, `ReservationJobRunner` is a `BackgroundService`. It ticks every 30 seconds and runs each due job per property:
- as the System actor;
- under a `pg_try_advisory_lock` per job and property, so only one API instance runs it.

| Job | Every | Does |
|---|---|---|
| `hold-expiry` | 5 min | Holds past expiry → Expired (audited) |
| `option-expiry` | 5 min | OnHold bookings past their option → Cancelled, "Option expired" |
| `group-cutoff-release` | 1 h | Active groups past cut-off → Released |
| `allocation-release` | 1 h | Hard allocations inside their release window → marked released |
| `waitlist-match` | 15 min | Waiting entries whose stay now fits → Available; stale ones → Expired |
| `channel-outbox` | 1 min | Pending `channel_inventory_changes` → `IChannelInventoryPublisher` (no-op), marked published |

**Configuration:** `Jobs:Enabled` (default true) and `Jobs:TickSeconds`. Tests turn the runner off and call `ReservationJobRunner.RunAsync` directly.

## API

All endpoints need `X-Property-Id`. Errors use these `errorCode`s:
- `no_availability` (409)
- `restriction_violated` (422)
- `price_changed` (409, when `expectedTotal` no longer matches)
- `invalid_status_transition` (422)
- `reservation_not_modifiable` (422)

| Endpoint | Permission |
|---|---|
| `GET /api/v1/availability?from&to&roomTypeId&channelId&groupId` (max 62 nights) | reservations.read |
| `POST /api/v1/availability/search` | reservations.read |
| `GET /api/v1/reservations` (status, arrival/departure/booked ranges, source, segment, channel, group, guest, search; sort arrival, departure, booked, confirmation, status) | reservations.read |
| `GET /api/v1/reservations/{id}`, `GET …/history`, `POST …/cancellation-quote` | reservations.read |
| `POST /api/v1/reservations` | reservations.create (+ reservations.overbook / rates.override for the reasons) |
| `PUT /api/v1/reservations/{id}` (send `version`) | reservations.update |
| `POST …/confirm`, `POST …/reinstate` | reservations.update |
| `POST …/cancel` | reservations.cancel |
| `POST …/no-show` | frontdesk.noshow |
| `GET/POST /api/v1/groups`, `GET/PUT /api/v1/groups/{id}` | read / reservations.groups |
| `PUT /api/v1/groups/{id}/blocks`, `GET …/pickup`, `POST …/rooming-list/preview`, `POST …/rooming-list/commit` (multipart CSV), `POST …/release`, `POST …/cancel` | reservations.groups (pickup: read) |
| `GET/POST /api/v1/holds`, `POST /api/v1/holds/{id}/release` | read / reservations.holds |
| `POST /api/v1/holds/{id}/convert` | reservations.create |
| `GET/POST /api/v1/waitlist`, `POST /api/v1/waitlist/{id}/status` | read / reservations.holds |
| `GET/POST /api/v1/lost-demand` | read / reservations.create |
| `GET /api/v1/channel-allocations`, `PUT /api/v1/channel-allocations` | read / channels.allocate |

**New permission:** `reservations.overbook`, held by Admin and Manager.

## Tables

| Table | Notes |
|---|---|
| `reservations` | Status, option, penalty, overbook and override reasons; `(property_id, confirmation_number)` unique |
| `reservation_rooms` | Type, plan, assigned room, occupancy, total, stored deposit and cancellation terms, cancelled flag |
| `reservation_nights` | Key `(reservation_room_id, date)`; price, room revenue, taxes, total, breakdown JSON, manual-price reason |
| `reservation_room_guests` | Link rows; may be deleted |
| `reservation_status_changes` | **Insert-only** (`MakeInsertOnly`); from, to, reason, actor, time |
| `groups`, `group_blocks` | Block cells per type and night |
| `inventory_holds`, `waitlist_entries`, `lost_demand`, `channel_allocations` | |
| `inventory_days` | Lock keys only, not audited (approved default 5) |
| `confirmation_counters` | One row per property, not audited |
| `channel_inventory_changes` | Outbox, not audited |
| `channels.free_sell` | New column |

## Screens (Pms.Web, Reservations area)

The sidebar has a Reservations section. Every page shares a sub-navigation.

**Availability calendar:**
- Room types × dates for 7–31 days, with an occupancy row.
- "Sellable for" a chosen channel.
- Sold-out cells are yellow and overbooked cells red; a tooltip shows each term.
- Clicking a number starts a booking for that night and type.

**Reservations list:**
- Filters: search, status, arrival range, booking range, channel, source and segment.
- Sortable, paged on the server and loaded by AJAX.

**Booking wizard:** three steps.
1. **Dates and guests** is a plain GET, so every step can be bookmarked.
2. **Room type and rate** shows availability, quotes, deposit and cancellation terms, and restriction reasons. Overrides are offered only to users with the permission.
3. **Guest, deposit and confirm:**
   - pick a guest (Select2) or create one inline;
   - status (Confirmed, Tentative, or OnHold with option hours) and guarantee;
   - source, segment, ETA, requests, reference, and the override reasons.

   The page sends the total it showed. If the price moved, the API refuses with `price_changed` and the page re-renders with the new quote and the message.

**Reservation detail:**
- Rooms with their stored nights, guests and stored terms.
- The status history with reasons.
- Buttons shown only when the transition is allowed: Modify, Confirm, Cancel (shows the penalty preview), No-show and Reinstate.

**Modify page:**
- Change the dates.
- Per room: type, plan, occupancy, or remove it.
- Add a room.
- Edit the details.
- A reason field.

**Group pages:**
- List with a pickup bar, and a create/edit modal.
- Detail page:
  - an editable block × pickup grid;
  - rooming-list upload with a row-by-row preview, then "Import N reservations" (all or nothing);
  - "Book in group", "Release now" and "Cancel group".

**Holds, waitlist and lost demand:**
- **Holds:** create (with an optional guest), release with a reason, and "Book" to convert.
- **Waitlist:** shows rooms free now, a "Book" link, and close. Adding an entry can also record the denial.
- **Lost demand:** a list and a form.

**Channel allocations:** a grid of picked/allocated cells, coloured by mode, and a "Set allocation" modal (range, weekdays, rooms, mode, release days).

## Demo data

The main property gets reservations when `Seed:DemoData` and the new `Seed:DemoReservations` are both on (both default to on in Development). All dates are relative to the business date.
- 40 reservations on BAR over the next 60 days, 1–4 nights each. They are Confirmed, Tentative, OnHold or Cancelled, with some on the BOOKING channel. The first fortnight is busier.
- The group ACME27, five weeks out, half picked up.
- 2 holds, 3 waitlist entries and 2 lost-demand rows.
- One hard BOOKING allocation of the first room type for 30 nights after the release window.

It ran against the local dev database on 2026-12-17: "Seeded 40 demo reservations, 1 group, 2 holds and 3 waitlist entries". Integration tests turn `Seed:DemoReservations` off, so the Phase 2 pricing tests on the main property stay deterministic.

## Deviations from the plan

1. **No `reservations.noshow` permission.** The existing `frontdesk.noshow` (Admin, Manager, Front Office) guards no-show instead of a new duplicate permission.
2. **Confirmation numbers** come from `INSERT … ON CONFLICT DO UPDATE … RETURNING` on `confirmation_counters`, taken before the booking transaction, not from an optimistic retry. The row lock makes it safe under concurrency, but a booking that then fails leaves a gap in the sequence.
3. **Optional money on rooms and reservations** (deposit, penalties) is stored as a nullable `numeric(18,2)` plus the reservation's currency, not as nullable `Money` complex types. Totals and night prices are `Money`.
4. **A modify reason** is written as its own audit row (`ModifyReason`) next to the reservation's Update row, because an Update row carries changed values only.
5. **Demo statuses:** CheckedIn, CheckedOut and NoShow are not seeded. They need room assignment and check-in, which belong to Phase 6.
6. **Hold and option expiry tests** wait about 3 seconds of real time instead of moving a fake clock. The jobs run through the real runner, so the test covers the scope, the System actor and the advisory lock.
7. **The Phase 3 stub `IOccupancyProvider`** (`Services/OccupancyProvider.cs`) and the empty stay-history provider were removed. Their replacements are registered in Application.

## Known limitations

- **Real browser not checked.** The browser-side behaviour (Select2 guest search, show/hide in the wizard, confirmation prompts, modals) has not been clicked through in a real browser. The browser pane needs a sign-in, which I leave to you. The Web tests render every screen and post the wizard, cancel, block and rooming-list forms through MVC → API → PostgreSQL, but do not run JavaScript.
- **Manual night prices** (`nightPrices` with `priceOverrideReason`, needing `rates.override`) are in the API but not on the Modify page.
- **One date range per booking.** All rooms share the reservation's dates (approved default 4). The rooming list may give a row its own dates, which becomes its own reservation.
- **The waitlist** is not sent anywhere; "Available" is a badge for staff (approved default 15).
- **The rooming-list preview** carries the file back to the commit as a hidden base64 field (at most 1 MB). The API re-validates everything on commit.
- **The availability and allocation grids** show at most 31 days in the UI; the API allows 62.
- **Deposits and penalties** are calculated and stored, but nothing is posted or collected until Billing (Phase 5).

## Open questions

The defaults stay in place until these are answered. They are the plan's questions; none was answered at approval.

1. **Overbooking allowance:** should a fixed allowance per room type (say +2) be sellable without `reservations.overbook`?
2. **Deposit deadline:** once Phase 5 can see payments, should an unpaid deposit past its due date auto-cancel the booking, or only warn?
3. **Multi-room cancellation penalty:** per room as built, or capped per reservation?
4. **Rooming list matching:** email only as built, or also name + date of birth?
5. **Channels with no allocation row:** uncapped as built. Should a channel with allocations on some nights be closed on the others?

## Phase numbering

The build plan's phase table now follows the briefs: 4 Reservations, 5 Billing, 6 Front desk, 9 Interfaces. The placeholder pages for Front Desk and Billing show Phase 6 and Phase 5.
