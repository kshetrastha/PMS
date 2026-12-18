# Manual test guide: front desk and admin

A step-by-step script for testing the **front desk** (arrivals, check-in, walk-in, room moves, check-out, no-shows, concierge, shift) and the **admin side** (property, rooms, room types, users and roles, interfaces) in the browser.

Each test case lists what to prepare, the steps, and what you should see. Tick the **Result** column as you go. Run the cases in order: later cases use data the earlier ones create.

---

## 0. Setup

### 0.1 Start the system

1. Start PostgreSQL. The local database is the one in `ConnectionStrings:Pms`; with Docker it is `docker compose up -d`.
2. Start the API in its own terminal:
   ```powershell
   dotnet run --project src/Pms.Api
   ```
   Wait for `Now listening on: https://localhost:7201`. In Development it migrates the database and seeds the demo hotel on first start.
3. Start the Web in a second terminal:
   ```powershell
   dotnet run --project src/Pms.Web
   ```
   Wait for `Now listening on: https://localhost:7101`.
4. Open **https://localhost:7101** and sign in as `admin` with the admin password you set in `Seed:AdminPassword`.

**Expected:** the dashboard shows the property **MAIN – Main Hotel** and its business date at the top. The sidebar shows every section: Front desk, Housekeeping, Reports, Reservations, Billing, Guests, Rates, Property and Administration.

> The API is also usable on its own at https://localhost:7201/swagger. Use it to check what a screen did.

### 0.2 Demo data you will use

| What | Demo values |
|---|---|
| Property | `MAIN`, time zone Asia/Kuala_Lumpur, currency MYR |
| Room types | **STD** Standard Queen (MYR 220), **DLX** Deluxe King (MYR 320), **STE** Executive Suite (MYR 580) |
| Rooms | 30 rooms on 3 floors: 101–110 STD; 201–205 DLX, 206–210 STD; 301–304 STE, 305–310 DLX |
| Room attributes | Sea view (rooms x08–x10), Accessible (101, 102), Connecting (x05, x06), High floor (3rd floor), Smoking (110) |
| Today | Arrivals with and without rooms, two guests in house with charges, a guest due out today with a balance, and a guaranteed booking from yesterday that the no-show job will mark |
| Taxes | Service charge 10%, SST 8%, tourism tax MYR 10 per room-night (Malaysians exempt) |

### 0.3 Create one user per role (admin test A6 covers this in detail)

The demo housekeeping users have random passwords, so create your own test users:

| User name | Role | Used for |
|---|---|---|
| `t.front` | FrontOffice | Front desk tests |
| `t.hk` | Housekeeping | Permission checks |
| `t.manager` | Manager | Overrides, voids |
| `t.accounts` | Accounting | Night audit, financial reports |

Give each a password of at least 12 characters and access to property **MAIN**. Use a private browser window for each user, so you can stay signed in as `admin` in the main window.

### 0.4 Note the business date

The front desk works on the **business date** shown in the header, not the calendar date. It moves only when the night audit closes the day. "Today" in this guide means the business date.

---

## Part 1: Front desk

Sign in as **`t.front`** (FrontOffice) unless a step says otherwise.

### FD-01 Front desk dashboard

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | Click **Front desk** in the sidebar. | Counters for **Arrivals**, **In house**, **Departures** and **No-shows** for today. A **Rooms not ready** list or "Every vacant room is ready." Balances over the alert threshold, or "No balance over the alert threshold." | ☐ |
| 2 | Compare the counters with **Arrivals**, **In house** and **Departures** in the sidebar. | Each count matches the number of rows on its list. | ☐ |
| 3 | If a room is listed under *Rooms not ready*, click **Mark clean**. | The room leaves the list. Housekeeping › Room status shows it clean, and updates live in an open second tab. | ☐ |

### FD-02 Arrivals list: filter, sort, paging

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | Open **Arrivals**. | Columns: Confirmation, Guest, Stay, Rooms, ETA, Status. Some rows show *Not assigned*. | ☐ |
| 2 | Tick **Unassigned only** and press **Filter**. | Only arrivals without a room remain. The address bar's query string changes. | ☐ |
| 3 | Type part of a guest's last name in **Search**. Wait about half a second. | The list reloads by itself without a full page reload. | ☐ |
| 4 | Click a column header, then click it again. | Rows sort ascending, then descending. | ☐ |
| 5 | Press the browser **Back** button. | The previous filter and list come back. | ☐ |
| 6 | Change **Date** to tomorrow and press **Filter**. | Tomorrow's arrivals. | ☐ |

### FD-03 Assign a room

**Prepare:** an arrival for today with *Not assigned* (from FD-02).

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | On the arrival's row, click **Assign**. | A dialog lists suggested rooms of the booked type: ready rooms first, then by room number. Each shows its state; out-of-service rooms are flagged. | ☐ |
| 2 | Choose a ready room of the booked type and click **Assign**. | The dialog closes with a success toast, and the row shows the room number. | ☐ |
| 3 | Open **Assign** for another arrival with overlapping nights and look for the room from step 2. | It is not offered: a room cannot be given twice for overlapping nights. | ☐ |
| 4 | Choose a room of a **higher** type (for example DLX for an STD booking). | The **Upgrade** option appears and asks for a reason (**Why**). Saving without a reason shows an error on the form. | ☐ |
| 5 | Enter a reason such as "Loyal guest" and save. | Assigned. The reservation's price does not change. | ☐ |
| 6 | Try to assign a room that is **out of order** (see A3). | Refused, with a message saying why. | ☐ |
| 7 | On the dashboard, click **Auto-assign tomorrow**. | A summary of assigned and not-assigned arrivals, using same-type rooms only. | ☐ |

### FD-04 Check in, with the pre-checks

**Prepare:** today's arrival with a room assigned (FD-03).

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | On the arrival's row, click **Check in**. | The check-in page lists **Pre-checks**: arrival date, room assigned and ready, identity document, guarantee and card hold, deposit. Any failures are listed **together**, not one at a time. | ☐ |
| 2 | If **Identity document** fails ("No document on file."), click **Add a document or scan**. Enter a type, number, country and expiry, and optionally attach a JPEG, PNG or PDF. | The document is saved and the check passes. Uploading a `.txt` file renamed to `.jpg` is refused. | ☐ |
| 3 | Under **Guarantee and card hold**, enter a test card token (for example `tok_visa_4242`). | The hint reads "The token from the card terminal. Never type a card number." | ☐ |
| 4 | Type a real-looking card number (`4111 1111 1111 1111`) as the token and try to check in. | Refused: card numbers are never accepted. | ☐ |
| 5 | Use a token and click **Check in**. | The confirmation page shows **Reservation and folio** links. The status is now *Checked in*. | ☐ |
| 6 | Click the folio link. | The folio is open. Any advance deposit has been moved onto it. | ☐ |
| 7 | Go back to the reservation and click **Registration card**. | A printable registration card with the guest, stay, room, rate and terms. | ☐ |
| 8 | Open **In house**. | The guest is listed, and Housekeeping › Room status shows the room as occupied. | ☐ |

### FD-05 Check-in that must fail

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | Try to check in a **future** arrival (tomorrow's list, row **Check in**). | Refused: check-in needs the arrival date. | ☐ |
| 2 | Try to check in an arrival with **no room**. | Pre-check *Room* fails and **Check in** stays unavailable. | ☐ |
| 3 | Try to check in an arrival whose room is **dirty**. | Pre-check fails. **Check in although a room is not clean** appears for users with the room-assign right, and needs a reason; the reason is stored with the check-in. Without the room-assign right the option is not offered (and the API returns 403). | ☐ |
| 4 | **Early check-in:** if the current time is before the property's check-in time (Property settings, *Check-in time*), check in today's arrival. | When early check-in is allowed, the page shows **Early check-in fee: MYR …**, and the fee posts to the folio (code 1040). When it is switched off (Housekeeping settings), check-in is refused with "Check-in starts at HH:mm". | ☐ |

### FD-06 Walk-in

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | Click **Walk-in**. | A six-step form: **1. Stay**, **2. Guest**, **3. Identity document**, **4. Room**, **5. Payment**, **6. Summary**. | ☐ |
| 2 | **Stay:** 1 night from today, room type STD, rate BAR. | **Availability** and the **Quoted** total appear, with taxes. | ☐ |
| 3 | **Guest:** choose **New guest (fill in below)** and enter a name, nationality and an email or phone. | Accepted. A name close to an existing guest shows a duplicate warning but does not block. | ☐ |
| 4 | **Identity document:** type, number, country and expiry. | Required when the property asks for ID. | ☐ |
| 5 | **Room:** choose a free ready room. | Only rooms free for these nights are listed, or "No free room for these nights." | ☐ |
| 6 | **Payment:** **Cash**, the quoted total. | — | ☐ |
| 7 | Check the **Summary** and submit. | One step books, captures the ID, assigns the room, takes the payment and checks in. The guest appears on **In house**. | ☐ |
| 8 | Start another walk-in and choose a room that is taken, or remove the payment amount. | Error shown on the form, and **nothing** is created: no reservation, guest or payment is left behind. | ☐ |

### FD-07 Mid-stay: move room, extend, change rate, late check-out

Open an in-house reservation: **In house** › row › **Open**. The stay panel has **Move room**, **Extend**, **Change rate** and **Late check-out**.

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | **Move room** to a free ready room of the same type, with a reason. | The new room shows on the reservation. The old room becomes *vacant, dirty* on Room status. The folio stays the same. | ☐ |
| 2 | **Move room** to a room another guest is in. | Refused. | ☐ |
| 3 | **Move room** to a higher type and choose to reprice. | Remaining nights are repriced; nights already posted keep their price. | ☐ |
| 4 | **Extend** by 1 night. | The quote shows the extra night's price first. Confirming moves the departure date. | ☐ |
| 5 | **Extend** into a sold-out date (fill the type first, or use STE). | Refused: the night is not available. | ☐ |
| 6 | **Change rate** for one future night to another rate plan. | That night shows the new plan in the nights table. A night that is already posted cannot be changed. | ☐ |
| 7 | **Late check-out** on the departure date with a time after check-out. | The suggested fee follows the rules: free within the grace period, then half a night, then a full night. Charging **less** than suggested needs a manager (`folio.adjust`) and a reason. As `t.front`, it is refused. | ☐ |
| 8 | Open **Status history** on the reservation. | Every change is listed with time and user. | ☐ |

### FD-08 Folio charges and payments during the stay

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | From the reservation, open the folio. Post a charge: F&B, MYR 100. | The charge line plus child lines for service charge (10.00) and SST (8.80, compounded on the service charge). Rounding is half away from zero. | ☐ |
| 2 | Post a minibar charge of MYR 25. | SST applies, service charge does not. | ☐ |
| 3 | As `t.front`, try **Void** on a charge. | Refused: front office cannot void or refund. | ☐ |
| 4 | As `t.manager`, void the F&B charge with a reason. | A **new** reversing line, including its tax lines, appears. The original stays visible. Voiding it a second time is refused. | ☐ |
| 5 | Look for an edit or delete button on any posted line. | There is none. Posted entries are only corrected by new rows. | ☐ |

### FD-09 Check-out

**Prepare:** the demo guest due out today with a balance, or a guest you checked in on a 1-night stay after the night audit.

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | Open **Departures** and click **Check out** on the row. | The check-out page shows each folio window with its balance. | ☐ |
| 2 | Click **Check out** without settling. | Refused: the balance must be zero. | ☐ |
| 3 | Enter **Method** Cash and an **Amount** lower than the balance. | Refused: the amount must settle the window. | ☐ |
| 4 | Settle each window with its exact balance and click **Check out**. | **Checked out** page. An invoice is issued per window, the folio closes, and the room becomes *vacant, dirty*. | ☐ |
| 5 | Open Billing › **Invoices** and open the new invoice. Download the PDF. | Gap-free number in the form `MAIN-INV-<year>-000123`. The PDF shows the property's tax registration numbers. | ☐ |
| 6 | **Early departure:** check out a guest before the departure date. | The page asks for **The guest is leaving before the departure date. Reason**, and refuses without it. | ☐ |
| 7 | **Card hold:** for a guest checked in with a card hold, use **Capture the card hold**. | The hold is captured for the amount and the rest is released. | ☐ |
| 8 | **City ledger:** choose **To the city ledger** as `t.front`. | Refused without the city-ledger permission, and also refused when the window has no company payee. | ☐ |

### FD-10 No-shows

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | Open **No-shows**. | Yesterday's guaranteed booking that did not arrive is listed, either pending the cut-off or already marked. | ☐ |
| 2 | If it is still pending, wait for the no-show job or run the night audit (manager test M-01). | The booking is marked *No-show*. A guaranteed booking is charged its no-show penalty **once**, and its room nights go back on sale. | ☐ |
| 3 | Click **Undo** on the row and enter a reason. | The status returns. The penalty is reversed by a new entry, not deleted. Undo is possible only until the departure date. | ☐ |
| 4 | Mark a **non-guaranteed** booking as no-show from the reservation (**No-show**, with a reason). | No penalty is posted. | ☐ |

### FD-11 Concierge

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | Open **Concierge** › **Vendors** › new vendor (for example "City Taxi", type Transport, with a folio transaction code). | Saved through the dialog. | ☐ |
| 2 | **New request**: choose an in-house reservation through the reservation lookup, the vendor, tomorrow 09:00, 2 persons, price MYR 80, **Post to folio** ticked. | Listed as *Requested*. | ☐ |
| 3 | **Confirm**, then **Complete**. | Status changes. On completion MYR 80 posts to the guest's room folio once. | ☐ |
| 4 | **Cancel** the completed request with a reason. | The folio charge is voided by a reversing entry. | ☐ |

### FD-12 Shift and handover

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | Open **My shift** › **Open** with a float (for example MYR 500). | The shift is open, showing expected cash = float. | ☐ |
| 2 | Take a cash payment on a folio (FD-08). | Expected cash goes up by that amount. | ☐ |
| 3 | **Close** with a counted amount that differs from the expected amount. | A reason is required. Above the variance limit, a supervisor must sign off. | ☐ |
| 4 | Add a handover note for a named colleague. Sign in as that colleague and **Acknowledge** it. | Only the named colleague can acknowledge it. | ☐ |

### FD-13 Front desk permission checks

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | As `t.hk` (Housekeeping), look at the sidebar. | No Front desk, Reservations or Billing sections. | ☐ |
| 2 | As `t.hk`, type `https://localhost:7101/FrontDesk/Lists/Arrivals` in the address bar. | The **Access denied** page. The API refused the call (403); it is not just hidden. | ☐ |
| 3 | As `t.front`, open Swagger, authorize with your token, and call `POST /api/v1/folio-entries/{id}/void`. | 403: the API enforces the permission even without the Web. | ☐ |

---

## Part 2: Admin side

Sign in as **`admin`**.

### A1 Property settings

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | **Property** › **Property settings**. | Sections: General, Address and contact, Tax registration, and "Time zone, currency and cut-offs". | ☐ |
| 2 | Change **Check-in time** and **Night audit cut-off time**, then **Save settings**. | A flash message confirms, and the values persist after a reload. | ☐ |
| 3 | Try to change the **currency**. | Locked: "room types already have rates in this currency". | ☐ |
| 4 | Enter an invalid **Time zone** (for example `Mars/Base`) and save. | Validation error on the field, shown inline. | ☐ |
| 5 | Enter an SST registration number and save. Issue an invoice (FD-09). | The number appears on the invoice PDF. | ☐ |
| 6 | Click **Discard changes** after editing a field. | The form reloads with the saved values. | ☐ |

### A2 Room types

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | **Room types** › new: code `FAM`, name "Family Room", max adults 3, max children 2, max occupancy 4, base occupancy 2, base rate 400, minimum rate 300, amenities WIFI and TV. | Saved through the dialog, and listed. The code is stored upper case. | ☐ |
| 2 | Edit FAM and set minimum rate 450 (above the base rate). | Error: the minimum rate cannot exceed the base rate. | ☐ |
| 3 | Set max occupancy below base occupancy. | Validation error on the form. | ☐ |
| 4 | Try to deactivate **STD**, which has active rooms. | Refused: a room type with active rooms cannot be deactivated. | ☐ |
| 5 | Deactivate **FAM** (no rooms), then filter **Status: Inactive**. | FAM shows as inactive. It is not deleted. | ☐ |

### A3 Rooms

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | **Rooms**. | Grid grouped **by floor**, with a status chip per room. | ☐ |
| 2 | Filter by **Floor** 2 and **Room type** DLX. | Only 201–205. The list reloads without a full page reload. | ☐ |
| 3 | New room: number `401`, floor 4, type STE, attribute High floor. | Created. | ☐ |
| 4 | New room `401` again. | Error: the room number must be unique in the property. | ☐ |
| 5 | **Bulk create**: floors 5–5, numbers 1–5, type STD, default pattern. Click **Preview**. | The preview lists 501–505 and creates nothing yet. | ☐ |
| 6 | Confirm the bulk create. | All 5 rooms are created. Repeating the same range creates **none** (all or nothing) and reports the duplicates. | ☐ |
| 7 | On room 105, **Take out of order / out of service**: **Out of order (not sellable)**, dates today to tomorrow. Save without a reason. | Error: a reason is required. | ☐ |
| 8 | Add the reason "AC leaking" and **Save status**. | The grid shows room 105 *Out of order*. Reservations › Availability shows one STD room fewer for those nights. | ☐ |
| 9 | Use the room's history in the same dialog to release it. | Released. The history keeps the period, marked "(withdrawn)" if it had not started yet. | ☐ |
| 10 | Set room 106 to **Out of service (sellable, flagged)**. | Still sellable, with a warning flag in room suggestions. | ☐ |
| 11 | As `t.front`, open **Rooms**. | Read-only: no new, edit or status buttons. | ☐ |

### A4 Amenities and room attributes

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | **Amenities** › new `COFFEE` "Coffee machine". | Saved and listed. | ☐ |
| 2 | Add COFFEE to DLX (A2 dialog). | Shown on the room type. | ☐ |
| 3 | **Room attributes** › new `QUIET` "Quiet side". Add it to room 107. | Room 107 shows the attribute. A guest preference "Quiet side" ranks room 107 higher in the FD-03 suggestions. | ☐ |
| 4 | Deactivate COFFEE. | Inactive, not deleted. | ☐ |

### A5 Properties (multi-property)

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | **Administration** › **Properties** › new property `SEC` "Second Hotel", time zone Asia/Kuala_Lumpur, MYR. | Created. Only users with *all properties* access can create properties. | ☐ |
| 2 | Use **Switch and open settings** on SEC. | The header now shows SEC, and its lists are empty: no rooms, guests or reservations from MAIN. | ☐ |
| 3 | Switch back to MAIN. | MAIN's data is back. | ☐ |
| 4 | As `t.front`, who has MAIN only, look for the property switcher. | Only MAIN is offered. | ☐ |

### A6 Users and roles

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | **Users** › new: user name `t.front`, display name, email, password of 11 characters, role FrontOffice, property MAIN. | Error on the password field: at least 12 characters. | ☐ |
| 2 | Use a 12+ character password and save. | Created through the dialog. | ☐ |
| 3 | Create a second user with the same user name. | Error: the user name is taken. | ☐ |
| 4 | Sign in as `t.front` in a private window. | Only the FrontOffice menu: Front desk, Reservations, Guests, and read-only Rooms. | ☐ |
| 5 | As admin, add the role **Manager** to `t.front` and save. In the private window, click any page. | The session picks up the change: either new menus appear or the user is asked to sign in again, because a security-stamp change re-issues tokens. | ☐ |
| 6 | Deactivate `t.front`. Click any page in the private window. | The user is signed out, and the old tokens stop working. | ☐ |
| 7 | In a private window, enter a wrong password 5 times for `t.manager`. | The account locks; the next attempt with the correct password is refused until the lockout ends. | ☐ |
| 8 | Reactivate `t.front` and filter Users by **Status: Inactive**. | Filters work. Users are deactivated, never deleted. | ☐ |
| 9 | As `t.manager`, look for **Users**. | Not shown: only Admin manages users. | ☐ |

### A7 Interfaces (admin)

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | **Administration** › **Interfaces**. | Summary tiles, configured interfaces, API keys, and tabs for Outgoing, Incoming, Call log, Alerts and Channel mapping. | ☐ |
| 2 | **New API key**, kind POS. | The key and secret are shown **once**, with a copy button. Reloading the page does not show them again. | ☐ |
| 3 | Turn **Require signatures** on for the key. Call `POST /api/v1/interfaces/pos/guests/lookup` from Swagger with only `X-Api-Key`. | 401: the signature is missing. | ☐ |
| 4 | **Channel mapping**: map STD and DLX with a rate code, and save. Click **Full sync**. | Outgoing shows one ARI message per mapped room type. | ☐ |
| 5 | **Outgoing**: open a failed or dead-letter message (if any) and **Retry** with a reason. | It is sent at once, or fails again with the vendor's answer in the call log. | ☐ |
| 6 | **Call log**: open an entry. | Request and response bodies with secrets, card numbers and contact details redacted. | ☐ |

### A8 Audit trail spot checks

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | Open the reservation you checked in (FD-04) › **Status history**. | Each status change shows time and user (`t.front`). | ☐ |
| 2 | Open a folio from FD-08. | The void line references the original entry and shows the reason, user and time. | ☐ |
| 3 | In Swagger, try `DELETE` on any folio entry, invoice or deposit. | No such endpoint exists. | ☐ |
| 4 | *(Database, optional, needs psql.)* Run `UPDATE folio_entries SET description = 'x';` | Error: "Table folio_entries is insert-only". | ☐ |
| 5 | **Administration** › **Audit log**. Filter **Entity** Reservation and paste the reservation id from step 1 into **Search**. | Every change to that reservation, newest first, with user, time and IP address. **Details** shows the before and after values. | ☐ |
| 6 | As admin, open the **Users, roles and properties** tab. | Changes that belong to no property (users, roles, properties). As `t.accounts`, the tab is not offered. | ☐ |

---

## Part 3: Manager checks that touch the front desk

Sign in as **`t.manager`** (or `t.accounts` for the audit).

### M-01 Night audit closes the day

| # | Step | Expected | Result |
|---|---|---|---|
| 1 | **Reports** › **Night audit**. | Status of today's business date with any warnings: arrivals not checked in, in-house balances, open shifts. | ☐ |
| 2 | Start the audit. If there are warnings, give a reason to continue. | Seven steps run in order and finish as *Completed*. The business date in the header moves forward one day. | ☐ |
| 3 | Open an in-house folio. | Tonight's room charge plus service charge, SST and tourism tax are posted once, dated the closed business date. | ☐ |
| 4 | Run the audit again for the same day (API `POST /api/v1/night-audit/runs`). | Nothing new is posted. | ☐ |
| 5 | **Reports** › **Dashboard**. | Occupancy, ADR and RevPAR for the closed day. | ☐ |
| 6 | **Reports centre** › Arrivals › export **CSV** and **PDF**. | Both files download. In the CSV, a guest name that starts with `=` is shown as text, not run as a formula. | ☐ |

---

## Reporting a problem

For each failure, note:
- the test id and step;
- the user and role;
- the business date;
- what you saw;
- the **trace id** from the error message or toast (`traceId` / `correlationId`).

The correlation id finds the matching lines in both the API and Web logs.
