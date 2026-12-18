# Phase 9 report: interfaces (doc 9(a)–(f))

Built to [PHASE_9_PLAN.md](PHASE_9_PLAN.md) with its 15 defaults approved ("Approve defaults"). The six vendor questions are still unanswered, so every adapter is **vendor-neutral**: a generic REST/JSON interface the PMS exposes, a generic signed-JSON webhook sender, a CSV journal, and a test payment gateway. A named vendor becomes one more adapter class behind the same interfaces.

## Brief checklist

| Brief item | Where | Status |
|---|---|---|
| IntegrationConfig per property, encrypted credentials | `integration_configs`; credentials and webhook secret encrypted with `ISensitiveDataProtector` (config id as associated data); write-only in the API | Done |
| Outbox | `integration_outbox`; `integration-outbox` job every 30 s; 10 attempts with backoff (30 s → 1 h, about 4 h in total), honours `Retry-After`; 4xx except 408/429 dead-letters at once; ARI messages coalesce per room type | Done |
| Inbox for idempotent webhooks | `integration_inbox`: unique (property, source, message id) plus a body hash; a resend returns the stored result, the same id with another body is a 409 `message_id_reused`; payload kept encrypted for reprocessing, redacted for display | Done |
| IntegrationLog | `integration_logs`: every call in and out, bodies redacted and cut to 8 KB, kept 90 days (`integration-log-retention` job) | Done |
| Dead-letter queue with manual retry UI | Admin › Interfaces › Outgoing: retry (sends at once) or discard, each with a reason; Incoming: reprocess or ignore failed messages; alerts page | Done |
| API keys + HMAC | Interface API keys (`pms_…`, SHA-256 stored) per kind and property; `X-Pms-Timestamp` + `X-Pms-Signature: v1=<hex HMAC-SHA256(secret, ts + "." + body)>`, ±5 min; secret rotation keeps the old one 24 h; vendor webhooks signed with the interface's webhook secret | Done |
| POS (9a): lookup by room, charges with idempotency key, outlet → transaction code mapping | `api/v1/interfaces/pos`: `guests/lookup`, `charges` and `charges/{check}/void` with `Idempotency-Key`; outlets map item categories to transaction codes | Done |
| Accounting (9b): daily GL export, CSV first, adapter interface | `IOutboundAdapter`; `csv` adapter (file kept and downloadable) and `generic-json` (POSTs the journal); balanced journal per closed date, versioned, insert-only | Done |
| Channel manager (9c): `IChannelInventoryPublisher` (ARI) | The Phase 4 no-op is replaced: inventory changes queue ARI messages (availability, price per mapped rate, restrictions) for mapped room types; nightly full sync of 365 days | Done |
| OTA booking / modify / cancel webhooks, source OTA | `api/v1/interfaces/channel/bookings` (API key) or the vendor webhook; source of business `OTA`, channel from the mapping, external reference = OTA booking id | Done |
| Mapping screens | Admin › Interfaces › Channel mapping (room types, rate plan × room type, channels) | Done |
| IBE (9d): availability, quote, book, cancel; rate limits; CORS; source IBE | `api/v1/public/ibe/*`; 60/min reads, 10/min writes per key prefix + IP; CORS origins from the IBE interface's `allowedOrigins`; source `IBE`; rate plans opt in with "Sell on the hotel website" | Done |
| Payment gateway (9e): `IPaymentGateway` with tokens, pre-auth, capture, refund, webhooks | `IPaymentGatewayAdapter` behind a routing `IPaymentGateway`; `fake` adapter with test scenarios; cards on file (token encrypted + brand + last 4 + expiry); dispute webhooks | Done |
| No raw card data | `CardDataGuard` (Luhn, 13–19 digits) on every inbound request, card fields and free text; validator refuses card numbers in token fields; redaction in logs and inbox | Done |
| Concierge (9f): requests, vendor, status, optional folio posting | Front desk › Concierge; vendors with a folio code; Requested → Confirmed → Completed / Cancelled; completion posts to the room folio once, cancellation voids it; external concierge API | Done |
| Tests with mocked vendors; build passes | See STEP 3 | Done |

## STEP 3 verification

Build: 0 warnings, 0 errors. Tests: **474 of 474 pass** (268 unit, 206 integration against PostgreSQL). Phase 9 added 19 unit tests (`InterfaceRulesTests`), 9 API tests (`InterfacesApiTests`) and 4 Web tests (`WebInterfacesTests`).

| Required check | Test | Result |
|---|---|---|
| Idempotent webhook replay posts once | `A_replayed_pos_charge_posts_once_and_a_void_reverses_it`: the same `Idempotency-Key` returns the same entry ids, one inbox row, one set of folio entries; the same key with another body is a 409. `Gateway_webhooks_must_be_signed_and_a_replayed_event_is_processed_once`: one dispute, one inbox row. `A_channel_booking_…`: the same `messageId` returns the same reservation | Pass |
| Outbox retries | `The_outbox_retries_failed_sends_and_dead_letters_rejected_ones`: with a mocked vendor (HttpMessageHandler), a 503 leaves the message Failed with a later next attempt and it is not resent early; a manual retry sends it (Sent); a 400 dead-letters a new message at once; it is discarded with a reason. Unit tests cover the backoff schedule, `Retry-After`, the 10-attempt dead letter and coalescing | Pass |
| Card data never stored | `Card_numbers_are_refused_and_never_stored`: a booking whose remarks carry a card number is refused (422 `card_data_not_accepted`), a card number as a token is refused (400); after a real booking with a token, no inbox, log, stored card or reservation text contains the number or the plain token. Unit tests cover detection and redaction | Pass |
| Channel booking creates the correct reservation | `A_channel_booking_creates_the_right_reservation_once_then_modifies_and_cancels_it`: room type and rate from the mapping, channel, source "Online travel agent", the OTA's nightly prices (180 + 180), external reference, guarantee card with last 4 only; then a modification moves the departure and a cancellation cancels it; an unmapped rate is refused and listed as a failed incoming message | Pass |
| Signatures | `Signed_keys_need_a_valid_fresh_signature`: no signature and a 10-minute-old signature are 401, a fresh one is 200. Unit tests: wrong secret, changed body, rotation overlap | Pass |
| IBE | `The_booking_engine_quotes_books_once_and_cancels_with_the_manage_token`: only plans sold on the website appear, the quote is 400.00, the same quote books once (source IBE), a wrong manage token is 404, free cancellation, CORS allows the configured origin and not another | Pass |
| Accounting | `The_gl_export_of_a_closed_day_balances…`: an open date is refused (422); unit test: an unbalanced journal cannot be stored | Pass |
| Concierge | `A_completed_concierge_request_posts_to_the_room_folio_and_a_cancel_voids_it` | Pass |
| Web | `Every_interface_screen_renders`; a new API key is shown once on a `no-store` page; a test card is added from the Web and shown as •••• 4242; an outlet is saved through the modal | Pass |

The full suite also re-checks the earlier rules: every API action declares `[HasPermission]`, `[Authorize]` or a permitted `[AllowAnonymous]`; commands implement `IRequirePermission`; Pms.Web references only Pms.Contracts; `Permissions.All` and `SystemRoles.Matrix` agree.

## Deviations from the plan

1. **Accounting export timing.** It runs as the `accounting-export` job (every 15 minutes, up to 7 closed dates per run) instead of inside the night audit, so an export failure can never hold up the audit. Exports normally appear within 15 minutes of the audit.
2. **GL control accounts** (guest ledger, deposit ledger, deposit clearing) are in the accounting interface's settings JSON, not in property settings: `guestLedgerAccount`, `depositLedgerAccount`, `depositClearingAccount`. City ledger transfers are not split out yet: they stay in the guest ledger balancing line.
3. **Gateway timeouts** are reported as declined with a Critical alert. There is no status check by idempotency key yet, because the fake gateway never times out. A real adapter adds it.
4. **"Front desk notified"** (OTA overbooking, disputes, unmapped GL lines) is an interface alert. It shows in Admin › Interfaces › Alerts and on the summary. There is no push notification.
5. **Log retention** deletes rows with `ExecuteDelete`. `integration_logs` is a technical table outside the audit interceptor, like the Phase 7 realtime tables. Business tables are untouched.
6. **Stored card tokens** are encrypted with the property id as associated data, not the row id, because the guarantee is stored before the row is saved.
7. **ReservationUpdater.** The body of `UpdateReservationCommand` moved into an internal `ReservationUpdater` so that channel modifications apply exactly the same rules. The behaviour is unchanged, and the Phase 4 tests pass.
8. **IBE idempotency** comes from the signed quote id, so the same quote books once and a resend returns the same booking. No `Idempotency-Key` header is needed.
9. **Webhook route.** Vendor webhooks use `POST /api/v1/webhooks/{configId}` with their own authentication scheme (signature with the interface's webhook secret, no API key). Payment events go to the payment handler; channel manager payloads go to the booking handler.
10. **Extra migration.** `InterfacesInboxPayload` adds `integration_inbox.encrypted_payload` after `Interfaces`. The database was not running, so the first migration could not be removed and regenerated.

## API

| Route | Permission | Purpose |
|---|---|---|
| `GET/POST/PUT api/v1/integrations/configs[/{id}]`, `PUT …/credentials`, `POST …/webhook-secret`, `POST …/test`, `GET adapters` | interfaces.manage (reads: monitor) | Interface configuration |
| `GET/POST api/v1/integrations/clients`, `POST …/{id}/rotate-secret`, `PUT …/{id}/signature`, `POST …/{id}/deactivate` | interfaces.manage | Interface API keys (shown once) |
| `GET summary`, `outbox`, `outbox/{id}`, `POST outbox/{id}/retry`, `…/discard`, `GET inbox`, `inbox/{id}`, `POST …/reprocess`, `…/ignore`, `GET logs`, `logs/{id}`, `alerts`, `POST alerts/{id}/acknowledge`, `GET payments/disputes` | interfaces.monitor | Monitor and dead letters |
| `GET/PUT api/v1/integrations/channel/mappings`, `POST channel/sync` | interfaces.manage | Channel mapping, full ARI sync |
| `POST api/v1/interfaces/pos/guests/lookup`, `charges`, `charges/{check}/void` | interfaces.pos | POS (API key) |
| `POST api/v1/interfaces/channel/bookings` | interfaces.channel | OTA bookings (API key) |
| `POST api/v1/interfaces/concierge/requests`, `requests/{ref}/status` | interfaces.concierge | External concierge (API key) |
| `POST api/v1/public/ibe/availability`, `quote`, `bookings`, `bookings/lookup`, `bookings/cancel` | interfaces.ibe | Booking engine (API key, CORS, rate limits) |
| `POST api/v1/webhooks/{configId}` | interfaces.webhook (signature scheme) | Vendor webhooks |
| `GET/POST/PUT api/v1/outlets[/{id}]` | billing.setup | POS outlets |
| `GET api/v1/accounting/exports`, `GET …/{id}/file`, `POST …`, `GET …/gl-check` | accounting.export | GL journal |
| `GET api/v1/payments/card-session`, `POST test-tokens`, `GET/POST cards`, `POST cards/{id}/remove` | payments.post (list: folio.read) | Cards on file |
| `GET/POST/PUT api/v1/concierge/vendors…`, `requests…`, `POST requests/{id}/confirm`, `…/complete`, `…/cancel` | concierge.read / concierge.manage | Concierge |

Interface keys act only for their own property. `X-Property-Id` is optional for them; if it is sent, it must match. Payments and deposits also accept `storedCardId` in place of a fresh `cardToken`.

## Data

- **Migration `Interfaces`** adds these tables:
  - `integration_configs`, `integration_outbox`, `integration_inbox`, `integration_logs`, `integration_alerts`
  - `outlets`, `outlet_item_mappings`, `channel_mappings`
  - `accounting_exports` (insert-only, `MakeInsertOnly`)
  - `stored_cards`, `payment_disputes`, `concierge_vendors`, `concierge_requests`
- **New columns:**
  - `api_clients`: kind, signature switch, encrypted current and previous signing secrets, rotation dates
  - `reservations`: `guarantee_card_id`, `overbooked_by_channel`, `manage_token_hash`
  - `rate_plans.sold_on_ibe`
- **Migration `InterfacesInboxPayload`** adds `integration_inbox.encrypted_payload`.
- **Actor type.** A new `ActorType.Integration` records vendor webhooks in the audit log as the interface configuration.
- **Roles and permissions.** Five interface roles ("Interface: POS", "Channel manager", "Booking engine", "Payment gateway", "Concierge") and the permission `interfaces.webhook` were added. Admin still holds every permission.

## Screens

- **Admin › Interfaces:**
  - summary tiles, configured interfaces (edit, credentials, test, webhook secret) and API keys (new, require signatures, new secret, deactivate);
  - Outgoing (retry or discard), Incoming (reprocess or ignore), Call log, and Alerts with open payment disputes;
  - Channel mapping with a full sync button.
  - Secrets appear once, on a `no-store` page with a copy button.
- **Billing:**
  - POS outlets, with category-to-code mapping;
  - Accounting export, with export now, version list, CSV download and a GL mapping warning;
  - Cards on file, opened from the reservation's billing panel, with the test card picker.
- **Front desk › Concierge:** requests with filters, a create or edit form with a reservation lookup, and confirm, complete and cancel; plus vendors.
- **Rates › Rate plan form:** "Sell on the hotel website (booking engine)".

## Limitations

- **Vendor adapters.** Only vendor-neutral adapters exist (`pms-api`, `generic-json`, `csv`, `fake`). Hosted card fields for a real gateway are not in the Web screens.
- **Accounting delivery.** The CSV adapter keeps the file for download; there is no SFTP delivery.
- **Card captures.** The test gateway answers immediately. Capture, release and refund through stored cards use the Phase 5/6 flows, which now resolve tokens via `StoredCardTokens`.
- **IBE inventory** is checked when the guest books, not held during the 15-minute quote (open question 6).
- **Rate limits** are kept in memory per API instance. A web farm needs a shared limiter.
- **CORS origins** for the IBE are cached for 1 minute after a change.
- **Startup log noise in tests.** At startup the Phase 8 audit recovery check runs before the test fixture migrates the database. It logs one harmless `audit_runs does not exist` error in test output. This is unchanged from Phase 8.

## Open questions (the defaults apply until answered)

1. The six vendor questions (plan section 10): POS, accounting package, channel manager, IBE, payment gateway and card terminals, and external concierge.
2. Should a POS lookup also require the guest's last name?
3. Should reservations be able to block POS postings ("no post"), and should the POS respect a credit limit?
4. OTA virtual cards: charge them automatically (on arrival or at check-out), or leave it to a user (default)?
5. Accounting: post deposits to the deposit ledger on receipt (default), or only when applied?
6. IBE: hold inventory during the 15-minute quote, or check only at booking (default)?
7. Are 90 days of integration logs enough for your audit needs?
