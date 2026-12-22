using Pms.Contracts.Security;

namespace Pms.Web.Navigation;

/// <summary>A sidebar link. <see cref="Section"/> groups items under a heading.</summary>
public sealed record MenuItem(string Title, string Icon, string? Area, string Controller, string Action, string? Permission, string? Section = null);

/// <summary>The sidebar. Items the user lacks permission for are filtered out server-side (UI hint only; the API enforces).</summary>
public static class Menu
{
    public const string PropertySection = "Property";
    public const string RatesSection = "Rates";
    public const string GuestsSection = "Guests";
    public const string ReservationsSection = "Reservations";
    public const string BillingSection = "Billing";
    public const string FrontDeskSection = "Front desk";
    public const string HousekeepingSection = "Housekeeping";
    public const string ReportsSection = "Reports";
    public const string AdminSection = "Administration";

    public static readonly IReadOnlyList<MenuItem> Items =
    [
        new("Dashboard", "bi-speedometer2", null, "Home", "Index", null),
        new("Stay View", "bi-calendar3-week", "FrontDesk", "StayView", "Index", Permissions.StayView.Read, FrontDeskSection),
        new("Front desk", "bi-person-badge", "FrontDesk", "Home", "Index", Permissions.FrontDesk.Read, FrontDeskSection),
        new("Arrivals", "bi-box-arrow-in-right", "FrontDesk", "Lists", "Arrivals", Permissions.FrontDesk.Read, FrontDeskSection),
        new("In house", "bi-house-door", "FrontDesk", "Lists", "InHouse", Permissions.FrontDesk.Read, FrontDeskSection),
        new("Departures", "bi-box-arrow-right", "FrontDesk", "Lists", "Departures", Permissions.FrontDesk.Read, FrontDeskSection),
        new("No-shows", "bi-person-x", "FrontDesk", "Lists", "NoShows", Permissions.FrontDesk.Read, FrontDeskSection),
        new("Walk-in", "bi-person-plus", "FrontDesk", "WalkIn", "Index", Permissions.FrontDesk.WalkIn, FrontDeskSection),
        new("My shift", "bi-cash-coin", "Reports", "Shifts", "Index", Permissions.Reports.ShiftsOperate, FrontDeskSection),
        new("Concierge", "bi-bell", "FrontDesk", "Concierge", "Index", Permissions.Concierge.Read, FrontDeskSection),

        new("Room status", "bi-grid-3x3", "Housekeeping", "Home", "Index", Permissions.Housekeeping.Read, HousekeepingSection),
        new("Task board", "bi-kanban", "Housekeeping", "Tasks", "Index", Permissions.Housekeeping.Assign, HousekeepingSection),
        new("My tasks", "bi-phone", "Housekeeping", "My", "Index", Permissions.Housekeeping.Update, HousekeepingSection),
        new("Inspections", "bi-clipboard-check", "Housekeeping", "Inspections", "Index", Permissions.Housekeeping.Inspect, HousekeepingSection),
        new("Maintenance", "bi-tools", "Housekeeping", "Maintenance", "Index", Permissions.Housekeeping.MaintenanceRead, HousekeepingSection),
        new("Room count", "bi-123", "Housekeeping", "RoomCount", "Index", Permissions.Housekeeping.Read, HousekeepingSection),

        new("Dashboard", "bi-bar-chart", "Reports", "Home", "Index", Permissions.Reports.Financial, ReportsSection),
        new("Reports centre", "bi-file-earmark-bar-graph", "Reports", "Centre", "Index", Permissions.Reports.Read, ReportsSection),
        new("Night audit", "bi-moon", "Reports", "NightAudit", "Index", Permissions.Reports.NightAuditRun, ReportsSection),
        new("Shifts and sign-offs", "bi-person-check", "Reports", "Shifts", "All", Permissions.Reports.Financial, ReportsSection),

        new("Availability", "bi-calendar-range", "Reservations", "Availability", "Index", Permissions.Reservations.Read, ReservationsSection),
        new("New booking", "bi-calendar-plus", "Reservations", "Reservations", "New", Permissions.Reservations.Create, ReservationsSection),
        new("Reservations", "bi-calendar-check", "Reservations", "Reservations", "Index", Permissions.Reservations.Read, ReservationsSection),
        new("Groups and blocks", "bi-people-fill", "Reservations", "Groups", "Index", Permissions.Reservations.Read, ReservationsSection),
        new("Holds", "bi-hourglass-split", "Reservations", "Holds", "Index", Permissions.Reservations.Read, ReservationsSection),
        new("Waitlist", "bi-list-ol", "Reservations", "Waitlist", "Index", Permissions.Reservations.Read, ReservationsSection),
        new("Lost demand", "bi-graph-down-arrow", "Reservations", "Waitlist", "LostDemand", Permissions.Reservations.Read, ReservationsSection),
        new("Channel allocations", "bi-diagram-2", "Reservations", "Allocations", "Index", Permissions.Reservations.Read, ReservationsSection),

        new("Folios", "bi-journal-text", "Billing", "Folios", "Index", Permissions.Billing.FolioRead, BillingSection),
        new("Invoices", "bi-receipt", "Billing", "Invoices", "Index", Permissions.Billing.FolioRead, BillingSection),
        new("Room charges", "bi-moon-stars", "Billing", "RoomCharges", "Index", Permissions.Billing.RoomCharges, BillingSection),
        new("Transaction codes", "bi-upc", "Billing", "TransactionCodes", "Index", Permissions.Billing.FolioRead, BillingSection),
        new("POS outlets", "bi-shop", "Billing", "Outlets", "Index", Permissions.Billing.Setup, BillingSection),
        new("Accounting export", "bi-journal-arrow-up", "Billing", "AccountingExports", "Index", Permissions.Interfaces.AccountingExport, BillingSection),

        new("Guest search", "bi-people", "Guests", "Guests", "Index", Permissions.Guests.Read, GuestsSection),
        new("Duplicate review", "bi-intersect", "Guests", "Duplicates", "Index", Permissions.Guests.Merge, GuestsSection),
        new("Companies and agents", "bi-briefcase", "Guests", "Companies", "Index", Permissions.Guests.Read, GuestsSection),
        new("Sources and segments", "bi-diagram-3", "Guests", "Sources", "Index", Permissions.Guests.Read, GuestsSection),

        new("Rate calendar", "bi-calendar3", "Rates", "Calendar", "Index", Permissions.Rates.Read, RatesSection),
        new("Rate plans", "bi-tags", "Rates", "RatePlans", "Index", Permissions.Rates.Read, RatesSection),
        new("Seasons", "bi-sun", "Rates", "Seasons", "Index", Permissions.Rates.Read, RatesSection),
        new("Dynamic rules", "bi-graph-up-arrow", "Rates", "DynamicRules", "Index", Permissions.Rates.Read, RatesSection),
        new("Policies", "bi-piggy-bank", "Rates", "DepositPolicies", "Index", Permissions.Rates.Read, RatesSection),
        new("Taxes and charges", "bi-percent", "Rates", "Taxes", "Index", Permissions.Taxes.Read, RatesSection),
        new("Rate quote", "bi-calculator", "Rates", "Quote", "Index", Permissions.Rates.Read, RatesSection),

        new("Rooms", "bi-door-closed", "Admin", "Rooms", "Index", Permissions.Rooms.Read, PropertySection),
        new("Room types", "bi-grid-3x3-gap", "Admin", "RoomTypes", "Index", Permissions.Rooms.Read, PropertySection),
        new("Amenities", "bi-cup-hot", "Admin", "Amenities", "Index", Permissions.Rooms.Read, PropertySection),
        new("Room attributes", "bi-tags", "Admin", "RoomAttributes", "Index", Permissions.Rooms.Read, PropertySection),
        new("Property settings", "bi-building-gear", "Admin", "PropertySettings", "Index", Permissions.Admin.PropertyManage, PropertySection),

        new("Properties", "bi-buildings", "Admin", "Properties", "Index", Permissions.Admin.PropertyManage, AdminSection),
        new("Users", "bi-person-gear", "Admin", "Users", "Index", Permissions.Admin.UsersManage, AdminSection),
        new("Roles", "bi-shield-lock", "Admin", "Roles", "Index", Permissions.Admin.RolesManage, AdminSection),
        new("Permissions", "bi-key", "Admin", "Permissions", "Index", Permissions.Admin.RolesManage, AdminSection),
        new("Audit log", "bi-journal-text", "Admin", "AuditLogs", "Index", Permissions.Admin.AuditRead, AdminSection),
        new("Interfaces", "bi-plug", "Admin", "Integrations", "Index", Permissions.Interfaces.Monitor, AdminSection),
    ];
}
