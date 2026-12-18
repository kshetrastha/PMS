#!/bin/bash
# Production database roles. Runs once, when the data volume is first created (docker-entrypoint-initdb.d).
# Passwords come from the environment (.env), never from this file:
#   pms_owner  owns the schema; used only by the migration job and backups
#   pms_app    the API's runtime role: data only (DML), and no UPDATE/DELETE/TRUNCATE on insert-only tables (revoked by migrations)
set -euo pipefail
: "${PMS_OWNER_PASSWORD:?PMS_OWNER_PASSWORD is required}"
: "${PMS_APP_PASSWORD:?PMS_APP_PASSWORD is required}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres \
     -v owner_pw="$PMS_OWNER_PASSWORD" -v app_pw="$PMS_APP_PASSWORD" <<'SQL'
CREATE ROLE pms_owner LOGIN PASSWORD :'owner_pw';
CREATE ROLE pms_app   LOGIN PASSWORD :'app_pw' NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;
CREATE DATABASE pms OWNER pms_owner;
SQL

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname pms <<'SQL'
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE, CREATE ON SCHEMA public TO pms_owner;
GRANT USAGE ON SCHEMA public TO pms_app;
ALTER DEFAULT PRIVILEGES FOR ROLE pms_owner IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO pms_app;
ALTER DEFAULT PRIVILEGES FOR ROLE pms_owner IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO pms_app;
ALTER DEFAULT PRIVILEGES FOR ROLE pms_owner IN SCHEMA public GRANT EXECUTE ON FUNCTIONS TO pms_app;
SQL
