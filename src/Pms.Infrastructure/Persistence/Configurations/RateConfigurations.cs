using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pms.Domain.Properties;
using Pms.Domain.Rates;
using Pms.Domain.Rooms;
using Pms.Domain.Taxes;

namespace Pms.Infrastructure.Persistence.Configurations;

internal sealed class TaxDefinitionConfiguration : IEntityTypeConfiguration<TaxDefinition>
{
    public void Configure(EntityTypeBuilder<TaxDefinition> b)
    {
        b.ToTable("tax_definitions", t =>
        {
            t.HasCheckConstraint("ck_tax_definitions_dates", "effective_to IS NULL OR effective_to >= effective_from");
            t.HasCheckConstraint("ck_tax_definitions_value",
                "(type = 'Percentage' AND rate BETWEEN 0 AND 100 AND amount IS NULL) OR (type <> 'Percentage' AND amount >= 0 AND amount_currency IS NOT NULL AND rate IS NULL)");
        });
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code, x.EffectiveFrom }).IsUnique();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Rate).HasPrecision(7, 4);
        b.Ignore(x => x.Amount);
        b.Property(x => x.AmountValue).HasColumnName("amount").HasPrecision(18, 2);
        b.Property(x => x.AmountCurrency).HasColumnName("amount_currency").HasMaxLength(3).IsFixedLength();
        b.Property(x => x.AppliesTo).HasConversion<int>();
        b.Property(x => x.ExemptionKind).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.ExemptionCountries).HasColumnType("text[]");
        b.Property(x => x.RevenueAccountCode).HasMaxLength(32);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RatePlanConfiguration : IEntityTypeConfiguration<RatePlan>
{
    public void Configure(EntityTypeBuilder<RatePlan> b)
    {
        b.ToTable("rate_plans", t =>
        {
            t.HasCheckConstraint("ck_rate_plans_dates", "valid_to IS NULL OR valid_from IS NULL OR valid_to >= valid_from");
            t.HasCheckConstraint("ck_rate_plans_parent", "parent_rate_plan_id IS NULL OR parent_rate_plan_id <> id");
        });
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Description).HasMaxLength(2000);
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.MealPlan).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.RoomUse).HasConversion<string>().HasMaxLength(16).HasDefaultValue(RoomUse.Revenue);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.ChannelVisibility).HasConversion<int>();
        b.Property(x => x.ParentAdjustmentType).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.ParentAdjustmentValue).HasPrecision(18, 2);
        b.Property(x => x.RoomRevenueAccountCode).HasMaxLength(32);
        b.Ignore(x => x.IsDerived);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RatePlan>().WithMany().HasForeignKey(x => x.ParentRatePlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Channel>().WithMany().HasForeignKey(x => x.ChannelId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CancellationPolicy>().WithMany().HasForeignKey(x => x.CancellationPolicyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<DepositPolicy>().WithMany().HasForeignKey(x => x.DepositPolicyId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.RoomTypes).WithOne().HasForeignKey(x => x.RatePlanId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.RoomTypes).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasMany(x => x.Components).WithOne().HasForeignKey(x => x.RatePlanId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Components).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class RatePlanRoomTypeConfiguration : IEntityTypeConfiguration<RatePlanRoomType>
{
    public void Configure(EntityTypeBuilder<RatePlanRoomType> b)
    {
        b.ToTable("rate_plan_room_types", t => t.HasCheckConstraint("ck_rate_plan_room_types_prices",
            "base_price >= 0 AND extra_adult_price >= 0 AND extra_child_price >= 0"));
        b.HasKey(x => new { x.RatePlanId, x.RoomTypeId });
        b.MapMoney(x => x.BasePrice, "base_price");
        b.MapMoney(x => x.ExtraAdultPrice, "extra_adult_price");
        b.MapMoney(x => x.ExtraChildPrice, "extra_child_price");
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class PackageComponentConfiguration : IEntityTypeConfiguration<PackageComponent>
{
    public void Configure(EntityTypeBuilder<PackageComponent> b)
    {
        b.ToTable("package_components", t => t.HasCheckConstraint("ck_package_components_value", "value >= 0"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(64).IsRequired();
        b.Property(x => x.Category).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.ValueType).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Frequency).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Value).HasPrecision(18, 4);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.RevenueAccountCode).HasMaxLength(32);
    }
}

internal sealed class SeasonConfiguration : IEntityTypeConfiguration<Season>
{
    public void Configure(EntityTypeBuilder<Season> b)
    {
        b.ToTable("seasons");
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Ranges).WithOne().HasForeignKey(x => x.SeasonId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Ranges).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasMany(x => x.Prices).WithOne().HasForeignKey(x => x.SeasonId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Prices).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class SeasonDateRangeConfiguration : IEntityTypeConfiguration<SeasonDateRange>
{
    public void Configure(EntityTypeBuilder<SeasonDateRange> b)
    {
        b.ToTable("season_date_ranges", t => t.HasCheckConstraint("ck_season_date_ranges_dates", "\"to\" >= \"from\""));
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
    }
}

internal sealed class SeasonPriceConfiguration : IEntityTypeConfiguration<SeasonPrice>
{
    public void Configure(EntityTypeBuilder<SeasonPrice> b)
    {
        b.ToTable("season_prices", t => t.HasCheckConstraint("ck_season_prices_price", "price >= 0"));
        b.HasKey(x => new { x.SeasonId, x.RatePlanId, x.RoomTypeId });
        b.MapMoney(x => x.Price, "price");
        b.HasOne<RatePlan>().WithMany().HasForeignKey(x => x.RatePlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DynamicPricingRuleConfiguration : IEntityTypeConfiguration<DynamicPricingRule>
{
    public void Configure(EntityTypeBuilder<DynamicPricingRule> b)
    {
        b.ToTable("dynamic_pricing_rules");
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.AdjustmentType).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.AdjustmentValue).HasPrecision(18, 4);
        b.Property(x => x.OccupancyFrom).HasPrecision(5, 2);
        b.Property(x => x.OccupancyTo).HasPrecision(5, 2);
        b.Property(x => x.Days).HasConversion<int>();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RatePlan>().WithMany().HasForeignKey(x => x.RatePlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RateOverrideConfiguration : IEntityTypeConfiguration<RateOverride>
{
    public void Configure(EntityTypeBuilder<RateOverride> b)
    {
        b.ToTable("rate_overrides", t => t.HasCheckConstraint("ck_rate_overrides_price", "price >= 0"));
        b.HasIndex(x => new { x.RatePlanId, x.RoomTypeId, x.Date }).IsUnique();
        b.MapMoney(x => x.Price, "price");
        b.Property(x => x.Reason).HasMaxLength(RateOverride.MaxReasonLength).IsRequired();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RatePlan>().WithMany().HasForeignKey(x => x.RatePlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RateRestrictionConfiguration : IEntityTypeConfiguration<RateRestriction>
{
    public void Configure(EntityTypeBuilder<RateRestriction> b)
    {
        b.ToTable("rate_restrictions", t =>
        {
            t.HasCheckConstraint("ck_rate_restrictions_stay",
                "(min_stay IS NULL OR min_stay BETWEEN 1 AND 365) AND (max_stay IS NULL OR max_stay BETWEEN 1 AND 365) AND (min_stay IS NULL OR max_stay IS NULL OR max_stay >= min_stay)");
        });
        // One row per (plan or all, room type or all, date); NULLS NOT DISTINCT so "all" is unique too.
        b.HasIndex(x => new { x.PropertyId, x.RatePlanId, x.RoomTypeId, x.Date }).IsUnique().AreNullsDistinct(false);
        b.Ignore(x => x.IsEmpty);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RatePlan>().WithMany().HasForeignKey(x => x.RatePlanId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RoomType>().WithMany().HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DepositPolicyConfiguration : IEntityTypeConfiguration<DepositPolicy>
{
    public void Configure(EntityTypeBuilder<DepositPolicy> b)
    {
        b.ToTable("deposit_policies");
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Due).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Value).HasPrecision(18, 4);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CancellationPolicyConfiguration : IEntityTypeConfiguration<CancellationPolicy>
{
    public void Configure(EntityTypeBuilder<CancellationPolicy> b)
    {
        b.ToTable("cancellation_policies");
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Description).HasMaxLength(1000);
        b.Property(x => x.PenaltyType).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.NoShowPenaltyType).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.PenaltyValue).HasPrecision(18, 4);
        b.Property(x => x.NoShowPenaltyValue).HasPrecision(18, 4);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ChannelConfiguration : IEntityTypeConfiguration<Channel>
{
    public void Configure(EntityTypeBuilder<Channel> b)
    {
        b.ToTable("channels");
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}
