# Phase 1 report: property module (doc sections 7, 8(a), 8(b))

Date: 2026-12-16. Status: **done, waiting for review.** Phase 2 has not been started.

Phase 1 adds property settings, room types (with amenities), room attributes and rooms, with out-of-order and out-of-service periods. Everything is built API-first:

- Business rules, validation and authorisation are in Pms.Application and Pms.Api.
- Pms.Web is a Razor UI over the API through typed clients.
- One demo property is seeded with 3 room types and 30 rooms.

## 1. Brief checklist

| Brief item | Where | Notes |
|---|---|---|
| **Property:** address, IANA time zone, currency, check-in, check-out and night-audit cut-off times, contacts, tax numbers | `Domain/Properties/Property.cs`, `Features/Properties/PropertyCommands.cs` | The time zone must be a valid IANA id. The currency must be ISO 4217 and is **locked once room types exist**. A time zone change clears the cached business date. |
| **RoomType:** code, name, description, capacity, base rate, minimum rate, beds, size, sort order, active | `Domain/Rooms/RoomType.cs`, `Features/Rooms/RoomTypeFeatures.cs` | Capacity is a `RoomCapacity` value object with limits. Rates use `Money` in the property currency, and the minimum must not exceed the base rate. **MinimumRate is an ASSUMPTION** (see section 6). |
| **Amenity** and RoomTypeAmenity | `Domain/Rooms/Amenity.cs`, `Features/Rooms/MasterFeatures.cs` | Kept per property. Inactive amenities stay on existing types but cannot be newly added. |
| **RoomAttribute** and RoomRoomAttribute | same files | Same rules as amenities. |
| **Room:** number unique per property, floor, room type, status, notes, active | `Domain/Rooms/Room.cs`, `Features/Rooms/RoomFeatures.cs` | The number is upper-cased and unique per property, including inactive rooms. This is enforced by a unique index, a validator, and 23505 → 409. The floor is an integer: 0 is the ground floor and a negative number is a basement. |
| **OutOfOrder** (not sellable) and **OutOfService** (sellable, flagged); a change needs a reason and a date range and is audited | `Domain/Rooms/RoomStatusPeriod.cs`, `Features/Rooms/RoomStatusFeatures.cs` | Each status is a dated period, and the room's current status is derived from the business date. Overlapping periods are rejected. Releasing a period ends it yesterday, or withdraws it if it has not started. Each change writes a `StatusChange` audit row. |
| Housekeeping and occupancy status | `Room.cs` TODO, `_List.cshtml` TODO | Left for Phase 7, as briefed. |
| **API:** CRUD, permissions, filtering, paging, bulk create | `Pms.Api/Controllers/RoomsControllers.cs`, `PropertiesController.cs` | All lists use `PagedQuery`, a `SortMap` whitelist, and run in the database. Bulk create has a dry run and is all-or-nothing. |
| **UI:** property settings, room types, amenities and attributes, rooms grid by floor with status chips, bulk-create dialog | `Pms.Web/Areas/Admin/...` | See section 2. |
| **Seed:** demo property with 3 room types and about 30 rooms | `Infrastructure/Persistence/Seeding/DemoDataSeeder.cs` | Seeds 8 amenities, 5 attributes, STD/DLX/STE and rooms 101–310 (30 rooms). Runs only when `Seed:DemoData` is true, which is on in Development and in the integration tests. It is idempotent. |
| **Verify:** unique room number per property | `RoomsApiTests.Room_numbers_are_unique_per_property_...` | Covers the API 409, the same number allowed in another property, and the raw database unique index. |
| **Verify:** a room type with active rooms can't be deactivated | `RoomsApiTests`, `WebRoomsTests.Room_type_form_...` | Returns 409 "Room type X still has N active room(s)". The Web form shows the message. |
| **Verify:** out-of-order change is audited | `RoomsApiTests.Out_of_order_...` | Two `StatusChange` rows (set, then release) contain the reason, the `OutOfOrder` status and the release. |
| **Verify:** tests and builds pass | section 5 | 0 warnings; 97 of 97 tests pass. |

### Permissions (approved defaults)

| Permission | Admin | Manager | Front Office | Housekeeping | Accounting |
|---|---|---|---|---|---|
| `rooms.read` (new) | ✓ | ✓ | ✓ | ✓ | ✓ |
| `rooms.manage` (new): room types, amenities, attributes, rooms, bulk | ✓ | ✓ | | | |
| `rooms.outoforder` (existing): set and release status periods | ✓ | ✓ | | ✓ | |
| `property.manage`: settings; create a property also needs access to all properties | ✓ | ✓ | | | |

## 2. Endpoints

### Pms.Api (all need `X-Property-Id` except `GET /properties`)

| Method and route | Permission |
|---|---|
| `GET /api/v1/properties/{id}` | property.manage. `{id}` must be the selected property, otherwise 403. |
| `PUT /api/v1/properties/{id}` | property.manage. Uses the version for concurrency (409). |
| `POST /api/v1/properties` | property.manage, and the user must have access to all properties. |
| `GET/POST /api/v1/room-types`, `GET/PUT /api/v1/room-types/{id}` | read: rooms.read; write: rooms.manage. Filters: search, isActive. Sorts: sortOrder, code, name, baseRate. |
| `GET/POST /api/v1/amenities`, `GET/PUT /api/v1/amenities/{id}` | rooms.read / rooms.manage |
| `GET/POST /api/v1/room-attributes`, `GET/PUT /api/v1/room-attributes/{id}` | rooms.read / rooms.manage |
| `GET/POST /api/v1/rooms`, `GET/PUT /api/v1/rooms/{id}` | rooms.read / rooms.manage. Filters: search, floor, roomTypeId, status (today), attributeId, isActive. Sorts: floor, roomNumber, roomType. |
| `POST /api/v1/rooms/bulk` | rooms.manage. Takes a floor range, a number range, a pattern (`{floor}`, `{n}`, `{nn}`, `{nnn}`) and `dryRun`, with at most 500 rooms. If any number already exists, it returns 409 and creates nothing. |
| `GET /api/v1/rooms/{id}/status-periods` | rooms.read |
| `POST /api/v1/rooms/{id}/status-periods` | rooms.outoforder. Returns 201. |
| `POST /api/v1/rooms/{id}/status-periods/{periodId}/release` | rooms.outoforder. Returns 204. |

### Pms.Web (Admin area; sidebar sections "Property" and "Administration")

| Page | What it does |
|---|---|
| `/Admin/Rooms` | Grid grouped by floor. Each chip is green (in service), red (out of order), amber (out of service) or grey (inactive). Filters: number, floor, type, status today, attribute, active. Modals: New room, Edit, **Bulk create** (preview, then Create), **Status** (history, new period, "Back in service"). |
| `/Admin/RoomTypes` | Paged list (sortable) with an add/edit modal, including an amenities Select2 and the minimum-rate floor. |
| `/Admin/Amenities`, `/Admin/RoomAttributes` | Shared list and modal views. |
| `/Admin/PropertySettings` | Full-page form for the selected property. The currency is read-only once locked. Saving does post-redirect-get with a flash toast. |
| `/Admin/Properties` | Lists the properties you can access. "New property" opens a modal; on success the access token is refreshed so the new property can be selected at once. "Switch and open settings" selects another property. |

New shared Web pieces:
- `this.Flash(msg)`, a TempData toast shown after a redirect.
- `data-pms-reload-page` on a modal trigger.
- Section headings in the sidebar menu.

## 3. Tables (migration `20261216105926_PropertyModule`)

- `properties`: gained the legal name, address, phone, email and website. It also gained the check-in, check-out and night-audit cut-off times; existing rows default to 15:00, 12:00 and 03:00. It also gained the SST, tourism-tax and company registration numbers.
- `room_types`: rates are stored as `numeric(18,2)` plus a `_currency` `char(3)` column. Unique on `(property_id, code)`. Check constraints on capacity and on `minimum_rate <= base_rate`.
- `amenities`, `room_attributes`: unique on `(property_id, code)`.
- `room_type_amenities`, `room_room_attributes`: link rows, the only rows that are ever deleted.
- `rooms`: unique on `(property_id, room_number)`.
- `room_status_periods`: status stored as text, `end_date >= start_date`, and the status may not be `InService`. Rows are never deleted: a release shortens the period or marks it cancelled.

Every table is property-scoped through the EF filter, soft-deletable where it is an entity, and audited by the interceptor.

## 4. How to run

Same commands as Phase 0. On first start in Development, the API applies `PropertyModule` and seeds the demo rooms into the local `pms` database. I checked this on 2026-12-16: the migration applied and the log says "Seeded demo room setup".

```powershell
dotnet run --project src/Pms.Api      # https://localhost:7201/swagger
dotnet run --project src/Pms.Web      # https://localhost:7101/Admin/Rooms
```

To skip the demo data, set `Seed:DemoData` to `false`.

## 5. Test results (2026-12-16)

- `dotnet build Pms.slnx`: **0 warnings, 0 errors.**
- `dotnet test --solution Pms.slnx`: **97 of 97 pass.**
  - 49 unit tests, 22 of them new: RoomCapacity, RoomType rates, RoomStatusPeriod (covers, overlaps, release, audit action), the bulk pattern expander, and the SortMap tie-breakers and whitelist. The architecture and permission-catalogue tests still pass.
  - 48 integration tests against PostgreSQL, 16 of them new:
    - 10 in `RoomsApiTests`: seed and ordering, uniqueness, deactivation guard, validation, out-of-order flow with audit, bulk, masters and concurrency, settings and currency lock, property creation, `property_required`.
    - 6 in `WebRoomsTests`: grid and AJAX partial, bulk preview then create, status dialog then release, room-type errors and deactivation guard, settings page with flash, Front Office read-only plus API 403.
- Manual browser check against the local database:
  - The rooms grid shows the 3 floors and their chips.
  - The bulk preview flagged 101–110 as existing and offered no Create button.
  - The status dialog, the room types list and the settings page rendered correctly.

## 6. Notes, assumptions and known limitations

- **ASSUMPTION: MinimumRate.** The doc does not define it. I treated it as the floor price below which no rate plan or override may sell the type. It is stored now, but nothing enforces it until rates exist in Phase 3.
- **Out-of-order periods** are stored as rows (approved default 3), so the history and the audit trail stay intact.
  - A period may not start before the business date, may cover at most 366 days, and may not overlap another active period on the same room.
  - The overlap check runs in the handler and has **no database-level lock or exclusion constraint**. Two simultaneous requests could, in theory, both pass. A Postgres `EXCLUDE USING gist` constraint can be added later if needed.
- **Deactivating a room** keeps its future status periods. They are harmless because inactive rooms are never sold, but they stay in the history.
- **Room types and reservations:** the deactivation guard checks active rooms only. Future reservations come in Phase 2 or later and will need their own guard.
- **Currency lock:** the currency can't change once any room type exists, including inactive ones, because rates are stored in it.
- **Time zone:** changing it can move the business date by a day. This is allowed (approved default 7) and clears the cached business date.
- **Display:** in a narrow browser window the settings page's time boxes can hide the AM/PM marker. The values are correct.
- Every write goes through the audit interceptor. Audit JSON now stores enums by name, for example `"OutOfOrder"`.

## 7. Open questions

1. Should MinimumRate be enforced as a hard block, or as a warning that a manager can override, once rate plans arrive?
2. Should out-of-order periods be allowed to start in the past, for example to record a room that broke yesterday? Today they can't.
3. Should Housekeeping also get `rooms.manage` for notes and attributes, or stay limited to status changes?
4. Should a room number be reusable after a room is deactivated? Today it stays reserved (approved default 6).
