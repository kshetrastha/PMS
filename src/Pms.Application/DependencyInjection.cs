using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pms.Application.Common.Behaviors;
using Pms.Application.Features.Auth;

namespace Pms.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services, Action<AuthTokenSettings>? configureTokens = null)
    {
        var assembly = typeof(DependencyInjection).Assembly;
        // Validators built inline with arguments (e.g. a "number required" flag) are not registered: DI could not build them.
        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true,
            filter: r => r.ValidatorType.GetConstructors().Any(c => c.GetParameters().All(p => p.ParameterType.IsInterface)));
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            // Order matters: authorization first, then validation.
            cfg.AddOpenBehavior(typeof(AuthorizationBehavior<,>));
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });

        var tokenSettings = new AuthTokenSettings();
        configureTokens?.Invoke(tokenSettings);
        services.AddSingleton(tokenSettings);
        services.AddScoped<TokenIssuer>();
        services.AddScoped<Features.Rates.PricingDataLoader>();
        services.AddScoped<Features.Rates.IRateQuoteService, Features.Rates.RateQuoteService>();
        // Reservations and inventory (Phase 4).
        services.AddScoped<Features.Reservations.IAvailabilityService, Features.Reservations.AvailabilityService>();
        services.AddScoped<Features.Rates.IOccupancyProvider, Features.Reservations.ReservationOccupancyProvider>();
        services.AddScoped<Features.Reservations.BookingService>();
        services.AddScoped<Features.Reservations.ReservationCreator>();
        services.AddScoped<Features.Reservations.ReservationUpdater>();
        services.AddScoped<Features.Reservations.WaitlistMatcher>();
        services.AddScoped<Features.Reservations.GroupPickup>();
        services.AddScoped<Features.Reservations.RoomingListChecker>();
        services.AddScoped<Features.Reservations.ReservationJobs>();
        services.AddScoped<Features.Guests.IGuestStayHistoryProvider, Features.Reservations.ReservationStayHistoryProvider>();
        services.AddScoped<Features.Guests.IGuestMergeParticipant, Features.Reservations.ReservationsMergeParticipant>();

        // Billing and folios (Phase 5).
        services.AddScoped<Features.Billing.TransactionCodeCatalog>();
        services.AddScoped<Features.Billing.FolioService>();
        services.AddScoped<Features.Billing.InvoiceSelection>();
        services.AddScoped<Features.Billing.InvoiceParties>();
        services.AddScoped<Features.Billing.IRoomChargePoster, Features.Billing.RoomChargePoster>();
        services.AddScoped<Features.Billing.IReservationBilling, Features.Billing.ReservationBilling>();
        services.AddScoped<Features.FrontDesk.DeskRooms>();
        services.AddScoped<Features.StayView.IStayViewDemoSeeder, Features.StayView.StayViewDemoSeeder>();
        services.AddScoped<Features.StayView.StayMoneyReader>();
        services.AddScoped<Features.StayView.StayChanger>();
        services.AddScoped<Features.FrontDesk.AssignedRooms>();
        services.AddScoped<Features.FrontDesk.RoomAssigner>();
        services.AddScoped<Features.FrontDesk.CheckInService>();
        services.AddScoped<Features.FrontDesk.StayFees>();
        services.AddScoped<Features.FrontDesk.MidStayService>();
        services.AddScoped<Features.FrontDesk.CheckOutService>();
        services.AddScoped<Features.FrontDesk.FrontDeskLists>();
        services.AddScoped<Features.FrontDesk.FrontDeskJobs>();
        services.AddScoped<Features.FrontDesk.IRoomStatusHook, Features.Housekeeping.HousekeepingRoomStatusHook>();
        services.AddScoped<Features.Housekeeping.RoomBoard>();
        services.AddScoped<Features.Housekeeping.RoomStates>();
        services.AddScoped<Features.Rooms.RoomBlocks>();
        services.AddScoped<Features.Housekeeping.SetHousekeepingStateByHand>();
        services.AddScoped<Features.Housekeeping.Attendants>();
        services.AddScoped<Features.Housekeeping.TaskGenerator>();
        services.AddScoped<Features.Housekeeping.TaskViews>();
        services.AddScoped<Features.Housekeeping.HousekeepingJobs>();
        services.AddScoped<Features.Housekeeping.MaintenanceSupport>();
        services.TryAddSingleton<Features.Housekeeping.IRealtimePublisher, Features.Housekeeping.NoRealtimePublisher>();

        // Night audit, reports and shifts (Phase 8).
        services.AddScoped<Features.Reporting.AuditPreChecks>();
        services.AddScoped<Features.Reporting.AuditStatistics>();
        services.AddScoped<Features.Reporting.NightAuditEngine>();
        services.AddScoped<Features.Reporting.NightAuditJobs>();
        services.AddScoped<Features.Reporting.AuditPackBuilder>();
        services.AddScoped<Features.Reporting.KpiCalculator>();
        services.AddScoped<Features.Reporting.ReportRunner>();
        services.AddScoped<Features.Reporting.ShiftCalculator>();
        services.TryAddScoped<Features.Reporting.IAuditStepHook, Features.Reporting.NoAuditStepHook>();

        // Interfaces (Phase 9): adapters are registered by Infrastructure (IIntegrationAdapter, IOutboundAdapter, IPaymentGatewayAdapter).
        services.AddScoped<Features.Integrations.IntegrationSecrets>();
        services.AddScoped<Features.Integrations.IntegrationAdapters>();
        services.AddScoped<Features.Integrations.IntegrationConfigs>();
        services.AddScoped<Features.Integrations.InboxGate>();
        services.AddScoped<Features.Integrations.OutboxDispatcher>();
        services.AddScoped<Features.Integrations.IntegrationJobs>();
        services.AddScoped<Features.Integrations.AccountingJournalBuilder>();
        services.AddScoped<Features.Integrations.AccountingExporter>();
        services.AddScoped<Features.Integrations.AccountingJobs>();
        services.AddScoped<Features.Integrations.ChannelAriBuilder>();
        services.AddScoped<Features.Integrations.ChannelSync>();
        services.AddScoped<Features.Integrations.ChannelJobs>();
        services.AddScoped<Features.Reservations.IChannelInventoryPublisher, Features.Integrations.ChannelInventoryPublisher>();
        services.AddScoped<Features.Integrations.IbeQuoter>();
        services.AddScoped<Features.Integrations.ConciergeWorkflow>();
        services.AddScoped<Features.Integrations.StoredCardTokens>();
        services.AddScoped<Features.Integrations.RoutingPaymentGateway>();
        services.AddScoped<Features.Billing.IPaymentGateway>(sp => sp.GetRequiredService<Features.Integrations.RoutingPaymentGateway>());
        services.AddScoped<Features.Billing.IBillingDemoSeeder, Features.Billing.BillingDemoSeeder>();
        services.AddScoped<Features.FrontDesk.IFrontDeskDemoSeeder, Features.FrontDesk.FrontDeskDemoSeeder>();
        services.AddScoped<Features.Housekeeping.IHousekeepingDemoSeeder, Features.Housekeeping.HousekeepingDemoSeeder>();
        services.AddScoped<Features.Reporting.IReportingDemoSeeder, Features.Reporting.ReportingDemoSeeder>();
        services.AddScoped<Features.Guests.IGuestMergeParticipant, Features.Billing.BillingMergeParticipant>();
        return services;
    }
}
