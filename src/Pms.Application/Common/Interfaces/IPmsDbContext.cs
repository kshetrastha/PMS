using Microsoft.EntityFrameworkCore;
using Pms.Domain.Auditing;
using Pms.Domain.Guests;
using Pms.Domain.Identity;
using Pms.Domain.Properties;
using Pms.Domain.Rates;
using Pms.Domain.Reservations;
using Pms.Domain.Rooms;
using Pms.Domain.Taxes;

namespace Pms.Application.Common.Interfaces;

public interface IPmsDbContext
{
    DbSet<Property> Properties { get; }
    DbSet<User> Users { get; }
    DbSet<Role> Roles { get; }
    DbSet<Permission> Permissions { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<UserPropertyAccess> UserPropertyAccess { get; }
    DbSet<ApiClient> ApiClients { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<RoomType> RoomTypes { get; }
    DbSet<RoomTypeAmenity> RoomTypeAmenities { get; }
    DbSet<Amenity> Amenities { get; }
    DbSet<RoomAttribute> RoomAttributes { get; }
    DbSet<Room> Rooms { get; }
    DbSet<RoomRoomAttribute> RoomRoomAttributes { get; }
    DbSet<RoomStatusPeriod> RoomStatusPeriods { get; }
    DbSet<TaxDefinition> TaxDefinitions { get; }
    DbSet<RatePlan> RatePlans { get; }
    DbSet<RatePlanRoomType> RatePlanRoomTypes { get; }
    DbSet<Season> Seasons { get; }
    DbSet<SeasonPrice> SeasonPrices { get; }
    DbSet<DynamicPricingRule> DynamicPricingRules { get; }
    DbSet<RateOverride> RateOverrides { get; }
    DbSet<RateRestriction> RateRestrictions { get; }
    DbSet<DepositPolicy> DepositPolicies { get; }
    DbSet<CancellationPolicy> CancellationPolicies { get; }
    DbSet<Channel> Channels { get; }
    DbSet<Guest> Guests { get; }
    DbSet<GuestIdentityDocument> GuestIdentityDocuments { get; }
    DbSet<GuestPreference> GuestPreferences { get; }
    DbSet<CommunicationLogEntry> CommunicationLogEntries { get; }
    DbSet<LoyaltyNote> LoyaltyNotes { get; }
    DbSet<GuestDuplicateDismissal> GuestDuplicateDismissals { get; }
    DbSet<SourceOfBusiness> SourcesOfBusiness { get; }
    DbSet<BusinessSegment> BusinessSegments { get; }
    DbSet<GeographicalSegment> GeographicalSegments { get; }
    DbSet<GeographicalSegmentCountry> GeographicalSegmentCountries { get; }
    DbSet<CompanyProfile> CompanyProfiles { get; }
    DbSet<Reservation> Reservations { get; }
    DbSet<ReservationRoom> ReservationRooms { get; }
    DbSet<ReservationNight> ReservationNights { get; }
    DbSet<ReservationRoomGuest> ReservationRoomGuests { get; }
    DbSet<ReservationStatusChange> ReservationStatusChanges { get; }
    DbSet<Group> Groups { get; }
    DbSet<GroupBlock> GroupBlocks { get; }
    DbSet<InventoryHold> InventoryHolds { get; }
    DbSet<WaitlistEntry> WaitlistEntries { get; }
    DbSet<LostDemand> LostDemand { get; }
    DbSet<ChannelAllocation> ChannelAllocations { get; }
    DbSet<ChannelInventoryChange> ChannelInventoryChanges { get; }
    DbSet<Domain.Billing.TransactionCode> TransactionCodes { get; }
    DbSet<Domain.Billing.Folio> Folios { get; }
    DbSet<Domain.Billing.FolioWindow> FolioWindows { get; }
    DbSet<Domain.Billing.FolioEntry> FolioEntries { get; }
    DbSet<Domain.Billing.RoutingRule> RoutingRules { get; }
    DbSet<Domain.Billing.AdvanceDepositEntry> AdvanceDepositEntries { get; }
    DbSet<Domain.Billing.Invoice> Invoices { get; }
    DbSet<Domain.Billing.InvoiceLine> InvoiceLines { get; }
    DbSet<Domain.Billing.InvoiceTaxLine> InvoiceTaxLines { get; }
    DbSet<Domain.FrontDesk.CheckInRecord> CheckInRecords { get; }
    DbSet<Domain.FrontDesk.CheckOutRecord> CheckOutRecords { get; }
    DbSet<Domain.FrontDesk.PaymentAuthorization> PaymentAuthorizations { get; }
    DbSet<Domain.Housekeeping.HousekeepingTask> HousekeepingTasks { get; }
    DbSet<Domain.Housekeeping.HousekeepingInspection> HousekeepingInspections { get; }
    DbSet<Domain.Housekeeping.RoomStatusEvent> RoomStatusEvents { get; }
    DbSet<Domain.Housekeeping.MaintenanceTicket> MaintenanceTickets { get; }
    DbSet<Domain.Housekeeping.MaintenanceTicketPhoto> MaintenanceTicketPhotos { get; }
    DbSet<Domain.Housekeeping.MaintenanceTicketEvent> MaintenanceTicketEvents { get; }
    DbSet<Domain.Housekeeping.StayChange> StayChanges { get; }
    DbSet<Domain.Reporting.BusinessDay> BusinessDays { get; }
    DbSet<Domain.Reporting.AuditRun> AuditRuns { get; }
    DbSet<Domain.Reporting.AuditRunStep> AuditRunSteps { get; }
    DbSet<Domain.Reporting.DailyRevenueSummary> DailyRevenueSummaries { get; }
    DbSet<Domain.Reporting.LedgerClose> LedgerCloses { get; }
    DbSet<Domain.Reporting.DailyStatistics> DailyStatistics { get; }
    DbSet<Domain.Reporting.DailySegmentStatistics> DailySegmentStatistics { get; }
    DbSet<Domain.Reporting.CashierShift> CashierShifts { get; }
    DbSet<Domain.Reporting.CashierShiftNote> CashierShiftNotes { get; }
    DbSet<Domain.Reporting.HousekeepingRoomCount> HousekeepingRoomCounts { get; }
    DbSet<Domain.Reporting.HousekeepingRoomCountLine> HousekeepingRoomCountLines { get; }
    DbSet<Domain.Integrations.IntegrationConfig> IntegrationConfigs { get; }
    DbSet<Domain.Integrations.OutboxMessage> OutboxMessages { get; }
    DbSet<Domain.Integrations.InboxMessage> InboxMessages { get; }
    DbSet<Domain.Integrations.IntegrationLog> IntegrationLogs { get; }
    DbSet<Domain.Integrations.IntegrationAlert> IntegrationAlerts { get; }
    DbSet<Domain.Integrations.Outlet> Outlets { get; }
    DbSet<Domain.Integrations.OutletItemMapping> OutletItemMappings { get; }
    DbSet<Domain.Integrations.ChannelMapping> ChannelMappings { get; }
    DbSet<Domain.Integrations.AccountingExport> AccountingExports { get; }
    DbSet<Domain.Integrations.StoredCard> StoredCards { get; }
    DbSet<Domain.Integrations.PaymentDispute> PaymentDisputes { get; }
    DbSet<Domain.Integrations.ConciergeVendor> ConciergeVendors { get; }
    DbSet<Domain.Integrations.ConciergeRequest> ConciergeRequests { get; }
    DbSet<AuditLog> AuditLogs { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Phase 9: forgets every tracked entity (after a rolled-back unit of work, before recording its failure).</summary>
    void ClearChanges();
}
