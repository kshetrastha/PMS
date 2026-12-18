using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pms.Domain.Billing;
using Pms.Domain.Identity;
using Pms.Domain.Properties;
using Pms.Domain.Reporting;
using Pms.Domain.Rooms;

namespace Pms.Infrastructure.Persistence.Configurations;

internal sealed class BusinessDayConfiguration : IEntityTypeConfiguration<BusinessDay>
{
    public void Configure(EntityTypeBuilder<BusinessDay> b)
    {
        b.ToTable("business_dates");
        b.HasIndex(x => x.PropertyId).IsUnique();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AuditRun>().WithMany().HasForeignKey(x => x.LastAuditRunId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AuditRunConfiguration : IEntityTypeConfiguration<AuditRun>
{
    public void Configure(EntityTypeBuilder<AuditRun> b)
    {
        b.ToTable("audit_runs");
        b.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(24);
        b.Property(x => x.OverrideReason).HasMaxLength(500);
        b.Property(x => x.WarningsJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.PackBlobName).HasMaxLength(200);
        // One completed run per day, and one unfinished run per property (plan section 3.1).
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate }).IsUnique().HasFilter("status = 'Completed'").HasDatabaseName("ux_audit_runs_completed_day");
        b.HasIndex(x => x.PropertyId).IsUnique().HasFilter("status <> 'Completed'").HasDatabaseName("ux_audit_runs_one_active");
        b.HasIndex(x => new { x.PropertyId, x.StartedAtUtc });
        b.HasMany(x => x.Steps).WithOne().HasForeignKey(s => s.RunId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Steps).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.StartedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AuditRunStepConfiguration : IEntityTypeConfiguration<AuditRunStep>
{
    public void Configure(EntityTypeBuilder<AuditRunStep> b)
    {
        b.ToTable("audit_run_steps");
        b.HasIndex(x => new { x.RunId, x.Step }).IsUnique();
        b.Property(x => x.Step).HasMaxLength(32).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Message).HasMaxLength(1000);
        b.Property(x => x.ResultJson).HasColumnType("jsonb").IsRequired();
    }
}

internal sealed class DailyRevenueSummaryConfiguration : IEntityTypeConfiguration<DailyRevenueSummary>
{
    public void Configure(EntityTypeBuilder<DailyRevenueSummary> b)
    {
        b.ToTable("daily_revenue_summaries");
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate, x.TransactionCodeId, x.BusinessSegmentId, x.SourceOfBusinessId, x.ChannelId })
            .IsUnique().AreNullsDistinct(false);
        b.Property(x => x.Code).HasMaxLength(16).IsRequired();
        b.Property(x => x.Description).HasMaxLength(200).IsRequired();
        b.Property(x => x.Category).HasMaxLength(32).IsRequired();
        b.Property(x => x.Debit).HasPrecision(18, 2);
        b.Property(x => x.Credit).HasPrecision(18, 2);
        b.Property(x => x.Net).HasPrecision(18, 2);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AuditRun>().WithMany().HasForeignKey(x => x.AuditRunId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TransactionCode>().WithMany().HasForeignKey(x => x.TransactionCodeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class LedgerCloseConfiguration : IEntityTypeConfiguration<LedgerClose>
{
    public void Configure(EntityTypeBuilder<LedgerClose> b)
    {
        b.ToTable("ledger_closes");
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate }).IsUnique();
        foreach (var p in new[] { nameof(LedgerClose.Charges), nameof(LedgerClose.Payments), nameof(LedgerClose.Refunds), nameof(LedgerClose.Adjustments),
                     nameof(LedgerClose.NetMovement), nameof(LedgerClose.GuestLedger), nameof(LedgerClose.DepositLedger), nameof(LedgerClose.CityLedgerMovement) })
            b.Property(p).HasPrecision(18, 2);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AuditRun>().WithMany().HasForeignKey(x => x.AuditRunId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DailyStatisticsConfiguration : IEntityTypeConfiguration<DailyStatistics>
{
    public void Configure(EntityTypeBuilder<DailyStatistics> b)
    {
        b.ToTable("daily_statistics", t => t.HasCheckConstraint("ck_daily_statistics_counts",
            "available_rooms >= 0 AND rooms_sold >= 0 AND occupied_rooms >= rooms_sold"));
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate }).IsUnique();
        b.Property(x => x.RoomRevenue).HasPrecision(18, 2);
        b.Property(x => x.TotalRevenue).HasPrecision(18, 2);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AuditRun>().WithMany().HasForeignKey(x => x.AuditRunId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DailySegmentStatisticsConfiguration : IEntityTypeConfiguration<DailySegmentStatistics>
{
    public void Configure(EntityTypeBuilder<DailySegmentStatistics> b)
    {
        b.ToTable("daily_segment_statistics");
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate, x.Dimension, x.Key }).IsUnique().AreNullsDistinct(false);
        b.Property(x => x.Dimension).HasConversion<string>().HasMaxLength(24);
        b.Property(x => x.Label).HasMaxLength(200).IsRequired();
        b.Property(x => x.RoomRevenue).HasPrecision(18, 2);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AuditRun>().WithMany().HasForeignKey(x => x.AuditRunId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CashierShiftConfiguration : IEntityTypeConfiguration<CashierShift>
{
    public void Configure(EntityTypeBuilder<CashierShift> b)
    {
        b.ToTable("cashier_shifts");
        b.HasIndex(x => x.UserId).IsUnique().HasFilter("status = 'Open'").HasDatabaseName("ux_cashier_shifts_one_open");
        b.HasIndex(x => new { x.PropertyId, x.OpenedAtUtc });
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.OpeningFloat).HasPrecision(18, 2);
        b.Property(x => x.CountedCash).HasPrecision(18, 2);
        b.Property(x => x.ExpectedCash).HasPrecision(18, 2);
        b.Property(x => x.Variance).HasPrecision(18, 2);
        b.Property(x => x.VarianceReason).HasMaxLength(500);
        b.Property(x => x.HandoverNotes).HasMaxLength(2000);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.HandedToUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.SignedOffBy).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CashierShiftNoteConfiguration : IEntityTypeConfiguration<CashierShiftNote>
{
    public void Configure(EntityTypeBuilder<CashierShiftNote> b)
    {
        b.ToTable("cashier_shift_notes");
        b.HasIndex(x => new { x.ShiftId, x.AtUtc });
        b.Property(x => x.Note).HasMaxLength(2000).IsRequired();
        b.HasOne<CashierShift>().WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class HousekeepingRoomCountConfiguration : IEntityTypeConfiguration<HousekeepingRoomCount>
{
    public void Configure(EntityTypeBuilder<HousekeepingRoomCount> b)
    {
        b.ToTable("housekeeping_room_counts");
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate, x.AtUtc });
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.CountId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class HousekeepingRoomCountLineConfiguration : IEntityTypeConfiguration<HousekeepingRoomCountLine>
{
    public void Configure(EntityTypeBuilder<HousekeepingRoomCountLine> b)
    {
        b.ToTable("housekeeping_room_count_lines", t => t.HasCheckConstraint("ck_room_count_persons", "persons IS NULL OR persons BETWEEN 0 AND 20"));
        b.HasIndex(x => new { x.CountId, x.RoomId }).IsUnique();
        b.Property(x => x.Observed).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Note).HasMaxLength(200);
        b.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
    }
}
