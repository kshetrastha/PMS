# Deployment

The production stack is `docker-compose.prod.yml`, a single server with Docker. For every setting, see [CONFIGURATION.md](CONFIGURATION.md).

## What runs

| Service | Image | Role |
|---|---|---|
| `db` | `postgres:18-bookworm` | PostgreSQL. On the first start, `docker/postgres/prod-init/01-roles.sh` creates two roles and the database: `pms_owner` owns the schema, and `pms_app` is the API's runtime role. |
| `migrate` | `pms-api` | Release job: `--migrate` applies migrations as `pms_owner`, then seeds, then exits. The API starts only after it succeeds. |
| `api` | `pms-api` (`docker/Dockerfile.api`) | The backend. It connects as `pms_app`. With `Database:RequireRestrictedRole=true` it refuses to start as a superuser or owner (finding F1). |
| `web` | `pms-web` (`docker/Dockerfile.web`) | The staff UI. It reaches the API inside the stack network. |
| `proxy` | `caddy:2` | TLS with automatic certificates, and the only published ports (80 and 443). |
| `backup` | `postgres:18-bookworm` | Nightly backups into `./backups`: see [BACKUP_AND_RESTORE.md](BACKUP_AND_RESTORE.md). |

**Both app images:**
- run as the non-root `app` user, on Debian with tzdata;
- listen on port 8080;
- have a Docker `HEALTHCHECK` (`dotnet <app>.dll --healthcheck`, which probes `/health/live`).

**What the proxy exposes.** The proxy serves two host names:
- `PMS_WEB_HOST` is the staff UI.
- `PMS_API_HOST` serves only what outside systems and the browser need: the booking engine (`/api/v1/public/ibe`), vendor interfaces (`/api/v1/interfaces`), webhooks (`/api/v1/webhooks`) and the live room-status hub (`/hubs`). Every other API path answers 404 there.

Staff traffic reaches the API only through the Web. To use Swagger in production, open an SSH tunnel to the server. Do not publish the API's port.

## First installation

1. Install Docker Engine with the compose plugin. Point DNS for both host names at the server, and open ports 80 and 443.
2. Copy the repository, or just these: `docker-compose.prod.yml`, `docker/`, `.env.example` and `src/` (needed to build the images).
3. Create `.env` from `.env.example` and fill in every value.
   - Generate the passwords and keys as `.env.example` describes.
   - Store the encryption keys in the hotel's password vault.
   - **Never** reuse the development passwords from the repository's `appsettings*.json`.
4. Build and start:
   ```bash
   docker compose -f docker-compose.prod.yml up -d --build
   docker compose -f docker-compose.prod.yml ps        # db, api, web, proxy, backup: healthy or running; migrate: exited (0)
   docker compose -f docker-compose.prod.yml logs migrate
   ```
5. Sign in at `https://<PMS_WEB_HOST>` with `SEED_ADMIN_USER`, then change the password straight away under the user menu.
6. Remove `SEED_ADMIN_PASSWORD` from `.env`. It is used only when no user exists yet.
7. Set up the hotel:
   - **Property settings:** time zone, currency, check-in and check-out times, night-audit cut-off, tax numbers.
   - Room types, rooms, rate plans, taxes.
   - **Users:** one per person, with the right role and property.
8. Run a backup and a restore drill before go-live (see the backup runbook).

## Upgrades

```bash
git pull                                                  # or copy the new release
docker compose -f docker-compose.prod.yml run --rm backup bash /backup.sh now   # backup first
docker compose -f docker-compose.prod.yml up -d --build   # migrate runs again, then api and web are replaced
docker compose -f docker-compose.prod.yml ps
```

- **Migrations only add.** Financial tables are insert-only, and no migration deletes posted data.
- **Before a release:**
  - CI checks that the model has no pending changes.
  - CI publishes an idempotent SQL script (`migrations.sql`), so a DBA can review the change.
- **Rolling back an upgrade:**
  1. Stop `api` and `web`.
  2. Restore the backup taken before the upgrade.
  3. Start the previous image tag (`PMS_VERSION`).

## Releases from CI

`.github/workflows/ci.yml` runs on every push and pull request:

1. Restore.
2. Build with warnings as errors.
3. Unit tests, including the architecture rules.
4. Integration tests against a PostgreSQL 18 service.
5. A check for model changes without a migration.
6. The idempotent migration script.
7. A licence check: MIT, Apache or BSD only, and MediatR stays on 12.5.
8. A build of both Docker images.

To publish images to a registry, add a login step and set `push: true`. Then set `PMS_VERSION` on the server and pull instead of building.

## Checks after a deployment

- `https://<PMS_WEB_HOST>/health/ready` returns `Healthy`. It checks the Web, the API and the database.
- Sign in. The dashboard shows the property and the business date.
- Housekeeping › Room status updates live in two browser tabs, which shows that the hub works through the proxy.
- `docker compose -f docker-compose.prod.yml logs api | grep -i "warn\|error"` shows no runtime-role warning.

## Security notes

- Response headers: CSP, nosniff, frame denial, referrer policy and Permissions-Policy on the Web; strict headers and `no-store` on `/api/v1/auth` for the API.
- Rate limits on sign-in, refresh and password changes are per client address. They rely on `ForwardedHeaders:KnownNetworks`, which must name only the proxy's network.
- Interface endpoints cannot point at private or metadata addresses in production (`Integrations:AllowPrivateTargets=false`).
- Logs go to stdout as JSON. Ship them with your log collector; they contain no personal data, tokens or card data.
