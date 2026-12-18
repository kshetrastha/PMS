using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Pms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Billing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "document_sequences",
                columns: table => new
                {
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    last_number = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_sequences", x => new { x.property_id, x.document_type, x.year });
                    table.ForeignKey(
                        name: "fk_document_sequences_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "folios",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reservation_room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    group_id = table.Column<Guid>(type: "uuid", nullable: true),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    status = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    closed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_folios", x => x.id);
                    table.CheckConstraint("ck_folios_owner", "(kind = 'Reservation' AND reservation_id IS NOT NULL AND reservation_room_id IS NOT NULL) OR (kind = 'GroupMaster' AND group_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_folios_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folios_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folios_reservation_rooms_reservation_room_id",
                        column: x => x.reservation_room_id,
                        principalTable: "reservation_rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folios_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "transaction_codes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    side = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    tax_category = table.Column<int>(type: "integer", nullable: false),
                    revenue_account_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    system_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    manual_posting = table.Column<bool>(type: "boolean", nullable: false),
                    price_includes_tax = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("pk_transaction_codes", x => x.id);
                    table.ForeignKey(
                        name: "fk_transaction_codes_properties_property_id",
                        column: x => x.property_id,
                        principalTable: "properties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "folio_windows",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    folio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    payee_type = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    payee_guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    payee_company_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    closed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_folio_windows", x => x.id);
                    table.CheckConstraint("ck_folio_windows_number", "number BETWEEN 1 AND 8");
                    table.CheckConstraint("ck_folio_windows_payee", "(payee_type = 'Guest' AND payee_guest_id IS NOT NULL AND payee_company_id IS NULL) OR (payee_type = 'Company' AND payee_company_id IS NOT NULL AND payee_guest_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_folio_windows_company_profiles_payee_company_id",
                        column: x => x.payee_company_id,
                        principalTable: "company_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folio_windows_folios_folio_id",
                        column: x => x.folio_id,
                        principalTable: "folios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folio_windows_guests_payee_guest_id",
                        column: x => x.payee_guest_id,
                        principalTable: "guests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "routing_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reservation_room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    group_id = table.Column<Guid>(type: "uuid", nullable: true),
                    description = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    categories = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    transaction_code_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    from_date = table.Column<DateOnly>(type: "date", nullable: true),
                    to_date = table.Column<DateOnly>(type: "date", nullable: true),
                    target_folio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_window = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("pk_routing_rules", x => x.id);
                    table.CheckConstraint("ck_routing_rules_owner", "reservation_id IS NOT NULL OR group_id IS NOT NULL");
                    table.ForeignKey(
                        name: "fk_routing_rules_folios_target_folio_id",
                        column: x => x.target_folio_id,
                        principalTable: "folios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_routing_rules_groups_group_id",
                        column: x => x.group_id,
                        principalTable: "groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_routing_rules_reservation_rooms_reservation_room_id",
                        column: x => x.reservation_room_id,
                        principalTable: "reservation_rooms",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_routing_rules_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "folio_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    folio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    window_id = table.Column<Guid>(type: "uuid", nullable: false),
                    window_number = table.Column<int>(type: "integer", nullable: false),
                    transaction_code_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    debit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    credit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(10,3)", precision: 10, scale: 3, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    service_date = table.Column<DateOnly>(type: "date", nullable: false),
                    posted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    posted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    actor_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    source_system = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    posting_key = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    parent_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tax_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    void_of_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    adjustment_of_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    transfer_of_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    refund_of_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    transfer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    routed_from_folio_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reservation_room_id = table.Column<Guid>(type: "uuid", nullable: true),
                    deposit_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    payment_method = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    gateway_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    authorization_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    card_brand = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    card_last4 = table.Column<string>(type: "character(4)", fixedLength: true, maxLength: 4, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_folio_entries", x => x.id);
                    table.UniqueConstraint("ak_folio_entries_sequence", x => x.sequence);
                    table.CheckConstraint("ck_folio_entries_one_side", "debit = 0 OR credit = 0");
                    table.CheckConstraint("ck_folio_entries_quantity", "quantity > 0");
                    table.ForeignKey(
                        name: "fk_folio_entries_folio_entries_adjustment_of_entry_id",
                        column: x => x.adjustment_of_entry_id,
                        principalTable: "folio_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folio_entries_folio_entries_parent_entry_id",
                        column: x => x.parent_entry_id,
                        principalTable: "folio_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folio_entries_folio_entries_refund_of_entry_id",
                        column: x => x.refund_of_entry_id,
                        principalTable: "folio_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folio_entries_folio_entries_transfer_of_entry_id",
                        column: x => x.transfer_of_entry_id,
                        principalTable: "folio_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folio_entries_folio_entries_void_of_entry_id",
                        column: x => x.void_of_entry_id,
                        principalTable: "folio_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folio_entries_folio_windows_window_id",
                        column: x => x.window_id,
                        principalTable: "folio_windows",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folio_entries_folios_folio_id",
                        column: x => x.folio_id,
                        principalTable: "folios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folio_entries_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_folio_entries_transaction_codes_transaction_code_id",
                        column: x => x.transaction_code_id,
                        principalTable: "transaction_codes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "invoices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    sequence_year = table.Column<int>(type: "integer", nullable: false),
                    sequence_number = table.Column<int>(type: "integer", nullable: false),
                    folio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    window_id = table.Column<Guid>(type: "uuid", nullable: false),
                    window_number = table.Column<int>(type: "integer", nullable: false),
                    folio_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    confirmation_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    guest_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    room_number = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    arrival = table.Column<DateOnly>(type: "date", nullable: true),
                    departure = table.Column<DateOnly>(type: "date", nullable: true),
                    issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                    posted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    issued_by = table.Column<Guid>(type: "uuid", nullable: true),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    payee_type = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    payee_guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    payee_company_id = table.Column<Guid>(type: "uuid", nullable: true),
                    payee_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    payee_address = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    payee_registration_no = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    payee_sst_registration_no = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    payee_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    seller_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    seller_address = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    seller_registration_no = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    seller_sst_registration_no = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    seller_tourism_tax_registration_no = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    subtotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    tax_total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    settled = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    balance_due = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    credited_invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    template_version = table.Column<int>(type: "integer", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoices", x => x.id);
                    table.ForeignKey(
                        name: "fk_invoices_folio_windows_window_id",
                        column: x => x.window_id,
                        principalTable: "folio_windows",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_invoices_folios_folio_id",
                        column: x => x.folio_id,
                        principalTable: "folios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_invoices_invoices_credited_invoice_id",
                        column: x => x.credited_invoice_id,
                        principalTable: "invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "advance_deposit_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency_code = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false),
                    method = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    posted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    posted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    actor_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    related_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    folio_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    gateway_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    authorization_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    card_brand = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    card_last4 = table.Column<string>(type: "character(4)", fixedLength: true, maxLength: 4, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_advance_deposit_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_advance_deposit_entries_advance_deposit_entries_related_ent",
                        column: x => x.related_entry_id,
                        principalTable: "advance_deposit_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_advance_deposit_entries_folio_entries_folio_entry_id",
                        column: x => x.folio_entry_id,
                        principalTable: "folio_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_advance_deposit_entries_reservations_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "invoice_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    folio_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(10,3)", precision: 10, scale: 3, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    tax_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    is_credit_note = table.Column<bool>(type: "boolean", nullable: false),
                    posted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoice_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_invoice_lines_folio_entries_folio_entry_id",
                        column: x => x.folio_entry_id,
                        principalTable: "folio_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_invoice_lines_invoices_invoice_id",
                        column: x => x.invoice_id,
                        principalTable: "invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "invoice_tax_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    property_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tax_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    posted_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoice_tax_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_invoice_tax_lines_invoices_invoice_id",
                        column: x => x.invoice_id,
                        principalTable: "invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_advance_deposit_entries_folio_entry_id",
                table: "advance_deposit_entries",
                column: "folio_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_advance_deposit_entries_property_id",
                table: "advance_deposit_entries",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_advance_deposit_entries_related_entry_id",
                table: "advance_deposit_entries",
                column: "related_entry_id",
                unique: true,
                filter: "kind = 'Void'");

            migrationBuilder.CreateIndex(
                name: "ix_advance_deposit_entries_reservation_id",
                table: "advance_deposit_entries",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_adjustment_of_entry_id",
                table: "folio_entries",
                column: "adjustment_of_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_folio_id",
                table: "folio_entries",
                column: "folio_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_parent_entry_id",
                table: "folio_entries",
                column: "parent_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_property_id",
                table: "folio_entries",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_property_id_business_date",
                table: "folio_entries",
                columns: new[] { "property_id", "business_date" });

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_property_id_posting_key",
                table: "folio_entries",
                columns: new[] { "property_id", "posting_key" },
                unique: true,
                filter: "posting_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_refund_of_entry_id",
                table: "folio_entries",
                column: "refund_of_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_reservation_id",
                table: "folio_entries",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_reservation_room_id",
                table: "folio_entries",
                column: "reservation_room_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_transaction_code_id",
                table: "folio_entries",
                column: "transaction_code_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_transfer_of_entry_id",
                table: "folio_entries",
                column: "transfer_of_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_void_of_entry_id",
                table: "folio_entries",
                column: "void_of_entry_id",
                unique: true,
                filter: "void_of_entry_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_folio_entries_window_id_sequence",
                table: "folio_entries",
                columns: new[] { "window_id", "sequence" });

            migrationBuilder.CreateIndex(
                name: "ix_folio_windows_folio_id_number",
                table: "folio_windows",
                columns: new[] { "folio_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_folio_windows_payee_company_id",
                table: "folio_windows",
                column: "payee_company_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_windows_payee_guest_id",
                table: "folio_windows",
                column: "payee_guest_id");

            migrationBuilder.CreateIndex(
                name: "ix_folio_windows_property_id",
                table: "folio_windows",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_folios_group_id",
                table: "folios",
                column: "group_id",
                unique: true,
                filter: "kind = 'GroupMaster'");

            migrationBuilder.CreateIndex(
                name: "ix_folios_property_id",
                table: "folios",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_folios_property_id_number",
                table: "folios",
                columns: new[] { "property_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_folios_reservation_id",
                table: "folios",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_folios_reservation_room_id",
                table: "folios",
                column: "reservation_room_id",
                unique: true,
                filter: "reservation_room_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_lines_folio_entry_id",
                table: "invoice_lines",
                column: "folio_entry_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_lines_invoice_id_line_number",
                table: "invoice_lines",
                columns: new[] { "invoice_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_invoice_lines_property_id",
                table: "invoice_lines",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoice_tax_lines_invoice_id_tax_code",
                table: "invoice_tax_lines",
                columns: new[] { "invoice_id", "tax_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_invoice_tax_lines_property_id",
                table: "invoice_tax_lines",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_credited_invoice_id",
                table: "invoices",
                column: "credited_invoice_id",
                unique: true,
                filter: "credited_invoice_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_folio_id",
                table: "invoices",
                column: "folio_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_property_id",
                table: "invoices",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_property_id_number",
                table: "invoices",
                columns: new[] { "property_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_invoices_property_id_type_sequence_year_sequence_number",
                table: "invoices",
                columns: new[] { "property_id", "type", "sequence_year", "sequence_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_invoices_reservation_id",
                table: "invoices",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_window_id",
                table: "invoices",
                column: "window_id");

            migrationBuilder.CreateIndex(
                name: "ix_routing_rules_group_id",
                table: "routing_rules",
                column: "group_id");

            migrationBuilder.CreateIndex(
                name: "ix_routing_rules_property_id",
                table: "routing_rules",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_routing_rules_reservation_id",
                table: "routing_rules",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "ix_routing_rules_reservation_room_id",
                table: "routing_rules",
                column: "reservation_room_id");

            migrationBuilder.CreateIndex(
                name: "ix_routing_rules_target_folio_id",
                table: "routing_rules",
                column: "target_folio_id");

            migrationBuilder.CreateIndex(
                name: "ix_transaction_codes_property_id",
                table: "transaction_codes",
                column: "property_id");

            migrationBuilder.CreateIndex(
                name: "ix_transaction_codes_property_id_code",
                table: "transaction_codes",
                columns: new[] { "property_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_transaction_codes_property_id_system_key",
                table: "transaction_codes",
                columns: new[] { "property_id", "system_key" },
                unique: true,
                filter: "system_key IS NOT NULL");

            // Global rule 1: posted financial data is insert-only (trigger for every role, UPDATE/DELETE/TRUNCATE revoked from pms_app).
            migrationBuilder.MakeInsertOnly("folio_entries");
            migrationBuilder.MakeInsertOnly("advance_deposit_entries");
            migrationBuilder.MakeInsertOnly("invoices");
            migrationBuilder.MakeInsertOnly("invoice_lines");
            migrationBuilder.MakeInsertOnly("invoice_tax_lines");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "advance_deposit_entries");

            migrationBuilder.DropTable(
                name: "document_sequences");

            migrationBuilder.DropTable(
                name: "invoice_lines");

            migrationBuilder.DropTable(
                name: "invoice_tax_lines");

            migrationBuilder.DropTable(
                name: "routing_rules");

            migrationBuilder.DropTable(
                name: "folio_entries");

            migrationBuilder.DropTable(
                name: "invoices");

            migrationBuilder.DropTable(
                name: "transaction_codes");

            migrationBuilder.DropTable(
                name: "folio_windows");

            migrationBuilder.DropTable(
                name: "folios");
        }
    }
}
