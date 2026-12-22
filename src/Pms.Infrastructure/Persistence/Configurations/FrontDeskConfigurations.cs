using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pms.Domain.Billing;
using Pms.Domain.FrontDesk;
using Pms.Domain.Properties;
using Pms.Domain.Reservations;

namespace Pms.Infrastructure.Persistence.Configurations;

internal sealed class CheckInRecordConfiguration : IEntityTypeConfiguration<CheckInRecord>
{
    public void Configure(EntityTypeBuilder<CheckInRecord> b)
    {
        b.ToTable("check_in_records");
        b.HasIndex(x => x.ReservationId);
        b.Property(x => x.VerifiedDocumentsJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.OverridesJson).HasColumnType("jsonb");
        b.Property(x => x.FeeWaiverReason).HasMaxLength(500);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CheckOutRecordConfiguration : IEntityTypeConfiguration<CheckOutRecord>
{
    public void Configure(EntityTypeBuilder<CheckOutRecord> b)
    {
        b.ToTable("check_out_records");
        b.HasIndex(x => x.ReservationId).IsUnique();
        b.Property(x => x.EarlyDepartureReason).HasMaxLength(500);
        b.Property(x => x.InvoiceNumbers).HasMaxLength(1000);
        b.Property(x => x.FeeWaiverReason).HasMaxLength(500);
        b.Property(x => x.OverriddenBalance).HasPrecision(18, 2);
        b.Property(x => x.BalanceOverrideReason).HasMaxLength(500);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PaymentAuthorizationConfiguration : IEntityTypeConfiguration<PaymentAuthorization>
{
    public void Configure(EntityTypeBuilder<PaymentAuthorization> b)
    {
        b.ToTable("payment_authorizations", t =>
        {
            t.HasCheckConstraint("ck_payment_authorizations_amounts", "amount > 0 AND captured_amount >= 0 AND captured_amount <= amount");
            t.HasCheckConstraint("ck_payment_authorizations_window", "window_number BETWEEN 1 AND 8");
        });
        b.HasIndex(x => new { x.FolioId, x.WindowNumber, x.Status });
        b.HasIndex(x => x.ReservationId);
        b.Property(x => x.GatewayReference).HasMaxLength(128).IsRequired();
        b.Property(x => x.CardBrand).HasMaxLength(32);
        b.Property(x => x.CardLast4).HasMaxLength(4).IsFixedLength();
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.CapturedAmount).HasPrecision(18, 2);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Folio>().WithMany().HasForeignKey(x => x.FolioId).OnDelete(DeleteBehavior.Restrict);
    }
}
