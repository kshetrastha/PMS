using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pms.Domain.Guests;
using Pms.Domain.Properties;
using Pms.Domain.Rates;
using Pms.Domain.Reservations;
using Pms.Domain.Rooms;

namespace Pms.Infrastructure.Persistence.Configurations;

internal sealed class ReservationConfiguration : IEntityTypeConfiguration<Reservation>
{
    public void Configure(EntityTypeBuilder<Reservation> b)
    {
        b.ToTable("reservations", t =>
        {
            t.HasCheckConstraint("ck_reservations_dates", "departure > arrival");
            t.HasCheckConstraint("ck_reservations_option", "option_until_utc IS NULL OR status = 'OnHold'");
        });
        b.Property(x => x.ConfirmationNumber).HasMaxLength(32).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.ConfirmationNumber }).IsUnique();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Guarantee).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.StatusReason).HasMaxLength(ReservationStatusChange.MaxReasonLength);
        b.Property(x => x.SpecialRequests).HasMaxLength(Reservation.MaxRequestsLength);
        b.Property(x => x.ExternalReference).HasMaxLength(64);
        b.Property(x => x.ManageTokenHash).HasMaxLength(64);
        b.HasIndex(x => new { x.ChannelId, x.ExternalReference }).HasFilter("external_reference IS NOT NULL");
        b.HasOne<Pms.Domain.Integrations.StoredCard>().WithMany().HasForeignKey(x => x.GuaranteeCardId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.OverbookReason).HasMaxLength(500);
        b.Property(x => x.RestrictionOverrideReason).HasMaxLength(500);
        b.Ignore(x => x.Nights);
        b.Ignore(x => x.Penalty);
        b.Ignore(x => x.Total);
        b.Ignore(x => x.DepositDue);
        b.Ignore(x => x.ActiveRooms);
        b.Ignore(x => x.TakesInventory);
        b.Ignore(x => x.IsModifiable);

        b.HasIndex(x => new { x.PropertyId, x.Arrival });
        b.HasIndex(x => new { x.PropertyId, x.Departure });
        b.HasIndex(x => new { x.PropertyId, x.Status });
        b.HasIndex(x => x.BookerGuestId);
        b.HasIndex(x => x.GroupId);
        b.HasIndex(x => x.ChannelId);

        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.BookerGuestId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CompanyProfile>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SourceOfBusiness>().WithMany().HasForeignKey(x => x.SourceOfBusinessId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Channel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BusinessSegment>().WithMany().HasForeignKey(x => x.BusinessSegmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<GeographicalSegment>().WithMany().HasForeignKey(x => x.GeographicalSegmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Group>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);

        b.HasMany(x => x.Rooms).WithOne().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Rooms).HasField("_rooms").UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasMany(x => x.History).WithOne().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.History).HasField("_history").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ReservationStatusChangeConfiguration : IEntityTypeConfiguration<ReservationStatusChange>
{
    public void Configure(EntityTypeBuilder<ReservationStatusChange> b)
    {
        b.ToTable("reservation_status_changes");
        b.Property(x => x.FromStatus).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.ToStatus).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Reason).HasMaxLength(ReservationStatusChange.MaxReasonLength).IsRequired();
        b.HasIndex(x => x.ReservationId);
    }
}

internal sealed class ReservationRoomConfiguration : IEntityTypeConfiguration<ReservationRoom>
{
    public void Configure(EntityTypeBuilder<ReservationRoom> b)
    {
        b.ToTable("reservation_rooms", t =>
        {
            t.HasCheckConstraint("ck_reservation_rooms_occupancy", "adults >= 1 AND children >= 0");
            t.HasCheckConstraint("ck_reservation_rooms_currency", "total_currency = currency_code");
        });
        b.HasIndex(x => new { x.ReservationId, x.LineNumber }).IsUnique();
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.MapMoney(x => x.Total, "total");
        b.Property(x => x.DepositPolicyName).HasMaxLength(128);
        b.Property(x => x.CancellationPolicyName).HasMaxLength(128);
        b.HasIndex(x => x.AssignedRoomId);
        b.Property(x => x.UpgradeReason).HasMaxLength(500);
        b.Property(x => x.RequestedAttributeIds).HasColumnType("uuid[]");
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.OriginalRoomTypeId).OnDelete(DeleteBehavior.Restrict);

        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RatePlan>().WithMany().HasForeignKey(x => x.RatePlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Room>().WithMany().HasForeignKey(x => x.AssignedRoomId).OnDelete(DeleteBehavior.Restrict);

        b.HasMany(x => x.Nights).WithOne().HasForeignKey(x => x.ReservationRoomId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Nights).HasField("_nights").UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasMany(x => x.Guests).WithOne().HasForeignKey(x => x.ReservationRoomId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Guests).HasField("_guests").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ReservationNightConfiguration : IEntityTypeConfiguration<ReservationNight>
{
    public void Configure(EntityTypeBuilder<ReservationNight> b)
    {
        b.ToTable("reservation_nights");
        b.HasKey(x => new { x.ReservationRoomId, x.Date });
        b.MapMoney(x => x.Price, "price");
        b.MapMoney(x => x.RoomRevenue, "room_revenue");
        b.MapMoney(x => x.Taxes, "taxes");
        b.MapMoney(x => x.Total, "total");
        b.Property(x => x.BreakdownJson).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.ManualPriceReason).HasMaxLength(500);
        b.HasIndex(x => x.RatePlanId);
        b.HasOne<Pms.Domain.Rates.RatePlan>().WithMany().HasForeignKey(x => x.RatePlanId).OnDelete(DeleteBehavior.Restrict);
        // Availability counts nights by type and date.
        b.HasIndex(x => new { x.PropertyId, x.RoomTypeId, x.Date });
    }
}

internal sealed class ReservationRoomGuestConfiguration : IEntityTypeConfiguration<ReservationRoomGuest>
{
    public void Configure(EntityTypeBuilder<ReservationRoomGuest> b)
    {
        b.ToTable("reservation_room_guests");
        b.HasKey(x => new { x.ReservationRoomId, x.GuestId });
        b.HasIndex(x => x.GuestId);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class GroupConfiguration : IEntityTypeConfiguration<Group>
{
    public void Configure(EntityTypeBuilder<Group> b)
    {
        b.ToTable("groups", t =>
        {
            t.HasCheckConstraint("ck_groups_dates", "departure > arrival AND cut_off_date <= arrival");
        });
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Notes).HasMaxLength(2000);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.HasIndex(x => new { x.PropertyId, x.Arrival });
        b.HasOne<RatePlan>().WithMany().HasForeignKey(x => x.RatePlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.OrganiserGuestId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CompanyProfile>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SourceOfBusiness>().WithMany().HasForeignKey(x => x.SourceOfBusinessId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BusinessSegment>().WithMany().HasForeignKey(x => x.BusinessSegmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Blocks).WithOne().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Blocks).HasField("_blocks").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class GroupBlockConfiguration : IEntityTypeConfiguration<GroupBlock>
{
    public void Configure(EntityTypeBuilder<GroupBlock> b)
    {
        b.ToTable("group_blocks", t => t.HasCheckConstraint("ck_group_blocks_rooms", "rooms > 0"));
        b.HasKey(x => new { x.GroupId, x.RoomTypeId, x.Date });
        b.HasIndex(x => new { x.PropertyId, x.RoomTypeId, x.Date });
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InventoryHoldConfiguration : IEntityTypeConfiguration<InventoryHold>
{
    public void Configure(EntityTypeBuilder<InventoryHold> b)
    {
        b.ToTable("inventory_holds", t =>
        {
            t.HasCheckConstraint("ck_inventory_holds_dates", "departure > arrival");
            t.HasCheckConstraint("ck_inventory_holds_rooms", "rooms > 0");
        });
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        b.Property(x => x.CloseReason).HasMaxLength(500);
        b.HasIndex(x => new { x.PropertyId, x.Status, x.ExpiresAtUtc });
        b.HasIndex(x => new { x.PropertyId, x.RoomTypeId, x.Arrival });
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CompanyProfile>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Group>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class WaitlistEntryConfiguration : IEntityTypeConfiguration<WaitlistEntry>
{
    public void Configure(EntityTypeBuilder<WaitlistEntry> b)
    {
        b.ToTable("waitlist_entries", t => t.HasCheckConstraint("ck_waitlist_entries_dates", "departure > arrival"));
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.ContactName).HasMaxLength(200).IsRequired();
        b.Property(x => x.Phone).HasMaxLength(32);
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.Notes).HasMaxLength(2000);
        b.HasIndex(x => new { x.PropertyId, x.Status, x.Arrival });
        b.HasIndex(x => x.GuestId);
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Channel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class LostDemandConfiguration : IEntityTypeConfiguration<LostDemand>
{
    public void Configure(EntityTypeBuilder<LostDemand> b)
    {
        b.ToTable("lost_demand", t => t.HasCheckConstraint("ck_lost_demand_dates", "departure > arrival"));
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Reason).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.ContactName).HasMaxLength(200);
        b.Property(x => x.Notes).HasMaxLength(2000);
        b.HasIndex(x => new { x.PropertyId, x.RecordedOn });
        b.HasIndex(x => x.GuestId);
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RatePlan>().WithMany().HasForeignKey(x => x.RatePlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Channel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ChannelAllocationConfiguration : IEntityTypeConfiguration<ChannelAllocation>
{
    public void Configure(EntityTypeBuilder<ChannelAllocation> b)
    {
        b.ToTable("channel_allocations", t =>
        {
            t.HasCheckConstraint("ck_channel_allocations_rooms", "rooms >= 0 AND release_days >= 0");
        });
        b.Property(x => x.Mode).HasConversion<string>().HasMaxLength(8);
        b.HasIndex(x => new { x.ChannelId, x.RoomTypeId, x.Date }).IsUnique();
        b.HasIndex(x => new { x.PropertyId, x.RoomTypeId, x.Date });
        b.HasOne<Channel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InventoryDayConfiguration : IEntityTypeConfiguration<InventoryDay>
{
    public void Configure(EntityTypeBuilder<InventoryDay> b)
    {
        b.ToTable("inventory_days");
        b.HasKey(x => new { x.PropertyId, x.RoomTypeId, x.Date });
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ConfirmationCounterConfiguration : IEntityTypeConfiguration<ConfirmationCounter>
{
    public void Configure(EntityTypeBuilder<ConfirmationCounter> b)
    {
        b.ToTable("confirmation_counters");
        b.HasKey(x => x.PropertyId);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ChannelInventoryChangeConfiguration : IEntityTypeConfiguration<ChannelInventoryChange>
{
    public void Configure(EntityTypeBuilder<ChannelInventoryChange> b)
    {
        b.ToTable("channel_inventory_changes");
        b.Property(x => x.Id).UseIdentityAlwaysColumn();
        b.Property(x => x.Cause).HasMaxLength(64).IsRequired();
        b.Property(x => x.LastError).HasMaxLength(500);
        b.HasIndex(x => new { x.PropertyId, x.Id }).HasFilter("published_at_utc IS NULL");
    }
}
