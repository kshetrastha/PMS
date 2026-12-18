using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pms.Domain.Common;
using Pms.Domain.Properties;
using Pms.Domain.Rooms;

namespace Pms.Infrastructure.Persistence.Configurations;

internal static class MoneyMapping
{
    public static void MapMoney<T>(this EntityTypeBuilder<T> b, System.Linq.Expressions.Expression<Func<T, Money?>> money, string column) where T : class =>
        b.ComplexProperty(money, m =>
        {
            m.Property(p => p.Amount).HasColumnName(column).HasPrecision(18, 2);
            m.Property(p => p.CurrencyCode).HasColumnName($"{column}_currency").HasMaxLength(3).IsFixedLength();
        });
}

internal sealed class RoomTypeConfiguration : IEntityTypeConfiguration<RoomType>
{
    public void Configure(EntityTypeBuilder<RoomType> b)
    {
        b.ToTable("room_types", t =>
        {
            t.HasCheckConstraint("ck_room_types_capacity",
                "max_adults >= 1 AND max_children >= 0 AND max_occupancy >= 1 AND max_occupancy <= max_adults + max_children AND base_occupancy BETWEEN 1 AND max_occupancy");
            t.HasCheckConstraint("ck_room_types_rates", "minimum_rate >= 0 AND minimum_rate <= base_rate AND minimum_rate_currency = base_rate_currency");
        });
        b.Property(x => x.Code).HasMaxLength(16).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Description).HasMaxLength(2000);
        b.Property(x => x.BedConfiguration).HasMaxLength(128);
        b.Property(x => x.SizeSqm).HasPrecision(8, 2);
        b.Ignore(x => x.Capacity);
        b.MapMoney(x => x.BaseRate, "base_rate");
        b.MapMoney(x => x.MinimumRate, "minimum_rate");
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Amenities).WithOne().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Amenities).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class RoomTypeAmenityConfiguration : IEntityTypeConfiguration<RoomTypeAmenity>
{
    public void Configure(EntityTypeBuilder<RoomTypeAmenity> b)
    {
        b.ToTable("room_type_amenities");
        b.HasKey(x => new { x.RoomTypeId, x.AmenityId });
        b.HasOne<Amenity>().WithMany().HasForeignKey(x => x.AmenityId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AmenityConfiguration : IEntityTypeConfiguration<Amenity>
{
    public void Configure(EntityTypeBuilder<Amenity> b)
    {
        b.ToTable("amenities");
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Icon).HasMaxLength(64);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RoomAttributeConfiguration : IEntityTypeConfiguration<RoomAttribute>
{
    public void Configure(EntityTypeBuilder<RoomAttribute> b)
    {
        b.ToTable("room_attributes");
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RoomConfiguration : IEntityTypeConfiguration<Room>
{
    public void Configure(EntityTypeBuilder<Room> b)
    {
        b.ToTable("rooms");
        b.Property(x => x.RoomNumber).HasMaxLength(Room.MaxRoomNumberLength).IsRequired();
        // Unique per property, inactive rooms included (a number is never reused for a different room).
        b.HasIndex(x => new { x.PropertyId, x.RoomNumber }).IsUnique();
        b.HasIndex(x => new { x.PropertyId, x.Floor });
        b.Property(x => x.Notes).HasMaxLength(2000);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Attributes).WithOne().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Attributes).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Property(x => x.HousekeepingState).HasConversion<string>().HasMaxLength(16);
    }
}

internal sealed class RoomRoomAttributeConfiguration : IEntityTypeConfiguration<RoomRoomAttribute>
{
    public void Configure(EntityTypeBuilder<RoomRoomAttribute> b)
    {
        b.ToTable("room_room_attributes");
        b.HasKey(x => new { x.RoomId, x.RoomAttributeId });
        b.HasOne<RoomAttribute>().WithMany().HasForeignKey(x => x.RoomAttributeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RoomStatusPeriodConfiguration : IEntityTypeConfiguration<RoomStatusPeriod>
{
    public void Configure(EntityTypeBuilder<RoomStatusPeriod> b)
    {
        b.ToTable("room_status_periods", t =>
        {
            t.HasCheckConstraint("ck_room_status_periods_dates", "end_date >= start_date OR is_cancelled");
            t.HasCheckConstraint("ck_room_status_periods_status", "status IN ('OutOfOrder', 'OutOfService')");
        });
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Reason).HasMaxLength(RoomStatusPeriod.MaxReasonLength).IsRequired();
        b.Property(x => x.ReleaseNote).HasMaxLength(RoomStatusPeriod.MaxReasonLength);
        b.Ignore(x => x.AuditAction);
        b.HasIndex(x => new { x.RoomId, x.StartDate, x.EndDate });
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
    }
}
