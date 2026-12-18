using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RatesAndTaxes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cancellation_policies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    free_cancellation_hours = table.Column<int>(type: "integer", nullable: false),
                    penalty_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    penalty_value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    no_show_penalty_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    no_show_penalty_value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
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
                    table.PrimaryKey("pk_cancellation_policies", x => x.id);
                    table.ForeignKey(
                        name: "fk_cancellation_policies_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "channels",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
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
                    table.PrimaryKey("pk_channels", x => x.id);
                    table.ForeignKey(
                        name: "fk_channels_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "deposit_policies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    nights = table.Column<int>(type: "integer", nullable: false),
                    due = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    due_days_before_arrival = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("pk_deposit_policies", x => x.id);
                    table.ForeignKey(
                        name: "fk_deposit_policies_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "seasons",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("pk_seasons", x => x.id);
                    table.ForeignKey(
                        name: "fk_seasons_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tax_definitions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    rate = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    amount_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: true),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                    applies_to = table.Column<int>(type: "integer", nullable: false),
                    calculation_order = table.Column<int>(type: "integer", nullable: false),
                    compound_on_prior_taxes = table.Column<bool>(type: "boolean", nullable: false),
                    is_inclusive = table.Column<bool>(type: "boolean", nullable: false),
                    revenue_account_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    exemption_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    exemption_countries = table.Column<List<string>>(type: "text[]", nullable: false),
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
                    table.PrimaryKey("pk_tax_definitions", x => x.id);
                    table.CheckConstraint("ck_tax_definitions_dates", "effective_to IS NULL OR effective_to >= effective_from");
                    table.CheckConstraint("ck_tax_definitions_value", "(type = 'Percentage' AND rate BETWEEN 0 AND 100 AND amount IS NULL) OR (type <> 'Percentage' AND amount >= 0 AND amount_currency IS NOT NULL AND rate IS NULL)");
                    table.ForeignKey(
                        name: "fk_tax_definitions_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "rate_plans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    meal_plan = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: true),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true),
                    channel_visibility = table.Column<int>(type: "integer", nullable: false),
                    tax_inclusive = table.Column<bool>(type: "boolean", nullable: false),
                    use_dynamic_pricing = table.Column<bool>(type: "boolean", nullable: false),
                    cancellation_policy_id = table.Column<Guid>(type: "uuid", nullable: true),
                    deposit_policy_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    parent_rate_plan_id = table.Column<Guid>(type: "uuid", nullable: true),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: true),
                    parent_adjustment_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    parent_adjustment_value = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    rate_parity = table.Column<bool>(type: "boolean", nullable: false),
                    room_revenue_account_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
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
                    table.PrimaryKey("pk_rate_plans", x => x.id);
                    table.CheckConstraint("ck_rate_plans_dates", "valid_to IS NULL OR valid_from IS NULL OR valid_to >= valid_from");
                    table.CheckConstraint("ck_rate_plans_parent", "parent_rate_plan_id IS NULL OR parent_rate_plan_id <> id");
                    table.ForeignKey(
                        name: "fk_rate_plans_cancellation_policies_cancellation_policy_id",
                        column: x => x.cancellation_policy_id,
                        principalTable: "cancellation_policies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rate_plans_channels_channel_id",
                        column: x => x.channel_id,
                        principalTable: "channels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rate_plans_deposit_policies_deposit_policy_id",
                        column: x => x.deposit_policy_id,
                        principalTable: "deposit_policies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rate_plans_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rate_plans_rate_plans_parent_rate_plan_id",
                        column: x => x.parent_rate_plan_id,
                        principalTable: "rate_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "season_date_ranges",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from = table.Column<DateOnly>(type: "date", nullable: false),
                    to = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_season_date_ranges", x => x.id);
                    table.CheckConstraint("ck_season_date_ranges_dates", "\"to\" >= \"from\"");
                    table.ForeignKey(
                        name: "fk_season_date_ranges_seasons_season_id",
                        column: x => x.season_id,
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "dynamic_pricing_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    rate_plan_id = table.Column<Guid>(type: "uuid", nullable: true),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: true),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    adjustment_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    adjustment_value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    occupancy_from = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    occupancy_to = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    days = table.Column<int>(type: "integer", nullable: false),
                    lead_days_from = table.Column<int>(type: "integer", nullable: true),
                    lead_days_to = table.Column<int>(type: "integer", nullable: true),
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
                    table.PrimaryKey("pk_dynamic_pricing_rules", x => x.id);
                    table.ForeignKey(
                        name: "fk_dynamic_pricing_rules_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_dynamic_pricing_rules_rate_plans_rate_plan_id",
                        column: x => x.rate_plan_id,
                        principalTable: "rate_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_dynamic_pricing_rules_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "package_components",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    rate_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    frequency = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    revenue_account_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_package_components", x => x.id);
                    table.CheckConstraint("ck_package_components_value", "value >= 0");
                    table.ForeignKey(
                        name: "fk_package_components_rate_plans_rate_plan_id",
                        column: x => x.rate_plan_id,
                        principalTable: "rate_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "rate_overrides",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rate_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    deactivated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deactivated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    price_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rate_overrides", x => x.id);
                    table.CheckConstraint("ck_rate_overrides_price", "price >= 0");
                    table.ForeignKey(
                        name: "fk_rate_overrides_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rate_overrides_rate_plans_rate_plan_id",
                        column: x => x.rate_plan_id,
                        principalTable: "rate_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rate_overrides_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "rate_plan_room_types",
                columns: table => new
                {
                    rate_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    base_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    base_price_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    extra_adult_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    extra_adult_price_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    extra_child_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    extra_child_price_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rate_plan_room_types", x => new { x.rate_plan_id, x.room_type_id });
                    table.CheckConstraint("ck_rate_plan_room_types_prices", "base_price >= 0 AND extra_adult_price >= 0 AND extra_child_price >= 0");
                    table.ForeignKey(
                        name: "fk_rate_plan_room_types_rate_plans_rate_plan_id",
                        column: x => x.rate_plan_id,
                        principalTable: "rate_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_rate_plan_room_types_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "rate_restrictions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rate_plan_id = table.Column<Guid>(type: "uuid", nullable: true),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: true),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    min_stay = table.Column<int>(type: "integer", nullable: true),
                    max_stay = table.Column<int>(type: "integer", nullable: true),
                    closed_to_arrival = table.Column<bool>(type: "boolean", nullable: false),
                    closed_to_departure = table.Column<bool>(type: "boolean", nullable: false),
                    stop_sell = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_rate_restrictions", x => x.id);
                    table.CheckConstraint("ck_rate_restrictions_stay", "(min_stay IS NULL OR min_stay BETWEEN 1 AND 365) AND (max_stay IS NULL OR max_stay BETWEEN 1 AND 365) AND (min_stay IS NULL OR max_stay IS NULL OR max_stay >= min_stay)");
                    table.ForeignKey(
                        name: "fk_rate_restrictions_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rate_restrictions_rate_plans_rate_plan_id",
                        column: x => x.rate_plan_id,
                        principalTable: "rate_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_rate_restrictions_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "season_prices",
                columns: table => new
                {
                    season_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rate_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_type_id = table.Column<Guid>(type: "uuid", nullable: false),
                    price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    price_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_season_prices", x => new { x.season_id, x.rate_plan_id, x.room_type_id });
                    table.CheckConstraint("ck_season_prices_price", "price >= 0");
                    table.ForeignKey(
                        name: "fk_season_prices_rate_plans_rate_plan_id",
                        column: x => x.rate_plan_id,
                        principalTable: "rate_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_season_prices_room_types_room_type_id",
                        column: x => x.room_type_id,
                        principalTable: "room_types",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_season_prices_seasons_season_id",
                        column: x => x.season_id,
                        principalTable: "seasons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cancellation_policies_property_id",
                table: "cancellation_policies",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_cancellation_policies_property_id_code",
                table: "cancellation_policies",
                columns: new[] { "property_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_channels_property_id",
                table: "channels",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_channels_property_id_code",
                table: "channels",
                columns: new[] { "property_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_deposit_policies_property_id",
                table: "deposit_policies",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_deposit_policies_property_id_code",
                table: "deposit_policies",
                columns: new[] { "property_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_dynamic_pricing_rules_property_id",
                table: "dynamic_pricing_rules",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_dynamic_pricing_rules_rate_plan_id",
                table: "dynamic_pricing_rules",
                column: "rate_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_dynamic_pricing_rules_room_type_id",
                table: "dynamic_pricing_rules",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_package_components_rate_plan_id",
                table: "package_components",
                column: "rate_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_overrides_property_id",
                table: "rate_overrides",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_overrides_rate_plan_id_room_type_id_date",
                table: "rate_overrides",
                columns: new[] { "rate_plan_id", "room_type_id", "date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_rate_overrides_room_type_id",
                table: "rate_overrides",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_plan_room_types_room_type_id",
                table: "rate_plan_room_types",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_plans_cancellation_policy_id",
                table: "rate_plans",
                column: "cancellation_policy_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_plans_channel_id",
                table: "rate_plans",
                column: "channel_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_plans_deposit_policy_id",
                table: "rate_plans",
                column: "deposit_policy_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_plans_parent_rate_plan_id",
                table: "rate_plans",
                column: "parent_rate_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_plans_property_id",
                table: "rate_plans",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_plans_property_id_code",
                table: "rate_plans",
                columns: new[] { "property_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_rate_restrictions_property_id",
                table: "rate_restrictions",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_restrictions_property_id_rate_plan_id_room_type_id_date",
                table: "rate_restrictions",
                columns: new[] { "property_id", "rate_plan_id", "room_type_id", "date" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_rate_restrictions_rate_plan_id",
                table: "rate_restrictions",
                column: "rate_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_rate_restrictions_room_type_id",
                table: "rate_restrictions",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_season_date_ranges_season_id",
                table: "season_date_ranges",
                column: "season_id");

            migrationBuilder.CreateIndex(
                name: "ix_season_prices_rate_plan_id",
                table: "season_prices",
                column: "rate_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_season_prices_room_type_id",
                table: "season_prices",
                column: "room_type_id");

            migrationBuilder.CreateIndex(
                name: "ix_seasons_property_id",
                table: "seasons",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_tax_definitions_property_id",
                table: "tax_definitions",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_tax_definitions_property_id_code_effective_from",
                table: "tax_definitions",
                columns: new[] { "property_id", "code", "effective_from" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dynamic_pricing_rules");

            migrationBuilder.DropTable(
                name: "package_components");

            migrationBuilder.DropTable(
                name: "rate_overrides");

            migrationBuilder.DropTable(
                name: "rate_plan_room_types");

            migrationBuilder.DropTable(
                name: "rate_restrictions");

            migrationBuilder.DropTable(
                name: "season_date_ranges");

            migrationBuilder.DropTable(
                name: "season_prices");

            migrationBuilder.DropTable(
                name: "tax_definitions");

            migrationBuilder.DropTable(
                name: "rate_plans");

            migrationBuilder.DropTable(
                name: "seasons");

            migrationBuilder.DropTable(
                name: "cancellation_policies");

            migrationBuilder.DropTable(
                name: "channels");

            migrationBuilder.DropTable(
                name: "deposit_policies");
        }
    }
}
