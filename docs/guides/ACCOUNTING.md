# Accounting guide

This guide is for accounts staff and night auditors (role **Accounting**): folios and corrections, invoices, city ledger, the night audit, shift sign-off and the export to the accounting system.

## Rules the system enforces

- **Nothing posted is edited or deleted.** Charges, payments, refunds, invoices and deposits are permanent. A mistake is corrected with a new line that refers to the original:
  - **Void** reverses a line in full.
  - **Adjust** corrects part of it.
  - **Refund** returns money.

  The database itself refuses changes to these tables.
- **Every correction needs a reason** and carries your name and the time.
- **Money is exact:** 2 decimals, rounded half away from zero, one currency per folio.
- **Business dates.** Postings carry the hotel's business date. The business date moves forward only at the night audit.

## Folios

**Folios** lists every folio. Filter by status, guest or room.

**Windows.** A folio has one or more windows, for example the room bill and the extras. Each window is invoiced separately.
- **Routing rules** send chosen charges, such as room and tax, to another window or to a company folio automatically.
- **Transfer** moves a line to another window. **Transfer balance** moves everything.

**Posting.**
- **Post charge** uses a transaction code. Its service charge and SST are added as child lines.
- **Payment** is by cash, card token, bank transfer or city ledger.

**Corrections.**
- **Void:** the whole line and its tax lines are reversed by a new line. A line can be voided only once.
- **Adjust:** an allowance or correction with a reason.
- **Refund:** money back to the guest, by the original method where possible.

**Close window / Reopen:** a window with a zero balance can be closed. Reopening one needs a reason.

## Invoices and credit notes

- An invoice is issued at check-out for each window, or with **Issue invoice** on a closed window.
- Numbers are gap-free per property and year (`<CODE>-INV-<year>-000123`). The PDF shows the property's tax registration numbers.
- An issued invoice is never changed. To correct one, issue a **credit note** against it, then a new invoice.
- **Invoices** lists invoices and credit notes. Filter by date, payee or type.

## City ledger

A folio window whose payee is a company or travel agent can be settled **To the city ledger** at check-out. This needs the city-ledger right. The amount posts as a city-ledger payment on GL account 1100-AR, and the invoice is issued to the company.

Collecting from the company happens in the accounting system, which receives these postings through the accounting export. The PMS does not keep receivables ageing.

## Shifts and sign-offs

**Shifts and sign-offs** lists every shift with:
- the expected cash: the float plus cash taken, minus cash paid out;
- the counted cash;
- the difference;
- the totals by payment method.

A difference above the limit must be signed off (**Sign off**) by a supervisor or accounts, with a note.

## Night audit

You can run the night audit (see the [Manager guide](MANAGER.md#night-audit) for the steps). After the audit:

1. Open the run and **Download the audit pack**. It contains the day's revenue, payments, taxes, balances, shift reports and statistics.
2. Check that the room charges posted for every in-house room. **Room charges** shows the run's lines; a room that failed shows why.
3. Review the **Rate discrepancies** report: prices below the rate, and charges that were voided or adjusted, each with its reason and user.

## Accounting export

**Accounting export** produces the day's journal for the accounting system: debits and credits by GL account from the transaction codes.

- **Export now** for a closed business date. The suggested date is the last closed day.
- Exporting a date again creates a new version. Earlier versions stay listed with their lines.
- Each transaction code's GL account is set in **Transaction codes**.
- Delivery follows the adapter configured by the administrator.

## Taxes

**Taxes and charges** holds:
- the service charge;
- SST;
- the tourism tax: per room and night, for foreign guests only.

Each tax has its rate, its base (on room, on F&B …) and its dates of validity.

A rate change applies from its start date. Nights already charged keep the tax that was in force when they were charged.

## Audit log

**Audit log** (Administration) shows every change to the property's data: who, when, from which address, and the before and after values.
- Filter by type of record (for example FolioEntry or Invoice), by user, or by date.
- Search by a record id or a correlation id.
- Changes to users, roles and properties are on a separate tab, which only administrators see.
