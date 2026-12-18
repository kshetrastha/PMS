-- Runs once, when the container's data volume is first created.
-- Development passwords only. In other environments create these roles with secrets from your vault.

CREATE ROLE pms_owner LOGIN PASSWORD 'pms_owner_dev';
CREATE ROLE pms_app   LOGIN PASSWORD 'pms_app_dev' NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;

CREATE DATABASE pms OWNER pms_owner;

\connect pms

-- Only the owner creates objects in the schema.
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE, CREATE ON SCHEMA public TO pms_owner;
GRANT USAGE ON SCHEMA public TO pms_app;

-- Tables the owner creates later (migrations) are usable by the runtime role.
-- Individual migrations then REVOKE what must stay immutable (see MigrationBuilderExtensions.MakeInsertOnly).
ALTER DEFAULT PRIVILEGES FOR ROLE pms_owner IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO pms_app;
ALTER DEFAULT PRIVILEGES FOR ROLE pms_owner IN SCHEMA public
    GRANT USAGE, SELECT ON SEQUENCES TO pms_app;
ALTER DEFAULT PRIVILEGES FOR ROLE pms_owner IN SCHEMA public
    GRANT EXECUTE ON FUNCTIONS TO pms_app;
