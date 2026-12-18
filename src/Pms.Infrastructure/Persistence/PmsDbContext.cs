using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Pms.Application.Common.Interfaces;
using Pms.Domain.Auditing;
using Pms.Domain.Common;
using Pms.Domain.Guests;
using Pms.Domain.Identity;
using Pms.Domain.Properties;
using Pms.Domain.Rates;
using Pms.Domain.Reservations;
using Pms.Domain.Rooms;
using Pms.Domain.Taxes;

namespace Pms.Infrastructure.Persistence;

public class PmsDbContext : DbContext, IPmsDbContext
{
    public const string PropertyFilter = "Property";

    private readonly ICurrentUser _currentUser;

    public PmsDbContext(DbContextOptions<PmsDbContext> options, ICurrentUser currentUser) : base(options)
        => _currentUser = currentUser;

    /// <summary>For test/derived contexts that add entities.</summary>
    protected PmsDbContext(DbContextOptions options, ICurrentUser currentUser) : base(options)
        => _currentUser = currentUser;

    /// <summary>
    /// Read by the property query filter on every query (EF parameterises context members).
    /// No selected property => Guid.Empty => no rows (fail closed).
    /// </summary>
    public Guid CurrentPropertyId => _currentUser.PropertyId ?? Guid.Empty;

    public DbSet<Property> Properties => Set<Property>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<UserPropertyAccess> UserPropertyAccess => Set<UserPropertyAccess>();
    public DbSet<ApiClient> ApiClients => Set<ApiClient>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<RoomType> RoomTypes => Set<RoomType>();
    public DbSet<RoomTypeAmenity> RoomTypeAmenities => Set<RoomTypeAmenity>();
    public DbSet<Amenity> Amenities => Set<Amenity>();
    public DbSet<RoomAttribute> RoomAttributes => Set<RoomAttribute>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<RoomRoomAttribute> RoomRoomAttributes => Set<RoomRoomAttribute>();
    public DbSet<RoomStatusPeriod> RoomStatusPeriods => Set<RoomStatusPeriod>();
    public DbSet<TaxDefinition> TaxDefinitions => Set<TaxDefinition>();
    public DbSet<RatePlan> RatePlans => Set<RatePlan>();
    public DbSet<RatePlanRoomType> RatePlanRoomTypes => Set<RatePlanRoomType>();
    public DbSet<Season> Seasons => Set<Season>();
    public DbSet<SeasonPrice> SeasonPrices => Set<SeasonPrice>();
    public DbSet<DynamicPricingRule> DynamicPricingRules => Set<DynamicPricingRule>();
    public DbSet<RateOverride> RateOverrides => Set<RateOverride>();
    public DbSet<RateRestriction> RateRestrictions => Set<RateRestriction>();
    public DbSet<DepositPolicy> DepositPolicies => Set<DepositPolicy>();
    public DbSet<CancellationPolicy> CancellationPolicies => Set<CancellationPolicy>();
    public DbSet<Channel> Channels => Set<Channel>();
    public DbSet<Guest> Guests => Set<Guest>();
    public DbSet<GuestIdentityDocument> GuestIdentityDocuments => Set<GuestIdentityDocument>();
    public DbSet<GuestPreference> GuestPreferences => Set<GuestPreference>();
    public DbSet<CommunicationLogEntry> CommunicationLogEntries => Set<CommunicationLogEntry>();
    public DbSet<LoyaltyNote> LoyaltyNotes => Set<LoyaltyNote>();
    public DbSet<GuestDuplicateDismissal> GuestDuplicateDismissals => Set<GuestDuplicateDismissal>();
    public DbSet<SourceOfBusiness> SourcesOfBusiness => Set<SourceOfBusiness>();
    public DbSet<BusinessSegment> BusinessSegments => Set<BusinessSegment>();
    public DbSet<GeographicalSegment> GeographicalSegments => Set<GeographicalSegment>();
    public DbSet<GeographicalSegmentCountry> GeographicalSegmentCountries => Set<GeographicalSegmentCountry>();
    public DbSet<CompanyProfile> CompanyProfiles => Set<CompanyProfile>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<ReservationRoom> ReservationRooms => Set<ReservationRoom>();
    public DbSet<ReservationNight> ReservationNights => Set<ReservationNight>();
    public DbSet<ReservationRoomGuest> ReservationRoomGuests => Set<ReservationRoomGuest>();
    public DbSet<ReservationStatusChange> ReservationStatusChanges => Set<ReservationStatusChange>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<GroupBlock> GroupBlocks => Set<GroupBlock>();
    public DbSet<InventoryHold> InventoryHolds => Set<InventoryHold>();
    public DbSet<WaitlistEntry> WaitlistEntries => Set<WaitlistEntry>();
    public DbSet<LostDemand> LostDemand => Set<LostDemand>();
    public DbSet<ChannelAllocation> ChannelAllocations => Set<ChannelAllocation>();
    public DbSet<ChannelInventoryChange> ChannelInventoryChanges => Set<ChannelInventoryChange>();
    public DbSet<Domain.Billing.TransactionCode> TransactionCodes => Set<Domain.Billing.TransactionCode>();
    public DbSet<Domain.Billing.Folio> Folios => Set<Domain.Billing.Folio>();
    public DbSet<Domain.Billing.FolioWindow> FolioWindows => Set<Domain.Billing.FolioWindow>();
    public DbSet<Domain.Billing.FolioEntry> FolioEntries => Set<Domain.Billing.FolioEntry>();
    public DbSet<Domain.Billing.RoutingRule> RoutingRules => Set<Domain.Billing.RoutingRule>();
    public DbSet<Domain.Billing.AdvanceDepositEntry> AdvanceDepositEntries => Set<Domain.Billing.AdvanceDepositEntry>();
    public DbSet<Domain.Billing.Invoice> Invoices => Set<Domain.Billing.Invoice>();
    public DbSet<Domain.Billing.InvoiceLine> InvoiceLines => Set<Domain.Billing.InvoiceLine>();
    public DbSet<Domain.Billing.InvoiceTaxLine> InvoiceTaxLines => Set<Domain.Billing.InvoiceTaxLine>();
    public DbSet<Domain.Billing.DocumentSequence> DocumentSequences => Set<Domain.Billing.DocumentSequence>();
    public DbSet<Domain.FrontDesk.CheckInRecord> CheckInRecords => Set<Domain.FrontDesk.CheckInRecord>();
    public DbSet<Domain.FrontDesk.CheckOutRecord> CheckOutRecords => Set<Domain.FrontDesk.CheckOutRecord>();
    public DbSet<Domain.FrontDesk.PaymentAuthorization> PaymentAuthorizations => Set<Domain.FrontDesk.PaymentAuthorization>();
    public DbSet<Domain.Housekeeping.HousekeepingTask> HousekeepingTasks => Set<Domain.Housekeeping.HousekeepingTask>();
    public DbSet<Domain.Housekeeping.HousekeepingInspection> HousekeepingInspections => Set<Domain.Housekeeping.HousekeepingInspection>();
    public DbSet<Domain.Housekeeping.RoomStatusEvent> RoomStatusEvents => Set<Domain.Housekeeping.RoomStatusEvent>();
    public DbSet<Domain.Housekeeping.MaintenanceTicket> MaintenanceTickets => Set<Domain.Housekeeping.MaintenanceTicket>();
    public DbSet<Domain.Housekeeping.MaintenanceTicketPhoto> MaintenanceTicketPhotos => Set<Domain.Housekeeping.MaintenanceTicketPhoto>();
    public DbSet<Domain.Housekeeping.MaintenanceTicketEvent> MaintenanceTicketEvents => Set<Domain.Housekeeping.MaintenanceTicketEvent>();
    public DbSet<Domain.Housekeeping.StayChange> StayChanges => Set<Domain.Housekeeping.StayChange>();
    public DbSet<Domain.Reporting.BusinessDay> BusinessDays => Set<Domain.Reporting.BusinessDay>();
    public DbSet<Domain.Reporting.AuditRun> AuditRuns => Set<Domain.Reporting.AuditRun>();
    public DbSet<Domain.Reporting.AuditRunStep> AuditRunSteps => Set<Domain.Reporting.AuditRunStep>();
    public DbSet<Domain.Reporting.DailyRevenueSummary> DailyRevenueSummaries => Set<Domain.Reporting.DailyRevenueSummary>();
    public DbSet<Domain.Reporting.LedgerClose> LedgerCloses => Set<Domain.Reporting.LedgerClose>();
    public DbSet<Domain.Reporting.DailyStatistics> DailyStatistics => Set<Domain.Reporting.DailyStatistics>();
    public DbSet<Domain.Reporting.DailySegmentStatistics> DailySegmentStatistics => Set<Domain.Reporting.DailySegmentStatistics>();
    public DbSet<Domain.Reporting.CashierShift> CashierShifts => Set<Domain.Reporting.CashierShift>();
    public DbSet<Domain.Reporting.CashierShiftNote> CashierShiftNotes => Set<Domain.Reporting.CashierShiftNote>();
    public DbSet<Domain.Reporting.HousekeepingRoomCount> HousekeepingRoomCounts => Set<Domain.Reporting.HousekeepingRoomCount>();
    public DbSet<Domain.Reporting.HousekeepingRoomCountLine> HousekeepingRoomCountLines => Set<Domain.Reporting.HousekeepingRoomCountLine>();
    public DbSet<Domain.Integrations.IntegrationConfig> IntegrationConfigs => Set<Domain.Integrations.IntegrationConfig>();
    public DbSet<Domain.Integrations.OutboxMessage> OutboxMessages => Set<Domain.Integrations.OutboxMessage>();
    public DbSet<Domain.Integrations.InboxMessage> InboxMessages => Set<Domain.Integrations.InboxMessage>();
    public DbSet<Domain.Integrations.IntegrationLog> IntegrationLogs => Set<Domain.Integrations.IntegrationLog>();
    public DbSet<Domain.Integrations.IntegrationAlert> IntegrationAlerts => Set<Domain.Integrations.IntegrationAlert>();
    public DbSet<Domain.Integrations.Outlet> Outlets => Set<Domain.Integrations.Outlet>();
    public DbSet<Domain.Integrations.OutletItemMapping> OutletItemMappings => Set<Domain.Integrations.OutletItemMapping>();
    public DbSet<Domain.Integrations.ChannelMapping> ChannelMappings => Set<Domain.Integrations.ChannelMapping>();
    public DbSet<Domain.Integrations.AccountingExport> AccountingExports => Set<Domain.Integrations.AccountingExport>();
    public DbSet<Domain.Integrations.StoredCard> StoredCards => Set<Domain.Integrations.StoredCard>();
    public DbSet<Domain.Integrations.PaymentDispute> PaymentDisputes => Set<Domain.Integrations.PaymentDispute>();
    public DbSet<Domain.Integrations.ConciergeVendor> ConciergeVendors => Set<Domain.Integrations.ConciergeVendor>();
    public DbSet<Domain.Integrations.ConciergeRequest> ConciergeRequests => Set<Domain.Integrations.ConciergeRequest>();

    public void ClearChanges() => ChangeTracker.Clear();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PmsDbContext).Assembly);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => !t.IsOwned()).ToList())
        {
            var clr = entityType.ClrType;

            if (typeof(BaseEntity).IsAssignableFrom(clr))
            {
                var b = modelBuilder.Entity(clr);
                b.Property(nameof(BaseEntity.Id)).ValueGeneratedNever();
                b.Property(nameof(BaseEntity.Version)).IsRowVersion(); // xmin
            }

            if (typeof(IPropertyScoped).IsAssignableFrom(clr))
            {
                var e = Expression.Parameter(clr, "e");
                var body = Expression.Equal(
                    Expression.Property(e, nameof(IPropertyScoped.PropertyId)),
                    Expression.Property(Expression.Constant(this), nameof(CurrentPropertyId)));
                modelBuilder.Entity(clr).HasQueryFilter(PropertyFilter, Expression.Lambda(body, e));
                modelBuilder.Entity(clr).HasIndex(nameof(IPropertyScoped.PropertyId));
            }
        }

        base.OnModelCreating(modelBuilder);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
        configurationBuilder.Properties<AuditAction>().HaveConversion<string>().HaveMaxLength(32);
        configurationBuilder.Properties<ActorType>().HaveConversion<string>().HaveMaxLength(16);
    }
}
