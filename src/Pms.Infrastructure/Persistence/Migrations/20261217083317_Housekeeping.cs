using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Housekeeping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "housekeeping_changed_by",
                table: "rooms",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "last_cleaned_at_utc",
                table: "rooms",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "last_deep_cleaned_on",
                table: "rooms",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "late_check_out_until",
                table: "reservation_rooms",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rate_plan_id",
                table: "reservation_nights",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("UPDATE reservation_nights n SET rate_plan_id = r.rate_plan_id FROM reservation_rooms r WHERE r.id = n.reservation_room_id;");
            migrationBuilder.AlterColumn<Guid>(name: "rate_plan_id", table: "reservation_nights", type: "uuid", nullable: false, oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);

            migrationBuilder.AddColumn<int>(
                name: "deep_clean_every_days",
                table: "properties",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "early_check_in_fee_enabled",
                table: "properties",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "early_check_in_full_night_before",
                table: "properties",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(6, 0, 0));

            migrationBuilder.AddColumn<int>(
                name: "early_check_in_grace_minutes",
                table: "properties",
                type: "integer",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<decimal>(
                name: "early_check_in_half_percent",
                table: "properties",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 50m);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "housekeeping_task_time",
                table: "properties",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(6, 0, 0));

            migrationBuilder.AddColumn<bool>(
                name: "inspection_required",
                table: "properties",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "late_check_out_full_night_after",
                table: "properties",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(18, 0, 0));

            migrationBuilder.AddColumn<int>(
                name: "late_check_out_grace_minutes",
                table: "properties",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<decimal>(
                name: "late_check_out_half_percent",
                table: "properties",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 50m);

            migrationBuilder.AddColumn<bool>(
                name: "turndown_enabled",
                table: "properties",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "turndown_time",
                table: "properties",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(18, 0, 0));

            migrationBuilder.AddColumn<decimal>(
                name: "fee_amount",
                table: "check_out_records",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "fee_waiver_reason",
                table: "check_out_records",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "fee_amount",
                table: "check_in_records",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "fee_waiver_reason",
                table: "check_in_records",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "housekeeping_tasks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    priority = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    assigned_to_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    started_by = table.Column<Guid>(type: "uuid", nullable: true),
                    finished_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    finished_by = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_housekeeping_tasks", x => x.id);
                    table.CheckConstraint("ck_housekeeping_tasks_minutes", "minutes > 0 AND sort_order >= 0");
                    table.ForeignKey(
                        name: "fk_housekeeping_tasks_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_housekeeping_tasks_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_housekeeping_tasks_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_housekeeping_tasks_users_assigned_to_user_id",
                        column: x => x.assigned_to_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_tickets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    area = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    priority = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    reported_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reported_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    assigned_to_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    assigned_to_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    resolution = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    resolved_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    closed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    room_status_period_id = table.Column<Guid>(type: "uuid", nullable: true),
                    block_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance_tickets", x => x.id);
                    table.CheckConstraint("ck_maintenance_tickets_room_or_area", "(room_id IS NULL) <> (area IS NULL)");
                    table.ForeignKey(
                        name: "fk_maintenance_tickets_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_maintenance_tickets_room_status_periods_room_status_period_",
                        column: x => x.room_status_period_id,
                        principalTable: "room_status_periods",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_maintenance_tickets_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_maintenance_tickets_users_assigned_to_user_id",
                        column: x => x.assigned_to_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "room_status_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dimension = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    from = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    to = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    cause = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    reference_id = table.Column<Guid>(type: "uuid", nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_room_status_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_room_status_events_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_room_status_events_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stay_changes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    from_room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    to_room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    from_room_type_id = table.Column<Guid>(type: "uuid", nullable: true),
                    to_room_type_id = table.Column<Guid>(type: "uuid", nullable: true),
                    from_date = table.Column<DateOnly>(type: "date", nullable: true),
                    to_date = table.Column<DateOnly>(type: "date", nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    details_json = table.Column<string>(type: "jsonb", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stay_changes", x => x.id);
                    table.ForeignKey(
                        name: "fk_stay_changes_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stay_changes_reservation_rooms_line_id",
                        column: x => x.line_id,
                        principalTable: "reservation_rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stay_changes_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stay_changes_rooms_from_room_id",
                        column: x => x.from_room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stay_changes_rooms_to_room_id",
                        column: x => x.to_room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "housekeeping_inspections",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: true),
                    passed = table.Column<bool>(type: "boolean", nullable: false),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    inspected_by = table.Column<Guid>(type: "uuid", nullable: true),
                    inspected_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_housekeeping_inspections", x => x.id);
                    table.ForeignKey(
                        name: "fk_housekeeping_inspections_housekeeping_tasks_task_id",
                        column: x => x.task_id,
                        principalTable: "housekeeping_tasks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_housekeeping_inspections_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_housekeeping_inspections_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_ticket_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ticket_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance_ticket_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_maintenance_ticket_events_maintenance_tickets_ticket_id",
                        column: x => x.ticket_id,
                        principalTable: "maintenance_tickets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_maintenance_ticket_events_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "maintenance_ticket_photos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ticket_id = table.Column<Guid>(type: "uuid", nullable: false),
                    blob_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    content_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    file_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    size_bytes = table.Column<int>(type: "integer", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance_ticket_photos", x => x.id);
                    table.ForeignKey(
                        name: "fk_maintenance_ticket_photos_maintenance_tickets_ticket_id",
                        column: x => x.ticket_id,
                        principalTable: "maintenance_tickets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_maintenance_ticket_photos_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reservation_nights_rate_plan_id",
                table: "reservation_nights",
                column: "rate_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_inspections_property_id",
                table: "housekeeping_inspections",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_inspections_property_id_room_id_inspected_at_u",
                table: "housekeeping_inspections",
                columns: new[] { "property_id", "room_id", "inspected_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_inspections_room_id",
                table: "housekeeping_inspections",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_inspections_task_id",
                table: "housekeeping_inspections",
                column: "task_id");

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_tasks_assigned_to_user_id",
                table: "housekeeping_tasks",
                column: "assigned_to_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_tasks_property_id",
                table: "housekeeping_tasks",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_tasks_property_id_business_date_assigned_to_us",
                table: "housekeeping_tasks",
                columns: new[] { "property_id", "business_date", "assigned_to_user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_tasks_property_id_room_id_business_date_type",
                table: "housekeeping_tasks",
                columns: new[] { "property_id", "room_id", "business_date", "type" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_tasks_reservation_id",
                table: "housekeeping_tasks",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_tasks_room_id",
                table: "housekeeping_tasks",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_ticket_events_property_id",
                table: "maintenance_ticket_events",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_ticket_events_ticket_id_at_utc",
                table: "maintenance_ticket_events",
                columns: new[] { "ticket_id", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_ticket_photos_property_id",
                table: "maintenance_ticket_photos",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_ticket_photos_ticket_id",
                table: "maintenance_ticket_photos",
                column: "ticket_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_tickets_assigned_to_user_id",
                table: "maintenance_tickets",
                column: "assigned_to_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_tickets_property_id",
                table: "maintenance_tickets",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_tickets_property_id_number",
                table: "maintenance_tickets",
                columns: new[] { "property_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_tickets_property_id_status",
                table: "maintenance_tickets",
                columns: new[] { "property_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_tickets_room_id",
                table: "maintenance_tickets",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_tickets_room_status_period_id",
                table: "maintenance_tickets",
                column: "room_status_period_id");

            migrationBuilder.CreateIndex(
                name: "ix_room_status_events_property_id",
                table: "room_status_events",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_room_status_events_property_id_business_date",
                table: "room_status_events",
                columns: new[] { "property_id", "business_date" });

            migrationBuilder.CreateIndex(
                name: "ix_room_status_events_property_id_room_id_at_utc",
                table: "room_status_events",
                columns: new[] { "property_id", "room_id", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_room_status_events_room_id",
                table: "room_status_events",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_stay_changes_from_room_id",
                table: "stay_changes",
                column: "from_room_id");

            migrationBuilder.CreateIndex(
                name: "ix_stay_changes_line_id",
                table: "stay_changes",
                column: "line_id");

            migrationBuilder.CreateIndex(
                name: "ix_stay_changes_property_id",
                table: "stay_changes",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_stay_changes_property_id_business_date_kind",
                table: "stay_changes",
                columns: new[] { "property_id", "business_date", "kind" });

            migrationBuilder.CreateIndex(
                name: "ix_stay_changes_reservation_id_at_utc",
                table: "stay_changes",
                columns: new[] { "reservation_id", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_stay_changes_to_room_id",
                table: "stay_changes",
                column: "to_room_id");

            migrationBuilder.AddForeignKey(
                name: "fk_reservation_nights_rate_plans_rate_plan_id",
                table: "reservation_nights",
                column: "rate_plan_id",
                principalTable: "rate_plans",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // History tables: insert-only (approved defaults 1 and 14).
            migrationBuilder.MakeInsertOnly("room_status_events");
            migrationBuilder.MakeInsertOnly("housekeeping_inspections");
            migrationBuilder.MakeInsertOnly("maintenance_ticket_events");
            migrationBuilder.MakeInsertOnly("stay_changes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var t in new[] { "room_status_events", "housekeeping_inspections", "maintenance_ticket_events", "stay_changes" })
                migrationBuilder.DropInsertOnly(t);

            migrationBuilder.DropForeignKey(
                name: "fk_reservation_nights_rate_plans_rate_plan_id",
                table: "reservation_nights");

            migrationBuilder.DropTable(
                name: "housekeeping_inspections");

            migrationBuilder.DropTable(
                name: "maintenance_ticket_events");

            migrationBuilder.DropTable(
                name: "maintenance_ticket_photos");

            migrationBuilder.DropTable(
                name: "room_status_events");

            migrationBuilder.DropTable(
                name: "stay_changes");

            migrationBuilder.DropTable(
                name: "housekeeping_tasks");

            migrationBuilder.DropTable(
                name: "maintenance_tickets");

            migrationBuilder.DropIndex(
                name: "ix_reservation_nights_rate_plan_id",
                table: "reservation_nights");

            migrationBuilder.DropColumn(
                name: "housekeeping_changed_by",
                table: "rooms");

            migrationBuilder.DropColumn(
                name: "last_cleaned_at_utc",
                table: "rooms");

            migrationBuilder.DropColumn(
                name: "last_deep_cleaned_on",
                table: "rooms");

            migrationBuilder.DropColumn(
                name: "late_check_out_until",
                table: "reservation_rooms");

            migrationBuilder.DropColumn(
                name: "rate_plan_id",
                table: "reservation_nights");

            migrationBuilder.DropColumn(
                name: "deep_clean_every_days",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "early_check_in_fee_enabled",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "early_check_in_full_night_before",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "early_check_in_grace_minutes",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "early_check_in_half_percent",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "housekeeping_task_time",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "inspection_required",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "late_check_out_full_night_after",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "late_check_out_grace_minutes",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "late_check_out_half_percent",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "turndown_enabled",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "turndown_time",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "fee_amount",
                table: "check_out_records");

            migrationBuilder.DropColumn(
                name: "fee_waiver_reason",
                table: "check_out_records");

            migrationBuilder.DropColumn(
                name: "fee_amount",
                table: "check_in_records");

            migrationBuilder.DropColumn(
                name: "fee_waiver_reason",
                table: "check_in_records");
        }
    }
}
