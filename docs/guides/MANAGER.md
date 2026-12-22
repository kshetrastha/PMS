# Manager guide

This guide is for duty and general managers (role **Manager**). Managers can do everything the front office, housekeeping and accounts can do. They also set up rates and the property, run reports and the night audit, and approve exceptions.

Only system administrators (role **Admin**) manage users, roles, API keys and interface settings.

> Every exception you approve (a waived fee, a price override, a void) asks for a reason. The reason is stored with your name, and it shows on the discrepancy reports and in the audit log.

## Daily routine

| When | What | Where |
|---|---|---|
| Morning | Check yesterday's figures: occupancy, ADR, RevPAR, revenue against last year. | **Reports** › **Dashboard**; **Reports centre** › Manager flash |
| Morning | Read the night-audit warnings and the audit pack. | **Night audit** › latest run › **Download the audit pack** |
| Morning | Review rate and housekeeping discrepancies. | **Reports centre** › Rate discrepancies; Housekeeping discrepancies |
| During the day | Approve exceptions: waived early or late fees, price overrides, voids, refunds, and shift differences above the limit. | On the folio, the reservation or the shift |
| Evening | Make sure arrivals are checked in or marked, departures are settled, and shifts are closed. | **Front desk**, **Shifts and sign-offs** |
| Night | Run the night audit, or check that accounts did. | **Night audit** |

## Approving exceptions

- **Fees.** The front desk can charge the suggested early check-in or late check-out fee. Charging less, or waiving it, needs you, with a reason.
- **Room not clean.** Only you can check a guest into a room that is not clean. Tick **Check in although a room is not clean** and give the reason.
- **Leaving without paying.** In **Stay View** › **Check out**, choose to leave the balance unpaid and give the reason. The folio stays open, so the money can still be collected.
- **Complimentary rooms.** **Stay View** › **New** › **Complimentary room**. The room price is zero. Services are charged as usual, and so are taxes set as a fixed amount per night.
- **Price overrides.** A booking price below the rate needs a reason. It shows on the **Rate discrepancies** report.
- **Void, adjust, refund** on a folio. These create new reversing or correcting lines. The original line stays visible. Nothing posted is ever edited or deleted.
- **Shift differences** above the limit: **Shifts and sign-offs** › **Sign off**.

## Rates and inventory

| Screen | Use |
|---|---|
| **Rate plans** | Plans per room type, such as BAR, corporate or packages. Each plan has its meal plan, its deposit and cancellation policies, and whether tax is included. |
| **Seasons** | Date ranges that change the base rates. |
| **Rate calendar** | Price, restrictions (minimum stay, closed to arrival or departure) and stop-sell, per day and room type. |
| **Dynamic rules** | Automatic changes by occupancy or days before arrival, within the minimum rate. |
| **Policies** | Deposit and cancellation rules. |
| **Taxes and charges** | Service charge, SST and tourism tax. The order matters: SST is compounded on the service charge. |
| **Rate quote** | Price a stay exactly as the booking screen would. |
| **Channel allocations** | Rooms given to each channel. |

A price stored on a booking does not change when you change the rates later. Only new bookings and repriced nights use the new rates.

## Property set-up

Under **Property**:
- **Property settings:** times, cut-offs and tax numbers. The currency locks once rates exist.
- **Room types**, **Rooms** (including **Bulk create**), **Amenities**, **Room attributes**.

Rooms and types are deactivated, never deleted.

## Reports

**Reports centre** groups the reports by subject. Every report can be filtered by date, and exported to CSV or PDF.

| Group | Reports |
|---|---|
| Front office | Arrivals, Departures, In house, Extensions, No-shows, Cancellations |
| Sales | Group pick-up, Waitlist, Lost demand |
| Revenue | Revenue summary, by source, segment, geography, channel and room type; KPIs; Manager flash |
| Control | Rate discrepancies, Housekeeping discrepancies, Shifts, Night-audit runs |

All figures use the property's own business dates and time zone.

## Night audit

The night audit closes the business day. Run it once a day, after the last arrival, from **Night audit** › **Run night audit**.

1. **Pre-checks** list what is still open: arrivals not checked in, departures not checked out, folios over the limit, open shifts. Fix what you can. To continue with warnings, give a reason.
2. The audit runs its steps in order:
   - no-shows;
   - room and package charges with their taxes, posted once per room and night;
   - folio and balance checks;
   - shift close;
   - statistics;
   - reports;
   - moving the business date forward.
3. If a step fails, the screen shows why. Fix the cause and **Resume from the failed step**. Steps that already finished are not repeated, and nothing is posted twice.
4. Download the **audit pack**: the day's reports as one file, kept for the records.

## Users and the audit log

- Ask an administrator for new users, role changes and leavers. Deactivate a leaver's account on their last day.
- **Audit log** (Administration) shows every change, with who made it, when, and from which address. **Details** shows the before and after values. Filter by type of record, user or date. Paste a record's id, or a request's correlation id, into the search box.
