# Phase 6 report: front desk (doc 1(a)–(f))

**Status:** built and tested, 2026-12-17. Approved 2026-12-17.
**Plan:** [PHASE_6_PLAN.md](PHASE_6_PLAN.md). All 15 defaults were approved as written ("Approve defaults"). Where the build differs from them, see "Deviations".
**Build:** `dotnet build Pms.slnx` gives 0 warnings and 0 errors.
**Tests:** 365 of 365 pass: 201 unit and 164 integration. Phase 5 ended at 315.
- 32 new unit tests (`FrontDeskRulesTests`). One Phase 4 test changed: NoShow → Confirmed is now allowed, because undoing a no-show needs it.
- 15 new API tests against PostgreSQL (`FrontDeskApiTests`).
- 3 new Web tests, Web → API → PostgreSQL (`WebFrontDeskTests`).

## Brief checklist

| Brief item | Status | Where |
|---|---|---|
| 1(c) Room assignment: ranked suggestions, manual pick, upgrade with a reason, no double booking | Done | `RoomAssignment.cs`, `RoomSuggestionRules`. A row lock on the room plus an overlap check. Out of order is refused; out of service gets a warning; a dirty room for today needs `force` |
| 1(c) Auto-assign for tomorrow | Done | Job `auto-assign` (every 15 min; acts once local time passes `AutoAssignTime`, 20:00) and `POST api/v1/front-desk/auto-assign`. Same type only; reports what it could not assign |
| 1(a) ID capture and check | Done | `IdRequirement` (None, PrimaryGuest, AllAdults), `RequireIdScan`. Expired documents don't count. The agent confirms which documents they saw; the list is kept on `check_in_records` |
| 1(d) Check-in with pre-checks | Done | `CheckIn.cs`. Every failed check comes back at once (`errors` keyed by code). Then folios are opened, held deposits applied, the card pre-authorised (`payment_authorizations`), the status set, and `IRoomStatusHook` called (the Phase 7 hook) |
| 1(d) Registration card PDF | Done | `RegistrationCardRenderer` (SimplePdf): stay, rooms, rate, guests with masked documents, house terms, signature line |
| 1(b) Check-out | Done | `CheckOut.cs`. Missed nights are posted; each window is settled (payment, pre-auth capture or city ledger); every window must be at zero (409 `balance_due`); uninvoiced charges are invoiced; windows and folios closed; unused holds released; rooms set Dirty |
| 1(b) Express check-out | Done | Balances go to the pre-authorisation, or to the city ledger for company windows when the user has `billing.cityledger` |
| 1(e) Walk-ins | Done | `POST api/v1/front-desk/walk-ins`, one transaction: guest, booking for tonight, documents, room, payment or card hold, check-in. A failure leaves nothing behind; a card already charged is voided |
| 1(f) No-shows | Done | Job `no-show` (every 5 min) at the property's cut-off in its own time zone. Guaranteed bookings get the penalty (posted, deposits applied); others get none. One transaction per booking. Undo puts the booking back and reverses the penalty |
| Dashboard | Done | `GET api/v1/front-desk/dashboard` and Front desk › Today |

## STEP 3 verification

| Check | Result | Evidence |
|---|---|---|
| A room can't be given twice | Pass | `Suggestions_rank_…_a_room_cannot_be_given_twice_for_overlapping_nights` (409 `room_unavailable`; a stay starting on the departure day is allowed). `Two_parallel_assignments_of_one_room_give_it_to_only_one_booking`: one 200, one 409, one row in the database |
| Room status rules | Pass | `Out_of_order_rooms_are_refused_and_dirty_rooms_need_force_on_the_arrival_date` |
| An upgrade moves inventory and keeps the price | Pass | `An_upgrade_needs_a_reason_moves_the_line_to_the_new_type_and_keeps_the_price`: 400 without a reason; the line moves STD → ONE, the original type and the reason are kept, the total is unchanged, the suite's availability drops to 0 |
| Auto-assign never upgrades | Pass | `Auto_assign_gives_same_type_rooms_only_and_reports_what_it_could_not_assign`; a second run assigns nothing |
| Pre-checks reported together | Pass | `Check_in_reports_every_failed_pre_check_at_once`: `room_not_assigned` and `id_required` in one 422; status unchanged. A future arrival is refused |
| Check-in effects | Pass | `Check_in_opens_folios_applies_deposits_holds_the_card_and_prints_a_registration_card`: one folio, the 150 deposit applied (balance −150), a hold of 350 (400 − 150 + 2 × 50) with a `fakeauth_` reference and last 4 only, the verified document recorded, a `%PDF-` file, a second check-in refused |
| A declined hold changes nothing | Pass | `A_declined_pre_authorisation_leaves_the_booking_untouched`: 402, still Confirmed, no folio, no check-in record |
| Check-out rules | Pass | `Check_out_needs_zero_balances_then_…`: 409 `balance_due`, 400 without an early-departure reason, then an invoice, a closed folio, room Dirty, the check-out record. `Express_check_out_captures_…`: 200 captured, 100 released. `City_ledger_needs_its_permission_and_a_company_payee`: 403 for FrontOffice, 422 for a guest-paid window |
| Walk-in is atomic | Pass | `A_walk_in_books_captures_id_assigns_pays_and_checks_in_in_one_call`; `A_walk_in_that_fails_a_step_leaves_nothing_behind`: a failed ID check after the guest, booking, room and payment steps leaves no guest, reservation or deposit |
| No-show job | Pass | `The_no_show_job_charges_guaranteed_bookings_once_…`: nothing before the cut-off; then 2 marked; a third run marks none; the NONREF penalty of 360 is posted once; the unguaranteed booking has none; inventory is released; undo needs `folio.adjust` (403 for FrontOffice), voids the penalty (folio back to 0) and takes the room again |
| Cut-off in the property's time zone | Pass | Unit: 23:00 in Kuala Lumpur and in London summer time; a time before check-in time means the next morning; a time in the DST gap (01:30 on 28 March 2027 in London) moves forward an hour |
| Dashboard and lists | Pass | `The_dashboard_and_lists_count_the_days_movements`; an unknown `sortBy` gives 400 |
| Web screens | Pass | `WebFrontDeskTests`: dashboard, all four lists (full page and AJAX), walk-in page; assignment through the modal; the check-in page shows the failed check, then checks in; registration card PDF; check-out with the hold; walk-in from the form, including the missing-guest error |
| Tests and builds pass | Pass | 365 of 365; 0 warnings |

The API was also started against the development database: the migration applied, the demo seed ran, and the `no-show` job marked the seeded missed arrival on its first run.

**Not covered by tests:**
- the no-show job with two properties in different time zones and a fake clock, as the plan asked: the integration test uses one property and sets its cut-off to have passed; time zones and DST are covered by the unit tests;
- an adjustment (rather than a void) when undoing a no-show on a later business date;
- refunding card amounts when a check-out fails after a capture (the code path exists);
- the auto-assign job's time gate (the button and the service are tested);
- express check-out to the city ledger.
- **No check by hand in a browser.** The web app needs a sign-in and I don't type the admin password, so the screens were checked through the HTTP tests only.

## Deviations from the plan

1. **No reprice on upgrade.** Default 5 said prices are kept "unless reprice is chosen". There is no reprice option: an upgrade always keeps the booked prices. To change the price, use Modify on the reservation.
2. **No room moves for in-house guests.** Assigning a room to a checked-in stay returns 422 `room_move_not_supported`; that belongs with mid-stay changes.
3. **Job signature.** `ReservationJob.Run` now takes the scope's `IServiceProvider` instead of `ReservationJobs`, so front desk jobs can share the runner (and its advisory lock).
4. **Invoices at check-out** are issued by calling the Phase 5 issue handler directly. FrontOffice has no `invoices.issue`, and check-out must not need it.
5. **`IRoomChargePoster.PostMissingNightsAsync`** was added so check-out posts any night the nightly run missed (never tonight's).
6. **`Reservation.MarkNoShow(…, chargePenalty)`**: the job passes `false` for unguaranteed bookings. The manual no-show endpoint from Phase 4 is unchanged and still charges the policy's penalty whatever the guarantee.
7. **Pre-check failures** use a new `PreCheckFailedException`: 409 for `room_unavailable` and `balance_due`, 422 otherwise, with `errors` keyed by the check's code instead of a field name.
8. **The check-in page links to the guest's page** to add a document or scan, instead of capturing one inline.
9. **The walk-in page** has no live quote or room picker. It links to Availability for prices and free rooms, and the API gives the best clean room of the type. The quoted total is optional; if given, a changed price stops the walk-in.
10. **Front desk settings** have API endpoints (`GET`/`PUT api/v1/front-desk/settings`, `admin.property.manage` to change) but no Web page yet.
11. **Bug fixed while testing:** undoing a no-show summed an unmapped property in SQL and returned 500.

## API

All under `api/v1/front-desk` unless noted; every call uses the property in `X-Property-Id`.

| Endpoint | Permission |
|---|---|
| GET `dashboard`, GET `lists?kind=Arrivals\|InHouse\|Departures\|NoShows` | `frontdesk.read` |
| GET `settings` / PUT `settings` | `frontdesk.read` / `admin.property.manage` |
| GET `reservations/{id}/rooms/{lineId}/suggestions?includeUpgrades=` | `frontdesk.roomassign` |
| POST `reservations/{id}/rooms/{lineId}/assign`, POST `…/unassign`, POST `auto-assign` | `frontdesk.roomassign` |
| GET `reservations/{id}/check-in`, GET `reservations/{id}/registration-card` | `frontdesk.read` |
| POST `reservations/{id}/check-in` | `frontdesk.checkin` (force also needs `frontdesk.roomassign`) |
| GET `reservations/{id}/check-out`, POST `…/check-out`, POST `…/express-check-out` | `frontdesk.checkout` (city ledger also needs `billing.cityledger`) |
| POST `walk-ins` | `frontdesk.walkin` |
| POST `no-shows/{id}/undo` | `frontdesk.noshow` + `folio.adjust` |
| POST `api/v1/rooms/{id}/housekeeping-state` | `housekeeping.update` |

## Data

- Migration `20261217071850_FrontDesk`.
- New tables: `check_in_records`, `check_out_records`, `payment_authorizations`.
- New columns:
  - `properties`: the front desk settings (cut-off 23:00, auto-assign 20:00, ID rule AllAdults, scan optional, early check-in allowed, hold 50 per night, house terms, balance alert 1000);
  - `rooms.housekeeping_state` (Clean, Dirty, Inspected);
  - `reservation_rooms`: original room type, upgrade reason, requested attributes.
- New permission `billing.cityledger`: Accounting, Manager and Admin have it; FrontOffice does not.

## Screens

- **Front desk › Today:** tiles for arrivals, in-house, departures and no-shows; rooms not ready (with Mark clean); in-house balances over the alert; Walk-in and Auto-assign tomorrow buttons.
- **Arrivals, In house, Departures, No-shows:** server-paged lists with search, date, unassigned, VIP and no-show status filters. Row actions by status and permission: Assign, Check in, Registration card, Check out, Undo.
- **Room assignment modal:** ranked rooms with the reasons, a toggle for other types, the upgrade reason and the force switch for a dirty room.
- **Check-in page:** pre-checks in green, amber or red, each red one linking to its fix; rooms; documents to tick per guest; card hold with the suggested amount; the override for a room that is not clean. Afterwards: registration card and the reservation.
- **Check-out page:** each window with its balance and settlement inputs (method, amount, card token, capture the hold, city ledger); early-departure reason; Express check-out. Afterwards: the invoice PDFs.
- **Walk-in page:** stay, guest (search or new), document, room, payment, and a sticky summary.
- **Reservation page:** Assign room or Change room on each room line, plus Check in, Check out, Registration card and Undo no-show, by status and permission.

The sidebar has a Front desk section with Today, Arrivals, In house, Departures, No-shows and Walk-in.

**Demo data** (default 15) on the next API start:
- rooms for two of today's arrivals; the rest are left without a room;
- a two-night stay due out today with both nights posted and unpaid;
- yesterday's guaranteed arrival that never came, which the no-show job marks.
- The demo guests have no identity documents, so with the default AllAdults rule every arrival shows the ID check as missing, not just one.

## Limitations

- Card holds made during a walk-in that then fails are not released at the fake gateway; only charges are voided.
- An early departure keeps its booked departure date. The nights after check-out are freed (a checked-out stay holds no inventory), but no fee is posted and the channels get no inventory change for those nights (open question 4).
- The registration card prints Latin-1 text only, like the Phase 5 PDFs.
- Housekeeping only has Clean, Dirty and Inspected, set by hand or by check-out; Phase 7 builds the rest.

## Open questions (the defaults apply until answered)

1. **Tourism tax at check-in.** In Malaysia it is often collected at check-in for the whole stay; it is posted nightly now. Keep nightly?
2. **ID for minors.** Children are never asked for ID. Correct?
3. **Early departure.** Shorten the stay and post an early-departure fee now, or wait for mid-stay changes? It waits for now.
4. **City ledger.** Is posting a city ledger payment with an invoice enough until the Phase 9 accounting export?
5. **Manual no-show of an unguaranteed booking.** The job charges nothing for these, but the manual no-show still charges the policy penalty. Should the manual action follow the same rule?
