using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NightAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "room_use",
                table: "rate_plans",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Revenue");

            migrationBuilder.AddColumn<TimeOnly>(
                name: "earliest_manual_audit_time",
                table: "properties",
                type: "time without time zone",
                nullable: false,
                defaultValue: new TimeOnly(18, 0, 0));

            migrationBuilder.AddColumn<bool>(
                name: "occupancy_excludes_out_of_order",
                table: "properties",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<decimal>(
                name: "shift_variance_threshold",
                table: "properties",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 50m);

            migrationBuilder.CreateTable(
                name: "audit_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    started_by = table.Column<Guid>(type: "uuid", nullable: true),
                    started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    finished_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    override_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    overridden_by = table.Column<Guid>(type: "uuid", nullable: true),
                    warnings_json = table.Column<string>(type: "jsonb", nullable: false),
                    pack_blob_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_audit_runs_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_audit_runs_users_started_by",
                        column: x => x.started_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cashier_shifts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    opening_float = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    opened_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    closed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    counted_cash = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    expected_cash = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    variance = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    variance_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    handover_notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    handed_to_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    needs_sign_off = table.Column<bool>(type: "boolean", nullable: false),
                    signed_off_by = table.Column<Guid>(type: "uuid", nullable: true),
                    signed_off_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    acknowledged_by = table.Column<Guid>(type: "uuid", nullable: true),
                    acknowledged_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cashier_shifts", x => x.id);
                    table.ForeignKey(
                        name: "fk_cashier_shifts_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cashier_shifts_users_handed_to_user_id",
                        column: x => x.handed_to_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cashier_shifts_users_signed_off_by",
                        column: x => x.signed_off_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cashier_shifts_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "housekeeping_room_counts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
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
                    table.PrimaryKey("pk_housekeeping_room_counts", x => x.id);
                    table.ForeignKey(
                        name: "fk_housekeeping_room_counts_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "audit_run_steps",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    step = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    finished_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    result_json = table.Column<string>(type: "jsonb", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_run_steps", x => x.id);
                    table.ForeignKey(
                        name: "fk_audit_run_steps_audit_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "audit_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "business_dates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    last_audit_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    changed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_business_dates", x => x.id);
                    table.ForeignKey(
                        name: "fk_business_dates_audit_runs_last_audit_run_id",
                        column: x => x.last_audit_run_id,
                        principalTable: "audit_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_business_dates_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "daily_revenue_summaries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    audit_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    transaction_code_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    business_segment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_of_business_id = table.Column<Guid>(type: "uuid", nullable: true),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: true),
                    debit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    credit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    net = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    entries = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("pk_daily_revenue_summaries", x => x.id);
                    table.ForeignKey(
                        name: "fk_daily_revenue_summaries_audit_runs_audit_run_id",
                        column: x => x.audit_run_id,
                        principalTable: "audit_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_daily_revenue_summaries_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_daily_revenue_summaries_transaction_codes_transaction_code_",
                        column: x => x.transaction_code_id,
                        principalTable: "transaction_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "daily_segment_statistics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    audit_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dimension = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    key = table.Column<Guid>(type: "uuid", nullable: true),
                    label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    rooms_sold = table.Column<int>(type: "integer", nullable: false),
                    room_revenue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_daily_segment_statistics", x => x.id);
                    table.ForeignKey(
                        name: "fk_daily_segment_statistics_audit_runs_audit_run_id",
                        column: x => x.audit_run_id,
                        principalTable: "audit_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_daily_segment_statistics_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "daily_statistics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    audit_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    physical_rooms = table.Column<int>(type: "integer", nullable: false),
                    out_of_order_rooms = table.Column<int>(type: "integer", nullable: false),
                    out_of_service_rooms = table.Column<int>(type: "integer", nullable: false),
                    available_rooms = table.Column<int>(type: "integer", nullable: false),
                    occupied_rooms = table.Column<int>(type: "integer", nullable: false),
                    comp_rooms = table.Column<int>(type: "integer", nullable: false),
                    house_use_rooms = table.Column<int>(type: "integer", nullable: false),
                    rooms_sold = table.Column<int>(type: "integer", nullable: false),
                    room_revenue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    total_revenue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    arrivals = table.Column<int>(type: "integer", nullable: false),
                    departures = table.Column<int>(type: "integer", nullable: false),
                    walk_ins = table.Column<int>(type: "integer", nullable: false),
                    no_shows = table.Column<int>(type: "integer", nullable: false),
                    cancellations = table.Column<int>(type: "integer", nullable: false),
                    adults = table.Column<int>(type: "integer", nullable: false),
                    children = table.Column<int>(type: "integer", nullable: false),
                    occupancy_excludes_out_of_order = table.Column<bool>(type: "boolean", nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_daily_statistics", x => x.id);
                    table.CheckConstraint("ck_daily_statistics_counts", "available_rooms >= 0 AND rooms_sold >= 0 AND occupied_rooms >= rooms_sold");
                    table.ForeignKey(
                        name: "fk_daily_statistics_audit_runs_audit_run_id",
                        column: x => x.audit_run_id,
                        principalTable: "audit_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_daily_statistics_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ledger_closes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    audit_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    charges = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    payments = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    refunds = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    adjustments = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    net_movement = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    guest_ledger = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    deposit_ledger = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    city_ledger_movement = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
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
                    table.PrimaryKey("pk_ledger_closes", x => x.id);
                    table.ForeignKey(
                        name: "fk_ledger_closes_audit_runs_audit_run_id",
                        column: x => x.audit_run_id,
                        principalTable: "audit_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_ledger_closes_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cashier_shift_notes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    shift_id = table.Column<Guid>(type: "uuid", nullable: false),
                    note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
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
                    table.PrimaryKey("pk_cashier_shift_notes", x => x.id);
                    table.ForeignKey(
                        name: "fk_cashier_shift_notes_cashier_shifts_shift_id",
                        column: x => x.shift_id,
                        principalTable: "cashier_shifts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "housekeeping_room_count_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    count_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<Guid>(type: "uuid", nullable: false),
                    observed = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    persons = table.Column<int>(type: "integer", nullable: true),
                    note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_housekeeping_room_count_lines", x => x.id);
                    table.CheckConstraint("ck_room_count_persons", "persons IS NULL OR persons BETWEEN 0 AND 20");
                    table.ForeignKey(
                        name: "fk_housekeeping_room_count_lines_housekeeping_room_counts_coun",
                        column: x => x.count_id,
                        principalTable: "housekeeping_room_counts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_housekeeping_room_count_lines_rooms_room_id",
                        column: x => x.room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_run_steps_run_id_step",
                table: "audit_run_steps",
                columns: new[] { "run_id", "step" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_audit_runs_property_id_started_at_utc",
                table: "audit_runs",
                columns: new[] { "property_id", "started_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_runs_started_by",
                table: "audit_runs",
                column: "started_by");

            migrationBuilder.CreateIndex(
                name: "ux_audit_runs_completed_day",
                table: "audit_runs",
                columns: new[] { "property_id", "business_date" },
                unique: true,
                filter: "status = 'Completed'");

            migrationBuilder.CreateIndex(
                name: "ux_audit_runs_one_active",
                table: "audit_runs",
                column: "property_id",
                unique: true,
                filter: "status <> 'Completed'");

            migrationBuilder.CreateIndex(
                name: "ix_business_dates_last_audit_run_id",
                table: "business_dates",
                column: "last_audit_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_business_dates_property_id",
                table: "business_dates",
                column: "property_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_cashier_shift_notes_property_id",
                table: "cashier_shift_notes",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_cashier_shift_notes_shift_id_at_utc",
                table: "cashier_shift_notes",
                columns: new[] { "shift_id", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_cashier_shifts_handed_to_user_id",
                table: "cashier_shifts",
                column: "handed_to_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_cashier_shifts_property_id",
                table: "cashier_shifts",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_cashier_shifts_property_id_opened_at_utc",
                table: "cashier_shifts",
                columns: new[] { "property_id", "opened_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_cashier_shifts_signed_off_by",
                table: "cashier_shifts",
                column: "signed_off_by");

            migrationBuilder.CreateIndex(
                name: "ux_cashier_shifts_one_open",
                table: "cashier_shifts",
                column: "user_id",
                unique: true,
                filter: "status = 'Open'");

            migrationBuilder.CreateIndex(
                name: "ix_daily_revenue_summaries_audit_run_id",
                table: "daily_revenue_summaries",
                column: "audit_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_daily_revenue_summaries_property_id",
                table: "daily_revenue_summaries",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_daily_revenue_summaries_property_id_business_date_transacti",
                table: "daily_revenue_summaries",
                columns: new[] { "property_id", "business_date", "transaction_code_id", "business_segment_id", "source_of_business_id", "channel_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_daily_revenue_summaries_transaction_code_id",
                table: "daily_revenue_summaries",
                column: "transaction_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_daily_segment_statistics_audit_run_id",
                table: "daily_segment_statistics",
                column: "audit_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_daily_segment_statistics_property_id",
                table: "daily_segment_statistics",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_daily_segment_statistics_property_id_business_date_dimensio",
                table: "daily_segment_statistics",
                columns: new[] { "property_id", "business_date", "dimension", "key" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_daily_statistics_audit_run_id",
                table: "daily_statistics",
                column: "audit_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_daily_statistics_property_id",
                table: "daily_statistics",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_daily_statistics_property_id_business_date",
                table: "daily_statistics",
                columns: new[] { "property_id", "business_date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_room_count_lines_count_id_room_id",
                table: "housekeeping_room_count_lines",
                columns: new[] { "count_id", "room_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_room_count_lines_property_id",
                table: "housekeeping_room_count_lines",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_room_count_lines_room_id",
                table: "housekeeping_room_count_lines",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_room_counts_property_id",
                table: "housekeeping_room_counts",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_housekeeping_room_counts_property_id_business_date_at_utc",
                table: "housekeeping_room_counts",
                columns: new[] { "property_id", "business_date", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_ledger_closes_audit_run_id",
                table: "ledger_closes",
                column: "audit_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_ledger_closes_property_id",
                table: "ledger_closes",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_ledger_closes_property_id_business_date",
                table: "ledger_closes",
                columns: new[] { "property_id", "business_date" },
                unique: true);

            // Plan section 2: every existing property starts at its local calendar date; only the night audit moves it from here.
            migrationBuilder.Sql("""
                INSERT INTO business_dates (id, property_id, date, changed_at_utc, created_at_utc)
                SELECT uuidv7(), p.id, (now() AT TIME ZONE p.time_zone_id)::date, now() AT TIME ZONE 'UTC', now() AT TIME ZONE 'UTC'
                FROM properties p
                WHERE NOT EXISTS (SELECT 1 FROM business_dates b WHERE b.property_id = p.id);
                """);

            // Closed-day records are never changed (global rule 1; plan section 9).
            migrationBuilder.MakeInsertOnly("daily_revenue_summaries");
            migrationBuilder.MakeInsertOnly("ledger_closes");
            migrationBuilder.MakeInsertOnly("daily_statistics");
            migrationBuilder.MakeInsertOnly("daily_segment_statistics");
            migrationBuilder.MakeInsertOnly("cashier_shift_notes");
            migrationBuilder.MakeInsertOnly("housekeeping_room_count_lines");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropInsertOnly("daily_revenue_summaries");
            migrationBuilder.DropInsertOnly("ledger_closes");
            migrationBuilder.DropInsertOnly("daily_statistics");
            migrationBuilder.DropInsertOnly("daily_segment_statistics");
            migrationBuilder.DropInsertOnly("cashier_shift_notes");
            migrationBuilder.DropInsertOnly("housekeeping_room_count_lines");

            migrationBuilder.DropTable(
                name: "audit_run_steps");

            migrationBuilder.DropTable(
                name: "business_dates");

            migrationBuilder.DropTable(
                name: "cashier_shift_notes");

            migrationBuilder.DropTable(
                name: "daily_revenue_summaries");

            migrationBuilder.DropTable(
                name: "daily_segment_statistics");

            migrationBuilder.DropTable(
                name: "daily_statistics");

            migrationBuilder.DropTable(
                name: "housekeeping_room_count_lines");

            migrationBuilder.DropTable(
                name: "ledger_closes");

            migrationBuilder.DropTable(
                name: "cashier_shifts");

            migrationBuilder.DropTable(
                name: "housekeeping_room_counts");

            migrationBuilder.DropTable(
                name: "audit_runs");

            migrationBuilder.DropColumn(
                name: "room_use",
                table: "rate_plans");

            migrationBuilder.DropColumn(
                name: "earliest_manual_audit_time",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "occupancy_excludes_out_of_order",
                table: "properties");

            migrationBuilder.DropColumn(
                name: "shift_variance_threshold",
                table: "properties");
        }
    }
}
