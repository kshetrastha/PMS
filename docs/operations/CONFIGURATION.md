# Configuration reference

Every setting the two hosts read, which host reads it, and whether it is a secret.

## Where settings come from

ASP.NET Core reads the sources below in this order; a later source overrides an earlier one:

1. `appsettings.json`
2. `appsettings.<Environment>.json`
3. user-secrets (Development only)
4. environment variables
5. the command line

In an environment variable, `:` becomes a double underscore: `ConnectionStrings:Pms` is `ConnectionStrings__Pms`, and `Cors:AllowedOrigins:0` is `Cors__AllowedOrigins__0`.

**Production (finding S6).**
- Secrets come from environment variables only: in `docker-compose.prod.yml` they are read from `.env`, which is git-ignored.
- The API image replaces the repository's `appsettings.json` with `docker/appsettings.api.json`, which holds no secret.
- `.dockerignore` keeps `appsettings.Development.json` and every local settings file out of the images.
- The repository's development settings hold a local database password and a development admin password. These are for the developer's machine only. **Never reuse them anywhere else**, and change them if the repository is ever shared.

**Generating secrets.**
- `openssl rand -base64 48` for passwords and the JWT signing key.
- `openssl rand -base64 32` for the encryption and HMAC keys, which must be exactly 32 bytes.
- Keep a copy of every key in the hotel's password vault. If the encryption keys are lost, guest identity data cannot be read back.

## Pms.Api

### Database

| Key | Secret | Default | Purpose |
|---|---|---|---|
| `ConnectionStrings:Pms` | **yes** | none | The runtime connection. In production this is the restricted role `pms_app`. It has data rights only, and no UPDATE, DELETE or TRUNCATE on insert-only tables. |
| `ConnectionStrings:PmsMigrations` | **yes** | none | Optional owner connection (`pms_owner`) used only by `--migrate` and `Database:MigrateOnStartup` to apply migrations. When it is not set, migrations use `ConnectionStrings:Pms`. |
| `Database:MigrateOnStartup` | no | `false` (`true` in Development) | Apply migrations and seed when the API starts. In production, run the release job `dotnet Pms.Api.dll --migrate` instead. |
| `Database:RequireRestrictedRole` | no | `false` | When `true`, the API refuses to start if its runtime role is a superuser or owns the tables, because revoked privileges would not protect the financial tables. When `false`, it only logs a warning outside Development. Production sets `true`. |

### Sign-in and tokens

| Key | Secret | Default | Purpose |
|---|---|---|---|
| `Jwt:SigningKey` | **yes** | dev-only key in Development | HMAC key for access tokens, at least 32 bytes. Changing it signs everyone out. |
| `Jwt:Issuer`, `Jwt:Audience` | no | `pms`, `pms-api` | Token issuer and audience. |
| `Jwt:AccessTokenMinutes` | no | `15` | Access token lifetime. |
| `Jwt:RefreshTokenHours` | no | `12` | Refresh token lifetime. Tokens rotate on every use. |
| `Jwt:ClockSkewSeconds` | no | `30` | Allowed clock difference. |
| `RateLimits:LoginPerMinute` | no | `10` | Sign-in attempts per client address per minute. Over the limit, the API answers 429 `rate_limited` (finding S3). |
| `RateLimits:RefreshPerMinute` | no | `60` | Token refreshes per client address per minute. |
| `RateLimits:ChangePasswordPerMinute` | no | `5` | Password changes per client address per minute. |

### Guest data protection

| Key | Secret | Default | Purpose |
|---|---|---|---|
| `Encryption:Keys:<id>` | **yes** | dev-only keys in Development | AES-256 keys (base64, 32 bytes) for identity numbers and document scans. Keep old keys after a rotation: rows encrypted with them still need them. |
| `Encryption:ActiveKeyId` | no | none | The key id used for new data. |
| `Encryption:HmacKey` | **yes** | dev-only key in Development | Key for the searchable identity-number hash (base64, at least 32 bytes). Never change it once data exists. |
| `Storage:IdDocumentsPath` | no | `App_Data/id-documents` (image: `/data/blobs`) | Folder for encrypted ID scans and night-audit report packs. Back it up together with the database. |

### Network

| Key | Secret | Default | Purpose |
|---|---|---|---|
| `Cors:AllowedOrigins` | no | none | The Web's public origin, for example `https://pms.example.com`. Only the live room-status hub allows cross-origin calls. |
| `ForwardedHeaders:KnownProxies` | no | none | Addresses allowed to send `X-Forwarded-For` (the reverse proxy and Pms.Web). Without this, rate limits and the audit log's IP address see the proxy, not the client (finding S4). |
| `ForwardedHeaders:KnownNetworks` | no | none | The same, as networks (CIDR). The compose file trusts its internal network, `172.30.0.0/24`. |
| `ForwardedHeaders:ForwardLimit` | no | `2` | How many proxy hops to unwrap: browser → Web → API, or vendor → proxy → API. |
| `ForwardedHeaders:AllowedHosts` | no | any | Values allowed in `X-Forwarded-Host`. |
| `AllowedHosts` | no | `*` | Host header filter. |

### Interfaces and background jobs

| Key | Secret | Default | Purpose |
|---|---|---|---|
| `Interfaces:IbeReadsPerMinute` | no | `60` | Booking-engine availability calls per API key per minute. |
| `Interfaces:IbeWritesPerMinute` | no | `10` | Booking-engine booking calls per API key per minute. |
| `Integrations:AllowPrivateTargets` | no | `true` in Development only | Lets interface endpoints point at private or loopback addresses. When `false`, outgoing interface calls to private, loopback, link-local or metadata addresses are refused at connect time, and redirects are not followed (finding S5). |
| `Jobs:Enabled` | no | `true` | Background jobs: hold expiry, waitlist, no-shows and the interface outbox. The migration job turns them off. |
| `Jobs:TickSeconds` | no | `30` | How often the jobs run. |

### First-start seed

Seeding is idempotent and runs with `--migrate` or `MigrateOnStartup`.

| Key | Secret | Default | Purpose |
|---|---|---|---|
| `Seed:AdminUserName` | no | none | Creates the first administrator if no user exists. |
| `Seed:AdminPassword` | **yes** | none | That administrator's password, at least 12 characters. Remove it after the first start and change the password in the application. |
| `Seed:AdminEmail` | no | `admin@localhost` | |
| `Seed:DefaultPropertyCode`, `Seed:DefaultPropertyName`, `Seed:DefaultTimeZoneId`, `Seed:DefaultCurrencyCode` | no | none, `Main Hotel`, `Asia/Kuala_Lumpur`, `MYR` | The first property. The time zone must be an IANA id; the image includes tzdata. |
| `Seed:DemoData`, `Seed:DemoReservations` | no | `false`, `true` | Demo rooms, rates, guests and bookings. **Never in production.** |

### Logging

| Key | Secret | Default | Purpose |
|---|---|---|---|
| `Serilog:MinimumLevel:*` | no | Information; Microsoft and System at Warning | Log levels. Logs are compact JSON on stdout and contain no personal data, tokens or card data (global rule 11). |

## Pms.Web

The Web has no database and no secrets.

| Key | Secret | Default | Purpose |
|---|---|---|---|
| `Api:BaseUrl` | no | `https://localhost:7201/` | Where the Web server reaches the API. In compose: `http://api:8080/`. |
| `Api:PublicUrl` | no | `Api:BaseUrl` | Where the **browser** reaches the API, used only for the live room-status hub. In compose: `https://<PMS_API_HOST>`. It also goes into the Content-Security-Policy `connect-src`. |
| `Api:TimeoutSeconds` | no | `30` | Timeout for API calls. |
| `DataProtection:KeysPath` | no | none (image: `/data/keys`) | Folder for the keys that encrypt the sign-in cookie. Without a persistent folder, every restart signs everyone out, and two Web instances cannot share sessions (finding S1). Mount a volume and back it up. |
| `ForwardedHeaders:KnownProxies`, `KnownNetworks`, `AllowedHosts` | no | none | As for the API: trust `X-Forwarded-*` only from the reverse proxy. Then the Web passes the real client address on to the API. |
| `ForwardedHeaders:ForwardLimit` | no | `1` | Proxy hops in front of the Web. |
| `Serilog:MinimumLevel:*` | no | as for the API | |

## Container-only variables

| Variable | Used by | Purpose |
|---|---|---|
| `HEALTHCHECK_URL` | both images | Overrides the URL that `--healthcheck` probes. The default is `http://localhost:8080/health/live`. |
| `POSTGRES_PASSWORD`, `PMS_OWNER_PASSWORD`, `PMS_APP_PASSWORD` | db, migrate, api, backup | **Secrets.** The roles are created on the first start by `docker/postgres/prod-init/01-roles.sh`. |
| `BACKUP_AT`, `BACKUP_KEEP_DAYS`, `BACKUP_KEEP_WEEKS`, `BACKUP_PATH` | backup | Time of day (UTC), retention, and target folder: see [BACKUP_AND_RESTORE.md](BACKUP_AND_RESTORE.md). |
| `PMS_WEB_HOST`, `PMS_API_HOST`, `ACME_EMAIL` | proxy | Public host names and the contact for TLS certificates. |

## Health endpoints

| Host | Endpoint | Meaning |
|---|---|---|
| API | `GET /health/live` | The process is running. |
| API | `GET /health/ready` | The database answers. |
| Web | `GET /health/live` | The process is running. |
| Web | `GET /health/ready` | The API's `/health/ready` answers. |

Both images run `--healthcheck` as their Docker `HEALTHCHECK`, which needs no curl in the image.
