using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Pms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Interfaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "guarantee_card_id",
                table: "reservations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "manage_token_hash",
                table: "reservations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "overbooked_by_channel",
                table: "reservations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "sold_on_ibe",
                table: "rate_plans",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "encrypted_signing_secret",
                table: "api_clients",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "api_clients",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "previous_encrypted_signing_secret",
                table: "api_clients",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "previous_secret_valid_until_utc",
                table: "api_clients",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "require_signature",
                table: "api_clients",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "secret_rotated_at_utc",
                table: "api_clients",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "accounting_exports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    export_version = table.Column<int>(type: "integer", nullable: false),
                    adapter = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    total_debit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    total_credit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    lines = table.Column<int>(type: "integer", nullable: false),
                    unmapped_lines = table.Column<int>(type: "integer", nullable: false),
                    warnings = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    posted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_accounting_exports", x => x.id);
                    table.ForeignKey(
                        name: "fk_accounting_exports_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "concierge_vendors",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    contact = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    transaction_code_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("pk_concierge_vendors", x => x.id);
                    table.ForeignKey(
                        name: "fk_concierge_vendors_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_concierge_vendors_transaction_codes_transaction_code_id",
                        column: x => x.transaction_code_id,
                        principalTable: "transaction_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_alerts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    severity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    acknowledged_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    acknowledged_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_alerts", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_alerts_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_integration_alerts_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_configs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    adapter = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    settings_json = table.Column<string>(type: "jsonb", nullable: false),
                    encrypted_credentials = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                    credentials_changed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    encrypted_webhook_secret = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    last_tested_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_test_ok = table.Column<bool>(type: "boolean", nullable: true),
                    last_test_message = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_configs", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_configs_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_inbox",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    config_id = table.Column<Guid>(type: "uuid", nullable: true),
                    api_client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    source = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    external_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    message_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    body_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    payload_json = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    result_status_code = table.Column<int>(type: "integer", nullable: true),
                    result_json = table.Column<string>(type: "text", nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    received_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    processed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    handled_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_inbox", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_inbox_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_logs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    config_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    direction = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    operation = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    path = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    status_code = table.Column<int>(type: "integer", nullable: true),
                    success = table.Column<bool>(type: "boolean", nullable: false),
                    duration_ms = table.Column<long>(type: "bigint", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    request_body = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: true),
                    response_body = table.Column<string>(type: "character varying(8192)", maxLength: 8192, nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    outbox_id = table.Column<Guid>(type: "uuid", nullable: true),
                    inbox_id = table.Column<Guid>(type: "uuid", nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_logs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "outlets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    default_transaction_code_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amounts_include_tax = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("pk_outlets", x => x.id);
                    table.ForeignKey(
                        name: "fk_outlets_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_outlets_transaction_codes_default_transaction_code_id",
                        column: x => x.default_transaction_code_id,
                        principalTable: "transaction_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payment_disputes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    gateway_reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    dispute_reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    folio_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payment_disputes", x => x.id);
                    table.ForeignKey(
                        name: "fk_payment_disputes_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stored_cards",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    adapter = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    encrypted_token = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    brand = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    last4 = table.Column<string>(type: "character(4)", fixedLength: true, maxLength: 4, nullable: true),
                    exp_month = table.Column<int>(type: "integer", nullable: true),
                    exp_year = table.Column<int>(type: "integer", nullable: true),
                    holder_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    removed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stored_cards", x => x.id);
                    table.ForeignKey(
                        name: "fk_stored_cards_guests_guest_id",
                        column: x => x.guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stored_cards_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stored_cards_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "concierge_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    vendor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    service_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    persons = table.Column<int>(type: "integer", nullable: false),
                    details = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    post_to_folio = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    vendor_confirmation = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    external_reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    folio_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_concierge_requests", x => x.id);
                    table.ForeignKey(
                        name: "fk_concierge_requests_concierge_vendors_vendor_id",
                        column: x => x.vendor_id,
                        principalTable: "concierge_vendors",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_concierge_requests_folio_entries_folio_entry_id",
                        column: x => x.folio_entry_id,
                        principalTable: "folio_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_concierge_requests_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_concierge_requests_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "channel_mappings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    config_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    local_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: true),
                    external_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_mappings", x => x.id);
                    table.ForeignKey(
                        name: "fk_channel_mappings_integration_configs_config_id",
                        column: x => x.config_id,
                        principalTable: "integration_configs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_outbox",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    config_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    message_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ordering_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    payload_json = table.Column<string>(type: "jsonb", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_attempt_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    external_reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    sent_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    handled_by = table.Column<Guid>(type: "uuid", nullable: true),
                    handled_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_outbox", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_outbox_integration_configs_config_id",
                        column: x => x.config_id,
                        principalTable: "integration_configs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_integration_outbox_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "outlet_item_mappings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    outlet_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    transaction_code_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outlet_item_mappings", x => x.id);
                    table.ForeignKey(
                        name: "fk_outlet_item_mappings_outlets_outlet_id",
                        column: x => x.outlet_id,
                        principalTable: "outlets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_outlet_item_mappings_transaction_codes_transaction_code_id",
                        column: x => x.transaction_code_id,
                        principalTable: "transaction_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reservations_channel_id_external_reference",
                table: "reservations",
                columns: new[] { "channel_id", "external_reference" },
                filter: "external_reference IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_guarantee_card_id",
                table: "reservations",
                column: "guarantee_card_id");

            migrationBuilder.CreateIndex(
                name: "ix_accounting_exports_property_id",
                table: "accounting_exports",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_accounting_exports_property_id_business_date_export_version",
                table: "accounting_exports",
                columns: new[] { "property_id", "business_date", "export_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_channel_mappings_config_id_kind_external_code",
                table: "channel_mappings",
                columns: new[] { "config_id", "kind", "external_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_channel_mappings_config_id_kind_local_id_room_type_id",
                table: "channel_mappings",
                columns: new[] { "config_id", "kind", "local_id", "room_type_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_channel_mappings_property_id",
                table: "channel_mappings",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_concierge_requests_folio_entry_id",
                table: "concierge_requests",
                column: "folio_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_concierge_requests_property_id",
                table: "concierge_requests",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_concierge_requests_property_id_external_reference",
                table: "concierge_requests",
                columns: new[] { "property_id", "external_reference" },
                unique: true,
                filter: "external_reference IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_concierge_requests_property_id_service_at_utc",
                table: "concierge_requests",
                columns: new[] { "property_id", "service_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_concierge_requests_reservation_id",
                table: "concierge_requests",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_concierge_requests_vendor_id",
                table: "concierge_requests",
                column: "vendor_id");

            migrationBuilder.CreateIndex(
                name: "ix_concierge_vendors_property_id",
                table: "concierge_vendors",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_concierge_vendors_transaction_code_id",
                table: "concierge_vendors",
                column: "transaction_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_alerts_property_id",
                table: "integration_alerts",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_alerts_property_id_acknowledged_at_utc",
                table: "integration_alerts",
                columns: new[] { "property_id", "acknowledged_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_integration_alerts_reservation_id",
                table: "integration_alerts",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_configs_property_id",
                table: "integration_configs",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ux_integration_configs_one_active",
                table: "integration_configs",
                columns: new[] { "property_id", "kind" },
                unique: true,
                filter: "is_active");

            migrationBuilder.CreateIndex(
                name: "ix_integration_inbox_property_id_status_received_at_utc",
                table: "integration_inbox",
                columns: new[] { "property_id", "status", "received_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_integration_inbox_message",
                table: "integration_inbox",
                columns: new[] { "source", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_integration_logs_inbox_id",
                table: "integration_logs",
                column: "inbox_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_logs_outbox_id",
                table: "integration_logs",
                column: "outbox_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_logs_property_id_created_at_utc",
                table: "integration_logs",
                columns: new[] { "property_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_integration_outbox_config_id",
                table: "integration_outbox",
                column: "config_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_outbox_due",
                table: "integration_outbox",
                columns: new[] { "property_id", "next_attempt_at_utc" },
                filter: "status IN ('Pending','Failed','Sending')");

            migrationBuilder.CreateIndex(
                name: "ix_integration_outbox_property_id_status_created_at_utc",
                table: "integration_outbox",
                columns: new[] { "property_id", "status", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_outlet_item_mappings_outlet_id_category",
                table: "outlet_item_mappings",
                columns: new[] { "outlet_id", "category" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_outlet_item_mappings_property_id",
                table: "outlet_item_mappings",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_outlet_item_mappings_transaction_code_id",
                table: "outlet_item_mappings",
                column: "transaction_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_outlets_default_transaction_code_id",
                table: "outlets",
                column: "default_transaction_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_outlets_property_id",
                table: "outlets",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_outlets_property_id_code",
                table: "outlets",
                columns: new[] { "property_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payment_disputes_property_id",
                table: "payment_disputes",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_payment_disputes_property_id_dispute_reference",
                table: "payment_disputes",
                columns: new[] { "property_id", "dispute_reference" },
                unique: true,
                filter: "dispute_reference IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_stored_cards_guest_id",
                table: "stored_cards",
                column: "guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_stored_cards_property_id",
                table: "stored_cards",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_stored_cards_reservation_id",
                table: "stored_cards",
                column: "reservation_id");

            migrationBuilder.AddForeignKey(
                name: "fk_reservations_stored_cards_guarantee_card_id",
                table: "reservations",
                column: "guarantee_card_id",
                principalTable: "stored_cards",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Global rule 1: a generated journal is never changed; exporting again creates the next version.
            migrationBuilder.MakeInsertOnly("accounting_exports");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_reservations_stored_cards_guarantee_card_id",
                table: "reservations");

            migrationBuilder.DropTable(
                name: "accounting_exports");

            migrationBuilder.DropTable(
                name: "channel_mappings");

            migrationBuilder.DropTable(
                name: "concierge_requests");

            migrationBuilder.DropTable(
                name: "integration_alerts");

            migrationBuilder.DropTable(
                name: "integration_inbox");

            migrationBuilder.DropTable(
                name: "integration_logs");

            migrationBuilder.DropTable(
                name: "integration_outbox");

            migrationBuilder.DropTable(
                name: "outlet_item_mappings");

            migrationBuilder.DropTable(
                name: "payment_disputes");

            migrationBuilder.DropTable(
                name: "stored_cards");

            migrationBuilder.DropTable(
                name: "concierge_vendors");

            migrationBuilder.DropTable(
                name: "integration_configs");

            migrationBuilder.DropTable(
                name: "outlets");

            migrationBuilder.DropIndex(
                name: "ix_reservations_channel_id_external_reference",
                table: "reservations");

            migrationBuilder.DropIndex(
                name: "ix_reservations_guarantee_card_id",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "guarantee_card_id",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "manage_token_hash",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "overbooked_by_channel",
                table: "reservations");

            migrationBuilder.DropColumn(
                name: "sold_on_ibe",
                table: "rate_plans");

            migrationBuilder.DropColumn(
                name: "encrypted_signing_secret",
                table: "api_clients");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "api_clients");

            migrationBuilder.DropColumn(
                name: "previous_encrypted_signing_secret",
                table: "api_clients");

            migrationBuilder.DropColumn(
                name: "previous_secret_valid_until_utc",
                table: "api_clients");

            migrationBuilder.DropColumn(
                name: "require_signature",
                table: "api_clients");

            migrationBuilder.DropColumn(
                name: "secret_rotated_at_utc",
                table: "api_clients");
        }
    }
}
