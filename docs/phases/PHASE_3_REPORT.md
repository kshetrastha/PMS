# Phase 3 report: guest profiles (doc 5(a)–(h), 8(d))

**Status:** built and tested, 2026-12-16. Approved 2026-12-16.
**Plan:** [PHASE_3_PLAN.md](PHASE_3_PLAN.md). Its 12 defaults were approved as written; the changes made while building are listed under "Deviations".
**Build:** `dotnet build Pms.slnx --no-incremental` gives 0 warnings and 0 errors.
**Tests:** 223 of 223 pass: 120 unit and 103 integration. Phase 2 ended at 149.

## Brief checklist

| Brief item | Status | Where |
|---|---|---|
| Guest: title, names, email, phones, address, nationality, DOB, language, VIP level, company link, marketing consent | Done | `Domain/Guests/Guest.cs`; phones are an owned collection (`guest_phones`); consent records when and from where |
| GuestIdentityDocument: type, number encrypted at rest, issuing country, expiry | Done | AES-256-GCM in the app plus an HMAC hash for search (see "How ID numbers are protected") |
| Scan in blob storage, encrypted, every access logged | Done | `IDocumentBlobStore` → encrypted local folder; every view or download writes a `SensitiveRead` audit row |
| Never returned by list APIs; the UI shows the masked number only | Done | Lists and document lists carry `maskedNumber` only. The full number comes from one audited endpoint that needs `guests.identity.read` |
| GuestPreference: category plus value | Done | 11 categories; a duplicate active preference is refused |
| CommunicationLog: channel, direction, subject, body, user, timestamp | Done | Email, SMS, phone, WhatsApp, in person. Append-only, paged, newest first |
| LoyaltyNote with tier and points | Done | Tier, number and points sit on the guest; notes are append-only and can be deactivated |
| Stay history: interface empty until reservations, endpoint designed now | Done | `IGuestStayHistoryProvider` (empty implementation) and `GET /guests/{id}/stays` with its final shape |
| Company and TravelAgent profiles | Done | One `CompanyProfile` table with a type. IATA number and commission are kept for travel agents only |
| Per-property SourceOfBusiness (IBE, OTA, Direct, Affiliates, Associations), BusinessSegment, GeographicalSegment, manageable in the UI | Done | Seeded for each property on first use. Geographic segments list their countries; a country can be in only one |
| Duplicate detection with scored matches (email, phone, ID number, name + DOB) | Done | `GuestMatching` (pure, unit-tested) and one SQL query for the queue |
| Merge screen picking surviving values, children re-pointed, merged profile inactive with `MergedIntoGuestId`, audited, `guests.merge` | Done | One transaction, one `Merge` audit row plus an Update row for every moved child |
| UI: search by name, email, phone or ID; profile tabs; duplicate queue and merge wizard; setup screens | Done | Guests area (see "Screens") |
| Verify: ID number encrypted in the database | Done | `GuestsApiTests.Document_numbers_and_scans_are_encrypted_at_rest_and_never_reach_the_audit_log` |
| Verify: merge moves children and is audited | Done | `GuestsApiTests.Merging_moves_every_child_record_and_is_audited` |
| Verify: duplicate-score tests pass | Done | `GuestDuplicateScoreTests` (unit) and `The_duplicate_queue_finds_the_seeded_pairs_with_their_scores` (database) |

## How ID numbers are protected

- **Number.** The number is normalised: letters and digits only, upper case. It is then encrypted with AES-256-GCM using a random nonce. The document's id is the associated data, so ciphertext cannot be copied onto another row. Format: version | key id | nonce | ciphertext | tag.
- **Search.** An HMAC-SHA256 of the normalised number (`number_hash`) lets "find by ID" and the duplicate rule work without decrypting anything.
- **Masked copy.** `masked_number` is the last four characters behind bullets, for example `••••••4567`.
- **Scans.** Only JPEG, PNG and PDF are accepted, checked by their bytes rather than the file name, up to 5 MB.
  - Each scan is encrypted with its own random data key. That key is wrapped by the master key and stored in the row.
  - The encrypted file gets a random 32-hex name under `Storage:IdDocumentsPath`.
  - Rotating the master key never means re-encrypting the files.
- **Audit log.** The ciphertext, hash and wrapped key are `[AuditIgnore]`, so they never enter `audit_logs`; neither does the plain number.
- **Reading.** Revealing a number or opening a scan needs `guests.identity.read` and writes a `SensitiveRead` row. Responses are `Cache-Control: no-store`, and scans also carry `nosniff`.
- **Web.** The Web site never stores a number or a scan:
  - "Find by ID" is a POST, so the number stays out of URLs, history and access logs.
  - Revealing is an AJAX POST, and the number is hidden again after 30 seconds.
  - A form re-rendered after an error never echoes a typed number back.
- **Keys.** `Encryption:Keys:<id>` takes 32 bytes, base64; `Encryption:ActiveKeyId` names the active key; `Encryption:HmacKey` takes 32 or more bytes. They are checked at start-up (`ValidateOnStart`).
  - Development falls back to fixed, publicly known keys (`EncryptionOptions.DevelopmentDefaults`), which are fine on a laptop only.
  - Every other environment refuses to start without real keys.

### Setting the keys (staging and production)

Generate each value with:

```powershell
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)
```

Then set them as environment variables (`Encryption__Keys__k1`, `Encryption__ActiveKeyId`, `Encryption__HmacKey`), or for a local non-Development run:

```powershell
dotnet user-secrets set "Encryption:Keys:k1" "<base64>" --project src/Pms.Api
```

```powershell
dotnet user-secrets set "Encryption:ActiveKeyId" "k1" --project src/Pms.Api
```

```powershell
dotnet user-secrets set "Encryption:HmacKey" "<base64>" --project src/Pms.Api
```

- **Rotation.** Add `k2`, set `ActiveKeyId` to `k2`, and keep `k1` for reading old rows.
- **Do not change the HMAC key**: that would break search and the ID duplicate rule for existing documents.
- **Back up the keys separately from the database.** Losing them makes every stored number and scan unreadable.

## Duplicate rules (as built)

| Rule | Points |
|---|---|
| Same ID document (number hash) | 70 |
| Same first and last name, same date of birth | 50 |
| First and last name swapped, same date of birth | 40 |
| Same email (lower case; Gmail dots and `+tag` ignored) | 40 |
| Same phone (last 9 digits) | 30 |
| Same name, and either date of birth missing | 15 |

- **Bands.** The score is capped at 100. 70 or more is **likely**; 40 to 69 is **possible**; the queue lists 40 and above.
- **Name matching** ignores case, accents and punctuation: "Satō" equals "Sato", "O'Brien-Smith" equals "OBrien Smith".
- **On create or edit** the matches come back in `possibleDuplicates`, and the form checks live as you type. Saving is never blocked.
- **"Not a duplicate"** stores the pair, which then stays out of the queue.
- **The seeded pairs** in the main property:

  | Pair | Score | Rule |
  |---|---|---|
  | Emma Wilson / Emma Wilson-Hart | 70 | Same passport |
  | Hiroshi Sato / Hiroshi Satō | 50 | Same name and date of birth |
  | Aisyah Rahman / Aisha Rahman | 40 | Same email |

## Merge (as built)

- **What moves.** Pick the survivor and the profile to merge in, then choose field by field which value survives: name, email, address, nationality, date of birth, language, VIP, company, marketing consent. The survivor's value wins unless the other is picked; the wizard pre-picks the other value where the survivor's is blank.
- **Phones** from the merged profile are added to the survivor.
- **Loyalty:** the higher tier wins, the points are added, and the survivor's number is kept (or the other's if the survivor has none).
- **Child records.** Documents, preferences, communication entries and loyalty notes are re-pointed. A document or preference the survivor already has is moved but retired, so nothing is lost.
- **`IGuestMergeParticipant`** lets later modules (reservations, folios) move their own rows in the same transaction.
- **The merged profile** becomes inactive with `MergedIntoGuestId`, `MergedAtUtc` and `MergedBy`. It still opens, read-only, with a link to the survivor; it cannot be edited, reactivated or merged again.
- **Concurrency.** Both profiles' versions are checked; a stale screen gets 409.
- **Audit.** One `Merge` row on the survivor records the counts. Every moved row and both guests get their own Update or StatusChange rows, all in one transaction.

## API

All guest routes need `X-Property-Id`.

**Guests** (`/api/v1/guests`):

| Endpoint | Permission |
|---|---|
| `GET /` (search, companyId, vipLevel, isActive; sort lastName, firstName, createdAt, vipLevel) | read |
| `POST /find-by-document` | read |
| `GET /{id}` | read |
| `POST /` | create |
| `PUT /{id}` | update |
| `POST /duplicate-check` | read |

**ID documents** (under `/api/v1/guests/{id}`):

| Endpoint | Permission |
|---|---|
| `GET documents` | read |
| `POST documents`, `PUT documents/{docId}` (multipart) | update |
| `POST documents/{docId}/deactivate` | update |
| `GET documents/{docId}/number` | identity.read |
| `GET documents/{docId}/image?download=` | identity.read |

**Other profile records** (under `/api/v1/guests/{id}`):

| Endpoint | Permission |
|---|---|
| `GET preferences` | read |
| `POST preferences`, `POST preferences/{prefId}/deactivate` | update |
| `GET communications` (paged) | read |
| `POST communications` | update |
| `PUT loyalty` | update |
| `GET loyalty-notes` | read |
| `POST loyalty-notes`, `POST loyalty-notes/{noteId}/deactivate` | update |
| `GET stays` (paged, empty for now) | read |

**Duplicates and merge** (all need `guests.merge`):
- `GET /api/v1/guests/duplicates?minScore=`
- `POST /api/v1/guests/duplicates/dismiss`
- `POST /api/v1/guests/{survivorId}/merge`

**Setup** (GET needs `guests.read`; POST and PUT need `guests.setup`):
- `/api/v1/sources-of-business`, `/api/v1/business-segments`, `/api/v1/geographical-segments`, `/api/v1/companies`
- Each has list, get, create and update. Lookups are deactivated through update, never deleted.

**Permissions:**
- New: `guests.setup`, for Admin and Manager.
- Front Office now also has `guests.identity.read`.
- `guests.merge` stays with Admin and Manager.

## Tables

All are added by migration `20261216164916_GuestProfiles`. Every table except the link table is property-scoped and soft-deletable, apart from the communication log.

| Table | Notes |
|---|---|
| `guests` | Name, email and phone keys for matching; merge columns; check constraints on VIP 0–5, points ≥ 0 and merge consistency |
| `guest_phones` | Owned rows; `number_key` = last 9 digits |
| `guest_identity_documents` | `number_ciphertext`, `number_hash`, `masked_number`, image metadata and `image_wrapped_key`; unique (guest, hash) among active rows |
| `guest_preferences` | |
| `communication_log_entries` | Append-only |
| `loyalty_notes` | |
| `guest_duplicate_dismissals` | Pair stored in uuid order, unique |
| `sources_of_business`, `business_segments`, `geographical_segments` | Code unique per property |
| `geographical_segment_countries` | Link rows; key (property, country), so a country is in one segment only |
| `company_profiles` | Code unique per property; commission 0–100 |

## Screens (Pms.Web, Guests area)

- **Guest search** (`/Guests/Guests`): a paged, sortable list searched by name, email or phone, with VIP and status filters.
  - A separate "Find by ID document number" box posts the number and lists the holders.
- **New and edit guest** (full page):
  - three phone rows with a primary choice, and a "no contact details" walk-in flag;
  - country and nationality pickers, and a Select2 company picker fed by `CompanyLookup`;
  - a live duplicate warning that never blocks saving.
- **Profile** with six tabs:

  | Tab | What it shows |
  |---|---|
  | Details | Contact and profile fields |
  | ID documents | Masked numbers. Reveal, view and download appear only with `guests.identity.read`. Add and edit modals upload the scan |
  | Preferences | Add and remove |
  | Communication | Paged log, newest first; log a new entry |
  | Loyalty | Tier, number and points; notes |
  | Stay history | Empty state until reservations exist |

  A merged or inactive profile shows a banner and no edit buttons.
- **Duplicate review** (`/Guests/Duplicates`, `guests.merge` only): pairs ranked by score with their reasons; "Not a duplicate" works without a page reload.
- **Merge wizard**: the two profiles side by side with one radio per field; a link to keep the other profile instead; a confirmation before merging.
- **Setup:** Companies and agents, Sources of business, Business segments, Geographic segments (countries chosen with Select2), each with modals.
- **Sidebar:** a new "Guests" section with Guest search, Duplicate review, Companies and agents, and Sources and segments.
- **Other changes:**
  - Page script `wwwroot/js/pages/guests/guests.js`.
  - `site.js` now sends modal forms marked `multipart/form-data` as `FormData`, for the scan upload.

## Demo data

The main property gets:
- the lookups;
- 5 companies and agents (ACME, GLOBEX, PETRONOVA, SUNTRAVEL, ORIENTX);
- 35 guests from several countries, plus the 3 deliberate duplicates above;
- ID documents for every other guest, preferences, communication entries and 2 loyalty notes.

## Deviations from the plan

1. **Number hash input.** The hash covers the normalised number only, not type + country + number. This lets "find by ID" work from the number alone, and lets the ID rule match the same passport typed with different spacing or country.
2. **Uniqueness.** It is enforced per guest (guest, hash, active), not per property; otherwise the ID duplicate rule could never fire. Two profiles holding one passport is exactly what the duplicate queue should show.
3. **Lookups** are seeded lazily on the first read for a property, plus by the demo seed, rather than when a property is created. The audit interceptor forbids writing to a property other than the selected one, so a property cannot be seeded from another property's request.
4. **The merged profile keeps its phones**; copies are added to the survivor. The merged profile stays a readable historical record.
5. **"Find by ID document number"** is a POST endpoint (`/guests/find-by-document`), not an `idNumber` filter on the list. A number in a query string would end up in URLs, browser history and access logs.
6. **Preferences** are removed through `POST …/deactivate`, not DELETE, like other soft-deletable records.

## Known limitations

- **Real browser not checked.** The browser-side behaviour has not been clicked through in a real browser: the live duplicate warning, the reveal that hides after 30 seconds, the confirmation prompts and the agent-only company fields. The Web tests render every screen and post every form through MVC → API → PostgreSQL, but do not run JavaScript.
- **Local disk only.** Scans are stored on the API server's disk. With more than one API instance, `IDocumentBlobStore` needs a shared store (for example S3 or Azure Blob with server-side encryption on top of ours). `App_Data/` is git-ignored.
- **Lost keys.** If the encryption keys are lost, numbers and scans cannot be recovered; this is by design. Searching by ID is exact only (no partial matches).
- **Scale.** The duplicate queue is computed on request. It is fine for tens of thousands of guests per property; beyond that it should become a background job with stored pairs.
- **Create-time check** looks at up to 200 candidates and returns the top 10.
- **No undo.** A merge cannot be undone, and dismissed pairs stay dismissed even if the guests change later (open questions 3 and 4).
- **Stay history** stays empty until reservations exist (Phase 2b) and must then get a real `IGuestStayHistoryProvider`. Reservations also need an `IGuestMergeParticipant` so a merge moves bookings.

## Open questions

The defaults stay in place until these are answered.

1. **Shared profiles across a hotel chain:** wanted later? Today each property has its own guests (global rule 4).
2. **ID retention (PDPA):** how long should scans and numbers be kept after the last stay? There is no automatic purge yet.
3. **Un-merge:** ever needed? It would require recording each moved row.
4. **Dismissed pairs:** should a pair come back to the queue when either guest's email, phone or ID changes?

## Phase numbering

- The briefs number phases differently from the draft build plan. The plan's phase table now follows the briefs: 2 rates and taxes, 2b reservations, 3 guest profiles. The rest keep the outline's order without numbers until their briefs arrive.
- Phase 2b (reservations) has a plan awaiting approval in [PHASE_2B_PLAN.md](PHASE_2B_PLAN.md). Nothing from it has been built.
