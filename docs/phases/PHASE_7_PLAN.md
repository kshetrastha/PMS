# Phase 7 plan: Room status, housekeeping and mid-stay changes (doc 3(a)–(c), 8(h))

**Status:** plan, waiting for approval (2026-12-17). Nothing in this document is built yet.

**Phase 6 is finished and approved (2026-12-17).** Phase 7 builds on:
- its occupancy rules (`DeskRooms`);
- the `rooms.housekeeping_state` column;
- the `IRoomStatusHook` that check-out already calls;
- the job runner.

The `Housekeeping` area placeholder in Pms.Web is replaced. The housekeeping permissions already exist in the catalogue (Phase 0) and in the Housekeeping role (`read`, `update`, `assign`, `inspect`, `roomsoutoforder`, `maintenance.read`, `maintenance.create`, `maintenance.manage`). No new permissions are needed except one, listed in section 8.

## 1. What gets built

| Brief item | Outline | Summary |
|---|---|---|
| Live room status | 3(a) | Three separate dimensions per room. They are combined into one display code and pushed to open screens over SignalR after each save |
| Cleaning task queues | 3(a)-7, 8(h) | `HousekeepingTask`, generated each day from departures and stay-overs, ranked for today's arrivals; assigned by drag and drop; an attendant view for phones |
| Inspection sign-offs | 3(a)-8 | A supervisor passes a room (Inspected) or fails it (Dirty, with notes and a re-clean task). Needs `housekeeping.inspect` |
| Maintenance tickets | 3(a)-9, 8(h) | `MaintenanceTicket` with photos. It can take the room out of order or out of service while open; closing it puts the room back in service |
| Time zones and cut-offs | 3(b) | An audit of every time rule (all in the property's zone and business date), plus the late check-out fee |
| Room moves | 3(c)-1 | Move an in-house guest to any room, with a reason. The old room becomes Vacant Dirty, the folio carries on, and the rate can change from the move date |
| Early check-ins | 3(c)-2 | Allowed when the room is ready; an optional early check-in fee |
| Extensions | 3(c)-3 | Availability check and quote for the extra nights, new departure date, deposit top-up when the policy asks for one |
| Split-rate stays | 3(c)-4 | A different rate plan per range of nights in one stay. Nightly posting already uses each night's snapshot |
| UI | | Room status board, task board, attendant view, inspection queue, maintenance list and detail, mid-stay dialogs on the reservation page |

## 2. The combined room status model

Each room has three dimensions. They are stored or derived separately and are never folded into one column.

| Dimension | Values | Source |
|---|---|---|
| **Occupancy** | Vacant / Occupied | **Derived.** Occupied when a CheckedIn reservation line has this room assigned. Never stored, so it can't drift from the reservations |
| **Housekeeping** | Clean / Dirty / Inspected | **Stored** on `rooms.housekeeping_state` (Phase 6), with the time and user of the last change |
| **Operational** | InService / OutOfOrder / OutOfService | **Derived** from `room_status_periods` (Phase 1) covering the business date. InService when none does |

Some flags are shown on top of these but don't change them:
- **Due out:** occupied and departing on the business date.
- **Arriving:** a Confirmed line assigned to the room for today.
- **DND:** the room's task today is marked Do not disturb.
- **Open ticket:** the room has an open maintenance ticket.

**Display code.** The board shows one short code:
- `OOO` or `OOS` when the room is not in service;
- otherwise occupancy plus housekeeping: `VC`, `VD`, `VI`, `OC`, `OD`, `OI`.

For example, an out-of-service room that is occupied and dirty shows `OOS`, with `OD` underneath. One function in Domain computes the code. It is shared by the API, the board and the realtime messages, and it is unit tested.

**What each dimension controls.**
- *Availability* only counts **Out of order** (Phase 4: physical − OOO). Out of service is still sellable; the Phase 6 assignment warns about it.
- *Ready for arrival* = Vacant, not Out of order, and Clean or Inspected. This is the Phase 6 `DeskRoom.Ready`, unchanged.

**Events that change housekeeping state.** Every change also writes a row to `room_status_events` (see section 4).

| Event | Housekeeping | Task |
|---|---|---|
| Check-out (Phase 6 hook) | → Dirty | The room's Departure task becomes ready to clean (created if missing). A stay-over task for the room becomes a Departure task |
| Room move | old room → Dirty | A Departure task for the old room |
| Daily task generation | stay-over rooms → Dirty | StayOver tasks |
| Task finished (departure, stay-over, deep clean) | → Clean | Done |
| Turndown finished | unchanged | Done |
| Inspection passed | → Inspected | Inspected |
| Inspection failed | → Dirty | A new re-clean task (High), same attendant, with the notes |
| Set by hand (board, Phase 6 endpoint) | as chosen | none |

**Operational status** changes only through `room_status_periods`. This happens either by hand (Phase 1 screen) or through a maintenance ticket.

**Phase 1 gap closed.** The Phase 1 TODO is fixed: setting a room out of order is now refused while a guest is in it, or while a Confirmed booking is assigned to it for those dates (409 `room_in_use`, listing the bookings). The agent must move or unassign them first. Out of service is still allowed, with a warning.

## 3. Workflows and validations

### 3.1 Real-time updates (SignalR)

**Hub.** `RoomStatusHub` in Pms.Api at `/hubs/rooms`, with `[Authorize]` (JWT).
- The token is read from the `access_token` query string, on the hub path only.
- The security-stamp check (Phase 0) applies, as on every request.

**Groups.** The client calls `Join(propertyId)`. The hub checks the caller's property access the same way `PropertyHeaderFilter` does; an id without access is refused with a `HubException`. It then adds the connection to `property:{id}`. Nothing is sent across properties.

**Broadcast after save.**
- A scoped `RealtimeChanges` collector is filled by an EF interceptor. It records the property and the ids of changed rooms, status periods, housekeeping tasks, maintenance tickets and reservation lines with a new assignment or status.
- The collector is flushed **after the transaction commits**:
  - `TransactionCommitted` inside `ITransactionRunner`;
  - `SavedChanges` when there is no explicit transaction.
- A rollback clears it, so nothing is sent for a failed change.
- The flush loads the current status of the affected rooms and sends:
  - `roomStatus` [{ roomId, number, floor, occupancy, housekeeping, operational, code, flags }];
  - `tasksChanged` { businessDate };
  - `ticketsChanged`.

**Jobs.** The job runner's changes (no-show, task generation) go through the same collector.

**Failures.** A failed broadcast is logged and never fails the request. On reconnect, the clients reload.

**Web.**
- A new action `POST /Realtime/Token` (antiforgery header, `Cache-Control: no-store`) returns { accessToken, expiresAtUtc, hubUrl, propertyId }.
  - It refreshes the API token first when less than 60 seconds is left, through the existing `TokenRefreshCoordinator`, so the cookie stays current.
  - It returns only the 15-minute access token, never the refresh token.
- The SignalR JS client (`@microsoft/signalr`, MIT, already in `libman.json`) uses it as `accessTokenFactory` and reconnects automatically.
- `hubUrl` comes from a new Web setting, `Api:PublicUrl`: the browser-facing API address, which falls back to `Api:BaseUrl`.
- *This is a deliberate change to the "tokens are never exposed to JS" rule.* CLAUDE.md will say so: only the access token, only through this action.

**CORS.**
- On the API, a policy named `web` allows only the origins in `Cors:AllowedOrigins`. Development sets this to `https://localhost:7101`.
- It allows GET and POST and any header, without credentials, because the token travels in the query string.
- It is applied **to the hub endpoint only**. The REST API sends no CORS headers, because Pms.Web calls it server to server.

**Screens.**
- The status board updates tiles in place from the `roomStatus` payload.
- The task board, inspection queue and attendant view reload their partial (debounced 500 ms) on `tasksChanged`.
- The maintenance list reloads on `ticketsChanged`.

### 3.2 Housekeeping tasks (3a-7, 8h)

**`HousekeepingTask`:**

| Field | Notes |
|---|---|
| Property, room, business date | One task per room, date and type (unique) |
| Type | Departure, StayOver, Turndown, DeepClean, Reclean |
| Priority | Low, Normal, High, Urgent. Set by the rules below; a supervisor can change it |
| Assigned attendant | A user with property access and `housekeeping.update`. Null means unassigned |
| Sort order | The order inside an attendant's list, set by dragging |
| Status | Pending, InProgress, Done, Inspected, Failed, DoNotDisturb, Skipped, Cancelled |
| Started, finished (UTC), started by, finished by, notes | |
| Reservation | The departing or staying reservation, if any |
| Minutes | Estimated time: Departure 30, StayOver 15, Turndown 10, DeepClean 90, Reclean 20 (constants) |

**Daily generation** (job `housekeeping-tasks`, every 15 minutes, plus a button):
- It runs for the business date once the property's local time passes `HousekeepingTaskTime` (default 06:00).
- **Departure task:** for each room with an in-house line departing on the business date. It shows as "Due out" until check-out, then "Ready to clean".
- **StayOver task:** for each room with an in-house line departing later. The room is set Dirty.
- **Turndown task:** only when `TurndownEnabled`, for occupied rooms (default off).
- **DeepClean task:** when `DeepCleanEveryDays` > 0 and the last deep clean of a vacant room was longer ago than that (default 0 = off). Otherwise it is created by hand.
- **Vacant dirty rooms** without a task get a Departure task, which covers rooms dirtied by hand or by a move.
- It is idempotent: it creates only missing tasks, so running it again during the day picks up late check-ins and moves.

**Priority rules.** Tasks are ordered by priority, then arrival ETA, then sort order.

| Situation | Priority |
|---|---|
| Room has an arrival today with a VIP guest | Urgent |
| Room has an arrival today | High (Urgent once the guest's ETA is less than 60 minutes away) |
| Reclean after a failed inspection | High |
| Departure with no arrival, stay-over | Normal |
| Turndown, deep clean | Low |

**Actions and permissions** (`housekeeping.update` unless noted):
- **Start:** Pending → InProgress. A Departure task can't start while the guest is still in the room (409 `guest_in_room`).
- **Finish:** InProgress → Done. The room becomes Clean (not for turndown).
- **Do not disturb / Skipped:** with a note. DND can be retried later the same day.
- An attendant acts only on their own tasks. Others' tasks need `housekeeping.assign`.
- **Assign, reorder, set priority, create by hand, cancel:** `housekeeping.assign`.
- **Attendants** for the board come from `GET api/v1/housekeeping/attendants`: active users with access to the property and `housekeeping.update`.

**Workload.** Each attendant column shows its task count and total minutes.

### 3.3 Inspections (3a-8)

- **Queue:** Done Departure, DeepClean and Reclean tasks, plus rooms marked Clean by hand, that have not been inspected yet. Rooms with an arrival today come first.
- **Pass:** Inspected. The room becomes Inspected.
- **Fail:** needs notes. The task becomes Failed and the room Dirty. A Reclean task (High) is created for the same attendant, with the notes.
- Each sign-off writes `housekeeping_inspections` (room, task, result, notes, inspector, time).
- Needs `housekeeping.inspect`.
- **The person who cleaned can't inspect their own task** (409 `self_inspection`). Admins are not exempt. See question 2.
- Inspection is optional for arrivals: Clean rooms are already ready (default 6). A property can switch on `InspectionRequired`, so that only Inspected rooms count as ready.

### 3.4 Maintenance tickets (3a-9, 8h)

**`MaintenanceTicket`:**

| Field | Notes |
|---|---|
| Number | `MT-000123`, per property, from `document_sequences` (Phase 5) |
| Room **or** area | Exactly one: a room, or free text for a public area ("Lobby lift") |
| Category | Plumbing, Electrical, AirConditioning, Furniture, Appliance, Safety, Cleaning, Other |
| Priority | Low, Normal, High, Urgent |
| Description, reported by, reported at | |
| Assigned to | A user with `maintenance.manage`, or free text for an outside contractor |
| Status | Open → InProgress ⇄ OnHold → Resolved → Closed; Open or InProgress → Cancelled |
| Resolution | Required to resolve |
| Room block | Optional: OutOfOrder or OutOfService, expected back date, and a link to the `room_status_periods` row it created |

**Photos:**
- up to 6 per ticket, JPEG, PNG or WebP, 5 MB each;
- stored through the Phase 3 `IDocumentBlobStore` under random names (not encrypted, because there is no personal data), in `maintenance_ticket_photos`;
- served through the API with `maintenance.read`;
- the phone form uses `accept="image/*" capture`.

**Room block:**
- Setting a block creates a status period from the business date to the expected back date. This uses the same command as the Phase 1 screen, with its checks, the new `room_in_use` check and the channel inventory record, and also needs `housekeeping.roomsoutoforder`.
- The expected date can be extended; that lengthens the period.
- **Closing or cancelling the ticket ends the period on the business date, so the room is back in service.** The room is set Dirty, so it is cleaned before it is sold. The release note names the ticket.

**Permissions:**
- raise: `maintenance.create` (FrontOffice and Housekeeping have it);
- list and read: `maintenance.read`;
- assign, change status, resolve, close: `maintenance.manage`.

Every change is audited. Status changes are also kept in `maintenance_ticket_events` (the timeline on the detail page).

### 3.5 Time zones and cut-offs (3b)

**Every time rule is checked** and uses `PropertyClock` (the property's IANA zone) and `IBusinessDateProvider`:
- no-show and auto-assign (Phase 6);
- task generation;
- turndown;
- the early check-in and late check-out fees;
- urgent ETA;
- the room-block dates.

A new architecture test fails if any Application file uses `DateTime.Now`, `DateTime.Today`, `DateTimeOffset.Now` or `TimeZoneInfo.Local`.

**Late check-out fee** (new property settings):
- `LateCheckOutGraceMinutes` 30;
- `LateCheckOutFullNightAfter` 18:00;
- `LateCheckOutHalfPercent` 50.

How it applies:
- At check-out on the departure date, local time is compared with `CheckOutTime` + grace.
  - Up to `LateCheckOutFullNightAfter`, the fee is 50% of the last night's room price.
  - After it, the fee is 100%.
- The check-out page (and express check-out) shows the fee already filled in.
- The agent can change or waive it with a reason. Lowering or waiving it needs `folio.adjust`.
- It is posted with a new system code **1030 Late check-out fee** (Room category, room tax category, so SST lines apply as for room revenue) before settlement.
- It can also be agreed in advance: the agent sets `LateCheckOutUntil` on the line, from the reservation page, and the fee is posted then.
- The fee and any waiver reason are kept on `check_out_records`.

A pure `LateCheckOutRules.Fee(...)` is unit tested across zones and DST.

### 3.6 Room moves (3c-1)

`POST api/v1/front-desk/reservations/{id}/rooms/{lineId}/move` { roomId, reason, rate: Keep | Reprice, ratePlanId?, force }
- **Permission:** `frontdesk.roommove` (new; FrontOffice, Manager, Admin).
- **Allowed** only for a CheckedIn line. Before arrival, a move is just Phase 6 reassignment.

**Checks, in order:**
1. Reason required.
2. The target room is active and not out of order.
3. It is not occupied, and not taken by another Confirmed or CheckedIn line for any night from the business date to departure (row lock on the room, as in Phase 6).
4. It is ready (Clean or Inspected), unless `force` is set with the reason.
5. For a different type, the new type has availability for the remaining nights (`LockAndCheckAsync`), unless the user has `reservations.overbook`.

**Effects, in one transaction:**
- The line's assigned room changes.
- **For a different type:**
  - the line's room type changes, and the original type is kept as in a Phase 6 upgrade;
  - only nights from the business date onward move to the new type, and past nights keep their type for history and statistics;
  - `InventoryChanges.Record` releases the old type and takes the new one for those nights, so the channels hear about both.
- **Rate.**
  - *Keep* (default) leaves the night snapshots alone.
  - *Reprice* quotes the new type and plan for the nights from the business date and replaces those snapshots, using the split-rate path in 3.9.
  - A night that already has a posted room charge never changes.
- **Folio** stays the same; nothing is moved or reposted. Postings after the move show the new room number.
- **Old room** becomes Dirty and gets a Departure task. The **new room** shows Occupied.
- A `stay_changes` row (Move) records from room and type, to room and type, the effective date, the rate choice and the reason.
- Both rooms are broadcast.

**Phase 6 change.** The `room_move_not_supported` 422 from Phase 6 assignment stays. A move must use this endpoint, so it always has a reason.

### 3.7 Early check-in (3c-2)

The Phase 6 check-in is unchanged, and the room must be ready (Phase 6 pre-check). New:
- **Early check-in fee** settings:
  - `EarlyCheckInFeeEnabled` (default true);
  - `EarlyCheckInGraceMinutes` 60;
  - `EarlyCheckInFullNightBefore` 06:00;
  - `EarlyCheckInHalfPercent` 50.
- Local time before `CheckInTime` − grace suggests a fee: 50% of the first night's room price, or 100% before 06:00 (the guest is really using the night before).
- The check-in page and check-in report show it, already filled in. The agent may change or waive it with a reason; lowering or waiving needs `folio.adjust`.
- It is posted after the folio opens, with a new system code **1040 Early check-in fee** (room tax category).
- The fee and any waiver go on `check_in_records`, plus a `stay_changes` row (EarlyCheckIn).
- **Arriving a day early is not an early check-in.** It changes the arrival date, which is a Phase 4 Modify before check-in.

### 3.8 Extensions (3c-3)

`POST api/v1/front-desk/reservations/{id}/extend` { newDeparture, lineIds? (default all active lines), ratePlanId? (default each line's last night's plan), reason, payment? }
`GET …/extend/quote?newDeparture=…` returns the same calculation without saving.
- **Permission:** `reservations.update`.
- **For** CheckedIn reservations. Confirmed ones keep using Modify.

**Checks:**
1. `newDeparture` > the current departure, and within 60 nights.
2. Quote the extra nights for each line's type and plan through `IRateQuoteService`.
   - The plan must be sellable on those dates (closed dates refuse).
   - Length-of-stay restrictions are judged on the whole new stay.
   - Closed-to-arrival is ignored, because the guest has already arrived.
3. Availability for each line's type on the extra nights (`LockAndCheckAsync`).
   - None gives 409 `no_availability`, with the dates that fail.
   - `reservations.overbook` may overbook, as in Phase 4.
4. The assigned room must be free on the extra nights.
   - Otherwise 409 `room_taken`, with the conflicting booking and suggested rooms.
   - The agent can move the guest first (3.6), or the other booking's room can be reassigned.

**Effects:**
- New nights are appended with their price snapshots and the departure date changes.
- `InventoryChanges.Record` (channels notified).
- Pre-authorisations are not touched.
- A `stay_changes` row (Extend) records the old and new departure, the added total and the reason.

**Deposit top-up:**
- If the plan's deposit policy (Phase 2) applies to the extra nights, the response gives `depositTopUp`. That is the policy amount for the new total, minus deposits applied and payments received.
- The dialog offers to take it at once as a folio payment (card token, cash or bank), using the same payment path as Phase 5.
- The extension doesn't wait for it, because the guest is in house. See question 5.

### 3.9 Split-rate stays (3c-4)

- **Data:** `reservation_nights.rate_plan_id`, NOT NULL, backfilled from the line's plan. The line's `RatePlanId` remains the *booked* plan, whose cancellation and no-show policy apply.
- **Endpoint:** `PUT api/v1/reservations/{id}/rooms/{lineId}/rates` { from, to, ratePlanId, reason }.
  - Permission: `reservations.update`.
  - Manual night prices still need `rates.override` (Phase 4).
  - Allowed before arrival and in house.
- **Rules:**
  - The range must lie inside the stay.
  - In house, `from` ≥ the business date, and no night in the range may have a posted room charge (409 `night_posted`).
  - The plan must be active, sellable for the line's room type on those dates, and in the reservation's currency.
- **Effect:**
  - the nights in the range get a new quote (price, revenue, taxes, breakdown, plan id);
  - the reservation total is recomputed;
  - inventory is unchanged, because the type is the same;
  - a `stay_changes` row (RateSplit) is written;
  - the reservation page shows the segments ("1–3 Mar BAR, 4–5 Mar CORP").
- **Nightly posting** (Phase 5 `RoomCharges`) already posts each night from its own snapshot. It now reads `TaxInclusive` and the posting description from **the night's** plan instead of the line's, and the package components come from the night's stored breakdown. A test posts a two-plan stay and checks each night's amount, tax lines and description.
- **Modify** (Phase 4) keeps working:
  - a whole-stay requote keeps each night's own plan when it is still valid;
  - changing the plan on Modify sets it for every night.

### 3.10 Stay changes and audit

Every mid-stay change (Move, Extend, RateSplit, EarlyCheckIn, LateCheckOut) writes one `stay_changes` row:
- the reservation and line;
- the kind;
- the business date;
- from and to room;
- from and to room type;
- from and to date;
- the amounts;
- the reason;
- a details JSON;
- the user.

The rows are insert-only. The reservation page shows them as a timeline. The audit interceptor still logs every entity change in the same transaction.

## 4. Data changes (one migration, `Housekeeping`)

**New tables:**
- `housekeeping_tasks`, unique on (property, room, business_date, type);
- `housekeeping_inspections`, insert-only;
- `room_status_events`, insert-only: room, dimension, from, to, cause, reference id, user, time. Used by the board's history and the night audit's housekeeping discrepancy report later;
- `maintenance_tickets`, `maintenance_ticket_photos` and `maintenance_ticket_events`;
- `stay_changes`, insert-only.

**Changed columns:**
- `rooms`: `housekeeping_changed_by`, `last_cleaned_at_utc`, `last_deep_cleaned_on`.
- `reservation_nights.rate_plan_id`: added nullable, backfilled from `reservation_rooms`, then made NOT NULL, with an index.
- `reservation_rooms.late_check_out_until` (time, nullable).
- `check_in_records` and `check_out_records`: fee amount and waiver reason.
- `properties`, new settings:
  - `HousekeepingTaskTime`, `TurndownEnabled`, `TurndownTime`, `DeepCleanEveryDays`, `InspectionRequired`;
  - `LateCheckOutGraceMinutes`, `LateCheckOutFullNightAfter`, `LateCheckOutHalfPercent`;
  - `EarlyCheckInFeeEnabled`, `EarlyCheckInGraceMinutes`, `EarlyCheckInFullNightBefore`, `EarlyCheckInHalfPercent`.

**Other changes:**
- Transaction code chart: system codes 1030 Late check-out fee and 1040 Early check-in fee. `EnsureChartAsync` adds missing system codes to existing properties.
- `document_sequences`: a new document type, MaintenanceTicket.
- Permission `frontdesk.roommove`, added to `Permissions.All` and `SystemRoles.Matrix` (FrontOffice; Manager and Admin through All).

None of the new tables is financial. The fees are ordinary folio entries, already insert-only.

## 5. API summary

**`/api/v1/housekeeping`:**

| Endpoint | Permission |
|---|---|
| GET `rooms` (board: every room with its three dimensions, code and flags; filters floor, type, occupancy, housekeeping, operational, flag) | `housekeeping.read` |
| GET `rooms/{id}/history` (paged `room_status_events`) | `housekeeping.read` |
| GET `tasks?date=&attendant=&status=&type=` (paged), GET `tasks/board?date=` (grouped by attendant) | `housekeeping.read` |
| POST `tasks/generate?date=` | `housekeeping.assign` |
| POST `tasks` (by hand), PUT `tasks/{id}/assign` { attendantId, sortOrder }, PUT `tasks/{id}/priority`, POST `tasks/{id}/cancel` | `housekeeping.assign` |
| POST `tasks/{id}/start`, `finish`, `dnd`, `skip` | `housekeeping.update` (own tasks; others need `assign`) |
| GET `my-tasks` | `housekeeping.update` |
| GET `inspections/queue`, POST `inspections` { roomId, taskId?, passed, notes } | `housekeeping.inspect` |
| GET `attendants` | `housekeeping.assign` |
| GET/POST `maintenance`, GET `maintenance/{id}` | `maintenance.read` / `maintenance.create` |
| PUT `maintenance/{id}`, POST `maintenance/{id}/assign`, `status`, `resolve`, `close`, `cancel`, `block`, `unblock` | `maintenance.manage` (+ `housekeeping.roomsoutoforder` for block) |
| POST/GET `maintenance/{id}/photos`, GET `maintenance/{id}/photos/{photoId}` | `maintenance.create` / `maintenance.read` |
| GET/PUT `settings` (housekeeping settings) | `housekeeping.read` / `admin.property.manage` |

**Front desk and reservations:**
- POST `front-desk/reservations/{id}/rooms/{lineId}/move`
- GET/POST `front-desk/reservations/{id}/extend[/quote]`
- PUT `reservations/{id}/rooms/{lineId}/rates`
- PUT `front-desk/reservations/{id}/rooms/{lineId}/late-check-out`
- GET `reservations/{id}/stay-changes`

The fee fields are added to the existing check-in and check-out requests and reports.

**Hub:** `/hubs/rooms` (`Join(propertyId)`; server messages `roomStatus`, `tasksChanged`, `ticketsChanged`).

## 6. UI (Pms.Web, Housekeeping area and reservation page)

- **Room status board** (`/Housekeeping`):
  - a grid by floor, with one tile per room showing the number, type, code and flag icons;
  - coloured: VC/VI green, VD amber, OC blue, OD purple, OOO red, OOS grey, with a legend;
  - filters for floor, type, occupancy, housekeeping, operational, due out and arriving;
  - counts per code at the top;
  - a tile menu (by permission): mark clean, dirty or inspected; inspect; raise a ticket; history;
  - live through SignalR, with a "Live" badge that turns grey while reconnecting.
- **Task board** (`/Housekeeping/Tasks`):
  - one column per attendant plus Unassigned, each with its count and minutes;
  - cards show the room, type, priority, status and arrival time;
  - dragging between or within columns with **SortableJS** (MIT, added to `libman.json`) posts to an MVC action, which calls `PUT tasks/{id}/assign`; a refusal puts the card back and shows a toast;
  - date picker, Generate and New task (modal).
- **Attendant view** (`/Housekeeping/My`):
  - a phone-first list of my tasks in order;
  - large Start / Finish / DND / Skip buttons, notes, and "Report issue", which opens the maintenance form with a camera upload;
  - no sidebar on small screens.
- **Inspection queue** (`/Housekeeping/Inspections`): rooms waiting, with Pass, or Fail (modal for notes).
- **Maintenance:**
  - a list (paged, with filters for status, priority, category, room and assignee, and sortable columns);
  - a detail page with the photos, timeline, assign, status, resolve and close, and block or unblock room;
  - New ticket (modal).
- **Reservation page:**
  - Move room, Extend stay, Change rate for nights and Late check-out dialogs, by status and permission;
  - the extension dialog shows the quote and the deposit top-up before saving;
  - a "Stay changes" timeline.
- **Check-in and check-out pages:** a fee line, already filled in, with waive and reason.
- **Settings:** housekeeping and fee settings on a Housekeeping › Settings page. The Phase 6 front desk settings get their page here too.
- **Sidebar:** a Housekeeping section with Room status, Tasks, My tasks, Inspections, Maintenance and Settings, by permission.
- **Page scripts:** `wwwroot/js/pages/housekeeping/*.js` and `js/realtime.js` (the shared hub connection, used by the board and lists).

## 7. Tests

| Area | Tests |
|---|---|
| Unit | Display code for every combination; ready rules with and without `InspectionRequired`; priority rules; late check-out and early check-in fees (grace, half and full, KL and London across DST); task state machine; ticket state machine; extension date and length rules; split-range validation |
| Status | Check-out sets Vacant Dirty and readies the Departure task; generation is idempotent and dirties stay-overs; finish → Clean; a Departure task can't start with the guest in the room |
| Inspection | Pass → Inspected; fail → Dirty with notes and a Reclean task for the same attendant; self-inspection refused; 403 without `housekeeping.inspect` |
| Maintenance | A ticket with an OOO block takes the room out of availability for those dates and back on close (availability numbers checked); OOO refused while occupied (409 `room_in_use`); photos stored and read back; permissions |
| Room move | Same type: occupancy moves, old room Dirty with a task, folio unchanged. Different type: inventory moves for the remaining nights only; reprice changes only unposted nights; two parallel moves into one room give one 200 and one 409 |
| Extension | Quote and extend: nights, total, departure and availability updated. **Blocked when there is no availability** (409, nothing changed); blocked when the room is taken; deposit top-up figure |
| Split rate | Two plans in one stay; nightly posting posts each night's own price, taxes and description; a posted night can't be repriced |
| Fees | The early check-in fee is posted with room tax; the late check-out fee is posted at check-out; a waiver needs `folio.adjust` |
| Realtime | A client joins its property and receives `roomStatus` after a housekeeping change; joining a property without access fails; a rolled-back change sends nothing; CORS preflight from the Web origin is allowed and from another origin is not |
| Architecture | No `DateTime.Now`, `Today` or `TimeZoneInfo.Local` in Application |
| Web | Board, task board (assign through the MVC action), attendant flow (start → finish), inspection pass, maintenance create with a photo, and the reservation page's extend and move dialogs |

The SignalR test client is `Microsoft.AspNetCore.SignalR.Client` (MIT), using the API test server's handler.

## 8. Defaults (to approve or change)

1. **Occupancy and operational status are derived**, not stored. Only housekeeping state is stored, with an insert-only `room_status_events` history.
2. **Real-time messages are sent only after commit**, from an EF interceptor and collector, never from controllers. A failed broadcast never fails the request.
3. **The access token is given to JS** through `POST /Realtime/Token`: the access token only, `no-store`, with antiforgery. CORS is on the hub endpoint only, for `Cors:AllowedOrigins`.
4. **Task generation** runs at 06:00 local for the business date and is idempotent. Stay-over rooms become Dirty when their task is created. Turndown and scheduled deep cleans are off by default.
5. **Priority:** VIP arrival → Urgent; arrival today → High (Urgent within 60 minutes of ETA); Reclean → High; others Normal; turndown and deep clean Low.
6. **Inspection is optional:** Clean is ready for arrival unless `InspectionRequired` is on. Self-inspection is refused.
7. **Maintenance blocks** use Phase 1 status periods. Closing or cancelling ends the block on the business date and sets the room Dirty. Out of order is refused while the room is occupied or assigned; out of service is allowed.
8. **Photos:** 6 per ticket, 5 MB, JPEG, PNG or WebP, in the existing blob store, not encrypted.
9. **Late check-out fee:** 30-minute grace, 50% of the last night until 18:00, 100% after, posted as code 1030 with room taxes; it can be waived with a reason and `folio.adjust`.
10. **Early check-in fee:** 60-minute grace, 50% of the first night, 100% before 06:00, code 1040, the same waiver rule. A day-early arrival is a Phase 4 Modify.
11. **Room move** keeps the rate by default; reprice affects unposted nights from the business date only. Past nights keep their room type. New permission `frontdesk.roommove`.
12. **Extension** is for in-house stays only, up to 60 extra nights. Closed-to-arrival is ignored, length of stay is judged on the whole stay, and the overbook permission may overbook. The deposit top-up is offered as a folio payment and does not block.
13. **Split rate:** `rate_plan_id` on each night. The booked plan on the line keeps the cancellation and no-show policy. Posted nights are frozen.
14. **One `stay_changes` table** for all mid-stay changes, insert-only, shown as a timeline.
15. **Demo data:**
    - today's tasks generated, with two attendants (new demo users `hk.anna` and `hk.ben`, given random passwords that are not printed and can be reset by an admin) and a mix of statuses;
    - two rooms waiting for inspection;
    - one open ticket blocking a room out of order;
    - one split-rate in-house stay.

## 9. Open questions

1. **Stay-over dirty at generation.** Should occupied rooms become Dirty when the morning tasks are generated (the default), or only when the attendant reports them?
2. **Self-inspection.** May a supervisor inspect a room they cleaned themselves (small properties)? The default refuses.
3. **Fee amounts.** Are 50% and 100%, with the 18:00 and 06:00 lines, right for late check-out and early check-in? Should the fees be taxed as room revenue (the default) or posted gross like the Phase 5 penalties?
4. **Early departure** (Phase 6 question 3). Should Phase 7 also shorten a stay (fewer nights, inventory released, optional fee), or keep it for later?
5. **Extension deposit.** Take the top-up as a folio payment (default), or raise the card pre-authorisation instead?
6. **Housekeeping discrepancies** (occupied in the system but reported vacant by the attendant, and the reverse). Should attendants report this now, on Finish, or wait for the night audit reports?
