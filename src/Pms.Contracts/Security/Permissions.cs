namespace Pms.Contracts.Security;

public sealed record PermissionDefinition(string Name, string Module, string Description);

/// <summary>
/// The permission catalogue. Names are "module.action" and are referenced from [HasPermission], the
/// asp-permission tag helper and IRequirePermission. The seeder syncs this list into the permissions table.
/// Never rename a permission without a data migration.
/// </summary>
public static class Permissions
{
    public static class FrontDesk
    {
        public const string Read = "frontdesk.read";
        public const string CheckIn = "frontdesk.checkin";
        public const string CheckOut = "frontdesk.checkout";
        public const string WalkIn = "frontdesk.walkin";
        public const string NoShow = "frontdesk.noshow";
        public const string RoomAssign = "frontdesk.roomassign";
        public const string RoomMove = "frontdesk.roommove";
        /// <summary>Manager override: check in to a room that is not clean, or check out with a balance due (each needs a reason).</summary>
        public const string Override = "frontdesk.override";
    }

    public static class StayView
    {
        public const string Read = "stayview.read";
    }

    public static class Reservations
    {
        public const string Read = "reservations.read";
        public const string Create = "reservations.create";
        public const string Update = "reservations.update";
        public const string Cancel = "reservations.cancel";
        public const string Groups = "reservations.groups";
        public const string Holds = "reservations.holds";
        public const string ChannelAllocate = "channels.allocate";
        public const string Overbook = "reservations.overbook";
    }

    public static class Rates
    {
        public const string Create = "rates.create";
        public const string Read = "rates.read";
        public const string Update = "rates.update";
        public const string Delete = "rates.delete";
        public const string Override = "rates.override";
    }

    public static class Taxes
    {
        public const string Read = "taxes.read";
        public const string Manage = "taxes.manage";
    }

    public static class Guests
    {
        public const string Read = "guests.read";
        public const string Create = "guests.create";
        public const string Update = "guests.update";
        public const string Merge = "guests.merge";
        public const string IdentityRead = "guests.identity.read";
        public const string Setup = "guests.setup";
    }

    public static class Billing
    {
        public const string FolioRead = "folio.read";
        public const string FolioPost = "folio.post";
        public const string FolioVoid = "folio.void";
        public const string FolioAdjust = "folio.adjust";
        public const string FolioRefund = "folio.refund";
        public const string FolioSplit = "folio.split";
        public const string PaymentsPost = "payments.post";
        public const string InvoicesIssue = "invoices.issue";
        public const string InvoicesCredit = "invoices.credit";
        public const string Setup = "billing.setup";
        public const string RoomCharges = "billing.roomcharges";
        public const string CityLedger = "billing.cityledger";
    }

    public static class Housekeeping
    {
        public const string Read = "housekeeping.read";
        public const string Update = "housekeeping.update";
        public const string Assign = "housekeeping.assign";
        public const string Inspect = "housekeeping.inspect";
        public const string RoomsOutOfOrder = "rooms.outoforder";
        public const string MaintenanceRead = "maintenance.read";
        public const string MaintenanceCreate = "maintenance.create";
        public const string MaintenanceManage = "maintenance.manage";
    }

    public static class Reports
    {
        public const string Read = "reports.read";
        public const string Financial = "reports.financial";
        public const string Export = "reports.export";
        public const string NightAuditRun = "nightaudit.run";
        /// <summary>Phase 8: open and close your own cashier / front-desk shift.</summary>
        public const string ShiftsOperate = "shifts.operate";
    }

    public static class Rooms
    {
        public const string Read = "rooms.read";
        public const string Manage = "rooms.manage";
    }

    /// <summary>Phase 9: interfaces to outside systems. The <c>Api*</c> permissions belong to API clients (one per interface role).</summary>
    public static class Interfaces
    {
        public const string Manage = "interfaces.manage";
        public const string Monitor = "interfaces.monitor";
        public const string Pos = "interfaces.pos";
        public const string Channel = "interfaces.channel";
        public const string Ibe = "interfaces.ibe";
        public const string Payments = "interfaces.payments";
        public const string Concierge = "interfaces.concierge";
        /// <summary>Held only by a vendor webhook (signed with an interface's webhook secret), never by a role.</summary>
        public const string Webhook = "interfaces.webhook";
        public const string AccountingExport = "accounting.export";

        /// <summary>Held only by interface API clients, never by staff roles.</summary>
        public static readonly IReadOnlyList<string> ApiOnly = [Pos, Channel, Ibe, Payments, Concierge, Webhook];
    }

    public static class Concierge
    {
        public const string Read = "concierge.read";
        public const string Manage = "concierge.manage";
    }

    public static class Admin
    {
        public const string PropertyManage = "property.manage";
        public const string UsersManage = "users.manage";
        public const string RolesManage = "roles.manage";
        public const string ApiClientsManage = "apiclients.manage";
        public const string AuditRead = "audit.read";
    }

    public static readonly IReadOnlyList<PermissionDefinition> All =
    [
        new(FrontDesk.Read, "Front desk", "View the front desk (arrivals, in-house, departures)"),
        new(FrontDesk.CheckIn, "Front desk", "Check guests in"),
        new(FrontDesk.CheckOut, "Front desk", "Check guests out"),
        new(FrontDesk.WalkIn, "Front desk", "Create walk-in stays"),
        new(FrontDesk.NoShow, "Front desk", "Mark reservations as no-show"),
        new(FrontDesk.RoomAssign, "Front desk", "Assign rooms before arrival"),
        new(FrontDesk.RoomMove, "Front desk", "Move in-house guests to another room"),
        new(FrontDesk.Override, "Front desk", "Override check-in to a room that is not clean and check-out with a balance due (with a reason)"),
        new(StayView.Read, "Front desk", "View the Stay View calendar"),

        new(Reservations.Read, "Reservations", "View reservations"),
        new(Reservations.Create, "Reservations", "Create reservations"),
        new(Reservations.Update, "Reservations", "Modify reservations"),
        new(Reservations.Cancel, "Reservations", "Cancel reservations"),
        new(Reservations.Groups, "Reservations", "Manage group bookings"),
        new(Reservations.Holds, "Reservations", "Manage holds and waitlist"),
        new(Reservations.ChannelAllocate, "Reservations", "Manage OTA / channel allocations"),
        new(Reservations.Overbook, "Reservations", "Book beyond availability (with a reason)"),

        new(Rates.Create, "Rates", "Create rate plans"),
        new(Rates.Read, "Rates", "View rate plans"),
        new(Rates.Update, "Rates", "Update rate plans"),
        new(Rates.Delete, "Rates", "Retire rate plans"),
        new(Rates.Override, "Rates", "Override a rate on a reservation"),
        new(Taxes.Read, "Taxes", "View tax and charge configuration"),
        new(Taxes.Manage, "Taxes", "Configure taxes and charges (SST, tourism tax, service charge)"),

        new(Guests.Read, "Guests", "View guest profiles"),
        new(Guests.Create, "Guests", "Create guest profiles"),
        new(Guests.Update, "Guests", "Update guest profiles"),
        new(Guests.Merge, "Guests", "Merge duplicate guest profiles"),
        new(Guests.IdentityRead, "Guests", "Reveal identity-document numbers and view scans (logged)"),
        new(Guests.Setup, "Guests", "Manage sources of business, segments and company / travel-agent profiles"),

        new(Billing.FolioRead, "Billing", "View folios"),
        new(Billing.FolioPost, "Billing", "Post charges to folios"),
        new(Billing.FolioVoid, "Billing", "Void folio entries"),
        new(Billing.FolioAdjust, "Billing", "Post adjustments"),
        new(Billing.FolioRefund, "Billing", "Issue refunds"),
        new(Billing.FolioSplit, "Billing", "Split folios / transfer charges"),
        new(Billing.PaymentsPost, "Billing", "Take payments and deposits"),
        new(Billing.InvoicesIssue, "Billing", "Issue invoices"),
        new(Billing.InvoicesCredit, "Billing", "Issue credit notes against invoices"),
        new(Billing.Setup, "Billing", "Manage transaction codes"),
        new(Billing.RoomCharges, "Billing", "Run the nightly room-charge posting by hand"),
        new(Billing.CityLedger, "Billing", "Settle folios to the city ledger (company accounts)"),

        new(Housekeeping.Read, "Housekeeping", "View room status and task queues"),
        new(Housekeeping.Update, "Housekeeping", "Change room clean/dirty status"),
        new(Housekeeping.Assign, "Housekeeping", "Assign cleaning tasks"),
        new(Housekeeping.Inspect, "Housekeeping", "Sign off room inspections"),
        new(Housekeeping.RoomsOutOfOrder, "Housekeeping", "Set rooms out of order / out of service"),
        new(Housekeeping.MaintenanceRead, "Housekeeping", "View maintenance tickets"),
        new(Housekeeping.MaintenanceCreate, "Housekeeping", "Raise maintenance tickets"),
        new(Housekeeping.MaintenanceManage, "Housekeeping", "Assign and close maintenance tickets"),

        new(Rooms.Read, "Rooms", "View room types, rooms, amenities and attributes"),
        new(Rooms.Manage, "Rooms", "Configure room types, rooms, amenities and attributes"),

        new(Reports.Read, "Reports", "View operational reports"),
        new(Reports.Financial, "Reports", "View financial and revenue reports"),
        new(Reports.Export, "Reports", "Export reports to CSV / PDF"),
        new(Reports.NightAuditRun, "Reports", "Run the night audit"),
        new(Reports.ShiftsOperate, "Reports", "Open and close your own cashier or front-desk shift"),

        new(Interfaces.Manage, "Interfaces", "Configure interfaces, mappings and interface API clients"),
        new(Interfaces.Monitor, "Interfaces", "View interface messages and logs; retry or discard failed messages"),
        new(Interfaces.Pos, "Interfaces", "API: point of sale (guest lookup, charges, voids)"),
        new(Interfaces.Channel, "Interfaces", "API: channel manager bookings"),
        new(Interfaces.Ibe, "Interfaces", "API: internet booking engine (search, quote, book, cancel)"),
        new(Interfaces.Payments, "Interfaces", "API: payment gateway webhooks"),
        new(Interfaces.Concierge, "Interfaces", "API: external concierge system"),
        new(Interfaces.Webhook, "Interfaces", "Webhook: signed vendor notifications (never granted to a role)"),
        new(Interfaces.AccountingExport, "Interfaces", "Download and re-run accounting exports"),
        new(Concierge.Read, "Concierge", "View guest service requests and vendors"),
        new(Concierge.Manage, "Concierge", "Create and update guest service requests and vendors"),

        new(Admin.PropertyManage, "Admin", "Configure property settings and create properties"),
        new(Admin.UsersManage, "Admin", "Manage users"),
        new(Admin.RolesManage, "Admin", "Manage roles and their permissions"),
        new(Admin.ApiClientsManage, "Admin", "Manage API clients and keys"),
        new(Admin.AuditRead, "Admin", "View the audit log"),
    ];

    public static readonly IReadOnlySet<string> AllNames = All.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
}
