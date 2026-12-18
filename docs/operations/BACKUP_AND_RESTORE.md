# Backup and restore

## What must be backed up

| What | Where | Why |
|---|---|---|
| Database `pms` | volume `db-data` | All business data: reservations, guests, folios, invoices, audit log. |
| Blob store | volume `blobs` (`/data/blobs`) | Encrypted ID-document scans and night-audit report packs. The database refers to them by name. |
| Web Data Protection keys | volume `web-keys` (`/data/keys`) | Sign-in cookies. Losing them only signs everyone out. |
| `.env` | server | All secrets, including the **encryption keys**. Without them, identity numbers and scans cannot be decrypted. Keep it in the password vault, **not** with the backups. |

## Nightly job

The `backup` service in `docker-compose.prod.yml` runs `docker/backup/backup.sh` every day at `BACKUP_AT` (UTC, default 02:30). Pick a time after the night audit.

Each run writes `backups/daily/<UTC timestamp>/`:
- `pms.dump`: `pg_dump --format=custom`, compressed. The job checks it by listing it with `pg_restore --list`.
- `blobs.tar.gz` and `web-keys.tar.gz`.
- `SHA256SUMS`.

**Retention:**
- Daily copies are kept for `BACKUP_KEEP_DAYS` (default 14).
- Sunday's copy is also kept under `backups/weekly/` for `BACKUP_KEEP_WEEKS` weeks (default 8).

**Off-site copy.** `./backups` is on the same server. Copy it somewhere else every day, for example with `rclone` or `restic` to object storage with versioning turned on. Encrypt it on the way: the dump contains personal data. The ID scans are already encrypted with the application's keys.

**Manual backup** (always before an upgrade):

```bash
docker compose -f docker-compose.prod.yml run --rm backup bash /backup.sh now
```

**Monitoring.** `docker compose -f docker-compose.prod.yml logs backup` shows a "backup … done" line per day. Alert on "BACKUP FAILED", or on a missing daily folder.

## Restore

### Restoring the whole system

Use this after losing the server, or to roll back an upgrade.

1. Stop the application, but keep the database running:
   ```bash
   docker compose -f docker-compose.prod.yml stop proxy web api backup
   ```
2. Check the backup:
   ```bash
   cd backups/daily/<stamp> && sha256sum -c SHA256SUMS
   ```
3. Recreate an empty database, then restore it as `pms_owner`:
   ```bash
   docker compose -f docker-compose.prod.yml exec db psql -U postgres -c "DROP DATABASE IF EXISTS pms WITH (FORCE);" -c "CREATE DATABASE pms OWNER pms_owner;"
   docker compose -f docker-compose.prod.yml exec db psql -U postgres -d pms -c "REVOKE CREATE ON SCHEMA public FROM PUBLIC; GRANT USAGE, CREATE ON SCHEMA public TO pms_owner; GRANT USAGE ON SCHEMA public TO pms_app;"
   docker compose -f docker-compose.prod.yml cp backups/daily/<stamp>/pms.dump db:/tmp/pms.dump
   docker compose -f docker-compose.prod.yml exec db pg_restore -U pms_owner -d pms --no-owner --exit-on-error /tmp/pms.dump
   ```
   The dump keeps the GRANTs and REVOKEs that the migrations made, so `pms_app` gets the same rights as before. The insert-only triggers come back with the tables.
4. Restore the files. The `blobs` volume is mounted read-only in the backup service, so use a throw-away container:
   ```bash
   docker run --rm -v pms_blobs:/data/blobs -v "$PWD/backups/daily/<stamp>":/b debian:bookworm-slim \
     sh -c "rm -rf /data/blobs/* && tar -C /data/blobs -xzf /b/blobs.tar.gz && chown -R 1654 /data/blobs"
   docker run --rm -v pms_web-keys:/data/keys -v "$PWD/backups/daily/<stamp>":/b debian:bookworm-slim \
     sh -c "rm -rf /data/keys/* && tar -C /data/keys -xzf /b/web-keys.tar.gz && chown -R 1654 /data/keys"
   ```
   1654 is the `app` user of the .NET images.
5. Start the stack again: `docker compose -f docker-compose.prod.yml up -d`. The migrate job brings an older backup up to the current schema.
6. **Check that the restore worked:**
   - `/health/ready` is healthy.
   - Sign in.
   - Open a folio and an invoice PDF.
   - Open a guest's ID document. This proves that the blob store and the encryption keys match.
   - The business date matches the last night audit.

**Recovery point.** A restore loses everything after the backup. Tell the front office the backup time, and have them re-enter that day's activity from the paper trail. Night-audit packs and shift reports help here.

### Restoring one table or one record

To investigate, restore into a separate database and copy out what you need. Never write to the insert-only financial tables by hand: correct them in the application with void or adjustment entries.

```bash
docker compose -f docker-compose.prod.yml exec db psql -U postgres -c "CREATE DATABASE pms_restore OWNER pms_owner;"
docker compose -f docker-compose.prod.yml exec db pg_restore -U pms_owner -d pms_restore --no-owner /tmp/pms.dump
# … compare, then: DROP DATABASE pms_restore;
```

## Restore drill

Run a drill **before go-live and every quarter**. Record the date, the backup used, the time taken and the result.

1. On a spare machine, or with a separate compose project name (`docker compose -p pms-drill …`), start the stack with a copy of `.env` and empty volumes.
2. Restore last night's backup as above.
3. Run the checks from step 6 of the full restore. Also compare the trial balance, or the night-audit pack totals, for the last closed day with production.
4. Remove the drill stack and its volumes: `docker compose -p pms-drill down -v`.

**Target times:**
- Restore within 1 hour, using the newest backup.
- Lose at most one day of data. For less, add WAL archiving, for example with pgBackRest. That is outside this release.
