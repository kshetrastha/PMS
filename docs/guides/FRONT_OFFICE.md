# Front office guide

This guide is for front desk agents (role **FrontOffice**). It covers the daily work: arrivals, check-in, the stay, check-out, payments and your shift.

> The screens show only what your role may do. If a button is missing, your role does not have that right; ask a manager. Never write card numbers anywhere: the system accepts only the token from the card terminal.

## Before you start

1. Sign in at the PMS address with your own user name. Never share an account: every change is recorded under the person who made it.
2. Check the **property** and the **business date** in the header. The business date is the hotel's trading day. It moves forward only when the night audit runs, not at midnight.
3. Open **My shift** › **Open shift** and enter the cash float you were given. Every cash payment you take is counted against your shift.

## The front desk screen

**Front desk** shows today's figures:
- arrivals, in-house guests, departures and no-shows;
- **Rooms not ready**: vacant rooms that are not clean yet;
- **balances over the alert threshold**: guests who owe more than the limit the hotel set.

Click any counter to open its list. Each list has a filter bar; the search box matches names, confirmation numbers and phone numbers, and the list updates as you type.

## Stay View: the room calendar

**Stay View** shows every room against the dates. Each bar is a stay, from the middle of the arrival day to the middle of the departure day, so one guest can leave and another arrive in the same room on the same day.

- **Read it.** The colour and the icon show the status; the legend explains both. **Due** means money is still to be paid. The number under each date is how many rooms of that type are free. The label beside a room shows whether it is clean.
- **Move around.** Show 7, 15 or 30 days; use the arrows, **Today** or the date field. Click a room type to fold it.
- **Find a booking.** Search by guest, phone or reference. Filter by room type, floor, status or source; bars that do not match the status or source fade.
- **See or do more.** Point at a bar for the details. Click it for the side panel: check in, check out, add a service or payment, change dates or room, cancel.

| To do this | Drag | Or use the form |
|---|---|---|
| Change room or dates | Drag the bar. | Click the bar › **Change dates or room** |
| Change the length | Drag the bar's edge. | The same form |
| Give an unassigned booking a room | Open **Unassigned** and drag it onto a room. Its dates stay. | Click it in the list and choose the room |
| Start a booking | Click an empty day, or drag across several. | **New** |

On a tablet, hold for a moment and then drag; a normal swipe scrolls. **Nothing is saved until you confirm.** The form shows the old and new price first. If you close it, the bar goes back.

**New** adds a reservation or walk-in, a group (one booking per room; if one room fails, none is made) and, for managers, a complimentary room or an out-of-order block. You can add the guest's ID and a photo of it (JPEG, PNG or PDF, up to 5 MB) in the same form.

## Reservations

| Task | Where | Notes |
|---|---|---|
| Check availability | **Availability** | Rooms free per type and night, after holds, group blocks and out-of-order rooms, with the price and restrictions of the chosen rate plan. Drag across the nights, or click the first and the last night, then **Book** or **Hold rooms**. The arrow beside a room type shows what takes its rooms. **Month** shows how full the whole hotel is each night. |
| New booking | **New booking** | Choose dates, room type and rate plan. The quote shows every night's price and the taxes. Pick an existing guest or create one; the system warns you about a likely duplicate guest. |
| Find a booking | **Reservations** | Search by confirmation number, channel reference or guest name. |
| Change or cancel | open the reservation | The cancellation fee follows the rate plan's policy, and the screen shows it before you confirm. |
| Groups | **Groups and blocks** | Rooms held for a group, with a pick-up deadline. |
| Option holds and waitlist | **Holds**, **Waitlist** | A hold expires by itself at its deadline. The waitlist offers a released room to the next person waiting. |

## Arrivals and room assignment

1. Open **Arrivals** for today. Tick **Unassigned only** to see who still needs a room.
2. Click **Assign** on a row. Suggested rooms of the booked type are listed, ready rooms first. Rooms that match the guest's preferences rank higher.
3. **Upgrade:** choosing a higher room type asks for a reason. The guest's price does not change.
4. A room cannot be given to two bookings for the same night, and an out-of-order room cannot be assigned.
5. **Auto-assign tomorrow** on the front desk screen assigns same-type rooms to tomorrow's arrivals in one go.

## Check-in

1. On the arrival's row, click **Check in**. The page runs the **pre-checks** and lists every problem at once:
   - it is the arrival date;
   - a room is assigned and ready;
   - an identity document is on file;
   - the guarantee is in place;
   - the deposit is paid.
2. **Identity document:** click **Add a document or scan**. Enter the type, number, country and expiry date, and attach a scan if you have one (JPEG, PNG or PDF). Scans are stored encrypted.
3. **Card guarantee:** enter the **token** that the card terminal gives you. Never type the card number. The system refuses anything that looks like a card number.
4. Click **Check in**. The folio opens, and any advance deposit moves onto it. Print the **Registration card** for the guest to sign.

**Room not clean yet.** Give the guest another room, or ask a manager. Only a manager can check a guest into a room that is not clean, and must give a reason.

**Early check-in.** Before the property's check-in time, the page shows the early check-in fee, and the fee is posted when you check in. Only a manager can lower or waive it, and must give a reason.

**Walk-in.** **Walk-in** books, records the ID, assigns the room, takes the payment and checks in, in one form with six steps. If any step fails, nothing is saved, so you can correct it and submit again.

## During the stay

Open the reservation from **In house**.

| Action | What happens |
|---|---|
| **Move room** | Give a reason. The old room becomes vacant and dirty. To a higher type, you can choose to reprice the nights not yet charged. |
| **Extend** | Shows the extra nights' price first. A sold-out night is refused. |
| **Change rate** | For future nights only. Nights already charged keep their price. |
| **Late check-out** | The suggested fee follows the hotel's rules (free grace period, half a night, a full night). Charging less needs a manager. |
| **Status history** | Who changed what, and when. |

**Folio.**
- **Post charge** adds a charge. Service charge and SST are added as separate lines automatically.
- **Payment** takes a payment by cash, card token or bank transfer.
- You cannot void or refund. A mistake is corrected by a manager or accounts with a reversing entry. **Posted lines are never edited or deleted.**

**Concierge.** **Concierge** records transport, tours and other requests with a vendor. When a request is completed, its price is posted to the guest's folio once. Cancelling it afterwards reverses the charge.

**Maintenance.** Report a problem from Housekeeping › **Room status** (**Report a problem**). Housekeeping and maintenance pick it up from there.

## Check-out

1. Open **Departures** and click **Check out**. Each folio window shows its balance.
2. Settle each window exactly: **Method** and **Amount**. Check-out is refused while any balance is left; only a manager can let the guest go without paying (from Stay View, with a reason).
   - **Card hold:** **Capture the card hold** takes the amount from the hold and releases the rest.
   - **City ledger** (company billing) needs a company on the window and the city-ledger right. Ask accounts.
3. Click **Check out**.
   - An invoice is issued for each window, with a gap-free number.
   - The room becomes vacant and dirty for housekeeping.
4. **Early departure** (before the booked departure date) asks for a reason.
5. Print or email the invoice from Billing › **Invoices**.

## No-shows

**No-shows** lists bookings that did not arrive. After the property's cut-off, the system marks them, and charges a guaranteed booking its no-show penalty once. If the guest turns up, use **Undo** with a reason, until the departure date. The penalty is then reversed by a new entry.

## Closing your shift

1. **My shift** shows the cash you should have: the float plus cash taken, minus cash paid out.
2. Count the drawer and enter **Counted**. If it differs, give a reason. Above the hotel's limit, a supervisor must **Sign off**.
3. Leave a handover note for the next agent. Only the colleague you name can **Acknowledge** it.

## When something goes wrong

- **"Access denied":** your role cannot do this. Ask a manager.
- **A red message on a form:** correct the field shown and try again. Nothing was saved.
- **"Too many sign-in attempts":** wait a minute. After 5 wrong passwords, the account locks for a while.
- **The page says your session ended:** sign in again. Your work up to the last save is kept.
