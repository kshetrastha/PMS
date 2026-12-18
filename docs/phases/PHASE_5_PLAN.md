# Phase 5 plan: billing and folios (doc 4(a)–(g), 8(g), 10)

Status: **approved 2026-12-17 (all defaults in section 7).** Being built.

**Out of scope here:**

| Item | Phase |
|---|---|
| Check-in and check-out endpoints. Check-in will call this phase's "open folio and apply deposits"; check-out will require closed windows | 6 |
| Late check-out fees, room moves, split-rate stays | 7 |
| Night audit and the stored business date. Night audit will call `PostRoomCharges(businessDate)` | 8 |
| API-key access for POS and other systems, the real payment gateway, the accounting export, city-ledger receivables, webhooks | 9 |
| Malaysian e-invoicing (LHDN MyInvois) submission | Open question 1 |

## 1. What gets built

### Transaction codes (brief item 1)

`TransactionCode` (per property, soft-deletable, audited):
- `code` (e.g. `1000`), `name`, `category`, `side` (Debit or Credit), `revenueAccountCode` (GL mapping, for the Phase 9 export).
- `taxCategory`: which Phase 2 tax categories apply (Room, F&B, Minibar, Other), or none for non-taxable codes.
- `priceIncludesTax`, for codes whose prices are entered gross, such as POS totals.
- `systemKey`, for the codes the system posts by itself (room charge, package lines, taxes, deposit applied, transfer). System codes can be renamed and remapped but not deactivated.
- `manualPosting`: whether staff may post it by hand.

**Applicable taxes** are not a second list on the code. They are the Phase 2 `TaxDefinition`s whose `AppliesTo` includes the code's tax category and that are in force on the business date. The code screen shows them. This keeps one source of truth for tax rates (Phase 2).

**Categories:** Room, FoodAndBeverage, Minibar, Merchandise, Misc, Tax, ServiceCharge, Deposit, Payment, Refund, Adjustment (as the brief lists). For tax purposes Merchandise and Misc count as Phase 2's "Other".

### Folios and windows (item 2)

- **Folio:** one per reservation room, or one group master folio per group with master billing. It has a folio number (`<PROP>-F000123`), a status (Open or Closed) and a currency.
- **FolioWindow:** windows 1 to 8 of a folio (doc 4(e)). Each window has:
  - a payee: the guest, or a company or travel agent profile;
  - a status: Open or Closed.

  Window 1 always exists.
- **Balance** is never stored. It is always `Σ debit − Σ credit` over the window's entries, computed in SQL. Folio balance = Σ of its windows.
- **When a folio opens:**
  - automatically at the first posting, deposit transfer or routed charge;
  - by an explicit "Open folio" (for Confirmed or CheckedIn reservations);
  - when a penalty is posted on cancel or no-show (default 9).
- **Closing a window** needs a zero balance. A folio is closed when all its windows are. Reopening needs `folio.adjust` and a reason.

### Ledger entries (item 3)

`FolioEntry` is **insert-only** (`IImmutableFinancialEntity`, `MakeInsertOnly`):

| Column | Notes |
|---|---|
| `id`, `property_id`, `folio_id`, `window_id` | |
| `transaction_code_id` plus a copy of the code and name | The copy keeps the ledger readable if a code is renamed later |
| `debit`, `credit` | `numeric(18,2)`. Exactly one is non-zero. The column follows the code's side |
| `quantity`, `unit_price` | For postings by quantity (2 × minibar 8.00) |
| `business_date`, `service_date` | Service date is the night for room charges |
| `posted_at_utc`, `posted_by`, `actor_type` | |
| `reference`, `source_system` | e.g. a POS check number and `POS-OUTLET1` |
| `parent_entry_id` | Tax and service-charge lines point to their base charge |
| `void_of_entry_id`, `adjustment_of_entry_id`, `transfer_of_entry_id`, `refund_of_entry_id` | Correction links |
| `transfer_id` | Pairs the two sides of a transfer |
| `reason` | Required on voids, adjustments, transfers and refunds |
| `posting_key` | Idempotency key, unique per property where not null (see "Nightly posting" and "POS") |
| Payment columns | Method, gateway reference, authorisation code, card brand and last 4 digits. **Never a card number**; the gateway takes a token |

No entity method changes an entry once created. The interceptor refuses Modified or Deleted, and the database refuses UPDATE, DELETE and TRUNCATE (trigger, plus revoked privileges for `pms_app`).

### Voids, adjustments, transfers and refunds (items 4, 9, 11)

See section 3.

### Nightly room charges (item 5)

`IRoomChargePoster.PostRoomChargesAsync(propertyId, businessDate)`. Night audit (Phase 8) will call it.

For every reservation room that is **CheckedIn** and has a stay night on the business date, it posts:
1. **The room charge** on the Room code, from the night's **stored price** (Phase 4 snapshot; a manual night price counts too).
2. **One line per package component** on that component's transaction code (default: by category, section 2).
3. **The tax and service-charge child lines** for the room charge and for each taxable component.

**Tax-inclusive plans:** the room line carries the net room revenue. The lines then add up to exactly the night's price plus any taxes added on top, which is the same split as Phase 2's `RateCalculator.Allocate`.

**Idempotent:**
- Every line gets a `posting_key` such as `night:{roomId}:{date}:ROOM` or `night:{roomId}:{date}:PKG:2`. A unique index in the database protects these keys.
- A second run, or two runs at once, posts nothing extra.
- A voided night is not posted again automatically. Staff post or adjust it by hand.

Routing rules (item 9) choose the target window as the lines are posted.

**Manual run:** an endpoint and a screen allow running it for the current business date or an earlier one, never a future one. It needs the new `billing.roomcharges` permission.

### Taxes and service charge (item 6)

- **Child lines** are computed when the charge is posted, from the `TaxDefinition`s in force on the service date (the night for room charges, otherwise the business date). They use the same calculation order, compounding and exemptions as Phase 2.
- **Rounding:** each child line is rounded to 2 decimals, half away from zero, per entry, as in Phase 2. An invoice's tax breakdown is the sum of the child lines, never recalculated from totals.
- **Price snapshot vs taxes:** the price comes from the booking snapshot, but **taxes are recalculated at posting** with the rules in force on the night. If SST changes between booking and stay, the new rate applies, as the law requires. On tax-inclusive plans the night's total stays the same and only the split changes. On tax-exclusive plans the guest pays the new tax.
- **Exemptions** (Tourism Tax for Malaysians) use the nationality of the room's primary guest, or the booker's if no primary guest is recorded. If the nationality is still unknown, the tax is charged, as Phase 2 does.

### Deposits (item 7)

**`AdvanceDepositEntry`** is the advance deposit ledger: an **insert-only** table per reservation that exists before any folio does. Its kinds are:
- **Received:** cash, card, bank transfer or OTA virtual card. Cards go through the gateway.
- **Refunded:** linked to the receipt it refunds; needs `folio.refund`.
- **Void:** same business date only.
- **AppliedToFolio:** see below.

**Deposit held** = Σ of these entries, shown on the reservation.

**Applying deposits:** when the folio opens at check-in (Phase 6), or on cancellation with a penalty, the held amount moves to the folio:
- an `AppliedToFolio` row (negative) in the deposit ledger;
- a credit entry on the DEP code in window 1, linked back to the deposit entry.

Both are written in one transaction.

**The reservation page** gets a Deposits panel: required amount and due date (from the Phase 4 snapshot), the deposit ledger, "Take deposit", "Refund" and "Void".

### Ancillary postings (item 8)

**Manual posting** (screen and API): code, quantity, unit price, reference and optional window. Taxes follow the code's tax category; if the code is `priceIncludesTax`, the taxes are backed out of the entered price.

**POS endpoint:** `POST /api/v1/billing/postings`.
- It finds the folio by folio id, or by room number among in-house rooms.
- It needs `sourceSystem` and an idempotency key. The key becomes `posting_key = ext:{sourceSystem}:{key}`, so a resend is answered with the original entry instead of a duplicate.
- **Phase 5:** it works with a user token and `folio.post`. Phase 9 adds API-key clients.

### Split folios and routing (item 9)

A **RoutingRule** (mutable, audited, soft-deletable) belongs to a reservation (all rooms or one room) or to a group. It has:
- **what it matches:** transaction categories and/or specific codes;
- **an optional date range;**
- **a target window:** a window of the same folio, or another folio's window, such as the group master folio.

**How it applies:**
- Rules apply **when a charge is posted**. The charge lands directly in the target window, with `routed_from_folio_id` recorded.
- Child tax lines follow their parent.
- Payments, deposits and refunds are never routed.
- Rules do not move entries that were posted earlier. Staff transfer those instead.

**Default rules:**
- A reservation guaranteed by a company: Room + Tax + ServiceCharge go to window 1 with the company as payee; everything else goes to window 2 with the guest as payee. This is the brief's example.
- A group with master billing: Room + Tax + ServiceCharge go to the group master folio.

Staff can change both on the folio screen (`folio.split`).

### Payments (item 10)

- **Methods:** Cash, Card, BankTransfer, CityLedger, OtaVirtualCard. Each method maps to its own credit code.
- **Card and virtual card:** these go through `IPaymentGateway` (authorise, capture, refund, void). `FakePaymentGateway` approves any test token except ones that start with `decline`. It returns a reference and the last 4 digits. Phase 9 plugs in a real gateway.
- **City ledger** needs a window whose payee is a company or agent. The receivable itself is followed up in Phase 9 (accounting).
- **Overpayment** is allowed and shows as a credit balance that can be refunded.

### Refunds (item 11)

See section 3.

### Invoices (item 12)

See section 4.

### Screens (item 13)

The Billing area replaces its placeholder:
- **Folios:**
  - search by confirmation number, room, guest or company;
  - filter open/closed and with a balance;
  - shows the balance.
- **Folio screen:**
  - **Header:** reservation, stay, guest, company and total balance.
  - **Windows as tabs,** each with its payee and balance.
  - **The ledger:** date, code, description, reference, debit, credit and a **running balance**. Child tax lines are indented under their charge. Voided entries are struck through, with their void row shown.
  - **Actions** (shown by permission): post charge, payment, void, adjust, transfer, refund, routing rules, add window, close window, issue invoice, print folio (a PDF without an invoice number, marked "not a tax invoice").
- **Invoices:**
  - **List:** filters number, date, payee, type.
  - **Invoice view:** PDF download and credit note.
- **Setup:**
  - transaction codes, with their applicable taxes shown;
  - the room charge run (manual, shows what was posted).
- **Reservation detail:**
  - a Deposits panel;
  - a "Folio" button once a folio exists.

## 2. Transaction code chart (seeded per property)

| Code | Name | Category | Side | Tax category | System key | Revenue / GL |
|---|---|---|---|---|---|---|
| 1000 | Room charge | Room | Debit | Room | RoomCharge | 4000-ROOM |
| 1010 | No-show charge | Room | Debit | Room | NoShowPenalty | 4010-NOSHOW |
| 1020 | Cancellation fee | Room | Debit | none | CancellationPenalty | 4020-CXL |
| 2000 | Food and beverage | FoodAndBeverage | Debit | F&B | | 4100-FB |
| 2010 | Package food and beverage | FoodAndBeverage | Debit | F&B | PackageFoodAndBeverage | 4110-FBPKG |
| 3000 | Minibar | Minibar | Debit | Minibar | | 4200-MB |
| 3010 | Package minibar | Minibar | Debit | Minibar | PackageMinibar | 4210-MBPKG |
| 4000 | Merchandise | Merchandise | Debit | Other | | 4300-MERCH |
| 5000 | Miscellaneous | Misc | Debit | Other | | 4400-MISC |
| 5010 | Laundry | Misc | Debit | Other | | 4410-LAUNDRY |
| 5020 | Package other | Misc | Debit | Other | PackageOther | 4420-PKGOTH |
| 5090 | Paid out | Misc | Debit | none | | 1190-PAIDOUT |
| 7000 | Service charge | ServiceCharge | Debit | none | Tax:SERVICE_CHARGE | 2100-SVC |
| 7010 | Sales and service tax | Tax | Debit | none | Tax:SST | 2200-SST |
| 7020 | Tourism tax | Tax | Debit | none | Tax:TOURISM_TAX | 2300-TTX |
| 6000 | Allowance | Adjustment | Credit | none | | 4900-ALLOW |
| 6090 | Balance transfer | Adjustment | either | none | BalanceTransfer | 1200-GUESTLEDGER |
| 8000 | Deposit applied | Deposit | Credit | none | DepositApplied | 2400-DEPOSITS |
| 9000 | Cash | Payment | Credit | none | Payment:Cash | 1000-CASH |
| 9010 | Card | Payment | Credit | none | Payment:Card | 1010-CARD |
| 9020 | Bank transfer | Payment | Credit | none | Payment:BankTransfer | 1020-BANK |
| 9030 | City ledger | Payment | Credit | none | Payment:CityLedger | 1100-AR |
| 9040 | OTA virtual card | Payment | Credit | none | Payment:OtaVirtualCard | 1030-VCC |
| 9100–9140 | Refund: cash, card, bank, virtual card | Refund | Debit | none | Refund:<method> | as the payment |

**Mapping rules:**
- **Taxes and service charge** map to a code by the `TaxDefinition` code (`Tax:SST`). If a property adds a new tax definition, its code is created on first use as `7xxx`, with the tax's revenue account. Service charge is a Phase 2 tax definition; its code gets category ServiceCharge.
- **Package components** use their category's package code by default. Phase 5 adds an optional transaction code per component on the rate plan's package form.
- **The cancellation fee** has no tax by default; whether SST applies to cancellation fees is open question 2.

## 3. Voids, adjustments, transfers and refunds

All four are new rows that point at the original. Nothing is ever edited. Each also writes an audit row: Void, Adjust, or Create with the reason.

**Void** (`folio.void`, reason required):
- **The row:** same code and window, the **same amounts with opposite sign in the same column**. A debit of 100.00 is voided by a debit of −100.00. This keeps revenue by code correct with a plain sum.
- **When:** only on the **same business date** as the original; otherwise use an adjustment.
- **Children:** voiding a charge voids its child tax lines in the same transaction. A child line cannot be voided alone.
- **Refused for:**
  - a void;
  - an entry that is already voided (unique index on `void_of_entry_id`);
  - an entry on an issued invoice (use a credit note);
  - one side of a transfer;
  - a card payment whose gateway void fails.

**Adjustment** (`folio.adjust`, reason required):
- **Linked to an entry:**
  - The row is on the **same code** with a signed amount in the same column (−50.00 to reduce a room charge).
  - The child tax lines are recalculated for the adjusted amount with the original entry's tax rules and date.
  - The total adjusted can never take the entry plus earlier adjustments below zero.
  - Allowed on any later business date.
- **Unlinked:** a credit on the Allowance code (goodwill), not taxed.

**Transfer between windows or folios** (`folio.split`, reason required):
- **Entry transfer** moves a charge with its child lines. Each moved line gets two rows sharing one `transfer_id`:
  - in the source window, the same code with opposite sign (it cancels the line there);
  - in the target window, the same code with the original sign.

  The target's invoice therefore keeps the room, tax and service-charge breakdown.
- **Balance transfer** moves an amount: a credit on 6090 in the source and a debit on 6090 in the target, sharing one `transfer_id`.
- **Refused for:** closed windows, invoiced entries, and different currencies.

**Refund** (`folio.refund`, reason required):
- **The row:** a debit on the refund code of the original method, with `refund_of_entry_id` pointing at the payment.
- **Limit:** the refundable amount is payment − voids − earlier refunds; the refund cannot exceed it.
- **Cards** are refunded through the gateway against the original transaction.
- **Deposits** are refunded in the deposit ledger the same way.

**Concurrency:** every write to a window first locks that window's row (`SELECT … FOR UPDATE` on `folio_windows`). Entries can't be locked themselves: `FOR UPDATE` needs UPDATE rights, which `pms_app` no longer has on `folio_entries`. So two refunds, two voids, or a posting racing a close cannot both pass their checks.

**Balance invariant:** `balance = Σ debit − Σ credit` holds by construction, because no stored balance exists. Tests check it after every scenario.

## 4. Invoices and numbering

**Issuing:**
- An invoice (`invoices.issue`) covers one window: all of its charges, taxes and allowances not yet on an invoice. A window with nothing new to invoice is refused.
- Payments, deposits and refunds are listed on it as settlement, with the balance due.
- A non-zero balance is allowed (city ledger, or an invoice before payment).

**Stored, insert-only tables:**
- `invoices`: number, type (Invoice or CreditNote), issue date (business date), issued at, issued by, payee snapshot, property snapshot and totals.
- `invoice_lines`: one per entry, with the entry id, code, description, quantity, amount and date.
- `invoice_tax_lines`: totals per tax code.

**What the snapshots hold:**
- **Property snapshot:** legal name, address, company and SST registration numbers.
- **Payee snapshot:** name, address, registration and SST numbers, and the company or guest id.
- **Why snapshots:** an issued invoice never changes, even if the company profile or property details change later.

**Invoiced entries:**
- "Invoiced" means a row exists in `invoice_lines`; the entry itself is not touched.
- An invoiced entry cannot be voided or transferred.

**Credit note** (`invoices.issue` plus the new `invoices.credit`, reason required):
- It references the original invoice and is a full reversal with its own number and negative lines.
- It frees the entries so they can be adjusted, transferred and invoiced again.
- An invoice can be credited only once.

**Numbering:**
- **Format:** `<PROPERTYCODE>-INV-<YYYY>-<NNNNNN>` for invoices and `<PROPERTYCODE>-CN-<YYYY>-<NNNNNN>` for credit notes. One sequence per property, document type and year; the year is the business date's year.
- **Gap-free:**
  - The number is taken **inside the issuing transaction**: `INSERT … ON CONFLICT DO NOTHING`, then `UPDATE invoice_sequences SET next_number = next_number + 1 … RETURNING`, on a row locked until commit. If issuing fails, the rollback returns the number.
  - Invoices are never deleted, and there are no draft numbers: a preview is computed, not saved.
  - Unlike the Phase 4 confirmation counter, this is not done before the transaction.
- **Concurrency:** parallel issues for the same property queue on the sequence row for a few milliseconds.

**PDF:**
- Rendered from the stored invoice with **PDFsharp/MigraDoc 6 (MIT)**. QuestPDF is not allowed (its Community licence is not MIT/Apache/BSD).
- It is rendered on request, not stored. The data is immutable, so the output is the same each time; the template version is stored on the invoice.
- A font with an open licence is embedded so the PDF looks the same on Linux.

## 5. Tables

| Table | Kind |
|---|---|
| `transaction_codes` | Mutable, soft delete, audited |
| `folios`, `folio_windows` | Mutable (status, payee), audited |
| `routing_rules` | Mutable, soft delete, audited |
| `folio_entries` | **Insert-only** |
| `advance_deposit_entries` | **Insert-only** |
| `invoices`, `invoice_lines`, `invoice_tax_lines` | **Insert-only** |
| `invoice_sequences` | Technical counter, not audited (like `confirmation_counters`) |
| `package_components.transaction_code_id` | New nullable column |

The new money rows are inserted through EF, so the audit interceptor writes their Create/Void/Adjust rows in the same transaction (global rule 2).

## 6. API (all need `X-Property-Id`)

| Endpoint | Permission |
|---|---|
| `GET/POST /api/v1/transaction-codes`, `PUT /{id}`, `POST /{id}/deactivate` | folio.read / **billing.setup** |
| `GET /api/v1/folios` (search, status, balance); `GET /{id}` (windows with balances); `GET /{id}/windows/{n}/entries` (with running balance) | folio.read |
| `POST /api/v1/reservations/{id}/folios` (open), `POST /api/v1/groups/{id}/master-folio` | folio.post |
| `POST /api/v1/folios/{id}/windows`, `PUT …/windows/{n}` (payee), `POST …/windows/{n}/close`, `POST /{id}/reopen` | folio.split / folio.post / folio.adjust |
| `POST /api/v1/folios/{id}/charges` | folio.post |
| `POST /api/v1/billing/postings` (POS, idempotent) | folio.post |
| `POST /api/v1/folios/{id}/payments` | payments.post |
| `POST /api/v1/folio-entries/{id}/void` | folio.void |
| `POST /api/v1/folio-entries/{id}/adjust`, `POST /api/v1/folios/{id}/allowances` | folio.adjust |
| `POST /api/v1/folio-entries/{id}/transfer`, `POST /api/v1/folios/{id}/balance-transfer` | folio.split |
| `POST /api/v1/folio-entries/{id}/refund` | folio.refund |
| `GET/POST/PUT /api/v1/folios/{id}/routing-rules`, `POST …/{ruleId}/deactivate` | folio.read / folio.split |
| `GET /api/v1/reservations/{id}/deposits`; `POST` (take); `POST /api/v1/deposits/{id}/refund`, `/void` | folio.read / payments.post / folio.refund / folio.void |
| `POST /api/v1/billing/room-charges` (business date; result: posted and skipped) | **billing.roomcharges** |
| `GET /api/v1/invoices`, `GET /{id}`, `GET /{id}/pdf`; `POST /api/v1/folios/{id}/windows/{n}/invoice/preview` | folio.read |
| `POST /api/v1/folios/{id}/windows/{n}/invoice` | invoices.issue |
| `POST /api/v1/invoices/{id}/credit-note` | **invoices.credit** |
| `GET /api/v1/folios/{id}/windows/{n}/print` (folio PDF, not an invoice) | folio.read |

- **No endpoint updates or deletes an entry, deposit or invoice.** An architecture test checks that the billing controllers have no PUT, PATCH or DELETE on them.
- **New permissions:**
  - `billing.setup` (Admin, Manager);
  - `billing.roomcharges` (Admin, Manager; night audit will run as System);
  - `invoices.credit` (Admin, Manager).
- **Existing permissions keep their roles:** Front Office has read, post and payments; Manager and Admin have all.
- **Error codes:**
  - `not_same_business_date`, `already_voided`, `invoiced_entry`, `window_closed`, `balance_not_zero` (all 422);
  - `refund_exceeds_payment` (422), `payment_declined` (402).

## 7. Defaults to approve

1. **Signed same-column voids.** A void is the same amounts with opposite sign in the original's column (debit −100), so revenue by code is a plain sum. The alternative is swapping columns (a credit of 100), which is more traditional but makes revenue reports subtract credits per code.
2. **Taxes are recalculated at posting** from the definitions in force on the night. The price stays the booking snapshot.
3. **Tax-inclusive nights are posted as net room revenue** plus tax lines, so the ledger sums to the night's price.
4. **Applicable taxes follow the code's tax category** (Phase 2 `AppliesTo`), with no separate tax list per code.
5. **Routing applies at posting time only.** Earlier entries are moved by transfer.
6. **Default routing:** company-guaranteed bookings send Room + Tax + ServiceCharge to window 1 (company); a master-billed group sends them to the master folio.
7. **Entry transfers mirror the line** (same code, opposite sign at the source, same sign at the target), keeping the breakdown on the target invoice. Balance transfers use code 6090.
8. **Invoices** need no zero balance. Numbers are per property, type and year, gap-free, taken inside the issuing transaction. Credit notes have their own sequence.
9. **Penalties are posted automatically.** Cancelling or no-showing a booking with a penalty opens its folio, posts the cancellation fee (1020) or no-show charge (1010), and applies the held deposits. Staff refund any surplus by hand.
10. **The PDF library is PDFsharp/MigraDoc 6 (MIT).** PDFs are rendered on request from the stored invoice.
11. **Card data:** the UI and API never take card numbers; only a gateway token, the brand and the last 4 digits are stored. The fake gateway declines tokens starting with `decline`.
12. **Up to 8 windows per folio.**
13. **The POS endpoint** uses a user token in Phase 5 and an API key in Phase 9. Its idempotency key is required.
14. **Demo data:**
    - **Check-in:** two demo reservations arriving today are put into CheckedIn directly in the seed, since check-in is Phase 6. Their rooms are assigned in the seed.
    - **Postings:** last night's room charges for those two stays, an F&B and a minibar posting, a card payment and a deposit.
    - **Invoices:** one issued invoice.

## 8. Tests (STEP 3)

**Unit tests:**
- entry invariants (one non-zero side, sign rules);
- void and adjustment builders (exact reversal, children included);
- the refundable-amount rule;
- tax child lines (inclusive and exclusive, compounding, exemption, rounding half away from zero);
- routing rule matching;
- invoice number formatting;
- the transfer pairs.

**Integration tests (PostgreSQL):**
- **No UPDATE/DELETE path:**
  - the interceptor throws on a modified or deleted entry, deposit or invoice;
  - raw `UPDATE`, `DELETE` and `TRUNCATE` on each insert-only table fail through the trigger;
  - `pms_app` has no UPDATE or DELETE privilege when the role exists;
  - the architecture test finds no PUT, PATCH or DELETE on billing controllers and no public setters on the ledger entities.
- **Voids:**
  - a void reverses exactly: the balance returns to its prior value and revenue by code nets to zero;
  - children are voided together;
  - another business date is refused;
  - a second void is refused, including two parallel voids.
- **Nightly posting:**
  - it is idempotent: run twice in a row and twice in parallel; the second run posts nothing;
  - the posted lines equal the stored night price plus taxes added on top.
- **Tax lines:**
  - SST compounding on service charge;
  - Tourism Tax exempt for MY and charged for others;
  - an SST rate change between booking and stay applies the new rate;
  - an ancillary F&B item with a gross price.
- **Split routing:**
  - company-guaranteed bookings put room and taxes in window 1 and minibar in window 2;
  - group master routing;
  - an entry transfer keeps the breakdown, and the balance transfer pair is correct.
- **Invoices:**
  - numbers are gap-free under concurrency: 20 parallel issues give 1 to 20 with no gap;
  - an issue forced to fail after taking its number leaves no gap;
  - the credit note flow.
- **Refunds:** more than the refundable amount is refused, including two parallel refunds.
- **Deposits:** take, refund and apply to the folio.
- **Penalties:** posted on cancel and no-show.
- **Balance check:** after every scenario, `balance = Σ debit − Σ credit`, checked in SQL against the API's balance.
- **Other:** property isolation, permissions on every action, and POS idempotency.

**Web tests:**
- every Billing screen renders;
- post, pay, void, transfer, invoice and credit note work through the modals;
- the invoice PDF downloads.

## 9. Open questions (the defaults above apply until answered)

1. **E-invoicing (LHDN MyInvois):** is submission needed, and when? The invoice data is kept so it can be added later, but nothing is sent.
2. **SST on cancellation and no-show fees:** taxable or not? The default is no tax on the cancellation fee; the no-show charge is taxed like a room night.
3. **Invoice numbering:** reset every year as planned, or one running sequence? Is a separate credit-note sequence acceptable to your auditors?
4. **Folio windows:** is 8 per folio enough?
5. **Deposits on cancellation:** should a deposit above the penalty be refunded automatically, or kept as a credit for a future stay? The default is a manual refund.
