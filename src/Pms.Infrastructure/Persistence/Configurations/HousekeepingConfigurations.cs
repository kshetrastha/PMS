using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pms.Domain.Housekeeping;
using Pms.Domain.Identity;
using Pms.Domain.Properties;
using Pms.Domain.Reservations;
using Pms.Domain.Rooms;

namespace Pms.Infrastructure.Persistence.Configurations;

internal sealed class HousekeepingTaskConfiguration : IEntityTypeConfiguration<HousekeepingTask>
{
    public void Configure(EntityTypeBuilder<HousekeepingTask> b)
    {
        b.ToTable("housekeeping_tasks", t => t.HasCheckConstraint("ck_housekeeping_tasks_minutes", "minutes > 0 AND sort_order >= 0"));
        b.HasIndex(x => new { x.PropertyId, x.RoomId, x.BusinessDate, x.Type }).IsUnique();
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate, x.AssignedToUserId });
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Priority).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Notes).HasMaxLength(HousekeepingTask.MaxNotesLength);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.AssignedToUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class HousekeepingInspectionConfiguration : IEntityTypeConfiguration<HousekeepingInspection>
{
    public void Configure(EntityTypeBuilder<HousekeepingInspection> b)
    {
        b.ToTable("housekeeping_inspections");
        b.HasIndex(x => new { x.PropertyId, x.RoomId, x.InspectedAtUtc });
        b.Property(x => x.Notes).HasMaxLength(HousekeepingTask.MaxNotesLength);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<HousekeepingTask>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RoomStatusEventConfiguration : IEntityTypeConfiguration<RoomStatusEvent>
{
    public void Configure(EntityTypeBuilder<RoomStatusEvent> b)
    {
        b.ToTable("room_status_events");
        b.HasIndex(x => new { x.PropertyId, x.RoomId, x.AtUtc });
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate });
        b.Property(x => x.Dimension).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.From).HasMaxLength(32);
        b.Property(x => x.To).HasMaxLength(32).IsRequired();
        b.Property(x => x.Cause).HasMaxLength(200).IsRequired();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MaintenanceTicketConfiguration : IEntityTypeConfiguration<MaintenanceTicket>
{
    public void Configure(EntityTypeBuilder<MaintenanceTicket> b)
    {
        b.ToTable("maintenance_tickets", t => t.HasCheckConstraint("ck_maintenance_tickets_room_or_area",
            "(room_id IS NULL) <> (area IS NULL)"));
        b.HasIndex(x => new { x.PropertyId, x.Number }).IsUnique();
        b.HasIndex(x => new { x.PropertyId, x.Status });
        b.HasIndex(x => x.RoomId);
        b.Property(x => x.Number).HasMaxLength(20).IsRequired();
        b.Property(x => x.Area).HasMaxLength(MaintenanceTicket.MaxAreaLength);
        b.Property(x => x.Category).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Priority).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.BlockStatus).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Description).HasMaxLength(MaintenanceTicket.MaxDescriptionLength).IsRequired();
        b.Property(x => x.Resolution).HasMaxLength(MaintenanceTicket.MaxDescriptionLength);
        b.Property(x => x.AssignedToName).HasMaxLength(120);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.AssignedToUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RoomStatusPeriod>().WithMany().HasForeignKey(x => x.RoomStatusPeriodId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MaintenanceTicketPhotoConfiguration : IEntityTypeConfiguration<MaintenanceTicketPhoto>
{
    public void Configure(EntityTypeBuilder<MaintenanceTicketPhoto> b)
    {
        b.ToTable("maintenance_ticket_photos");
        b.HasIndex(x => x.TicketId);
        b.Property(x => x.BlobName).HasMaxLength(100).IsRequired();
        b.Property(x => x.ContentType).HasMaxLength(50).IsRequired();
        b.Property(x => x.FileName).HasMaxLength(200).IsRequired();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MaintenanceTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MaintenanceTicketEventConfiguration : IEntityTypeConfiguration<MaintenanceTicketEvent>
{
    public void Configure(EntityTypeBuilder<MaintenanceTicketEvent> b)
    {
        b.ToTable("maintenance_ticket_events");
        b.HasIndex(x => new { x.TicketId, x.AtUtc });
        b.Property(x => x.Kind).HasMaxLength(32).IsRequired();
        b.Property(x => x.Text).HasMaxLength(2000);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MaintenanceTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StayChangeConfiguration : IEntityTypeConfiguration<StayChange>
{
    public void Configure(EntityTypeBuilder<StayChange> b)
    {
        b.ToTable("stay_changes");
        b.HasIndex(x => new { x.ReservationId, x.AtUtc });
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate, x.Kind });
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        b.Property(x => x.DetailsJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ReservationRoom>().WithMany().HasForeignKey(x => x.LineId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Room>().WithMany().HasForeignKey(x => x.FromRoomId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Room>().WithMany().HasForeignKey(x => x.ToRoomId).OnDelete(DeleteBehavior.Restrict);
    }
}
