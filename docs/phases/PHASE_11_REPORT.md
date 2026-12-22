# Phase 11 report: Stay View

The room calendar is at **Front desk › Stay View**. A walk-in can be booked, given a room, checked in, charged, paid and checked out from it. A double booking is refused, even when two people save at the same moment.

## Results

| Check | Result |
|---|---|
| `dotnet build Pms.slnx -warnaserror` | 0 errors, 0 warnings |
| Unit tests | 310 passed |
| Integration tests (PostgreSQL, API and web) | 257 run: 255 passed, 2 skipped (they were skipped before this phase too) |
| Browser tests (Edge) | 10 passed |
| Migrations | one new, `StayView`; the model has no pending changes |
| 102 rooms × 30 days, 675 bars | API answer 55 ms (median of 12); page fragment 106 ms to fetch and 85 ms to draw, in a Debug build on this machine |

Not run: the changed CI workflow (its browser tests use Chrome on the CI runner; here they ran in Edge) and the Docker images.

## Where each requirement is met

| Requirement | How | Tests |
|---|---|---|
| Calendar: room types that fold, 7/15/30 days, today, sticky header and room column, legend, free rooms per type, cleaning status | `StayView/Index` and `_Grid` views; `GET /api/v1/stay-view` | E2E, API |
| Hover details, side panel, room total, services, payments, balance | `_Panel`; `GET stay-view/bookings/{id}` | E2E walk-in |
| Drag to change room, dates or length, with the price shown before saving | `stay-view.js` opens the change form; `POST …/change/preview`, then `…/change` | E2E drag, tablet |
| Every drag also works through a form | the same change form, from the panel | E2E keyboard |
| Reservation or walk-in, group, complimentary, out-of-order block, ID photo | `_BookingForm`, `_BlockForm` | E2E, web |
| Search, filters, unassigned list | `GET stay-view/search`, `/unassigned` | E2E, API |
| No overlapping stays or blocks in a room | room row lock, availability check, and an exclusion constraint on `room_occupancies` | simultaneous bookings, block against booking, direct SQL |
| Departure and arrival on the same day in one room | half-open dates | API |
| Cancelled bookings and no-shows free the room | the triggers drop them from `room_occupancies` | API |
| Check-in needs an assigned, clean, unblocked room | existing pre-checks; a dirty room now needs `frontdesk.override` | API |
| Check-out with a balance needs a manager and a reason | `BalanceOverrideReason`, stored with the check-out and in the audit log | API |
| Room dirty after check-out | existing rule | E2E, API |
| Complimentary: zero room price, services charged | rate plan `COMP` | API, unit |
| Money, currency, tax and time zone | existing `Money` type and hotel settings | existing |
| Housekeeping may only look and mark rooms | `stayview.read`; the API leaves money and contact details out | API, web, E2E |
| ID photos private and restricted | existing encrypted store; type checked by content, 5 MB limit | web, existing |
| Every booking, payment and room change logged | existing audit log, written in the same transaction | API walk-in checks the entries |
| Loading, empty and error states; failed drags go back | grid, panel, search and rates | E2E |
| Bookings from a channel manager later | `BookingService`, already used by the channel intake | existing |

## Data model

The existing tables already covered most of your model, so I kept them:

| In your spec | Here |
|---|---|
| Booking, BookingGroup | `reservations`, `reservation_rooms`, `group_blocks` |
| BookingService, Payment | `folio_entries`, `payments` (insert-only) |
| RoomBlock | `room_status_periods` (out of order) |
| ActivityLog | `audit_logs` |
| Room "cleaning" | a housekeeping task in progress |
| Status "reserved" | Tentative, OnHold and Confirmed; only Confirmed bookings can have a room |

New: the table `room_occupancies` (filled by triggers, with the exclusion constraint) and the column `assigned_room_from`. If existing bookings already overlap, the migration stops, lists them and changes nothing.

## Things that work differently from before

- Front desk agents can no longer check a guest into a dirty room by giving a reason. Only managers can.
- Moving a booking's dates now also checks that its assigned room is free on the new dates.

## Found and fixed while testing

- Housekeeping could open an empty side panel by clicking a bar. No data was shown, because the API refused the request. The panel no longer opens.
- Housekeeping saw a **New** button for out-of-order blocks. It is hidden here; their existing right to block rooms on the housekeeping screens is unchanged.
- The booking form suggested the corporate rate because it was cheapest. Standard rates now come first.
- Escape now closes the side panel wherever the focus is.

## Confirmed rules

You confirmed these four rules on 2026-12-22.

1. Only managers can check a guest into a dirty room, with a reason.
2. A manager can let a guest leave with a balance by giving a reason while signed in. The folio stays open, and there is no separate manager PIN.
3. Only managers can give a complimentary room. Taxes set as a fixed amount per night still apply.
4. Housekeeping sees guest names on the calendar, but no phone numbers, prices or balances.

## Limits

- A front desk agent cannot change the dates of a complimentary booking, because that needs the manager's rate right.
- Leaving a balance unpaid at check-out is only in Stay View, not on the older check-out page.
- The Word copy of the manual test guide does not have this phase's change to step FD-05.3; the Markdown file does.
- The search and filters were checked with a mouse and keyboard, not with a screen reader.
