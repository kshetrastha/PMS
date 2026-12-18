using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Phase 10 (P2): trigram indexes for the search boxes. Reservation and guest searches use LIKE '%term%', which a B-tree cannot
    /// serve; with 55,000 reservations a name search took 245 ms and grew with the table. pg_trgm is a trusted extension, so the
    /// database owner (pms_owner) can create it. Expression indexes are SQL only, so the model snapshot does not change.
    /// Also indexes the audit log's search columns (record id, correlation id) for Admin › Audit log.
    /// </summary>
    public partial class SearchIndexes : Migration
    {
        private static readonly (string Name, string Sql)[] Indexes =
        [
            ("ix_guests_first_name_key_trgm", "guests USING gin (first_name_key gin_trgm_ops)"),
            ("ix_guests_last_name_key_trgm", "guests USING gin (last_name_key gin_trgm_ops)"),
            ("ix_guests_full_name_key_trgm", "guests USING gin (((first_name_key || ' ') || last_name_key) gin_trgm_ops)"),
            ("ix_guests_reverse_name_key_trgm", "guests USING gin (((last_name_key || ' ') || first_name_key) gin_trgm_ops)"),
            ("ix_guests_email_trgm", "guests USING gin (email gin_trgm_ops)"),
            ("ix_guest_phones_number_key_trgm", "guest_phones USING gin (number_key gin_trgm_ops)"),
            ("ix_reservations_confirmation_number_trgm", "reservations USING gin (lower(confirmation_number) gin_trgm_ops)"),
            ("ix_reservations_external_reference_trgm", "reservations USING gin (lower(external_reference) gin_trgm_ops) WHERE external_reference IS NOT NULL"),
            ("ix_audit_logs_entity_id", "audit_logs (entity_id)"),
            ("ix_audit_logs_correlation_id", "audit_logs (correlation_id) WHERE correlation_id IS NOT NULL"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS pg_trgm;");
            foreach (var (name, sql) in Indexes)
                migrationBuilder.Sql($"CREATE INDEX IF NOT EXISTS {name} ON {sql};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (name, _) in Indexes)
                migrationBuilder.Sql($"DROP INDEX IF EXISTS {name};");
            // The extension stays: other database objects may use it, and dropping it needs the owner anyway.
        }
    }
}
