using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FrontDesk : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "housekeeping_changed_at_utc",
                table: "rooms",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "housekeeping_state",
                table: "rooms",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Clean");

            migrationBuilder.AddColumn<Guid>(
                name: "original_room_type_id",
                table: "reservation_rooms",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<List<Guid>>(
                name: "requested_attribute_ids",
                table: "reservation_rooms",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<string>(
                name: "upgrade_reason",
                table: "reservation_rooms",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "allow_early_check_in",
                table: "properties",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "auto_assign_time",
                table: "properties",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(20, 0, 0));

            migrationBuilder.AddColumn<decimal>(
                name: "balance_alert_threshold",
                table: "properties",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 1000m);

            migrationBuilder.AddColumn<string>(
                name: "id_requirement",
                table: "properties",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "AllAdults");

            migrationBuilder.AddColumn<decimal>(
                name: "incidental_hold_per_night",
                table: "properties",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 50m);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "no_show_cutoff_time",
                table: "properties",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(23, 0, 0));

            migrationBuilder.AddColumn<string>(
                name: "registration_terms",
                table: "properties",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "require_id_scan",
                table: "properties",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "check_in_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    checked_in_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    checked_in_by = table.Column<Guid>(type: "uuid", nullable: true),
                    verified_documents_json = table.Column<string>(type: "jsonb", nullable: false),
                    overrides_json = table.Column<string>(type: "jsonb", nullable: true),
                    early_check_in = table.Column<bool>(type: "boolean", nullable: false),
                    walk_in = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_in_records", x => x.id);
                    table.ForeignKey(
                        name: "fk_check_in_records_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_check_in_records_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "check_out_records",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    checked_out_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    checked_out_by = table.Column<Guid>(type: "uuid", nullable: true),
                    express = table.Column<bool>(type: "boolean", nullable: false),
                    early_departure_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    invoice_numbers = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_out_records", x => x.id);
                    table.ForeignKey(
                        name: "fk_check_out_records_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_check_out_records_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payment_authorizations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    folio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    window_number = table.Column<int>(type: "integer", nullable: false),
                    gateway_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    card_brand = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    card_last4 = table.Column<string>(type: "character(4)", fixedLength: true, maxLength: 4, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    captured_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    closed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payment_authorizations", x => x.id);
                    table.CheckConstraint("ck_payment_authorizations_amounts", "amount > 0 AND captured_amount >= 0 AND captured_amount <= amount");
                    table.CheckConstraint("ck_payment_authorizations_window", "window_number BETWEEN 1 AND 8");
                    table.ForeignKey(
                        name: "fk_payment_authorizations_folios_folio_id",
                        column: x => x.folio_id,
                        principalTable: "folios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_payment_authorizations_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_payment_authorizations_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reservation_rooms_original_room_type_id",
                table: "reservation_rooms",
                column: "original_room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_check_in_records_property_id",
                table: "check_in_records",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_check_in_records_reservation_id",
                table: "check_in_records",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_check_out_records_property_id",
                table: "check_out_records",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_check_out_records_reservation_id",
                table: "check_out_records",
                column: "reservation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payment_authorizations_folio_id_window_number_status",
                table: "payment_authorizations",
                columns: new[] { "folio_id", "window_number", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_payment_authorizations_property_id",
                table: "payment_authorizations",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_payment_authorizations_reservation_id",
                table: "payment_authorizations",
                column: "reservation_id");

            migrationBuilder.AddForeignKey(
                name: "fk_reservation_rooms_room_types_original_room_type_id",
                table: "reservation_rooms",
                column: "original_room_type_id",
                principalTable: "room_types",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_reservation_rooms_room_types_original_room_type_id",
                table: "reservation_rooms");

            migrationBuilder.DropTable(
                name: "check_in_records");

            migrationBuilder.DropTable(
                name: "check_out_records");

            migrationBuilder.DropTable(
                name: "payment_authorizations");

            migrationBuilder.DropIndex(
                name: "ix_reservation_rooms_original_room_type_id",
                table: "reservation_rooms");

            migrationBuilder.DropColumn(
                name: "housekeeping_changed_at_utc",
                table: "rooms");

            migrationBuilder.DropColumn(
                name: "housekeeping_state",
                table: "rooms");

            migrationBuilder.DropColumn(
                name: "original_room_type_id",
                table: "reservation_rooms");

            migrationBuilder.DropColumn(
                name: "requested_attribute_ids",
                table: "reservation_rooms");

            migrationBuilder.DropColumn(
                name: "upgrade_reason",
                table: "reservation_rooms");

            migrationBuilder.DropColumn(
                name: "allow_early_check_in",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "auto_assign_time",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "balance_alert_threshold",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "id_requirement",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "incidental_hold_per_night",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "no_show_cutoff_time",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "registration_terms",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "require_id_scan",
                table: "properties");
        }
    }
}
