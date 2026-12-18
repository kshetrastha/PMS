# Phase 2 report: rates (doc 2(e), 2(f), 8(c)) and tax configuration (doc 4(b))

Status: **built and tested. Waiting for review.** Phase 2b (reservations) has not started.

From now on, every price comes from **`IRateQuoteService`** (API: `POST /api/v1/rates/quote`). Nothing else may calculate a room price.

## 1. Brief checklist

| # | Item | Where |
|---|------|-------|
| 1 | Taxes and charges as effective-dated data per property. Each has a type (%, fixed per room per night, fixed per stay), the charge categories it applies to, a calculation order, a compound flag, an "included in inclusive prices" flag, a revenue account, and a nationality exemption. | `Domain/Taxes/TaxDefinition.cs`, `Features/Rates/TaxFeatures.cs`, Web `Rates/Taxes` |
| 2 | Rate plan fields: code, name, type (BAR, Standard, Dynamic, Package, OTA, Corporate, Group), room types, currency, meal plan, validity dates, sales channels, tax-inclusive flag, cancellation and deposit policy | `Domain/Rates/RatePlan.cs`, Web `Rates/RatePlans` |
| 3 | Price per room type: base, extra adult, extra child | `RatePlanRoomType` |
| 4 | Seasons: name, several date ranges, priority, a price per plan × room type | `Season`, Web `Rates/Seasons` (form and prices dialog) |
| 5 | Dynamic rules by occupancy band, day of week and lead time. A night never goes below `RoomType.MinimumRate`. Occupancy comes from `IOccupancyProvider`. | `DynamicPricingRule`, `NoReservationsOccupancyProvider` (stub, always 0%) |
| 6 | Rate overrides per date, plan and room type, with a required reason. Every change is audited. | `RateOverride`, `POST /rates/overrides`, calendar dialog |
| 7 | Restrictions MinStay, MaxStay, CTA, CTD and StopSell per date, plan (or all plans) and room type (or all) | `RateRestriction`, `POST /rates/restrictions`, calendar dialog |
| 8 | Packages: F&B, minibar and other components; amount or % of price; per night, per stay or per person per night; a revenue account per component; the remainder goes to room revenue | `PackageComponent`, package builder on the rate plan form |
| 9 | OTA plans per channel: markup or markdown against a parent (BAR) and a rate-parity flag | `RatePlan.ParentRatePlanId/ChannelId/ParentAdjustment*/RateParity`, `Channel` |
| 10 | Deposit policy: fixed, % of stay or first N nights; due at booking or N days before arrival | `DepositPolicy` |
| 11 | Cancellation policy: free window in hours before check-in (property time), late penalty (first night, %, fixed) and no-show penalty | `CancellationPolicy` |
| 12 | Quote service: nightly breakdown (base, season, extras, dynamic, parent, override, floor, components, taxes, room revenue), totals, violations, warnings, deposit and cancellation terms | `Domain/Rates/Pricing/RateCalculator.cs` (a pure engine), `Features/Rates/QuoteFeatures.cs` |
| 13 | UI: rate plan list and form, rate calendar grid with override and restriction dialogs, season editor, dynamic rule editor, package builder with live breakdown, tax settings, policies, channels and a quote tester | `Pms.Web/Areas/Rates` |

### Approved defaults, as built

- **Price of a night.** The engine works in this order:
  1. The plan price, or the highest-priority season price for that date.
  2. Plus extra adults and children above the base occupancy.
  3. Dynamic rules in the order occupancy → day of week → lead time. Only the highest-priority matching rule of each kind applies, and each applies to the result of the previous one.
  4. An active override replaces the result. Extra-person prices are still added on top of the override.
  5. Round half away from zero to 2 decimal places.
  6. Raise to `MinimumRate` if below it. This also applies to overrides.

  Derived (OTA) plans take the parent's price for the night, then apply their markup. A parity plan that comes out below its parent is raised to the parent's price with a `RATE_PARITY` warning.
- **Taxes.** Each night uses only taxes in force on that date. A per-stay tax uses the arrival date and is charged on the first night. Taxes are applied in `CalculationOrder` order.
  - The demo data uses:
    - service charge 10% (order 10: Room, F&B);
    - SST 8% (order 20: Room, F&B, Minibar), compounding on the service charge;
    - Tourism Tax of MYR 10 per room per night (order 30: Room). It is not included in inclusive prices and is exempt for nationality MY.
  - If the nationality is unknown, the tourism tax is charged and the line is marked `Conditional`.
- **Tax-inclusive prices and packages.** The engine first takes out fixed and % components. It then solves for the room net so that net + included taxes equal the price exactly. Each line is rounded and the rounding remainder goes to room revenue. Taxes marked "not included" (tourism tax) are added on top.
- **Restrictions.** MinStay, MaxStay and CTA are checked on the arrival date, CTD on the departure date, and StopSell on every night. Restriction rows for the plan, room type and "all" combine as follows: the largest min stay, the smallest max stay, and any flag that is set anywhere. A violation still produces a price, but `Sellable` is false.
- **Other validation.**
  - Two active seasons with the same priority and overlapping dates are rejected (400 on `Priority`).
  - A parity plan with a negative markup is rejected (400 on `ParentAdjustmentValue`).
  - Overrides below the floor or in the past are rejected.
  - Tax rows with the same code must not overlap in time (400 on `EffectiveFrom`).
- **Permissions.**
  - `rates.read` covers the lists, calendar, quote and package breakdown.
  - `rates.create` is needed to create, `rates.update` to edit, override and set restrictions, and `rates.delete` to retire something (`isActive=false`).
  - New permission `taxes.read`: every role with `rates.read`. New permission `taxes.manage`: Admin, Manager and Accounting.
  - `rates.override` stays reserved for reservation-level overrides.
- **Currency.** Every plan uses the property's currency.

## 2. Endpoints

### Pms.Api (all need `X-Property-Id`)

| Method and route | Permission |
|---|---|
| `GET/POST /api/v1/taxes`, `GET/PUT /api/v1/taxes/{id}` | taxes.read / taxes.manage |
| `GET/POST /api/v1/rate-plans`, `GET/PUT /api/v1/rate-plans/{id}` | rates.read / create / update (delete to retire) |
| `GET/POST /api/v1/seasons`, `GET/PUT /api/v1/seasons/{id}`, `PUT /api/v1/seasons/{id}/prices` | rates.* |
| `GET/POST /api/v1/dynamic-rules`, `GET/PUT /api/v1/dynamic-rules/{id}` | rates.* |
| `GET/POST /api/v1/deposit-policies`, `/cancellation-policies`, `/channels` (+ `GET/PUT /{id}`) | rates.* |
| `POST /api/v1/rates/quote` | rates.read |
| `POST /api/v1/rates/package-breakdown` | rates.read |
| `GET /api/v1/rates/calendar?ratePlanId&from&days` (1–62 days) | rates.read |
| `POST /api/v1/rates/overrides` (price, or null to remove; reason required) | rates.update |
| `POST /api/v1/rates/restrictions` | rates.update |

Lists follow the paging conventions (`page`, `pageSize`, `sortBy`, `sortDir`, `search`, `isActive` and endpoint filters).

### Pms.Web (Rates area; a "Rates" sidebar section)

These screens are under `/Rates`:
- `Calendar` is the landing page.
- `RatePlans` has a full-page form with the package builder.
- `Seasons`, `DynamicRules`, `DepositPolicies`, `CancellationPolicies`, `Channels` and `Taxes` use list pages with dialog forms.
- `Quote` is the quote tester.

Page JavaScript is in `wwwroot/js/pages/rates/rates.js`. It handles repeatable rows, fields that show only for certain values, and the live breakdown.

## 3. Tables (migration `20261216142447_RatesAndTaxes`)

The migration creates these tables:
- `tax_definitions`
- `rate_plans`, `rate_plan_room_types`, `package_components`
- `seasons`, `season_date_ranges`, `season_prices`
- `dynamic_pricing_rules`
- `rate_overrides`, `rate_restrictions`
- `deposit_policies`, `cancellation_policies`
- `channels`

Enums are stored as text, and flag sets as integers. Money uses `numeric(18,2)` plus a currency column. Check constraints cover dates, values and stay limits.

Unique indexes:
- `(property, code)` for plans, policies and channels;
- `(property, code, effective_from)` for taxes;
- `(plan, room type, date)` for overrides;
- `(property, plan, room type, date)` for restrictions, with `NULLS NOT DISTINCT` so "all plans" and "all room types" are unique too.

Every property-owned table has the property filter. None of these tables are financial, so `MakeInsertOnly` does not apply. Plans, policies, seasons, rules, taxes and overrides are deactivated, never deleted.

**Demo seed** (Development; only if the property has no rate plans yet):
- the 3 taxes above;
- 3 channels;
- 2 deposit and 2 cancellation policies;
- rate plans BAR (dynamic), CORP, BB (a tax-inclusive package with breakfast at MYR 35 per person per night and a welcome minibar per stay) and BKG (BAR + 15%, rate parity);
- seasons "School holidays" (priority 10) and "Year-end peak" (priority 20);
- rules "High occupancy" (+15% above 80%), "Weekend" (+10% Friday and Saturday) and "Early bird" (−10% from 60 days ahead);
- a minimum stay of 2 nights on 31 Dec 2026.

## 4. How to run

Nothing changes from Phase 1. `dotnet run --project src/Pms.Api` migrates and seeds. Then:
- open `https://localhost:7101/Rates` for the screens;
- or call `POST /api/v1/rates/quote` in Swagger.

## 5. Test results (2026-12-16)

- `dotnet build Pms.slnx`: 0 warnings, 0 errors.
- `dotnet test --solution Pms.slnx`: **149 of 149 pass**.
  - 71 unit tests, 22 of them new in `RateCalculatorTests`.
  - 78 integration tests against PostgreSQL, 30 of them new in `RatesApiTests` and `WebRatesTests`.

Each check from the brief has unit tests (`tests/Pms.UnitTests/RateCalculatorTests.cs`):
- **Precedence (override > dynamic > season > base):** `Base_price_applies…`, `Season_beats_base…`, `Dynamic_rules_apply_on_top_of_the_season…`, `Override_beats_dynamic_season_and_base`.
- **Floor price:** `Price_never_goes_below_the_room_type_minimum_rate_even_with_an_override`.
- **Min-stay violation:** `Min_stay_on_the_arrival_date_is_a_violation_but_the_stay_is_still_priced`.
- **Package breakdown sums exactly:** `Package_breakdown_sums_exactly…` and `Package_allocation_never_loses_a_cent` (4 prices).
- **Taxes in the configured order:** `Taxes_are_applied_in_calculation_order…`. It includes the reversed order, which gives a different result.
- **Mid-stay tax change:** `Tax_rate_change_mid_stay_uses_each_nights_rate`. It is also covered through the API, with a 5% → 7% change in the middle of a 4-night stay.

The integration tests also cover:
- the demo BAR quote to the cent (MYR 352.14 a night for a non-Malaysian guest, 342.14 for a Malaysian);
- OTA markup;
- package parts adding up;
- overrides: a reason is required, the floor applies, and each change has an audit row;
- restrictions;
- season prices;
- 403 for roles without the permission;
- property isolation;
- every Rates screen and form rendering through Web → API → PostgreSQL.

**Not done:** a manual browser check. The browser pane needed a sign-in, and I don't type the admin password. The web tests render every screen through the real API, but nobody has looked at the layout yet.

## 6. Notes, assumptions and known limitations

- **Occupancy is a stub.** `NoReservationsOccupancyProvider` returns 0% until reservations exist, so occupancy rules only match bands that include 0%. Phase 2b must replace it with sold rooms ÷ sellable rooms per date.
- **Calendar prices** are one-night prices at base occupancy, before taxes. They include season, dynamic rules, override and floor. Stay-length effects show only in the quote.
- **Removing an override** keeps the row, deactivated with the removal reason, so the history stays in the table and in `audit_logs`.
- **Restrictions are replaced, not merged.** Saving restrictions for some days overwrites them for those days; saving with everything empty clears them.
- **Packages on a derived plan** are not allowed. A package plan has its own prices.
- **Overrides on a derived (OTA) plan** replace the derived price for that night.
- **The live breakdown** prices the first selected room type at 2 adults for one night, using the taxes in force on the business date.
- **The calendar's default start date** is today's UTC date, not the property's business date. The API still rejects overrides and restrictions for past business dates.
- **The Reservations placeholder** now reads "Phase 2b", as agreed.
- **Fix during testing:** the channel list cast the text-stored `Type` column to an integer inside SQL, which PostgreSQL rejected. It now maps the type after the query.

## 7. Open questions

1. **Tourism tax for an unknown nationality.** It is charged now and flagged "conditional". Should check-in require a nationality before posting, so the flag is settled there? This matters for Phase 5.
2. **Rounding.** Taxes are rounded per night and per line. Some auditors expect per-folio rounding. Is per night acceptable for your SST returns?
3. **Parity.** Should parity also compare against the website price, once there is an IBE (internet booking engine)? It currently compares only against the parent plan.
4. **Lead time** is counted from the property business date. Should it use the booking date of an existing reservation when re-quoting on amendment? This matters for Phase 2b.
5. **Deposits on tax-inclusive plans** are calculated from the guest total, including taxes added on top such as tourism tax. Should tourism tax be left out of the deposit?
