# Phase 7 report: room status, housekeeping and mid-stay changes (doc 3(a)–(c), 8(h))

**Status:** built and tested, 2026-12-17. Approved 2026-12-17.
**Plan:** [PHASE_7_PLAN.md](PHASE_7_PLAN.md). All 15 defaults were approved as written ("Approve defaults"). Where the build differs from them, see "Deviations".
**Build:** `dotnet build Pms.slnx` gives 0 errors and 0 warnings.
**Tests:** 398 of 398 pass: 220 unit and 178 integration. Phase 6 ended at 365.
- 12 new unit tests, 18 cases (`HousekeepingRulesTests`): status codes, readiness, priority, generation and deep-clean timing, the task and ticket state machines, both fee curves, extension and rate-range limits. One new architecture test: Domain and Application never read the server clock or time zone.
- 11 new API tests against PostgreSQL (`HousekeepingApiTests`), including SignalR and CORS.
- 3 new Web tests, Web → API → PostgreSQL (`WebHousekeepingTests`).

## Brief checklist

| Brief item | Status | Where |
|---|---|---|
| 3(a) Live room status: three dimensions | Done | Occupancy is derived from in-house stays, housekeeping is stored on the room (history in insert-only `room_status_events`), operational comes from Phase 1 status periods. `RoomStatusCode`: VC, VD, VI, OC, OD, OI, OOO, OOS. `GET api/v1/housekeeping/rooms` (filters and counts) and `rooms/{id}/history` |
| 3(a) Real-time updates | Done | SignalR hub `/hubs/rooms` in Pms.Api. `RealtimeChanges` collects changed rooms, tasks and tickets while saving and publishes after the commit (nothing on rollback). Pms.Web: `POST /Realtime/Token` (antiforgery, `no-store`, access token only) and `realtime.js`, which reloads the open board, task board, inspection queue and maintenance list. CORS on the hub only, for `Cors:AllowedOrigins` |
| 3(a)/8(h) Cleaning task queues | Done | `TaskGenerator`: departures, stay-overs (room set Dirty), vacant dirty rooms, turndowns and deep cleans when switched on, out-of-order rooms skipped. Job `housekeeping-tasks` (every 15 min, acts once local time passes the task time, 06:00) and `POST tasks/generate`. Idempotent. Arrival priority (default 5) |
| 3(a) Task board, drag to assign | Done | `GET board` (unassigned column plus one per attendant); `PUT tasks/{id}/assign` renumbers the column. Housekeeping › Task board uses SortableJS 1.15.6 (MIT) |
| 3(a) Attendant mobile view | Done | `GET my-tasks`; Housekeeping › My tasks: start, finish, do not disturb, skip (with a reason). Starting an unassigned task takes it. A departure clean with the guest still in the room is refused (409 `guest_in_room`) |
| 3(a) Inspections | Done | `GET inspections` (clean rooms whose last clean was a departure, deep clean or re-clean, or set clean by hand). `POST inspections` needs `housekeeping.inspect`. Pass → Inspected. Fail → Dirty and a High re-clean for the same attendant. Self-inspection is refused (409 `self_inspection`) |
| 3(a) Maintenance tickets with photos | Done | `MT-000001` numbering; room or public area; category, priority, assignee, status flow, resolve, close, cancel. A block takes the room OOO or OOS through `RoomBlocks` (needs `rooms.outoforder`); close, cancel or unblock ends the block on the business date and sets the room Dirty. Photos: 6 per ticket, 5 MB, JPEG/PNG/WebP sniffed from the bytes, in the existing blob store |
| 3(b) Time zones and cut-offs | Done | All local times come from `PropertyClock` (the property's zone). New architecture test: no `DateTime.Now/UtcNow/Today`, `DateTimeOffset.Now/UtcNow`, `TimeZoneInfo.Local` or `TimeProvider.System` in Domain or Application |
| 3(b) Late check-out fee | Done | `StayFeeRules.LateCheckOut` (default 9): 30-minute grace, 50 % of the last night, 100 % after 18:00. Posted at check-out (before settlement) or when a late check-out is agreed (`PUT reservations/{id}/late-check-out`), code 1030 with room taxes. Less than suggested needs `folio.adjust` and a reason |
| 3(c) Room move | Done | `POST reservations/{id}/rooms/{lineId}/move` (new permission `frontdesk.roommove`). Row locks on both rooms; out of order, occupied or taken rooms refused; a not-ready room needs `force`. The old room becomes Vacant Dirty with a departure task; the folio continues; a type change moves inventory; optional reprice of unposted nights |
| 3(c) Early check-in fee | Done | `StayFeeRules.EarlyCheckIn` (default 10): 60-minute grace, 50 %, 100 % before 06:00. Suggested on the check-in report, posted at check-in (code 1040), same waiver rule |
| 3(c) Extension | Done | `GET reservations/{id}/extend/quote` (nights, prices, availability, deposit top-up) and `POST …/extend`: availability is locked and checked (409 `no_availability`; overbooking needs `reservations.overbook`), nights appended, inventory taken, an optional payment posted for the top-up |
| 3(c) Split-rate stays | Done | `rate_plan_id` on each night. `PUT reservations/{id}/rooms/{lineId}/rates` re-quotes a range on another plan; posted nights are frozen (409 `night_posted`). Nightly posting uses each night's own plan. `GET …/rate-segments` |
| UI | Done | Housekeeping area: room status board (grid by floor, colours, filters, history), task board, My tasks, inspection queue, maintenance list and detail (photos, events, block), settings. Reservation page: a Stay changes panel with Move, Extend (price and availability check first), Change rate and Late check-out dialogs, the change timeline and the rate plans by night. Fee lines on the check-in and check-out pages |

## STEP 3 verification

| Check | Result | Evidence |
|---|---|---|
| Check-out sets Vacant Dirty | Pass | `Check_out_leaves_the_room_vacant_dirty_and_the_clean_and_inspection_flow_returns_it_to_sale`: OC before check-out, VD after, not ready, one pending departure task for the reservation |
| Inspection flow | Pass | Same test: the attendant starts (and takes) and finishes the task; the room is VC and in the queue with the cleaner; the cleaner's own inspection gets 409 `self_inspection`; a failed inspection gives Dirty and a High re-clean assigned to the cleaner, the first task Failed; after the re-clean a pass gives VI and ready; two inspection rows and an `Inspected` status event |
| An OOO ticket removes the room from availability | Pass | `An_out_of_order_ticket_takes_the_room_out_of_availability_and_closing_it_returns_the_room_dirty`: FrontOffice cannot block (403); room and area together is 400; with the ticket, out of order +1 and sellable −1, the board shows OOO; a non-image photo is refused; close before resolve is 422; after resolve and close the room is back in service, VD, and sellable as before |
| An extension is blocked without availability | Pass | `An_extension_is_quoted_then_blocked_when_a_night_is_sold_out_and_extends_the_stay_when_it_is_not`: with every STD room sold tomorrow the quote says unavailable, the extension is 409 `no_availability`, overbooking without the permission is 403, the departure is unchanged. The suite's extension (2 × 300) with a cash payment of 600 appends the nights, posts the payment and takes the inventory |
| Split-rate nightly postings | Pass | `A_night_moved_to_another_plan_is_posted_at_that_plan_and_a_posted_night_cannot_change`: tonight on NONREF (180), tomorrow on BAR (200); the room-charge run posts 180 for tonight and the night stores NONREF; repricing a posted night is 409 `night_posted` |
| Room moves | Pass | `A_move_leaves_the_old_room_vacant_dirty_keeps_the_folio_and_refuses_a_taken_room` (409 `room_taken`, 400 without a reason, old room VD with a departure task, same folio, a Move in the timeline). `An_upgrade_move_can_reprice_the_remaining_nights` (2 nights repriced to 600, inventory moves from STD to ONE). `Two_parallel_moves_into_one_room_give_it_to_only_one_guest`: one 200, one 409, one row in the database |
| Fees | Pass | `An_agreed_late_check_out_posts_its_fee_and_charging_less_needs_folio_adjust_and_a_reason`: 11:00 is refused; 15:00 posts 100 (50 %); 19:00 posts the other 100, not the full night again; a waiver is 403 for FrontOffice, 400 for an admin without a reason, and posts 0 with one. Unit tests cover both fee curves at their edges |
| Task generation | Pass | `Generation_gives_dirty_rooms_a_task_first_for_arrivals_and_runs_once`: two tasks, the room with an arrival first (High); a second run creates none; the board's unassigned column is in priority order |
| Real time | Pass | `The_hub_pushes_status_changes_to_the_property_group_and_only_the_web_origin_passes_cors`: a SignalR client (long polling) joins the property, a status change is pushed with the room as VD; joining a property without access is refused; the hub preflight allows only `Cors:AllowedOrigins`, and the REST API sends no CORS headers |
| Web screens | Pass | `WebHousekeepingTests`: every housekeeping page renders; a task dragged to an attendant (AJAX); a ticket reported through the modal (422 when invalid) that blocks the room; the realtime token needs antiforgery, is `no-store` and has no refresh token; on the reservation page the room is moved, the stay extended after the price check, and a night repriced, and the timeline and rate segments show it |
| Tests and builds pass | Pass | 398 of 398; 0 warnings. The Phase 6 tests needed one change: the test hotel turns stay fees off (they depend on the wall clock) |

**Bugs the tests found and fixed:**
- **Real-time messages were never sent.** EF Core wraps a plain `SaveChanges` in its own transaction, which starts after the changes were collected; the "transaction started" hook cleared them. It now clears only for a transaction opened outside `SaveChanges`.
- **The hub refused every Join.** The access check read the user from the HTTP context, which a hub method does not have (always so with long polling). `IPropertyAccessService` gained an overload for a named actor, and the hub passes its own caller.
- **The ticket form saved "Housekeeping" as the area.** MVC binds the route's `area` value into a property called `Area`; the form field is now `Location`.
- **The move dialog sorted rooms by an unknown key** (`number`; the API allows `roomNumber`).
- **A closed or cancelled ticket could still be edited.** `MaintenanceTicket.Update` now refuses it (`ticket_closed`).

**Not covered by tests:**
- the `housekeeping-tasks` job's time gate (the generator and the button are tested; the gate is unit-tested);
- a stay-over task on the second day of a stay, which needs the business date to move (the generator code path exists);
- maintenance status changes other than resolve and close (assign, on hold, reopen, cancel, unblock, change of the expected date);
- the early check-in fee at check-in: the fee depends on the wall clock, which the integration tests cannot control, so the test hotel turns stay fees off and only the agreed late check-out (with a fixed time) is tested end to end;
- the room status board updating in a real browser: the hub and the token endpoint are tested, `realtime.js` is not.
- the demo seed against the development database: it runs at every test start (with no demo bookings there), but the API was not started against the development database this phase, so new migrations `Housekeeping` and `LateCheckOutFeeSwitch` apply there on the next start.
- **No check by hand in a browser.** I don't type the admin password, so the screens were checked through the HTTP tests only.

## Deviations from the plan

1. **A switch for the late check-out fee.** The plan had a switch for the early check-in fee only. A matching `LateCheckOutFeeEnabled` (default on) was added, with migration `LateCheckOutFeeSwitch`, because without it the fee depends on the time of day the tests run. The test hotel turns both fees off; the fee test turns the late fee on.
2. **Two migrations.** The plan said one migration (`Housekeeping`); the switch above is in a second, small one.
3. **Extension availability errors** use 409 `no_availability` (the reservation code), not a new code.
4. **The early check-in fee is posted by default** (default 10 as written). Properties seeded before Phase 7 get codes 1030 and 1040 added the first time a fee is posted.

## API

All routes need the permissions shown in Swagger. New permission: `frontdesk.roommove` (FrontOffice, Manager, Admin).

- `api/v1/housekeeping`:
  - `rooms`, `rooms/{id}/history`;
  - `board`, `tasks` (paged, sortable), `my-tasks`, `tasks/generate`, `tasks` POST;
  - `tasks/{id}/assign|priority` PUT; `tasks/{id}/start|finish|dnd|skip|cancel` POST;
  - `attendants`, `inspections` GET and POST;
  - `maintenance` (paged, sortable, `openOnly`), `maintenance/{id}`, create, update, `assign|status` PUT, `resolve|close|cancel|block|unblock` POST, `photos` POST (multipart) and GET;
  - `settings` GET and PUT (`admin.propertymanage`).
- `api/v1/front-desk/reservations/{id}`: `rooms/{lineId}/move`, `extend/quote`, `extend`, `late-check-out`. Check-in and check-out take `Fee` and `FeeWaiverReason`; their reports carry `SuggestedFee`.
- `api/v1/reservations/{id}`: `rooms/{lineId}/rates` PUT, `rate-segments`, `stay-changes`.
- Hub `/hubs/rooms`: `Join(propertyId)`; messages `roomStatus`, `tasksChanged`, `ticketsChanged`.

## Data

- Migration `Housekeeping`: `housekeeping_tasks`, `housekeeping_inspections`, `room_status_events` (insert-only), `maintenance_tickets`, `maintenance_ticket_photos`, `maintenance_ticket_events` (insert-only), `stay_changes` (insert-only); `rate_plan_id` on `reservation_nights`; `late_check_out_until` on `reservation_rooms`; fee columns on `check_in_records` and `check_out_records`; the housekeeping and fee settings on `properties`; document sequence `MT`.
- Migration `LateCheckOutFeeSwitch`: `late_check_out_fee_enabled` on `properties` (default true).
- Transaction codes 1030 Late check-out fee and 1040 Early check-in fee (room category).
- Demo seed (default 15): attendants `hk.anna` and `hk.ben` with random passwords that are never shown (an admin resets them to sign in), today's tasks shared between them, two rooms cleaned and waiting for inspection, an out-of-order ticket for two nights, and the last night of an in-house stay on another plan.

## Screens

- **Housekeeping › Room status:** a grid by floor with the status colours, filters (floor, type, occupancy, housekeeping, operational, flags), counts, a live badge, set clean/dirty/inspected, and each room's history.
- **Task board:** columns per attendant, drag and drop, generate, add a task, priority, cancel.
- **My tasks:** the attendant's list for a phone, with start, finish, do not disturb and skip.
- **Inspections:** the queue with pass and fail (with notes).
- **Maintenance:** the list (open by default), the ticket page (photos, events, assign, status, resolve, close, cancel, block and unblock) and the report form.
- **Settings:** task time, turndown, deep cleans, inspection required, and both fees.
- **Reservation page:** the Stay changes panel and its four dialogs.
- **Check-in and check-out pages:** the suggested fee, the fee to charge, and the waiver reason; the agreed late check-out time.

## Limitations

- Early departure that shortens a stay (fewer nights, inventory released) is still not built; see question 4.
- The SignalR backplane is in-memory: a second API instance would need Redis or another backplane.
- Housekeeping discrepancies (occupied in the system, reported vacant) are not reported yet; see question 6.
- Photos are stored unencrypted, as default 8 says.

## Open questions (the defaults apply until answered)

1. **Stay-over dirty at generation.** Should occupied rooms become Dirty when the morning tasks are generated (built), or only when the attendant reports them?
2. **Self-inspection.** May a supervisor inspect a room they cleaned themselves (small properties)? Built: refused.
3. **Fee amounts.** Are 50 % and 100 %, with the 18:00 and 06:00 lines, right? Should the fees be taxed as room revenue (built) or posted gross like the Phase 5 penalties?
4. **Early departure.** Should a later phase shorten a stay (fewer nights, inventory released, optional fee)?
5. **Extension deposit.** Take the top-up as a folio payment (built), or raise the card pre-authorisation instead?
6. **Housekeeping discrepancies.** Should attendants report them now, on Finish, or wait for the night audit reports?
