using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GuestProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "business_segments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    deactivated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deactivated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_business_segments", x => x.id);
                    table.ForeignKey(
                        name: "fk_business_segments_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "geographical_segments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    deactivated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deactivated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_geographical_segments", x => x.id);
                    table.ForeignKey(
                        name: "fk_geographical_segments_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "sources_of_business",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    deactivated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deactivated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sources_of_business", x => x.id);
                    table.ForeignKey(
                        name: "fk_sources_of_business_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "geographical_segment_countries",
                columns: table => new
                {
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    segment_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_geographical_segment_countries", x => new { x.property_id, x.country_code });
                    table.ForeignKey(
                        name: "fk_geographical_segment_countries_geographical_segments_segmen",
                        column: x => x.segment_id,
                        principalTable: "geographical_segments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "company_profiles",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    registration_no = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    sst_registration_no = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    iata_number = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    address_line1 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    address_line2 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    city = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    state = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    postcode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    contact_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    contact_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    contact_phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    commission_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    default_source_of_business_id = table.Column<Guid>(type: "uuid", nullable: true),
                    default_business_segment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    deactivated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deactivated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_company_profiles", x => x.id);
                    table.CheckConstraint("ck_company_profiles_commission", "commission_percent IS NULL OR commission_percent BETWEEN 0 AND 100");
                    table.ForeignKey(
                        name: "fk_company_profiles_business_segments_default_business_segment",
                        column: x => x.default_business_segment_id,
                        principalTable: "business_segments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_company_profiles_sources_of_business_default_source_of_busi",
                        column: x => x.default_source_of_business_id,
                        principalTable: "sources_of_business",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "guests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    first_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    last_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    no_contact_details = table.Column<bool>(type: "boolean", nullable: false),
                    address_line1 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    address_line2 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    city = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    state = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    postcode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    nationality_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    date_of_birth = table.Column<DateOnly>(type: "date", nullable: true),
                    language_code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    vip_level = table.Column<int>(type: "integer", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: true),
                    marketing_consent = table.Column<bool>(type: "boolean", nullable: false),
                    marketing_consent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    marketing_consent_source = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    loyalty_tier = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    loyalty_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    loyalty_points = table.Column<int>(type: "integer", nullable: false),
                    first_name_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    last_name_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    email_key = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    deactivated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deactivated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    merged_into_guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    merged_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    merged_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_guests", x => x.id);
                    table.CheckConstraint("ck_guests_loyalty_points", "loyalty_points >= 0");
                    table.CheckConstraint("ck_guests_merge", "merged_into_guest_id IS NULL OR (NOT is_active AND merged_into_guest_id <> id)");
                    table.CheckConstraint("ck_guests_vip_level", "vip_level BETWEEN 0 AND 5");
                    table.ForeignKey(
                        name: "fk_guests_company_profiles_company_id",
                        column: x => x.company_id,
                        principalTable: "company_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_guests_guests_merged_into_guest_id",
                        column: x => x.merged_into_guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_guests_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "communication_log_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    direction = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    logged_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_communication_log_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_communication_log_entries_guests_guest_id",
                        column: x => x.guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "guest_duplicate_dismissals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_a_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_b_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_guest_duplicate_dismissals", x => x.id);
                    table.CheckConstraint("ck_guest_duplicate_dismissals_order", "guest_a_id < guest_b_id");
                    table.ForeignKey(
                        name: "fk_guest_duplicate_dismissals_guests_guest_a_id",
                        column: x => x.guest_a_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_guest_duplicate_dismissals_guests_guest_b_id",
                        column: x => x.guest_b_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "guest_identity_documents",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    issuing_country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    expiry_date = table.Column<DateOnly>(type: "date", nullable: true),
                    number_ciphertext = table.Column<byte[]>(type: "bytea", nullable: false),
                    number_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    masked_number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    image_blob_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    image_content_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    image_size_bytes = table.Column<int>(type: "integer", nullable: true),
                    image_wrapped_key = table.Column<byte[]>(type: "bytea", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    deactivated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deactivated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_guest_identity_documents", x => x.id);
                    table.ForeignKey(
                        name: "fk_guest_identity_documents_guests_guest_id",
                        column: x => x.guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "guest_phones",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    number_key = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    is_primary = table.Column<bool>(type: "boolean", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_guest_phones", x => x.id);
                    table.ForeignKey(
                        name: "fk_guest_phones_guests_guest_id",
                        column: x => x.guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "guest_preferences",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    deactivated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deactivated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_guest_preferences", x => x.id);
                    table.ForeignKey(
                        name: "fk_guest_preferences_guests_guest_id",
                        column: x => x.guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "loyalty_notes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    deactivated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deactivated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_loyalty_notes", x => x.id);
                    table.ForeignKey(
                        name: "fk_loyalty_notes_guests_guest_id",
                        column: x => x.guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_business_segments_property_id",
                table: "business_segments",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_business_segments_property_id_code",
                table: "business_segments",
                columns: new[] { "property_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_communication_log_entries_guest_id_occurred_at_utc",
                table: "communication_log_entries",
                columns: new[] { "guest_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_communication_log_entries_property_id",
                table: "communication_log_entries",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_company_profiles_default_business_segment_id",
                table: "company_profiles",
                column: "default_business_segment_id");

            migrationBuilder.CreateIndex(
                name: "ix_company_profiles_default_source_of_business_id",
                table: "company_profiles",
                column: "default_source_of_business_id");

            migrationBuilder.CreateIndex(
                name: "ix_company_profiles_property_id",
                table: "company_profiles",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_company_profiles_property_id_code",
                table: "company_profiles",
                columns: new[] { "property_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_geographical_segment_countries_property_id",
                table: "geographical_segment_countries",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_geographical_segment_countries_segment_id",
                table: "geographical_segment_countries",
                column: "segment_id");

            migrationBuilder.CreateIndex(
                name: "ix_geographical_segments_property_id",
                table: "geographical_segments",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_geographical_segments_property_id_code",
                table: "geographical_segments",
                columns: new[] { "property_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_guest_duplicate_dismissals_guest_a_id_guest_b_id",
                table: "guest_duplicate_dismissals",
                columns: new[] { "guest_a_id", "guest_b_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_guest_duplicate_dismissals_guest_b_id",
                table: "guest_duplicate_dismissals",
                column: "guest_b_id");

            migrationBuilder.CreateIndex(
                name: "ix_guest_duplicate_dismissals_property_id",
                table: "guest_duplicate_dismissals",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_guest_identity_documents_guest_id_number_hash",
                table: "guest_identity_documents",
                columns: new[] { "guest_id", "number_hash" },
                unique: true,
                filter: "is_active");

            migrationBuilder.CreateIndex(
                name: "ix_guest_identity_documents_property_id",
                table: "guest_identity_documents",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_guest_identity_documents_property_id_number_hash",
                table: "guest_identity_documents",
                columns: new[] { "property_id", "number_hash" });

            migrationBuilder.CreateIndex(
                name: "ix_guest_phones_guest_id",
                table: "guest_phones",
                column: "guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_guest_phones_number_key",
                table: "guest_phones",
                column: "number_key");

            migrationBuilder.CreateIndex(
                name: "ix_guest_preferences_guest_id",
                table: "guest_preferences",
                column: "guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_guest_preferences_property_id",
                table: "guest_preferences",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_guests_company_id",
                table: "guests",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_guests_merged_into_guest_id",
                table: "guests",
                column: "merged_into_guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_guests_property_id",
                table: "guests",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_guests_property_id_email_key",
                table: "guests",
                columns: new[] { "property_id", "email_key" });

            migrationBuilder.CreateIndex(
                name: "ix_guests_property_id_last_name_key_first_name_key",
                table: "guests",
                columns: new[] { "property_id", "last_name_key", "first_name_key" });

            migrationBuilder.CreateIndex(
                name: "ix_loyalty_notes_guest_id",
                table: "loyalty_notes",
                column: "guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_loyalty_notes_property_id",
                table: "loyalty_notes",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_sources_of_business_property_id",
                table: "sources_of_business",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_sources_of_business_property_id_code",
                table: "sources_of_business",
                columns: new[] { "property_id", "code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "communication_log_entries");

            migrationBuilder.DropTable(
                name: "geographical_segment_countries");

            migrationBuilder.DropTable(
                name: "guest_duplicate_dismissals");

            migrationBuilder.DropTable(
                name: "guest_identity_documents");

            migrationBuilder.DropTable(
                name: "guest_phones");

            migrationBuilder.DropTable(
                name: "guest_preferences");

            migrationBuilder.DropTable(
                name: "loyalty_notes");

            migrationBuilder.DropTable(
                name: "geographical_segments");

            migrationBuilder.DropTable(
                name: "guests");

            migrationBuilder.DropTable(
                name: "company_profiles");

            migrationBuilder.DropTable(
                name: "business_segments");

            migrationBuilder.DropTable(
                name: "sources_of_business");
        }
    }
}
