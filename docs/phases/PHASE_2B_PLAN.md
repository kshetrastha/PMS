# Phase 2b plan: reservations and inventory

Status: **superseded 2026-12-16 by [PHASE_4_PLAN.md](PHASE_4_PLAN.md)** (the Phase 4 brief covers reservations). Kept for reference; nothing was built from it.

Scope comes from the build plan's Phase 2 row that Phase 2 did not cover (approved Phase 2 default 14), and from the outline's sections 2(a)–(d), 2(g), 8(e) and 8(f).

## What gets built

1. **A minimal guest record:** name, email, phone and nationality (ISO country code).
   - Bookings need a guest, and nationality decides tourism tax.
   - Screens get a guest search and a quick-create.
   - Phase 5 adds the full profile, merging, preferences and the communication log.
2. **Reservations and reservation rooms (8(e)).**
   - The header holds:
     - the confirmation number;
     - the booking guest;
     - the source or channel;
     - the business source (Direct, IBE, OTA, Affiliate, Association);
     - the market segment;
     - the geographic source;
     - the OTA reference;
     - special requests;
     - the status.
   - Each room line holds arrival and departure, adults and children, room type, rate plan, and the cancellation and deposit policy.
3. **A price stored for each night,** taken from `IRateQuoteService`.
   - A booked price does not change when rates change later.
   - Changing one night's price needs `rates.override` and a reason.
4. **Booking statuses (2(d)):** Tentative, Confirmed, Cancelled, CheckedIn, CheckedOut and NoShow.
   - Phase 2b handles create, confirm, amend, cancel and reinstate.
   - Check-in, check-out and no-show transitions come in Phase 3. The statuses exist now so that availability can count them.
5. **Availability for each room type and night.**
   - It starts from the active rooms, minus out-of-order periods.
   - From that it subtracts rooms that are booked (Tentative, Confirmed or CheckedIn).
   - It also subtracts active holds, the unpicked rooms in group blocks, and channel allocations that have not been released.
   - Bookings take a per-room-type PostgreSQL advisory lock inside the transaction. This stops two parallel requests from both taking the last room.
6. **The occupancy stub is replaced** by sold rooms ÷ sellable rooms for each date. This turns on the Phase 2 "high occupancy" rule.
7. **Group bookings (2(b)).**
   - A group has a code, a name, a contact, dates, a rate plan and a cut-off date.
   - It blocks a number of rooms per room type per night.
   - The group's reservations are counted as pickup against the block.
   - Unpicked rooms go back on sale automatically after the cut-off date. No background job is needed.
8. **Holds (8(f)(1)).**
   - A hold is a temporary block: room type, dates, count, expiry time and reason.
   - An expired hold stops counting.
   - A hold can be converted into a reservation.
9. **Waitlist and demand capture (8(f)(2)).**
   - A waitlist entry moves through Waiting, Offered, Booked, Expired and Cancelled.
   - When an availability search fails, it can record the lost demand.
   - A "now available" view shows waiting entries that could be booked.
10. **Channel allocations (2(g)).**
    - An allocation sets aside rooms for a channel, per room type and date, with a release period in days.
    - The channel's own bookings count as pickup.
    - Unsold rooms go back on general sale when the release period starts.
11. **Cancellation.**
    - A reason is required.
    - The penalty is calculated from the stored cancellation policy and saved on the reservation.
    - Charging the penalty is Phase 4.
12. **Deposit.** The required amount and the due date come from the policy and show on the reservation as "deposit due". Collecting payments is Phase 4.
13. **Screens (Reservations area):**
    - the reservation list;
    - a create form with live availability and price;
    - a detail page;
    - amend and cancel dialogs;
    - an availability grid (room type × date);
    - groups, showing each block and its pickup;
    - holds;
    - the waitlist;
    - the channel allocation grid.

**Not in Phase 2b:**
- check-in and check-out, room assignment and no-shows (Phase 3);
- folios and payments (Phase 4);
- the full guest profile (Phase 5);
- automatic OTA and channel-manager sync (Phase 9).

## Defaults to approve

1. **Overbooking** is refused unless the user has a new `reservations.overbook` permission (Admin and Manager) and gives a reason.
2. **Restriction violations** (min or max stay, CTA, CTD, stop sell) block a booking. A user with `rates.override` can book anyway, with a reason.
3. **Out-of-service rooms stay sellable.** Only out-of-order periods reduce inventory, as in Phase 1.
4. **New bookings default to Confirmed.** Tentative must be chosen explicitly, and it still takes inventory.
5. **Confirmation numbers** are `<PROPERTYCODE>-<6 digits>`, numbered per property. They come from a counter row with an optimistic concurrency check and a retry.
6. **Arrival dates** cannot be before the property's business date. A stay can be up to 90 nights, the same limit as the quote.
7. **Amending a booking.**
   - Nights with the same room type, rate plan and guest count keep their stored price.
   - New or changed nights are quoted again.
   - Lead time counts from the original booking date. This answers Phase 2 open question 4.
8. **Group cut-off** defaults to 21 days before arrival. Unpicked rooms are released once the business date is past the cut-off.
9. **Hold expiry** defaults to 24 hours, up to a maximum of 14 days.
10. **Channel release period** defaults to 7 days before arrival.
11. **The waitlist is matched by hand.** "Now available" is a filtered view, and nothing is offered automatically.
12. **Cancellation penalty.**
    - The time before arrival is measured in the property's time zone, up to the arrival date and check-in time.
    - Cancelling inside the free window costs nothing. Otherwise the policy amount applies.
13. **Reinstating a booking** is allowed before the arrival date if inventory is still available. It needs `reservations.update`.
14. **Guest nationality** is optional when booking. Without it, tourism tax stays "conditional" as in Phase 2, and Phase 3 check-in will require it.
15. **Permissions:**
    - Phase 2b uses the existing `reservations.*` and `channels.allocate` permissions (Admin and Manager).
    - `rates.override` is now used to change one night's price.
    - `reservations.overbook` is new.
16. **Demo data:**
    - one group, one hold and two waitlist entries;
    - allocations for the BOOKING channel;
    - about 15 reservations across the statuses, so occupancy and the high-occupancy rule show in the demo.

## Tests planned

- **Unit tests:**
  - the availability calculation, including out-of-order periods, holds, group blocks and allocations;
  - group cut-off release, hold expiry and allocation release;
  - allowed status changes;
  - the cancellation penalty window;
  - amended bookings keeping their stored prices.
- **Integration tests against PostgreSQL:**
  - parallel bookings for the last room give exactly one success;
  - occupancy turns on the high-occupancy rule;
  - overbooking and restriction overrides need the right permission;
  - cancellation is audited;
  - property isolation.
- **Web tests:** every Reservations screen renders.
