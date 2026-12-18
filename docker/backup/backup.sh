#!/bin/bash
# Nightly backup job (docker-compose.prod.yml, service "backup"). See docs/operations/BACKUP_AND_RESTORE.md.
#  - pg_dump in custom format (compressed; restore with pg_restore, table by table if needed)
#  - the blob volume (encrypted ID scans and night-audit report packs)
#  - the Web's Data Protection keys (without them, everyone signs in again after a restore; nothing else is lost)
# Daily copies are kept BACKUP_KEEP_DAYS days; the Sunday copy is kept BACKUP_KEEP_WEEKS weeks.
set -euo pipefail
: "${PGHOST:?}" "${PGUSER:?}" "${PGPASSWORD:?}"
PGDATABASE="${PGDATABASE:-pms}"
TARGET="${BACKUP_DIR:-/backups}"
AT="${BACKUP_AT:-02:30}"            # UTC
KEEP_DAYS="${BACKUP_KEEP_DAYS:-14}"
KEEP_WEEKS="${BACKUP_KEEP_WEEKS:-8}"

run_backup() {
  local stamp dir
  stamp="$(date -u +%Y%m%dT%H%M%SZ)"
  dir="$TARGET/daily/$stamp"
  mkdir -p "$dir"
  pg_dump --format=custom --no-owner --file="$dir/pms.dump" "$PGDATABASE"
  pg_restore --list "$dir/pms.dump" > /dev/null        # the dump is readable
  tar -C /data/blobs -czf "$dir/blobs.tar.gz" .
  tar -C /data/keys -czf "$dir/web-keys.tar.gz" .
  (cd "$dir" && sha256sum pms.dump blobs.tar.gz web-keys.tar.gz > SHA256SUMS)
  if [ "$(date -u +%u)" = "7" ]; then mkdir -p "$TARGET/weekly" && cp -r "$dir" "$TARGET/weekly/$stamp"; fi
  find "$TARGET/daily" -mindepth 1 -maxdepth 1 -type d -mtime "+$KEEP_DAYS" -exec rm -rf {} +
  find "$TARGET/weekly" -mindepth 1 -maxdepth 1 -type d -mtime "+$((KEEP_WEEKS * 7))" -exec rm -rf {} + 2>/dev/null || true
  echo "$(date -u +%FT%TZ) backup $stamp done ($(du -sh "$dir" | cut -f1))"
}

if [ "${1:-}" = "now" ]; then run_backup; exit 0; fi

while true; do
  now=$(date -u +%s)
  next=$(date -u -d "today $AT" +%s)
  [ "$next" -le "$now" ] && next=$(date -u -d "tomorrow $AT" +%s)
  echo "$(date -u +%FT%TZ) next backup at $(date -u -d "@$next" +%FT%TZ)"
  sleep $((next - now))
  run_backup || echo "$(date -u +%FT%TZ) BACKUP FAILED" >&2
done
