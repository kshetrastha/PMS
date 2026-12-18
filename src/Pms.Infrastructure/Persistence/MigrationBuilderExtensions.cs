using Microsoft.EntityFrameworkCore.Migrations;

namespace Pms.Infrastructure.Persistence;

public static class MigrationBuilderExtensions
{
    public const string AppRole = "pms_app";

    /// <summary>
    /// Makes a table insert-only at the database level: UPDATE/DELETE/TRUNCATE raise an exception for every role
    /// (including the owner), and the runtime role loses those privileges. Use for audit_logs and all posted financial tables.
    /// </summary>
    public static void MakeInsertOnly(this MigrationBuilder mb, string table)
    {
        mb.Sql("""
            CREATE OR REPLACE FUNCTION pms_block_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              RAISE EXCEPTION 'Table % is insert-only (% blocked)', TG_TABLE_NAME, TG_OP
                USING ERRCODE = 'insufficient_privilege';
            END $$;
            """);
        mb.Sql($"CREATE TRIGGER trg_{table}_no_update_delete BEFORE UPDATE OR DELETE ON {table} FOR EACH ROW EXECUTE FUNCTION pms_block_mutation();");
        mb.Sql($"CREATE TRIGGER trg_{table}_no_truncate BEFORE TRUNCATE ON {table} FOR EACH STATEMENT EXECUTE FUNCTION pms_block_mutation();");
        mb.Sql($"""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{AppRole}') THEN
                REVOKE UPDATE, DELETE, TRUNCATE ON {table} FROM {AppRole};
              END IF;
            END $$;
            """);
    }

    public static void DropInsertOnly(this MigrationBuilder mb, string table)
    {
        mb.Sql($"DROP TRIGGER IF EXISTS trg_{table}_no_update_delete ON {table};");
        mb.Sql($"DROP TRIGGER IF EXISTS trg_{table}_no_truncate ON {table};");
    }
}
