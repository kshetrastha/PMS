# PMS: hotel property management system

Reservations, front desk, rates, billing, housekeeping, night audit and reports for one or more hotels. ASP.NET Core 10 and PostgreSQL 18.

- **Pms.Api** holds all business rules, data access and permissions (`/api/v1`, Swagger).
- **Pms.Web** is the browser interface. It only calls the API.

More detail: [architecture](docs/ARCHITECTURE.md), [build plan](docs/PMS_BUILD_PLAN.md), [progress](docs/PROGRESS.md), [user guides](docs/guides/), [deployment](docs/operations/DEPLOYMENT.md).

## Set up

You need the .NET 10 SDK or later, and PostgreSQL 18 (or Docker, to run it). The first build downloads the client libraries, so it needs the network once.

1. Build:

   ```powershell
   dotnet build Pms.slnx
   ```

2. Start PostgreSQL on `localhost:5433`:

   ```powershell
   docker compose up -d
   ```

   To use a PostgreSQL server of your own, set the connection instead:

   ```powershell
   dotnet user-secrets set "ConnectionStrings:Pms" "Host=localhost;Port=5432;Database=pms;Username=<user>;Password=<password>" --project src/Pms.Api
   ```

3. Choose the first administrator's password (at least 12 characters):

   ```powershell
   dotnet user-secrets set "Seed:AdminPassword" "<password>" --project src/Pms.Api
   ```

4. Start the API. In Development it creates or updates the database and adds demo data:

   ```powershell
   dotnet run --project src/Pms.Api
   ```

5. In a second terminal, start the website:

   ```powershell
   dotnet run --project src/Pms.Web
   ```

Open https://localhost:7101 and sign in as `admin`. The calendar is **Front desk › Stay View**. Swagger is at https://localhost:7201/swagger.

**Upgrading a database that already holds bookings.** The `StayView` migration makes PostgreSQL refuse overlapping stays in one room. If existing data already overlaps, the migration stops, changes nothing and lists the rooms and bookings. Move one booking of each pair to another room, then run it again. Back up first ([BACKUP_AND_RESTORE.md](docs/operations/BACKUP_AND_RESTORE.md)).

## Environment variables

Any setting can be an environment variable: write `__` for `:`, for example `ConnectionStrings__Pms`. These are the ones you are most likely to need. The full list is in [CONFIGURATION.md](docs/operations/CONFIGURATION.md).

| Variable | For | Purpose |
|---|---|---|
| `ConnectionStrings__Pms` | API | Database connection. **Secret.** |
| `Jwt__SigningKey` | API | Signs access tokens; at least 32 bytes. **Secret.** Development has its own key. |
| `Encryption__Keys__<id>`, `Encryption__ActiveKeyId`, `Encryption__HmacKey` | API | Encrypt ID numbers and photos. **Secret.** Development has its own keys. |
| `Storage__IdDocumentsPath` | API | Private folder for encrypted ID photos. |
| `Seed__AdminUserName`, `Seed__AdminPassword` | API | Create the first administrator. The password is **secret**. |
| `Seed__DemoData`, `Seed__DemoReservations` | API | Demo rooms, rates, guests, bookings and calendar entries. Never in production. |
| `Cors__AllowedOrigins__0` | API | Address of the website, for live updates. |
| `Api__BaseUrl`, `Api__PublicUrl` | Web | Where the server, and the browser, reach the API. |
| `PMS_TEST_POSTGRES` | tests | PostgreSQL server for the tests, when Docker is not available. |
| `PMS_E2E_CHANNEL` | tests | Browser for the browser tests: `msedge` (default) or `chrome`. |

Keep secrets in user-secrets or environment variables, never in `appsettings` files.

**Currency, time zone and tax** are not environment variables. Each hotel has its own: currency and time zone under **Administration › Properties**, tax rates under **Rates › Taxes and charges**.

## Tests

```powershell
dotnet test --solution Pms.slnx
```

Or one suite at a time:

```powershell
dotnet test --project tests/Pms.UnitTests
```

```powershell
dotnet test --project tests/Pms.IntegrationTests
```

```powershell
dotnet test --project tests/Pms.E2ETests
```

| Suite | Needs | Covers |
|---|---|---|
| Unit | nothing | Business rules, prices, architecture rules |
| Integration | PostgreSQL | API and web pages against a real database, permissions, simultaneous bookings |
| E2E | PostgreSQL and Microsoft Edge (or Chrome) | Stay View in a real browser, including dragging, touch and keyboard |

The database tests start PostgreSQL in Docker. Without Docker, point `PMS_TEST_POSTGRES` at a server where the user may create databases. They create databases named `pms_it_*`, delete them afterwards, and never touch your own.

There is no separate lint step: the compiler's nullable and analyzer checks do that job, and CI treats every warning as an error:

```powershell
dotnet build Pms.slnx -warnaserror
```
