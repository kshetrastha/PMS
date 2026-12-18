using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pms.Domain.Identity;
using Pms.Domain.Properties;

namespace Pms.Infrastructure.Persistence.Configurations;

internal sealed class PropertyConfiguration : IEntityTypeConfiguration<Property>
{
    public void Configure(EntityTypeBuilder<Property> b)
    {
        b.ToTable("properties");
        b.Property(x => x.Code).HasMaxLength(16).IsRequired();
        b.HasIndex(x => x.Code).IsUnique();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.TimeZoneId).HasMaxLength(64).IsRequired();
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength().IsRequired();
        b.Property(x => x.LegalName).HasMaxLength(200);
        b.Property(x => x.AddressLine1).HasMaxLength(200);
        b.Property(x => x.AddressLine2).HasMaxLength(200);
        b.Property(x => x.City).HasMaxLength(100);
        b.Property(x => x.State).HasMaxLength(100);
        b.Property(x => x.Postcode).HasMaxLength(20);
        b.Property(x => x.CountryCode).HasMaxLength(2).IsFixedLength();
        b.Property(x => x.Phone).HasMaxLength(40);
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.Website).HasMaxLength(256);
        b.Property(x => x.SstRegistrationNo).HasMaxLength(64);
        b.Property(x => x.TourismTaxRegistrationNo).HasMaxLength(64);
        b.Property(x => x.CompanyRegistrationNo).HasMaxLength(64);
        b.Property(x => x.IdRequirement).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.IncidentalHoldPerNight).HasPrecision(18, 2);
        b.Property(x => x.BalanceAlertThreshold).HasPrecision(18, 2);
        b.Property(x => x.RegistrationTerms).HasMaxLength(Property.MaxRegistrationTermsLength);
        b.Property(x => x.LateCheckOutHalfPercent).HasPrecision(5, 2);
        b.Property(x => x.EarlyCheckInHalfPercent).HasPrecision(5, 2);
        b.Property(x => x.ShiftVarianceThreshold).HasPrecision(18, 2);
    }
}

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.ToTable("users");
        b.Property(x => x.UserName).HasMaxLength(64).IsRequired();
        b.Property(x => x.NormalizedUserName).HasMaxLength(64).IsRequired();
        b.HasIndex(x => x.NormalizedUserName).IsUnique();
        b.Property(x => x.Email).HasMaxLength(256).IsRequired();
        b.Property(x => x.DisplayName).HasMaxLength(128).IsRequired();
        b.Property(x => x.PasswordHash).HasMaxLength(512).IsRequired();
        b.Property(x => x.SecurityStamp).HasMaxLength(64).IsRequired();

        b.HasMany(x => x.Roles).WithOne().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.PropertyAccess).WithOne().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Roles).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Navigation(x => x.PropertyAccess).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> b)
    {
        b.ToTable("roles");
        b.Property(x => x.Name).HasMaxLength(64).IsRequired();
        b.HasIndex(x => x.Name).IsUnique();
        b.Property(x => x.Description).HasMaxLength(256).IsRequired();
        b.HasMany(x => x.Permissions).WithOne().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Permissions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class PermissionConfiguration : IEntityTypeConfiguration<Permission>
{
    public void Configure(EntityTypeBuilder<Permission> b)
    {
        b.ToTable("permissions");
        b.HasKey(x => x.Name);
        b.Property(x => x.Name).HasMaxLength(64);
        b.Property(x => x.Module).HasMaxLength(64).IsRequired();
        b.Property(x => x.Description).HasMaxLength(256).IsRequired();
    }
}

internal sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> b)
    {
        b.ToTable("role_permissions");
        b.HasKey(x => new { x.RoleId, x.PermissionName });
        b.Property(x => x.PermissionName).HasMaxLength(64);
        b.HasOne<Permission>().WithMany().HasForeignKey(x => x.PermissionName).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
    public void Configure(EntityTypeBuilder<UserRole> b)
    {
        b.ToTable("user_roles");
        b.HasKey(x => new { x.UserId, x.RoleId });
        b.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class UserPropertyAccessConfiguration : IEntityTypeConfiguration<UserPropertyAccess>
{
    public void Configure(EntityTypeBuilder<UserPropertyAccess> b)
    {
        b.ToTable("user_property_access");
        b.HasKey(x => new { x.UserId, x.PropertyId });
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ApiClientConfiguration : IEntityTypeConfiguration<ApiClient>
{
    public void Configure(EntityTypeBuilder<ApiClient> b)
    {
        b.ToTable("api_clients");
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.KeyPrefix).HasMaxLength(16).IsRequired();
        b.HasIndex(x => x.KeyPrefix).IsUnique();
        b.Property(x => x.KeyHash).HasMaxLength(128).IsRequired();
        b.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.EncryptedSigningSecret).HasMaxLength(500);
        b.Property(x => x.PreviousEncryptedSigningSecret).HasMaxLength(500);
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("refresh_tokens");
        b.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
        b.HasIndex(x => x.TokenHash).IsUnique();
        b.HasIndex(x => x.FamilyId);
        b.HasIndex(x => new { x.UserId, x.RevokedAtUtc });
        b.Property(x => x.CreatedByIp).HasMaxLength(64);
        b.Property(x => x.RevokedReason).HasMaxLength(128);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
