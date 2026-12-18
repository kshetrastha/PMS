# Phase 6 plan: Front desk operations (doc 1(a)–(f))

**Status:** plan, waiting for approval (2026-12-17). Nothing in this document is built yet.

**Phase 5 is finished and approved (2026-12-17).** Phase 6 builds on its folio screen, deposits and invoices.


## 1. What gets built

| Brief item | Outline | Summary |
|---|---|---|
| Room assignment | 1(c) | Ranked suggestions, manual pick, nightly auto-assign for tomorrow, upgrade with reason, no double booking of a room |
| ID capture | 1(d) | `GuestIdentityDocument` (Phase 3) captured or confirmed at check-in for each adult, with an optional scan, per a property setting |
| Check-in | 1(a) | Pre-checks, folios and routing, deposit transfer, card pre-authorisation, room set occupied, status CheckedIn, registration card PDF |
| Check-out | 1(b) | Settle, every window at zero (or city ledger with permission), invoices, close folios, room vacant dirty, express check-out |
| Walk-ins | 1(e) | One screen and one atomic API call: quote, guest, ID, payment, room, check-in |
| No-shows | 1(f) | Job at the property's no-show cut-off (property time zone, business date), penalty, inventory release, manual no-show and undo |
| Dashboard | 1 | Arrivals, in-house, departures, unassigned arrivals, rooms not ready, balances due, walk-in button |

## 2. Room state for Phase 6 (until Housekeeping)

Rooms have no housekeeping state yet. They only have an operational status: InService, or out of order / out of service through `RoomStatusPeriod`. Two facts are added:

- **Occupied** is derived, never stored. A room is occupied while a CheckedIn reservation line has it assigned. Deriving it means occupancy can't drift from the bookings.
- **Housekeeping state** is a new column `rooms.housekeeping_state` with values `Clean`, `Dirty` or `Inspected`; the default is Clean.
  - Check-out sets it to Dirty.
  - A small "mark clean" action, with the existing permission `housekeeping.update`, sets it back.
  - The Housekeeping phase builds task queues, inspection sign-offs and SignalR on top of this column. It does not replace it.

`IRoomStatusHook` (`OnCheckedIn(roomId)` and `OnCheckedOut(roomId)`) is the Phase 7 hook named in the brief. The Phase 6 implementation only writes the housekeeping state.

**Ready** means in service tonight (no out-of-order period), vacant, and Clean or Inspected. An out-of-service room is assignable with a warning. An out-of-order room never is.

## 3. Workflows and validations

### 3.1 Room assignment (1c)

**Suggestions:** `GET /api/v1/front-desk/reservations/{id}/rooms/{lineId}/suggestions`.

1. **Candidates:** active rooms of the line's room type, or of any type when `includeUpgrades=true`. A room is excluded when:
   - it is out of order on any night of the stay;
   - it is assigned to another active line whose stay overlaps;
   - for an arrival today, it is occupied by a guest who has not checked out.
2. **Score (higher first):**

   | Factor | Points |
   |---|---|
   | Ready now (arrivals today) | +50 |
   | Each guest preference matched | +20 |
   | Each requested attribute | +15 |
   | Out of service | −30 |
   | Upgrade | −10 per type step |

   - Guest preferences come from Phase 3. Floor, View, Smoking and Room preferences are matched against the room's floor and its attribute names.
   - Requested attributes are new: an optional list on the room line.
   - Ties go to the lower room number.
3. **Response:** each room comes with its reasons, for example "Ready", "High floor (preference)", "Out of service: aircon noisy" or "Upgrade to DLX".

**Assign:** `POST …/rooms/{lineId}/assign {roomId, reason?}`. Permission `frontdesk.roomassign`.

- The reservation must be Confirmed or CheckedIn. A CheckedIn reservation means a room move; full room moves come in Mid-stay changes, so Phase 6 refuses it with a clear message.
- The room must be the same type, or the request is an upgrade (below).
- Overlap checks run under a row lock on the room (`SELECT … FOR UPDATE` on `rooms`), so two clerks can't give one room to two stays.
- An occupied or out-of-order room returns 409 `room_unavailable`.
- A dirty room is allowed for a future arrival. For an arrival today, a dirty room needs `force=true`.

**Unassign:** `POST …/unassign`. Confirmed reservations only.

**Upgrade:** assigning a room of another type needs a reason.

- The line's room type changes to the new one, so inventory moves under the Phase 4 inventory locks and availability is checked.
- `OriginalRoomTypeId` and `UpgradeReason` are stored.
- The nightly prices stay as booked unless `reprice=true` is sent. Reprice quotes the new type through the Phase 4 modify path, and the clerk confirms the new total.

**Auto-assign:** a batch for tomorrow's arrivals, run by the job `auto-assign` and the button `POST /api/v1/front-desk/auto-assign {date?}`. The date defaults to business date + 1.

- Unassigned Confirmed lines are processed VIPs first, then longest stays, then booking date.
- Each line takes its top suggestion of the same type. The batch never upgrades.
- The response lists what was assigned and what could not be, with reasons.
- The job runs once a day at `AutoAssignTime`, a new property setting with default 20:00 local time.

### 3.2 ID capture (1d)

The new property setting `IdRequirement` is `None`, `PrimaryGuest` or `AllAdults`. The default is AllAdults, as in the brief. A second new setting, `RequireIdScan`, defaults to false.

- The check-in screen lists each adult on each room line. Each adult is a guest profile linked to the line through Phase 4 `ReservationRoomGuest`. Unnamed adults are added there, by search or quick create.
- **Capture:**
  - A guest with a valid document on file can confirm it with one click. Valid means active and not expired on the business date.
  - Otherwise the clerk captures a new one through the Phase 3 documents API (number encrypted, scan optional).
  - The check-in records which document was checked for each guest: `CheckInRecord.VerifiedDocuments`.
- **Rules:**
  - Without the documents the setting requires, the API returns 422 `id_required`, naming the guests.
  - An expired document doesn't count.
  - With `RequireIdScan` on, a document without a scan doesn't count.

### 3.3 Check-in (1a)

`POST /api/v1/front-desk/check-in/{reservationId}`. Permission `frontdesk.checkin`. The body is `{ verifiedDocuments: [{guestId, documentId}], preAuth?: {cardToken, amount?}, expectedTotal? }`.

**Pre-checks.** All of them run, and all failures come back together as validation errors so the screen can show each one:

| Check | Error |
|---|---|
| Status is Confirmed | 422 `invalid_status_transition` |
| Arrival = business date | 422 `not_arrival_date`. An earlier arrival date is changed in the reservation first. Arriving the day before is a date change, not an early check-in (Mid-stay changes) |
| Before the property's `CheckInTime` | Needs the new setting `AllowEarlyCheckIn` (default true). Otherwise 422 `too_early` |
| Every active line has an assigned room | 422 `room_not_assigned` |
| Each assigned room is vacant and not out of order | 409 `room_unavailable` |
| Each assigned room is ready | `room_not_ready`. Overridable with `force=true` and permission `frontdesk.roomassign` |
| ID documents per `IdRequirement` | 422 `id_required` |
| Guarantee satisfied, see the rules below | 422 `guarantee_required` |

**Guarantee rules** (any one of these is enough):

- The required deposit (Phase 4 `DepositDue`) is held, or was applied.
- The guarantee is Company or TravelAgent and the reservation has a company.
- A card pre-authorisation is taken now or was taken earlier. The default amount is the stay balance plus `IncidentalHoldPerNight` × nights, a new setting with default MYR 50.

**Actions, in one transaction:**

1. Open the folios with their default payees and routing (Phase 5 `OpenReservationFoliosAsync`).
2. Apply the held deposits (Phase 5 `ApplyDepositsAsync`).
3. Store the pre-authorisation.
4. `Reservation.CheckIn`.
5. Record the `CheckInRecord`: who, when, documents, forced overrides and their reasons.
6. Call `IRoomStatusHook.OnCheckedIn`.

All six steps are audited.

**Card pre-authorisation:**

- `IPaymentGateway` gains `AuthorizeAsync`, `CaptureAsync` and `ReleaseAsync`; the fake gateway implements them.
- The new table `payment_authorizations` stores folio, window, token reference, brand, last 4, amount, status (Authorized, Captured, Released) and expiry.
- It is not a ledger table: an authorisation moves no money. Its status changes are audited.
- A capture posts an ordinary Phase 5 card payment entry.

**Registration card:** `GET /api/v1/front-desk/check-in/{reservationId}/registration-card` returns a PDF made with the Phase 5 `SimplePdf`.

- It shows the property, guest names, address, nationality, document type and masked number, the stay and room, and the rate, or "As agreed" for company-paid stays.
- It also has the house terms (a new property text setting) and a signature line.
- It is also available before check-in for pre-printing.

### 3.4 Check-out (1b)

`GET /api/v1/front-desk/check-out/{reservationId}` gives a summary: each folio window with its balance, payee, uninvoiced lines and any pre-authorisation.

`POST /api/v1/front-desk/check-out/{reservationId}`. Permission `frontdesk.checkout`. The body is `{ settlements: [{folioId, window, method, amount, cardToken?, usePreAuth?}], cityLedger: [{folioId, window}], issueInvoices: true }`.

1. **Status:** CheckedIn. Departure must be on or before the business date. An earlier departure is an early departure: allowed with a reason, but the departure date only changes in Mid-stay changes. Until then the remaining nights simply get no room charge.
2. **Posting:** tonight's room charge is not posted at check-out. It was posted by the nightly run for every night up to departure − 1. If the last night's charge is missing, for example because the run was skipped, the check-out posts it first through the idempotent `RoomChargePoster`.
3. **Settlement:** payments are posted on the chosen windows, using the Phase 5 payment path.
   - `usePreAuth` captures the pre-authorisation up to the balance and releases the rest.
   - City ledger needs the new permission `billing.cityledger` and a window whose payee is a company or travel agent. It posts the Phase 5 city ledger payment for the balance. Accounts receivable follow in Phase 9.
4. **Zero balance:** every window must be at zero, or the API returns 409 `balance_due` with each window's balance.
5. **Invoices** are issued for every window with uninvoiced charges (Phase 5 issue path, gap-free numbers). Windows are closed, folios close with their last window, and unused pre-authorisations are released.
6. `Reservation.CheckOut`, then `IRoomStatusHook.OnCheckedOut`, which sets the room to Dirty.

All of this runs in one transaction, except gateway captures. Those run first; if a later step fails, the capture is released (compensation), and the result says so.

**Express check-out:** `POST …/express-check-out`, with the same permission.

- It is allowed when every window's balance can be covered by its own pre-authorisation or by a company or city ledger payee with the permission.
- It captures, invoices and checks out in one call. It is for guests who leave without visiting the desk.
- E-mailing the invoice comes in Phase 9; the invoice is in the list and can be printed.

**Folio windows with no activity** (zero balance, no lines) close without an invoice.

### 3.5 Walk-ins (1e)

`POST /api/v1/front-desk/walk-ins`, an atomic composite. Permission `frontdesk.walkin`.

**Body:**

- Stay: room type, rate plan, nights, adults and children, `expectedTotal`.
- Guest: an existing `guestId`, or new guest details (name, contact, nationality).
- ID documents: type, country, number and expiry for each adult.
- Room: a `roomId`, or empty for the top suggestion.
- Payment: method, amount and card token, or a pre-authorisation.

**In one transaction:**

1. Quote and book. This is the Phase 4 booking path with arrival = business date, source "Walk-in", status Confirmed and guarantee from the payment. Availability is locked and the price is confirmed against `expectedTotal`.
2. Create the guest if new. The Phase 3 duplicate check runs and returns possible matches as a warning; the screen offers "use this guest" before submitting.
3. Capture the ID documents.
4. Assign the room.
5. Take the payment as a deposit or pre-authorisation.
6. Check in with the same pre-checks as 3.3.

The response has the reservation, folio and registration card link. Scans are uploaded afterwards to the document through the Phase 3 endpoint. A failure anywhere rolls everything back, except a gateway charge, which is voided.

The walk-in screen uses one page with sections:

1. availability and quote for today, using the Phase 4 availability search;
2. guest search or create, with Select2 over the Guests API and an inline form;
3. ID;
4. room, with suggestions;
5. payment;
6. a summary, and Check in.

### 3.6 No-shows (1f)

**Setting:** `NoShowCutoffTime`, new, default 23:00. It is read on the arrival date in the property's time zone. A time earlier than `CheckInTime` means the following morning, so 02:00 means 02:00 the day after arrival.

**The job `no-show`** runs on the existing built-in runner every tick. It does not use Hangfire, which is LGPL (global rule 13), as was decided in Phase 4.

1. For each property, compute local now in the property's time zone.
2. Take Confirmed reservations whose arrival is on or before the business date and whose cut-off has passed.
3. **Guaranteed** reservations (anything but `None`) go through the existing `MarkNoShow` path as System, with the reason "No-show at cut-off". That path:
   - posts the no-show penalty per the cancellation policy snapshot (Phase 2/4) to the folio and applies held deposits (Phase 5);
   - releases inventory;
   - matches the waitlist.
4. **Non-guaranteed** reservations are marked NoShow without a penalty.
5. Each reservation runs in its own transaction, so one failure doesn't stop the batch. The job is idempotent: a reservation that is already NoShow is skipped.

**Manual no-show:** the existing Phase 4 endpoint. Permission `frontdesk.noshow`, a reason required. It is now available before the cut-off on the arrival date.

**Undo:** `POST /api/v1/front-desk/no-shows/{reservationId}/undo {reason}`. Needs `frontdesk.noshow` and `folio.adjust`.

- It reinstates the booking (Phase 4 `Reinstate`, availability checked).
- It reverses the penalty: a void on the same business date, or an adjustment later, with the reason.
- Applied deposits stay on the folio as a credit for the stay.
- Everything is audited.

### 3.7 Dashboard

`GET /api/v1/front-desk/dashboard` returns counts and short lists for the business date:

- arrivals (expected, checked in, unassigned);
- in-house;
- departures (due, checked out);
- rooms not ready;
- rooms out of order;
- in-house folios with a balance over a threshold;
- no-shows pending the cut-off.

Each tile links to a paged list: `GET /api/v1/front-desk/arrivals|in-house|departures?…`, which are `ListQuery` lists filtered in the database. The tiles use the Phase 4 reservation list where it already fits.

## 4. Data changes

| Table | Change |
|---|---|
| `properties` | `no_show_cutoff_time`, `auto_assign_time`, `id_requirement`, `require_id_scan`, `allow_early_check_in`, `incidental_hold_per_night`, `registration_terms`, `balance_alert_threshold` (on the property settings screen) |
| `rooms` | `housekeeping_state` (Clean/Dirty/Inspected), `housekeeping_changed_at_utc` |
| `reservation_rooms` | `original_room_type_id`, `upgrade_reason`, `requested_attribute_ids uuid[]` |
| `check_in_records` (new) | reservation, checked-in at/by, verified documents (guest, document) as JSON, overrides with reasons, early check-in flag |
| `check_out_records` (new) | reservation, at/by, express flag, early departure reason, invoices issued |
| `payment_authorizations` (new) | per window: token reference, brand, last 4, amount, captured amount, status, expiry. Audited, not a ledger table |

No financial table changes. Charges and payments still go through the Phase 5 ledger only.

## 5. API summary (`/api/v1/front-desk`)

| Method and route | Permission |
|---|---|
| GET `dashboard`, `arrivals`, `in-house`, `departures` | `frontdesk.read` |
| GET `reservations/{id}/rooms/{lineId}/suggestions` | `frontdesk.roomassign` |
| POST `reservations/{id}/rooms/{lineId}/assign`, `…/unassign` | `frontdesk.roomassign` |
| POST `auto-assign` | `frontdesk.roomassign` |
| GET `check-in/{id}` (pre-check report), `check-in/{id}/registration-card` | `frontdesk.read` |
| POST `check-in/{id}` | `frontdesk.checkin` |
| GET `check-out/{id}` (summary), POST `check-out/{id}`, POST `check-out/{id}/express` | `frontdesk.checkout` (+ `billing.cityledger` for city ledger) |
| POST `walk-ins` | `frontdesk.walkin` |
| POST `no-shows/{id}/undo` | `frontdesk.noshow` + `folio.adjust` |
| POST `/api/v1/rooms/{id}/housekeeping-state` | `housekeeping.update` |

The new permission `billing.cityledger` goes into `Permissions.All`. FrontOffice does not get it; Manager and Accounting do.

## 6. UI (Pms.Web, FrontDesk area)

1. **Dashboard** (`FrontDesk/Home`): tiles, today's lists in tabs (arrivals, in-house, departures), a Walk-in button and an Auto-assign tomorrow button.
2. **Arrivals list:** server-paged, with filters for unassigned, VIP and group. Row actions are Assign, Check in and Registration card.
3. **Room assignment modal:** the suggestions table with reasons, the upgrade toggle, a reason field and the force-dirty switch.
4. **Check-in page:** one page per reservation.
   - It shows the pre-check list with green and red items; each red item links to its fix (assign, ID, deposit).
   - It has a per-adult ID panel: confirm the document on file, or capture a new one with a scan.
   - It has a pre-authorisation panel and the Check in button. After check-in it offers the registration card and the folio.
5. **In-house list** with balances, and links to the folio and Check out.
6. **Check-out page:**
   - each folio window with its balance and settlement inputs (method, amount, use pre-auth, city ledger);
   - invoices to be issued;
   - the Check out and Express buttons. After check-out it offers the invoice PDFs.
7. **Walk-in page:** the six sections in 3.5, with a sticky summary.
8. **Departures list** and a **no-show list** (pending and done, with Undo).

The reservation detail page gets Assign room, Check in and Check out buttons according to status and permission. The list pages follow the CLAUDE.md conventions: Razor tables, `_List` partials, modals and `wwwroot/js/pages/frontdesk/*.js`.

## 7. Tests

**Unit**
- Suggestion scoring.
- No-show cut-off computation, including next-morning times, time zones and DST-free Asia/Kuala_Lumpur alongside a DST zone.
- Guarantee rules.
- The ID requirement for each setting.
- Check-in and check-out guards.

**Integration**

| Area | Cases |
|---|---|
| Check-in is blocked | no room, ID missing or expired, unmet guarantee, wrong date, occupied room, out-of-order room |
| Check-in succeeds | folios opened, deposit applied, pre-auth stored, room occupied, audit rows written |
| Assignment | no double assignment under parallel requests (room lock); out-of-order rooms are refused; an upgrade moves inventory and keeps prices; auto-assign never upgrades and reports what it couldn't assign |
| Check-out is blocked | an open balance returns 409 `balance_due` |
| Check-out succeeds | after settlement: invoices issued, folios closed, room Dirty; city ledger needs its permission; express check-out captures the pre-auth |
| Walk-in end to end | through the API and through the Web; rollback when a step fails |
| No-show job | uses the property's time zone and business date, with two properties in different zones and a fake clock; penalty posted once; inventory released; undo reverses the penalty |
| Security | permissions for each endpoint; property isolation |
| Web | the check-in page, check-out page and walk-in flow end to end |

## 8. Defaults (to approve or change)

1. **Hangfire is replaced** by the built-in job runner from Phase 4 for `no-show` and `auto-assign` (global rule 13).
2. **Occupied is derived** from CheckedIn assignments. A minimal `housekeeping_state` column is added now; Phase 7 builds on it.
3. **Out of service** is assignable with a warning. **Out of order** never is. **Dirty** is allowed for future arrivals; for today's arrivals it needs `force`.
4. **Room double-booking** is prevented with a row lock on the room plus an overlap check, not a Postgres exclusion constraint, because the `btree_gist` extension may not be installable by the app role.
5. **An upgrade changes the line's room type** (inventory follows) and keeps prices unless reprice is chosen.
6. **Auto-assign** runs nightly at 20:00 local time for tomorrow's arrivals, same type only.
7. **`IdRequirement` = AllAdults**, scan optional, and expired documents don't count.
8. **Check-in only on the arrival date.** Before `CheckInTime` is allowed (`AllowEarlyCheckIn` = true) with no early fee; early-check-in charges come in Mid-stay changes.
9. **Guarantee** is met by a deposit held or applied, a company or travel agent guarantee, or a card pre-authorisation of balance + MYR 50 per night.
10. **Card pre-authorisations** are stored outside the ledger in `payment_authorizations`; a capture posts a normal card payment.
11. **Check-out needs zero on every window**, or city ledger with `billing.cityledger`. Invoices are issued automatically for windows with uninvoiced charges.
12. **No-show cut-off** defaults to 23:00 local on the arrival date, and times before `CheckInTime` mean the next morning. Non-guaranteed bookings become NoShow without a penalty.
13. **No-show undo** needs `frontdesk.noshow` + `folio.adjust`, and reverses the penalty by void or adjustment.
14. **Walk-in** is one atomic API call, with scans uploaded afterwards.
15. **Demo data:**
    - a few of today's arrivals: some with rooms and some without, one missing ID;
    - two in-house guests (the Phase 5 seed);
    - a departure due today with a balance;
    - a past-cut-off guaranteed booking for the no-show list.

## 9. Open questions

1. ~~**Phase 5 first?**~~ Settled: Phase 5 was finished and approved first (2026-12-17).
2. **Tourism tax at check-in.** In Malaysia it is often collected at check-in for the whole stay; Phase 5 posts it nightly. Keep nightly?
3. **ID for minors.** Children are never required to show ID. Correct?
4. **Early departure.** Should it shorten the stay, change inventory and post an early departure fee now, or wait for Mid-stay changes? The default is to wait.
5. **City ledger accounts receivable.** Is posting a city ledger payment with an invoice enough until the Phase 9 accounting export?
