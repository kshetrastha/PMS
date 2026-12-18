using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Pms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Reservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "free_sell",
                table: "channels",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "channel_allocations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    rooms = table.Column<int>(type: "integer", nullable: false),
                    mode = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    release_days = table.Column<int>(type: "integer", nullable: false),
                    released_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_allocations", x => x.id);
                    table.CheckConstraint("ck_channel_allocations_rooms", "rooms >= 0 AND release_days >= 0");
                    table.ForeignKey(
                        name: "fk_channel_allocations_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_channel_allocations_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "channel_inventory_changes",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from = table.Column<DateOnly>(type: "date", nullable: false),
                    to = table.Column<DateOnly>(type: "date", nullable: false),
                    cause = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    published_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_inventory_changes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "confirmation_counters",
                columns: table => new
                {
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_number = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_confirmation_counters", x => x.property_id);
                    table.ForeignKey(
                        name: "fk_confirmation_counters_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "groups",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    organiser_guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    company_id = table.Column<Guid>(type: "uuid", nullable: true),
                    arrival = table.Column<DateOnly>(type: "date", nullable: false),
                    departure = table.Column<DateOnly>(type: "date", nullable: false),
                    cut_off_date = table.Column<DateOnly>(type: "date", nullable: false),
                    rate_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_of_business_id = table.Column<Guid>(type: "uuid", nullable: true),
                    business_segment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    master_billing = table.Column<bool>(type: "boolean", nullable: false),
                    notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    released_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_groups", x => x.id);
                    table.CheckConstraint("ck_groups_dates", "departure > arrival AND cut_off_date <= arrival");
                    table.ForeignKey(
                        name: "fk_groups_business_segments_business_segment_id",
                        column: x => x.business_segment_id,
                        principalTable: "business_segments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_groups_company_profiles_company_id",
                        column: x => x.company_id,
                        principalTable: "company_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_groups_guests_organiser_guest_id",
                        column: x => x.organiser_guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_groups_rate_plans_rate_plan_id",
                        column: x => x.rate_plan_id,
                        principalTable: "rate_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_groups_sources_of_business_source_of_business_id",
                        column: x => x.source_of_business_id,
                        principalTable: "sources_of_business",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "inventory_days",
                columns: table => new
                {
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_days", x => new { x.property_id, x.room_type_id, x.date });
                    table.ForeignKey(
                        name: "fk_inventory_days_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "lost_demand",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    arrival = table.Column<DateOnly>(type: "date", nullable: false),
                    departure = table.Column<DateOnly>(type: "date", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: true),
                    rate_plan_id = table.Column<Guid>(type: "uuid", nullable: true),
                    rooms = table.Column<int>(type: "integer", nullable: false),
                    adults = table.Column<int>(type: "integer", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    contact_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quoted_total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    recorded_on = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_lost_demand", x => x.id);
                    table.CheckConstraint("ck_lost_demand_dates", "departure > arrival");
                    table.ForeignKey(
                        name: "fk_lost_demand_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_lost_demand_guests_guest_id",
                        column: x => x.guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_lost_demand_rate_plans_rate_plan_id",
                        column: x => x.rate_plan_id,
                        principalTable: "rate_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_lost_demand_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "group_blocks",
                columns: table => new
                {
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rooms = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_group_blocks", x => new { x.group_id, x.room_type_id, x.date });
                    table.CheckConstraint("ck_group_blocks_rooms", "rooms > 0");
                    table.ForeignKey(
                        name: "fk_group_blocks_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_group_blocks_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reservations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    confirmation_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    booker_guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_of_business_id = table.Column<Guid>(type: "uuid", nullable: true),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: true),
                    business_segment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    geographical_segment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    group_id = table.Column<Guid>(type: "uuid", nullable: true),
                    arrival = table.Column<DateOnly>(type: "date", nullable: false),
                    departure = table.Column<DateOnly>(type: "date", nullable: false),
                    eta = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    special_requests = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    guarantee = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    external_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    option_until_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    booked_on = table.Column<DateOnly>(type: "date", nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    overbook_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    restriction_override_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    penalty_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    cancelled_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservations", x => x.id);
                    table.CheckConstraint("ck_reservations_dates", "departure > arrival");
                    table.CheckConstraint("ck_reservations_option", "option_until_utc IS NULL OR status = 'OnHold'");
                    table.ForeignKey(
                        name: "fk_reservations_business_segments_business_segment_id",
                        column: x => x.business_segment_id,
                        principalTable: "business_segments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservations_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservations_company_profiles_company_id",
                        column: x => x.company_id,
                        principalTable: "company_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservations_geographical_segments_geographical_segment_id",
                        column: x => x.geographical_segment_id,
                        principalTable: "geographical_segments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservations_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservations_guests_booker_guest_id",
                        column: x => x.booker_guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservations_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservations_sources_of_business_source_of_business_id",
                        column: x => x.source_of_business_id,
                        principalTable: "sources_of_business",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "inventory_holds",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrival = table.Column<DateOnly>(type: "date", nullable: false),
                    departure = table.Column<DateOnly>(type: "date", nullable: false),
                    rooms = table.Column<int>(type: "integer", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    company_id = table.Column<Guid>(type: "uuid", nullable: true),
                    group_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    closed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    close_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_holds", x => x.id);
                    table.CheckConstraint("ck_inventory_holds_dates", "departure > arrival");
                    table.CheckConstraint("ck_inventory_holds_rooms", "rooms > 0");
                    table.ForeignKey(
                        name: "fk_inventory_holds_company_profiles_company_id",
                        column: x => x.company_id,
                        principalTable: "company_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_inventory_holds_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_inventory_holds_guests_guest_id",
                        column: x => x.guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_inventory_holds_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_inventory_holds_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reservation_rooms",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rate_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    adults = table.Column<int>(type: "integer", nullable: false),
                    children = table.Column<int>(type: "integer", nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    deposit_policy_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    deposit_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    deposit_due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    cancellation_policy_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    free_cancellation_until_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancellation_penalty = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    no_show_penalty = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    is_cancelled = table.Column<bool>(type: "boolean", nullable: false),
                    cancelled_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_penalty = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    total_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservation_rooms", x => x.id);
                    table.CheckConstraint("ck_reservation_rooms_currency", "total_currency = currency_code");
                    table.CheckConstraint("ck_reservation_rooms_occupancy", "adults >= 1 AND children >= 0");
                    table.ForeignKey(
                        name: "fk_reservation_rooms_rate_plans_rate_plan_id",
                        column: x => x.rate_plan_id,
                        principalTable: "rate_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservation_rooms_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservation_rooms_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservation_rooms_rooms_assigned_room_id",
                        column: x => x.assigned_room_id,
                        principalTable: "rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reservation_status_changes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    to_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservation_status_changes", x => x.id);
                    table.ForeignKey(
                        name: "fk_reservation_status_changes_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "waitlist_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrival = table.Column<DateOnly>(type: "date", nullable: false),
                    departure = table.Column<DateOnly>(type: "date", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rooms = table.Column<int>(type: "integer", nullable: false),
                    adults = table.Column<int>(type: "integer", nullable: false),
                    children = table.Column<int>(type: "integer", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    contact_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    requested_on = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    available_since_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_waitlist_entries", x => x.id);
                    table.CheckConstraint("ck_waitlist_entries_dates", "departure > arrival");
                    table.ForeignKey(
                        name: "fk_waitlist_entries_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_waitlist_entries_guests_guest_id",
                        column: x => x.guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_waitlist_entries_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_waitlist_entries_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reservation_nights",
                columns: table => new
                {
                    reservation_room_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    breakdown_json = table.Column<string>(type: "jsonb", nullable: false),
                    manual_price_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    price_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    room_revenue = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    room_revenue_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    taxes = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    taxes_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    total_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservation_nights", x => new { x.reservation_room_id, x.date });
                    table.ForeignKey(
                        name: "fk_reservation_nights_reservation_rooms_reservation_room_id",
                        column: x => x.reservation_room_id,
                        principalTable: "reservation_rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "reservation_room_guests",
                columns: table => new
                {
                    reservation_room_id = table.Column<Guid>(type: "uuid", nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_primary = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservation_room_guests", x => new { x.reservation_room_id, x.guest_id });
                    table.ForeignKey(
                        name: "fk_reservation_room_guests_guests_guest_id",
                        column: x => x.guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reservation_room_guests_reservation_rooms_reservation_room_",
                        column: x => x.reservation_room_id,
                        principalTable: "reservation_rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_allocations_channel_id_room_type_id_date",
                table: "channel_allocations",
                columns: new[] { "channel_id", "room_type_id", "date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_channel_allocations_property_id",
                table: "channel_allocations",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_allocations_property_id_room_type_id_date",
                table: "channel_allocations",
                columns: new[] { "property_id", "room_type_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_channel_allocations_room_type_id",
                table: "channel_allocations",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_inventory_changes_property_id_id",
                table: "channel_inventory_changes",
                columns: new[] { "property_id", "id" },
                filter: "published_at_utc IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_group_blocks_property_id",
                table: "group_blocks",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_group_blocks_property_id_room_type_id_date",
                table: "group_blocks",
                columns: new[] { "property_id", "room_type_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_group_blocks_room_type_id",
                table: "group_blocks",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_groups_business_segment_id",
                table: "groups",
                column: "business_segment_id");

            migrationBuilder.CreateIndex(
                name: "ix_groups_company_id",
                table: "groups",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_groups_organiser_guest_id",
                table: "groups",
                column: "organiser_guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_groups_property_id",
                table: "groups",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_groups_property_id_arrival",
                table: "groups",
                columns: new[] { "property_id", "arrival" });

            migrationBuilder.CreateIndex(
                name: "ix_groups_property_id_code",
                table: "groups",
                columns: new[] { "property_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_groups_rate_plan_id",
                table: "groups",
                column: "rate_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_groups_source_of_business_id",
                table: "groups",
                column: "source_of_business_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_days_room_type_id",
                table: "inventory_days",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_holds_company_id",
                table: "inventory_holds",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_holds_group_id",
                table: "inventory_holds",
                column: "group_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_holds_guest_id",
                table: "inventory_holds",
                column: "guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_holds_property_id",
                table: "inventory_holds",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_holds_property_id_room_type_id_arrival",
                table: "inventory_holds",
                columns: new[] { "property_id", "room_type_id", "arrival" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_holds_property_id_status_expires_at_utc",
                table: "inventory_holds",
                columns: new[] { "property_id", "status", "expires_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_holds_reservation_id",
                table: "inventory_holds",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_holds_room_type_id",
                table: "inventory_holds",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_lost_demand_channel_id",
                table: "lost_demand",
                column: "channel_id");

            migrationBuilder.CreateIndex(
                name: "ix_lost_demand_guest_id",
                table: "lost_demand",
                column: "guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_lost_demand_property_id",
                table: "lost_demand",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_lost_demand_property_id_recorded_on",
                table: "lost_demand",
                columns: new[] { "property_id", "recorded_on" });

            migrationBuilder.CreateIndex(
                name: "ix_lost_demand_rate_plan_id",
                table: "lost_demand",
                column: "rate_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_lost_demand_room_type_id",
                table: "lost_demand",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_nights_property_id",
                table: "reservation_nights",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_nights_property_id_room_type_id_date",
                table: "reservation_nights",
                columns: new[] { "property_id", "room_type_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_reservation_room_guests_guest_id",
                table: "reservation_room_guests",
                column: "guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_room_guests_property_id",
                table: "reservation_room_guests",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_rooms_assigned_room_id",
                table: "reservation_rooms",
                column: "assigned_room_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_rooms_property_id",
                table: "reservation_rooms",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_rooms_rate_plan_id",
                table: "reservation_rooms",
                column: "rate_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_rooms_reservation_id_line_number",
                table: "reservation_rooms",
                columns: new[] { "reservation_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_reservation_rooms_room_type_id",
                table: "reservation_rooms",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_status_changes_property_id",
                table: "reservation_status_changes",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservation_status_changes_reservation_id",
                table: "reservation_status_changes",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_booker_guest_id",
                table: "reservations",
                column: "booker_guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_business_segment_id",
                table: "reservations",
                column: "business_segment_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_channel_id",
                table: "reservations",
                column: "channel_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_company_id",
                table: "reservations",
                column: "company_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_geographical_segment_id",
                table: "reservations",
                column: "geographical_segment_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_group_id",
                table: "reservations",
                column: "group_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_property_id",
                table: "reservations",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_reservations_property_id_arrival",
                table: "reservations",
                columns: new[] { "property_id", "arrival" });

            migrationBuilder.CreateIndex(
                name: "ix_reservations_property_id_confirmation_number",
                table: "reservations",
                columns: new[] { "property_id", "confirmation_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_reservations_property_id_departure",
                table: "reservations",
                columns: new[] { "property_id", "departure" });

            migrationBuilder.CreateIndex(
                name: "ix_reservations_property_id_status",
                table: "reservations",
                columns: new[] { "property_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_reservations_source_of_business_id",
                table: "reservations",
                column: "source_of_business_id");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_channel_id",
                table: "waitlist_entries",
                column: "channel_id");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_guest_id",
                table: "waitlist_entries",
                column: "guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_property_id",
                table: "waitlist_entries",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_property_id_status_arrival",
                table: "waitlist_entries",
                columns: new[] { "property_id", "status", "arrival" });

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_reservation_id",
                table: "waitlist_entries",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_waitlist_entries_room_type_id",
                table: "waitlist_entries",
                column: "room_type_id");

            // The status timeline is insert-only (who and when are in the audit columns and audit_logs).
            migrationBuilder.MakeInsertOnly("reservation_status_changes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_allocations");

            migrationBuilder.DropTable(
                name: "channel_inventory_changes");

            migrationBuilder.DropTable(
                name: "confirmation_counters");

            migrationBuilder.DropTable(
                name: "group_blocks");

            migrationBuilder.DropTable(
                name: "inventory_days");

            migrationBuilder.DropTable(
                name: "inventory_holds");

            migrationBuilder.DropTable(
                name: "lost_demand");

            migrationBuilder.DropTable(
                name: "reservation_nights");

            migrationBuilder.DropTable(
                name: "reservation_room_guests");

            migrationBuilder.DropTable(
                name: "reservation_status_changes");

            migrationBuilder.DropTable(
                name: "waitlist_entries");

            migrationBuilder.DropTable(
                name: "reservation_rooms");

            migrationBuilder.DropTable(
                name: "reservations");

            migrationBuilder.DropTable(
                name: "groups");

            migrationBuilder.DropColumn(
                name: "free_sell",
                table: "channels");
        }
    }
}
