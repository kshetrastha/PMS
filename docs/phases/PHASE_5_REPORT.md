# Phase 5 report: billing and folios (doc 4(a)–(g), 8(g), strict 10)

**Status:** built and tested, 2026-12-17. Approved 2026-12-17.
**Plan:** [PHASE_5_PLAN.md](PHASE_5_PLAN.md). Its 14 defaults were approved as written. Default 10 (PDFsharp/MigraDoc) could not be kept: see "Deviations".
**Build:** `dotnet build Pms.slnx` gives 0 warnings and 0 errors.
**Tests:** 315 of 315 pass: 169 unit and 146 integration. Phase 4 ended at 284.
- 13 new unit tests (`BillingRulesTests`).
- 15 new billing API tests against PostgreSQL (`BillingApiTests`).
- 3 new Web tests, Web → API → PostgreSQL (`WebBillingTests`).

## Brief checklist

| Brief item | Status | Where |
|---|---|---|
| Transaction codes: code, name, category, side, tax category, revenue account, manual or system | Done | `TransactionCode`, seeded chart per property (`EnsureChartAsync`), API `api/v1/transaction-codes`, Billing › Transaction codes |
| Folios with windows (up to 8), payee per window, open/close/reopen | Done | `Folio`, `FolioWindow`. A window closes only at a zero balance; reopening needs a reason |
| Immutable ledger of `FolioEntry` | Done | `IImmutableFinancialEntity`, `MakeInsertOnly` on `folio_entries`, `advance_deposit_entries`, `invoices`, `invoice_lines`, `invoice_tax_lines` |
| Void and adjustment | Done | New rows that reference the original. Voids only on the posting business date, once; adjustments with a reason, tax lines scaled |
| Nightly room charges, idempotent | Done | `RoomCharges.cs`, unique `(property_id, posting_key)`. Billing › Room charges runs it by hand; the night audit (Phase 8) will call the same command |
| Taxes and service charge | Done | Child tax lines from the Phase 2 definitions: order, compounding, inclusive prices, effective dates, nationality exemption, half away from zero |
| Deposits | Done | Held against the reservation (`advance_deposit_entries`), refunded or voided there, applied to the folio. Panel on the reservation page |
| Ancillary postings and POS endpoint | Done | Manual charges (modal) and `POST api/v1/billing/postings`, idempotent by source system and key; finds the folio by id or in-house room |
| Split folios, routing, transfers | Done | Routing rules by category or code, dates and target window/folio. Default routing for company-guaranteed bookings and master-billed groups. Entry transfers and balance transfers |
| Payments through `IPaymentGateway` (fake), refunds | Done | `FakePaymentGateway`. Only a token, the brand and the last 4 digits are stored. Refunds are capped at the refundable amount |
| Gap-free invoices with PDF, credit notes | Done | `IDocumentNumbers` takes the number inside the issuing transaction. Separate credit-note sequence. PDF from `SimplePdf` |
| UI: folio screen with window tabs, ledger with running balance, posting modals, deposit capture on the reservation | Done | Billing area: Folios, folio screen, Invoices, Room charges, Transaction codes; deposits panel on the reservation page |

## STEP 3 verification

| Check | Result | Evidence |
|---|---|---|
| No UPDATE/DELETE path for entries | Pass | `Folio_entries_cannot_be_updated_or_deleted_through_EF_or_SQL`: the interceptor throws for EF; raw `UPDATE`, `DELETE` and `TRUNCATE` on all 5 tables fail on the trigger; `pms_app` has no UPDATE or DELETE privilege. `There_is_no_update_or_delete_endpoint_for_entries_deposits_or_invoices` |
| A void reverses exactly | Pass | `Void_reverses_the_charge_and_its_taxes_exactly_once_and_needs_folio_void` (balance back to the prior value, revenue by code nets to zero, tax children voided with the parent, not alone). `Parallel_voids_of_one_entry_post_one_reversal`. Unit: `A_void_mirrors_…`, `Voids_are_allowed_only_on_the_posting_business_date_and_once` |
| Nightly posting is idempotent | Pass | `Room_charges_post_rate_and_taxes_once_however_often_the_run_repeats`: two parallel runs and a third run post one night once (200 + 20 + 17.60 + 10 = 247.60); a future night is refused |
| Taxes are correct | Pass | `Charges_get_tax_and_service_charge_lines_…`: F&B 100.05 gives SC 10.01 and SST 8.80 (compound); minibar SST only; misc untaxed. Unit tests cover inclusive splits, effective dates and the Malaysian tourism-tax exemption |
| Split routing is correct | Pass | `Company_booking_routes_room_to_the_company_and_incidentals_to_the_guest`; the entry transfer posts 6 rows sharing one transfer id |
| Invoice numbers are gap-free under concurrency | Pass | `Invoice_numbers_are_gap_free_under_concurrency_and_a_rollback_leaves_no_gap`: 20 parallel issues number 1 to 20; a rolled-back issue does not use up a number |
| Balance = Σ debit − Σ credit | Pass | Scenario tests compare the API's balance with a straight SQL sum (`LedgerBalanceAsync`) |
| Tests and builds pass | Pass | 315 of 315; 0 warnings |

Also covered: property isolation (404), permissions (FrontOffice gets 403 on void and refund), POS idempotency including parallel calls, the NONREF cancellation penalty with deposit, the immutable issued invoice and its credit note.

**Web tests:**
- every Billing screen and modal renders;
- a charge and a card payment post through the modals; a missing code and a declined card re-render the form (422);
- a deposit is taken on the reservation page and moved to the folio;
- an invoice is issued, its PDF downloads, and a credit note is issued.

**Not covered by tests:**
- an SST rate change between booking and stay;
- group master routing (built, no test of its own);
- two parallel refunds of one payment (the refund takes the folio lock, like voids);
- the no-show penalty (the cancellation penalty is tested; both use the same posting code path);
- the void, adjust and transfer modals are tested only for rendering; their API commands are tested directly.
- The new screens were checked through these HTTP tests, not by hand in a browser.

## Deviations from the plan

1. **No PDF package.** PDFsharp-MigraDoc 6.5.1 is published under AGPL-3.0, not MIT, so global rule 13 rules it out. QuestPDF is also excluded. A small writer of our own, `Infrastructure/Billing/SimplePdf.cs` (PDF 1.4, A4, Helvetica, Latin-1), renders invoices and folio print-outs. It has no images or non-Latin-1 text.
2. **`document_sequences` table** with the key (property, document type, year) holds invoice and credit-note counters; the number is taken by `INSERT … ON CONFLICT DO UPDATE … RETURNING` inside the issuing transaction.
3. **Tax and component lines are children** of the room charge (`parent_entry_id`); the posting key sits on the parent only.
4. **Package components** are posted under their mapped component codes.
5. **Deposits link one way:** an applied deposit row points to the folio entry it created, not the reverse.
6. **`FolioEntry.Sequence`** is an identity column used to order the ledger and compute the running balance.
7. **`POST api/v1/reservations/{id}/deposits/apply`** was added so a held deposit can be moved to the folio by hand before Phase 6 check-in does it.
8. **`Reservation.AssignRoom`** was added as a minimal hook so billing can find in-house rooms. It has no endpoint; Phase 6 adds the assignment rules.
9. **The cancellation penalty is posted gross:** the NONREF test posts 447.68 (the stay total including taxes) under code 1020, with no tax lines. See open question 2.
10. **One `ReasonRequest`:** billing reuses the Reservations contract instead of a duplicate.
11. **The POS endpoint creates the transaction code chart** if the property does not have it yet.
12. **Bug fixed while testing the Web:** filtering the invoice list by type returned 500, because the type column (stored as text) was cast to an integer in the projection.

## Screens

- **Billing › Folios:** list with status and balance filters, sorting and paging.
- **Folio screen:** window tabs with balances; the ledger with debit, credit and running balance, card brand and last 4, reasons and who posted; actions per line (void, adjust, transfer, refund) shown by permission; post charge, payment, allowance, balance transfer, invoice preview and issue, print, close and reopen window; add window and change payee; routing rules.
- **Billing › Invoices:** list with type and date filters, details, PDF, credit note.
- **Billing › Room charges:** run for the business date or a past night, with the result per room.
- **Billing › Transaction codes:** list, create, edit, activate and deactivate (system codes cannot be deactivated).
- **Reservation page:** a "Deposits and folio" panel to take, refund and void deposits, move them to the folio, and open or go to the folio.

The sidebar has a Billing section with the four Billing pages, each shown by permission.

## Limitations

- Check-in and check-out are Phase 6. Until then a folio is opened by hand or by the demo seed, and deposits are applied by hand.
- The payment gateway is a fake; there is no real card processing.
- No e-invoicing submission (open question 1).
- `SimplePdf` supports Latin-1 text only; names in other scripts print as "?".

## Open questions (the defaults apply until answered)

1. **E-invoicing (LHDN MyInvois):** is submission needed, and when? The invoice data is kept so it can be added later.
2. **Tax on cancellation and no-show fees:** the fee is posted gross with no tax lines today. Should SST be split out, or the fee be the room-only amount?
3. **Invoice numbering:** reset every year, or one running sequence? Is a separate credit-note sequence acceptable to your auditors?
4. **Folio windows:** is 8 per folio enough?
5. **Deposits above the penalty on cancellation:** refund automatically, or keep as a credit? Today staff refund by hand.
