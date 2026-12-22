using Pms.Contracts.Security;
using static Pms.Contracts.Security.Permissions;

namespace Pms.Application.Security;

// Permission names live in Pms.Contracts.Security.Permissions so Pms.Web can share them for UI hints.

/// <summary>Seeded roles and their default permissions. The seeder resets system roles to this matrix on startup.</summary>
public static class SystemRoles
{
    public const string FrontOffice = "FrontOffice";
    public const string Housekeeping = "Housekeeping";
    public const string Manager = "Manager";
    public const string Accounting = "Accounting";
    public const string Admin = "Admin";
    public const string InterfacePos = "Interface: POS";
    public const string InterfaceChannel = "Interface: Channel manager";
    public const string InterfaceIbe = "Interface: Booking engine";
    public const string InterfacePayments = "Interface: Payment gateway";
    public const string InterfaceConcierge = "Interface: Concierge";

    /// <summary>The role of an interface's API client (and of its signed webhooks); null for kinds with no inbound API.</summary>
    public static string? ForInterface(Pms.Domain.Integrations.IntegrationKind kind) => kind switch
    {
        Pms.Domain.Integrations.IntegrationKind.Pos => InterfacePos,
        Pms.Domain.Integrations.IntegrationKind.ChannelManager => InterfaceChannel,
        Pms.Domain.Integrations.IntegrationKind.Ibe => InterfaceIbe,
        Pms.Domain.Integrations.IntegrationKind.PaymentGateway => InterfacePayments,
        Pms.Domain.Integrations.IntegrationKind.Concierge => InterfaceConcierge,
        _ => null,
    };

    private static readonly string[] AdminOnly = [Permissions.Admin.UsersManage, Permissions.Admin.RolesManage, Permissions.Admin.ApiClientsManage,
        Permissions.Interfaces.Manage, .. Permissions.Interfaces.ApiOnly];

    public static readonly IReadOnlyDictionary<string, (string Description, IReadOnlyList<string> Permissions)> Matrix =
        new Dictionary<string, (string, IReadOnlyList<string>)>
        {
            [FrontOffice] = ("Front desk agents", [
                StayView.Read, FrontDesk.Read, FrontDesk.CheckIn, FrontDesk.CheckOut, FrontDesk.WalkIn, FrontDesk.NoShow, FrontDesk.RoomAssign, FrontDesk.RoomMove,
                Reservations.Read, Reservations.Create, Reservations.Update, Reservations.Cancel, Reservations.Groups, Reservations.Holds,
                Guests.Read, Guests.Create, Guests.Update, Guests.IdentityRead,
                Rates.Read, Taxes.Read,
                Billing.FolioRead, Billing.FolioPost, Billing.PaymentsPost,
                Permissions.Housekeeping.Read, Permissions.Housekeeping.MaintenanceCreate,
                Reports.Read, Reports.ShiftsOperate,
                Permissions.Concierge.Read, Permissions.Concierge.Manage,
                Rooms.Read,
            ]),
            [Housekeeping] = ("Housekeeping staff and supervisors", [
                StayView.Read,
                Permissions.Housekeeping.Read, Permissions.Housekeeping.Update, Permissions.Housekeeping.Assign,
                Permissions.Housekeeping.Inspect, Permissions.Housekeeping.RoomsOutOfOrder,
                Permissions.Housekeeping.MaintenanceRead, Permissions.Housekeeping.MaintenanceCreate,
                Rooms.Read,
            ]),
            [Accounting] = ("Accounts and night audit", [
                Billing.FolioRead, Billing.FolioPost, Billing.FolioVoid, Billing.FolioAdjust, Billing.FolioRefund,
                Billing.FolioSplit, Billing.PaymentsPost, Billing.InvoicesIssue, Billing.CityLedger,
                Rates.Read, Taxes.Read, Taxes.Manage, Reservations.Read, Guests.Read,
                Reports.Read, Reports.Financial, Reports.Export, Reports.NightAuditRun, Reports.ShiftsOperate,
                Permissions.Admin.AuditRead, Permissions.Interfaces.AccountingExport, Permissions.Interfaces.Monitor,
                Rooms.Read,
            ]),
            [Manager] = ("Duty and general managers", AllNames.Except(AdminOnly).ToList()),
            [Admin] = ("System administrators (all permissions)", AllNames.ToList()),
            // Phase 9: roles for interface API clients. Each holds its interface permission and what that interface needs to do its work.
            [InterfacePos] = ("API client: point of sale", [Permissions.Interfaces.Pos]),
            // A channel booking keeps the price the OTA sold (rates.override) and is accepted when the room type is full (default 4).
            [InterfaceChannel] = ("API client: channel manager", [Permissions.Interfaces.Channel, Rates.Override, Reservations.Overbook]),
            [InterfaceIbe] = ("API client: internet booking engine", [Permissions.Interfaces.Ibe]),
            [InterfacePayments] = ("API client: payment gateway webhooks", [Permissions.Interfaces.Payments]),
            [InterfaceConcierge] = ("API client: concierge system", [Permissions.Interfaces.Concierge]),
        };
}
