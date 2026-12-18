using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pms.Domain.Billing;
using Pms.Domain.Guests;
using Pms.Domain.Integrations;
using Pms.Domain.Properties;
using Pms.Domain.Reservations;

namespace Pms.Infrastructure.Persistence.Configurations;

// Phase 9: interfaces. The outbox, inbox and call log are technical records (not property-filtered by EF; every query filters by
// property explicitly). Configuration, mappings, cards, disputes and concierge are property-scoped business data.

internal sealed class IntegrationConfigConfiguration : IEntityTypeConfiguration<IntegrationConfig>
{
    public void Configure(EntityTypeBuilder<IntegrationConfig> b)
    {
        b.ToTable("integration_configs");
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Adapter).HasMaxLength(40).IsRequired();
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.SettingsJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.EncryptedCredentials).HasMaxLength(8000);
        b.Property(x => x.EncryptedWebhookSecret).HasMaxLength(500);
        b.Property(x => x.LastTestMessage).HasMaxLength(300);
        b.HasIndex(x => new { x.PropertyId, x.Kind }).IsUnique().HasFilter("is_active").HasDatabaseName("ux_integration_configs_one_active");
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> b)
    {
        b.ToTable("integration_outbox");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.MessageType).HasMaxLength(64).IsRequired();
        b.Property(x => x.OrderingKey).HasMaxLength(100).IsRequired();
        b.Property(x => x.PayloadJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.CorrelationId).HasMaxLength(64);
        b.Property(x => x.LastError).HasMaxLength(OutboxMessage.MaxErrorLength);
        b.Property(x => x.ExternalReference).HasMaxLength(200);
        b.Property(x => x.HandledReason).HasMaxLength(500);
        b.HasIndex(x => new { x.PropertyId, x.NextAttemptAtUtc }).HasFilter("status IN ('Pending','Failed','Sending')").HasDatabaseName("ix_integration_outbox_due");
        b.HasIndex(x => new { x.PropertyId, x.Status, x.CreatedAtUtc });
        b.HasOne<IntegrationConfig>().WithMany().HasForeignKey(x => x.ConfigId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InboxMessageConfiguration : IEntityTypeConfiguration<InboxMessage>
{
    public void Configure(EntityTypeBuilder<InboxMessage> b)
    {
        b.ToTable("integration_inbox");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Source).HasMaxLength(64).IsRequired();
        b.Property(x => x.ExternalId).HasMaxLength(128).IsRequired();
        b.Property(x => x.MessageType).HasMaxLength(64).IsRequired();
        b.Property(x => x.BodyHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.PayloadJson).IsRequired();
        b.Property(x => x.ResultJson);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.HasIndex(x => new { x.Source, x.ExternalId }).IsUnique().HasDatabaseName("ux_integration_inbox_message");
        b.HasIndex(x => new { x.PropertyId, x.Status, x.ReceivedAtUtc });
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class IntegrationLogConfiguration : IEntityTypeConfiguration<IntegrationLog>
{
    public void Configure(EntityTypeBuilder<IntegrationLog> b)
    {
        b.ToTable("integration_logs");
        b.Property(x => x.Id).UseIdentityAlwaysColumn();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Direction).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.Operation).HasMaxLength(100).IsRequired();
        b.Property(x => x.Path).HasMaxLength(300);
        b.Property(x => x.RequestBody).HasMaxLength(IntegrationLog.MaxBodyLength);
        b.Property(x => x.ResponseBody).HasMaxLength(IntegrationLog.MaxBodyLength);
        b.Property(x => x.Error).HasMaxLength(1000);
        b.Property(x => x.CorrelationId).HasMaxLength(64);
        b.HasIndex(x => new { x.PropertyId, x.CreatedAtUtc });
        b.HasIndex(x => x.OutboxId);
        b.HasIndex(x => x.InboxId);
    }
}

internal sealed class IntegrationAlertConfiguration : IEntityTypeConfiguration<IntegrationAlert>
{
    public void Configure(EntityTypeBuilder<IntegrationAlert> b)
    {
        b.ToTable("integration_alerts");
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Severity).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.Code).HasMaxLength(64).IsRequired();
        b.Property(x => x.Message).HasMaxLength(500).IsRequired();
        b.Property(x => x.Reference).HasMaxLength(100);
        b.HasIndex(x => new { x.PropertyId, x.AcknowledgedAtUtc });
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OutletConfiguration : IEntityTypeConfiguration<Outlet>
{
    public void Configure(EntityTypeBuilder<Outlet> b)
    {
        b.ToTable("outlets");
        b.Property(x => x.Code).HasMaxLength(16).IsRequired();
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.HasMany(x => x.Mappings).WithOne().HasForeignKey(m => m.OutletId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Mappings).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasOne<TransactionCode>().WithMany().HasForeignKey(x => x.DefaultTransactionCodeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class OutletItemMappingConfiguration : IEntityTypeConfiguration<OutletItemMapping>
{
    public void Configure(EntityTypeBuilder<OutletItemMapping> b)
    {
        b.ToTable("outlet_item_mappings");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Category).HasConversion<string>().HasMaxLength(16);
        b.HasIndex(x => new { x.OutletId, x.Category }).IsUnique();
        b.HasOne<TransactionCode>().WithMany().HasForeignKey(x => x.TransactionCodeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ChannelMappingConfiguration : IEntityTypeConfiguration<ChannelMapping>
{
    public void Configure(EntityTypeBuilder<ChannelMapping> b)
    {
        b.ToTable("channel_mappings");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.ExternalCode).HasMaxLength(64).IsRequired();
        // One code per PMS item (and room type for rates), and one PMS item per code.
        b.HasIndex(x => new { x.ConfigId, x.Kind, x.LocalId, x.RoomTypeId }).IsUnique().AreNullsDistinct(false);
        b.HasIndex(x => new { x.ConfigId, x.Kind, x.ExternalCode }).IsUnique();
        b.HasOne<IntegrationConfig>().WithMany().HasForeignKey(x => x.ConfigId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AccountingExportConfiguration : IEntityTypeConfiguration<AccountingExport>
{
    public void Configure(EntityTypeBuilder<AccountingExport> b)
    {
        b.ToTable("accounting_exports");
        b.Property(x => x.Adapter).HasMaxLength(40).IsRequired();
        b.Property(x => x.TotalDebit).HasPrecision(18, 2);
        b.Property(x => x.TotalCredit).HasPrecision(18, 2);
        b.Property(x => x.Warnings).HasMaxLength(2000);
        b.Property(x => x.FileName).HasMaxLength(100).IsRequired();
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength().IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate, x.ExportVersion }).IsUnique();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StoredCardConfiguration : IEntityTypeConfiguration<StoredCard>
{
    public void Configure(EntityTypeBuilder<StoredCard> b)
    {
        b.ToTable("stored_cards");
        b.Property(x => x.Adapter).HasMaxLength(40).IsRequired();
        b.Property(x => x.EncryptedToken).HasMaxLength(1000).IsRequired();
        b.Property(x => x.Brand).HasMaxLength(20);
        b.Property(x => x.Last4).HasMaxLength(4).IsFixedLength();
        b.Property(x => x.HolderName).HasMaxLength(100);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
        b.HasIndex(x => x.GuestId);
        b.HasIndex(x => x.ReservationId);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PaymentDisputeConfiguration : IEntityTypeConfiguration<PaymentDispute>
{
    public void Configure(EntityTypeBuilder<PaymentDispute> b)
    {
        b.ToTable("payment_disputes");
        b.Property(x => x.GatewayReference).HasMaxLength(100).IsRequired();
        b.Property(x => x.DisputeReference).HasMaxLength(100);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength().IsRequired();
        b.Property(x => x.Reason).HasMaxLength(200);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
        b.HasIndex(x => new { x.PropertyId, x.DisputeReference }).IsUnique().HasFilter("dispute_reference IS NOT NULL");
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ConciergeVendorConfiguration : IEntityTypeConfiguration<ConciergeVendor>
{
    public void Configure(EntityTypeBuilder<ConciergeVendor> b)
    {
        b.ToTable("concierge_vendors");
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Contact).HasMaxLength(200);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.HasOne<TransactionCode>().WithMany().HasForeignKey(x => x.TransactionCodeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ConciergeRequestConfiguration : IEntityTypeConfiguration<ConciergeRequest>
{
    public void Configure(EntityTypeBuilder<ConciergeRequest> b)
    {
        b.ToTable("concierge_requests");
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(12);
        b.Property(x => x.Details).HasMaxLength(1000).IsRequired();
        b.Property(x => x.Price).HasPrecision(18, 2);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength().IsRequired();
        b.Property(x => x.VendorConfirmation).HasMaxLength(100);
        b.Property(x => x.ExternalReference).HasMaxLength(100);
        b.Property(x => x.CancelReason).HasMaxLength(500);
        b.HasIndex(x => new { x.PropertyId, x.ServiceAtUtc });
        b.HasIndex(x => x.ReservationId);
        b.HasIndex(x => new { x.PropertyId, x.ExternalReference }).IsUnique().HasFilter("external_reference IS NOT NULL");
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ConciergeVendor>().WithMany().HasForeignKey(x => x.VendorId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FolioEntry>().WithMany().HasForeignKey(x => x.FolioEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}
