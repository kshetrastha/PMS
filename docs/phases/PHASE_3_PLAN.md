# Phase 3 plan: guest profiles (doc 5(a)–(h), 8(d))

Status: **proposed 2026-12-16, waiting for approval.** Nothing is built yet.

**Phase numbering.** The build plan put guest profiles in Phase 5. Your brief makes them Phase 3, and its notes say:
- the stay history connects in Phase 4;
- check-in uses ID documents in Phase 6.

I follow your numbering, and the report will renumber the build plan's phase table to match. The Phase 2b reservations plan ([PHASE_2B_PLAN.md](PHASE_2B_PLAN.md)) is kept for whichever phase you assign to reservations. Its minimal guest record is dropped, because this phase builds the full one.

## 1. What gets built

| # | Item | Design |
|---|---|---|
| 1 | **Guest** (5a, 8d-1) | **Fields:** title, first name, last name, email, phones (child rows: type, number, primary flag), address (2 lines, city, state, postcode, country), nationality (ISO 3166 alpha-2), date of birth, language (BCP 47 code, e.g. `en`, `ms`), VIP level (0–5, where 0 means none), company or travel agent link, marketing consent (yes/no, the date it was recorded and its source, as the Malaysian personal-data law PDPA requires). **Generated columns for matching:** `email_normalized`, `phone_normalized` and `name_key`. **State:** soft-delete via `IsActive`, plus `MergedIntoGuestId`. |
| 2 | **GuestIdentityDocument** (8d-1) | **Fields:** type (Passport, National ID / MyKad, Driving licence, Other), issuing country, expiry, and the number. **Number storage:** encrypted, with a matching hash and a masked display form (see section 2). **Scanned image:** optional, stored in encrypted blob storage. **Responses:** never included in guest list APIs. The profile shows the masked number only. |
| 3 | **GuestPreference** (5c, 8d-2) | **Category:** a fixed list (Room, Bed, Pillow, Floor, View, Smoking, Diet, Allergy, Newspaper, Amenity, Other). **Value:** free text up to 200 characters. Adding the same category and value twice is rejected. |
| 4 | **CommunicationLog** (8d-3) | **Fields:** channel (Email, SMS, Phone, WhatsApp, In person), direction (Inbound, Outbound), subject, body or summary, user and UTC time (both set by the server), and an optional link to a reservation for later. **Append-only:** entries can't be edited or deleted. A correction is a new entry. |
| 5 | **Loyalty** (5d) | The guest gets tier (None, Silver, Gold, Platinum), membership number and points (integer). Changes are audited. **LoyaltyNote** holds free text with an author and time. A note is deactivated, never deleted. There is no earning or redemption engine. |
| 6 | **Stay history** (5b) | `IGuestStayHistoryProvider` returns an empty page until reservations exist. The endpoint and contract are final now: `GET /api/v1/guests/{id}/stays`, paged, returning reservation id, confirmation number, arrival, departure, nights, room type, room, rate plan, total and status. |
| 7 | **Company / TravelAgent profiles** | One `CompanyProfile` entity with a type (Company, TravelAgent). **Fields:** code, name, registration number, SST number, IATA number (travel agents), address, contact name, email and phone, commission percentage (travel agents), default source of business, default business segment, notes, active. Guests link to one company. |
| 8 | **Lookups** (5f, 5g, 5h), per property | **SourceOfBusiness:** seeded with IBE, OTA, DIRECT, AFFILIATE and ASSOCIATION; more can be added. **BusinessSegment:** seeded with Transient, Corporate, Group, Government and Leisure. **GeographicalSegment:** code, name and a list of countries; a country belongs to at most one segment per property. Seeded with Domestic (MY), ASEAN, Rest of Asia, Europe, Middle East, Americas and Oceania. All three have a code (unique per property), a name, a sort order and an active flag; they are deactivated, never deleted. |
| 9 | **Duplicate detection and merge** (5e) | See section 3. |
| 10 | **UI** (Guests area) | **Guest search** by name, email, phone or ID number; ID search uses the matching hash, so it needs an exact number. **Guest profile page** with tabs: Details, ID Documents, Preferences, Communication, Loyalty, Stay History. **Duplicate review queue**, plus a **merge wizard** that compares two profiles side by side and lets you pick each field. **Setup screens** for sources, business segments, geographic segments and company/agent profiles. |

### Permissions

The guest permissions already exist. `guests.setup` is new.

| Permission | What it allows | Roles |
|---|---|---|
| `guests.read` | Search, profile, masked ID numbers, preferences, communication, loyalty, stays | Admin, Manager, Front Office, Accounting (unchanged) |
| `guests.create`, `guests.update` | Create and edit guests, add ID documents, preferences, log entries and notes | Admin, Manager, Front Office (unchanged) |
| `guests.identity.read` | Reveal the full ID number, view or download the scan | Admin, Manager, **Front Office (new grant: they check ID at check-in)** |
| `guests.merge` | Duplicate queue, dismiss a pair, merge | Admin, Manager (unchanged) |
| `guests.setup` (new) | Sources, segments, geographic segments, company and agent profiles | Admin, Manager |

## 2. How ID documents are stored securely

### Number

Three values are stored for each number.

**The encrypted number.**
- Encrypted in the application with **AES-256-GCM** (`System.Security.Cryptography.AesGcm`, built into .NET, no new package).
- Stored as `bytea`, laid out as `keyId | nonce (12 bytes) | ciphertext | tag (16 bytes)`.
- The document id is bound as associated data. A ciphertext copied into another row fails to decrypt.

**The matching hash.**
- `number_hash` = HMAC-SHA256(document type + issuing country + number with spaces and dashes removed, upper-cased), using a **separate** HMAC key.
- It drives duplicate matching and ID search without decrypting anything.
- It has a unique index per property and document type. The same passport cannot be stored twice in one property, though it can belong to a guest who is later merged.

**The masked number.**
- Stored as plain text: the last 4 characters with bullets in front (`•••••1234`).
- This is what the API and UI show.

### Keys

- **Where they live:** config `Encryption:Keys:<id>` (32 bytes, base64), `Encryption:ActiveKeyId` and `Encryption:HmacKey`. They come from user-secrets locally and environment variables elsewhere, never from `appsettings`.
- **Development:** has a dev-only key, like the JWT signing key. Startup fails outside Development if the keys are missing or shorter than 32 bytes.
- **Rotation:** each value records its key id, so old keys stay readable while new writes use the active key. A re-encrypt job is left for later; see the open questions.

### Scanned image

- **Storage:** `IDocumentBlobStore`. The implementation for this phase writes to a folder outside `wwwroot` (`Storage:IdDocumentsPath`). An Azure or S3 implementation can replace it later behind the same interface.
- **Encryption:**
  - Each file is encrypted with AES-256-GCM using its own random data key.
  - That data key is wrapped with the master key and stored on the document row.
  - Files are named by a random GUID, so nothing about the guest is in the path.
- **Upload checks:**
  - JPEG, PNG or PDF only, checked by the file's leading bytes, not its extension;
  - at most 5 MB, over a multipart API endpoint;
  - the Web site forwards the file without storing it.
- **Access logging:**
  - Every reveal of a number and every image view or download writes an `audit_logs` row with the new action **`SensitiveRead`** (user, time, IP, correlation id, document id; never the number).
  - It goes through the same insert-only table, inside its own transaction.
- **Download:** served only through `GET /api/v1/guests/{id}/documents/{docId}/image` with `Cache-Control: no-store`.
- **Replacement:** replacing or removing a scan deactivates the document row. The old file is kept until a retention policy is agreed (open question 2).

### Never exposed

- The ciphertext, the hash and the wrapped key are `[AuditIgnore]`. The audit log records the masked number only.
- List and search APIs never return documents. The profile returns `{ type, country, expiry, maskedNumber, hasImage }`.
- Logs never contain the number. The Serilog destructuring policy drops it, and a test checks the log output.

## 3. Duplicate matching rules

A pair of active guests in the same property scores points for each rule it meets. The score is capped at 100.

| Rule | Points |
|---|---|
| Same ID document (same `number_hash`) | **70** |
| Same first and last name (normalised: lower case, accents and punctuation removed, spaces collapsed) **and** same date of birth | **50** |
| Same email (trimmed, lower case; for Gmail, dots and `+tag` removed) | **40** |
| Same phone (digits only; the last 9 digits must match, so `+60 12-345 6789` matches `012 3456789`) | **30** |
| Same name with no date of birth on one or both | **15** |
| First and last name swapped, with the same date of birth | **40** (instead of the 50) |

**Score bands**
- **≥ 70:** likely duplicate.
- **40–69:** possible duplicate.
- **Below 40:** not shown.

A single matching email or phone alone (40 or 30) is therefore only "possible", or hidden. Families often share an email or phone number.

**When duplicates are checked**
- **Creating a guest:** the API returns the matches scoring 40 or more as a warning (`possibleDuplicates`), and the UI shows them before saving. Saving goes ahead anyway; nothing is blocked.
- **Review queue:** `GET /api/v1/guests/duplicates` is paged and runs in the database. It is a union of self-joins on the indexed normalised columns, grouped by pair and scored in SQL.

**Not a duplicate.** A pair marked "not a duplicate" is saved in `guest_duplicate_dismissals` and does not reappear. Changing either guest's matching fields does not bring it back either; see open question 4.

## 4. Merge

- **Request:** `POST /api/v1/guests/{survivorId}/merge` with `{ mergedGuestId, fieldChoices }`, which picks per field whether to keep the survivor's value or take the other's. Requires `guests.merge`, and both guests must be active and in the selected property.
- **Done in one transaction**, entirely through EF, so the audit interceptor sees every row:
  - **Moved to the survivor:** ID documents, phones, preferences (exact duplicates are dropped), communication log, loyalty notes and the company link.
  - **Loyalty:** the higher tier is kept, and points are added together.
  - **The merged guest:** set inactive, with `MergedIntoGuestId`, `MergedAtUtc` and `MergedBy`.
- **Later modules:** reservations, folios and so on implement `IGuestMergeParticipant`, which re-points their rows. Phase 3 ships the interface and the guest's own children.
- **Audit:** the normal Update rows for every moved child, plus a summary row with the new action **`Merge`**. That row holds both guest ids, the fields taken from each, and the counts of moved rows.
- **Reading a merged guest:** `GET /guests/{mergedId}` still works, so old links don't break. It returns the guest with `mergedIntoGuestId`, and the Web redirects to the survivor. There is no un-merge; see open question 3.

## 5. API (all need `X-Property-Id`)

**Guests**
- `GET/POST /api/v1/guests` and `GET/PUT /api/v1/guests/{id}`
  - Search with `search` (name, email, phone), `idNumber` (exact, matched by hash), `companyId`, `vipLevel`, `isActive`.
  - Sort by `lastName`, `firstName`, `createdAt` or `vipLevel`.

**Guest children**
- `.../guests/{id}/documents`: GET, POST (multipart), PUT, and POST `{docId}/deactivate`.
- `.../guests/{id}/documents/{docId}/number` and `.../image`: require `guests.identity.read`; every call is logged.
- `.../guests/{id}/preferences`: GET, POST and `{prefId}/deactivate`. Preferences are deactivated, never deleted (global rule 3).
- `.../guests/{id}/communications`: GET (paged) and POST.
- `.../guests/{id}/loyalty`: PUT, plus `.../loyalty-notes` with GET, POST and deactivate.
- `.../guests/{id}/stays`.

**Duplicates and merge**
- `GET /api/v1/guests/duplicates`.
- `POST /api/v1/guests/duplicates/dismiss`.
- `POST /api/v1/guests/{id}/merge`.

**Setup** (CRUD and paged lists for each)
- `/api/v1/sources-of-business`
- `/api/v1/business-segments`
- `/api/v1/geographical-segments`
- `/api/v1/companies`

## 6. Defaults to approve

1. **Guests belong to one property**, like everything else (global rule 4). A guest seen at two hotels has two profiles. Sharing profiles across a chain needs a cross-property design; see open question 1.
2. **Lookups are created for every new property,** not only in the demo seed.
3. **Required fields:** first name and last name. At least one contact (email or phone) is also required, unless the guest is flagged "walk-in / no contact".
4. **Nationality and date of birth are optional** on the profile. Check-in in Phase 6 can require them.
5. **Encryption:**
   - AES-256-GCM in the application, plus an HMAC hash for matching, with dev-only keys in Development and keys from secrets elsewhere;
   - no PostgreSQL `pgcrypto`, so the database never sees the key.
6. **Images** go in a local encrypted folder for now, behind `IDocumentBlobStore`.
7. **Duplicate scores and bands** as in section 3.
8. **Merge:** one pair at a time; the survivor's values win unless you pick the other's; no un-merge.
9. **Communication log** and **loyalty notes** are append-only. Notes can be deactivated.
10. **Allergy and diet preferences** count as personal data. They are shown only to users with `guests.read`, which every guest screen already requires.
11. **New audit actions:** `Merge` and `SensitiveRead`.
12. **Demo data:**
    - about 40 guests;
    - 3 companies and 2 travel agents;
    - preferences, log entries and loyalty;
    - 3 deliberate duplicate pairs (one each for email, ID and name + date of birth);
    - ID numbers encrypted with the dev key.

## 7. Tests (STEP 3)

**Unit tests**
- Duplicate scoring: each rule, the bands, the email and phone normalisation, the name swap, and family members sharing an email.
- Encryption: round-trip, tampering detected, wrong key id, and associated-data binding.
- Masking, and checking file types by their leading bytes.

**Integration tests (PostgreSQL)**
- **Encryption at rest:** read `guest_identity_documents` with raw SQL and confirm the plain number appears nowhere, in neither the row nor `audit_logs`. The API returns the masked number, and the full number only with `guests.identity.read`, which writes a `SensitiveRead` row.
- **Merge:** children are moved, the merged guest is inactive with `MergedIntoGuestId`, and the Merge and Update audit rows are present. It needs `guests.merge` (403 without it) and respects property isolation.
- **Duplicate queue:** finds the seeded pairs with the expected scores, and a dismissed pair disappears.
- **Lookups:** codes are unique and a country can't be in two geographic segments.
- **Image upload:** a wrong file type is rejected, and downloading is logged.

**Web:** every Guests screen and form renders, through the API.

## 8. Open questions (defaults above apply if not answered)

1. **Shared guest profiles across a hotel chain:** is this wanted later? It changes rule 4 for guests.
2. **ID retention:** how long should ID scans and numbers be kept after the last stay (PDPA)? For now there is no automatic purge.
3. **Un-merge:** is it ever needed? It would mean recording every moved row so the move can be reversed.
4. **Dismissed duplicates:** should a dismissed pair come back if either guest's email, phone or ID changes?
