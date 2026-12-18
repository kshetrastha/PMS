using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pms.Domain.Guests;
using Pms.Domain.Properties;

namespace Pms.Infrastructure.Persistence.Configurations;

internal sealed class GuestConfiguration : IEntityTypeConfiguration<Guest>
{
    public void Configure(EntityTypeBuilder<Guest> b)
    {
        b.ToTable("guests", t =>
        {
            t.HasCheckConstraint("ck_guests_vip_level", $"vip_level BETWEEN 0 AND {Guest.MaxVipLevel}");
            t.HasCheckConstraint("ck_guests_loyalty_points", "loyalty_points >= 0");
            t.HasCheckConstraint("ck_guests_merge", "merged_into_guest_id IS NULL OR (NOT is_active AND merged_into_guest_id <> id)");
        });
        b.Property(x => x.Title).HasMaxLength(16);
        b.Property(x => x.FirstName).HasMaxLength(100).IsRequired();
        b.Property(x => x.LastName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.AddressLine1).HasMaxLength(200);
        b.Property(x => x.AddressLine2).HasMaxLength(200);
        b.Property(x => x.City).HasMaxLength(100);
        b.Property(x => x.State).HasMaxLength(100);
        b.Property(x => x.Postcode).HasMaxLength(20);
        b.Property(x => x.CountryCode).HasMaxLength(2);
        b.Property(x => x.NationalityCode).HasMaxLength(2);
        b.Property(x => x.LanguageCode).HasMaxLength(16);
        b.Property(x => x.MarketingConsentSource).HasMaxLength(100);
        b.Property(x => x.LoyaltyTier).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.LoyaltyNumber).HasMaxLength(32);
        b.Property(x => x.FirstNameKey).HasMaxLength(100).IsRequired();
        b.Property(x => x.LastNameKey).HasMaxLength(100).IsRequired();
        b.Property(x => x.EmailKey).HasMaxLength(256).IsRequired();
        b.Ignore(x => x.FullName);

        b.HasIndex(x => new { x.PropertyId, x.LastNameKey, x.FirstNameKey });
        b.HasIndex(x => new { x.PropertyId, x.EmailKey });
        b.HasIndex(x => x.CompanyId);
        b.HasIndex(x => x.MergedIntoGuestId);

        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CompanyProfile>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.MergedIntoGuestId).OnDelete(DeleteBehavior.Restrict);

        b.OwnsMany(x => x.Phones, p =>
        {
            p.ToTable("guest_phones");
            p.WithOwner().HasForeignKey("GuestId");
            p.HasKey(x => x.Id);
            p.Property(x => x.Id).ValueGeneratedNever();
            p.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
            p.Property(x => x.Number).HasMaxLength(32).IsRequired();
            p.Property(x => x.NumberKey).HasMaxLength(16).IsRequired();
            p.HasIndex(x => x.NumberKey);
        });
        b.Navigation(x => x.Phones).HasField("_phones").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class GuestIdentityDocumentConfiguration : IEntityTypeConfiguration<GuestIdentityDocument>
{
    public void Configure(EntityTypeBuilder<GuestIdentityDocument> b)
    {
        b.ToTable("guest_identity_documents");
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.IssuingCountryCode).HasMaxLength(2).IsRequired();
        b.Property(x => x.NumberCiphertext).IsRequired();
        b.Property(x => x.NumberHash).HasMaxLength(64).IsRequired();
        b.Property(x => x.MaskedNumber).HasMaxLength(16).IsRequired();
        b.Property(x => x.ImageBlobName).HasMaxLength(64);
        b.Property(x => x.ImageContentType).HasMaxLength(64);
        b.Ignore(x => x.HasImage);
        b.HasIndex(x => new { x.PropertyId, x.NumberHash });
        // One active copy of a document per guest; the same document on two guests is what the duplicate queue finds.
        b.HasIndex(x => new { x.GuestId, x.NumberHash }).IsUnique().HasFilter("is_active");
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class GuestPreferenceConfiguration : IEntityTypeConfiguration<GuestPreference>
{
    public void Configure(EntityTypeBuilder<GuestPreference> b)
    {
        b.ToTable("guest_preferences");
        b.Property(x => x.Category).HasConversion<string>().HasMaxLength(32);
        b.Property(x => x.Value).HasMaxLength(GuestPreference.MaxValueLength).IsRequired();
        b.HasIndex(x => x.GuestId);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CommunicationLogEntryConfiguration : IEntityTypeConfiguration<CommunicationLogEntry>
{
    public void Configure(EntityTypeBuilder<CommunicationLogEntry> b)
    {
        b.ToTable("communication_log_entries");
        b.Property(x => x.Channel).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Direction).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Subject).HasMaxLength(CommunicationLogEntry.MaxSubjectLength).IsRequired();
        b.Property(x => x.Body).HasMaxLength(CommunicationLogEntry.MaxBodyLength);
        b.HasIndex(x => new { x.GuestId, x.OccurredAtUtc });
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class LoyaltyNoteConfiguration : IEntityTypeConfiguration<LoyaltyNote>
{
    public void Configure(EntityTypeBuilder<LoyaltyNote> b)
    {
        b.ToTable("loyalty_notes");
        b.Property(x => x.Text).HasMaxLength(LoyaltyNote.MaxTextLength).IsRequired();
        b.HasIndex(x => x.GuestId);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class GuestDuplicateDismissalConfiguration : IEntityTypeConfiguration<GuestDuplicateDismissal>
{
    public void Configure(EntityTypeBuilder<GuestDuplicateDismissal> b)
    {
        b.ToTable("guest_duplicate_dismissals", t => t.HasCheckConstraint("ck_guest_duplicate_dismissals_order", "guest_a_id < guest_b_id"));
        b.HasIndex(x => new { x.GuestAId, x.GuestBId }).IsUnique();
        b.HasIndex(x => x.GuestBId);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestAId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.GuestBId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal abstract class GuestLookupConfiguration<T> : IEntityTypeConfiguration<T> where T : GuestLookup
{
    protected abstract string Table { get; }

    public void Configure(EntityTypeBuilder<T> b)
    {
        b.ToTable(Table);
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Description).HasMaxLength(500);
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SourceOfBusinessConfiguration : GuestLookupConfiguration<SourceOfBusiness>
{
    protected override string Table => "sources_of_business";
}

internal sealed class BusinessSegmentConfiguration : GuestLookupConfiguration<BusinessSegment>
{
    protected override string Table => "business_segments";
}

internal sealed class GeographicalSegmentConfiguration : GuestLookupConfiguration<GeographicalSegment>
{
    protected override string Table => "geographical_segments";
}

internal sealed class GeographicalSegmentCountryConfiguration : IEntityTypeConfiguration<GeographicalSegmentCountry>
{
    public void Configure(EntityTypeBuilder<GeographicalSegmentCountry> b)
    {
        b.ToTable("geographical_segment_countries");
        // A country is in at most one segment per property.
        b.HasKey(x => new { x.PropertyId, x.CountryCode });
        b.Property(x => x.CountryCode).HasMaxLength(2);
        b.HasIndex(x => x.SegmentId);
        b.HasOne<GeographicalSegment>().WithMany().HasForeignKey(x => x.SegmentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CompanyProfileConfiguration : IEntityTypeConfiguration<CompanyProfile>
{
    public void Configure(EntityTypeBuilder<CompanyProfile> b)
    {
        b.ToTable("company_profiles", t => t.HasCheckConstraint("ck_company_profiles_commission", "commission_percent IS NULL OR commission_percent BETWEEN 0 AND 100"));
        b.Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.RegistrationNo).HasMaxLength(50);
        b.Property(x => x.SstRegistrationNo).HasMaxLength(50);
        b.Property(x => x.IataNumber).HasMaxLength(8);
        b.Property(x => x.AddressLine1).HasMaxLength(200);
        b.Property(x => x.AddressLine2).HasMaxLength(200);
        b.Property(x => x.City).HasMaxLength(100);
        b.Property(x => x.State).HasMaxLength(100);
        b.Property(x => x.Postcode).HasMaxLength(20);
        b.Property(x => x.CountryCode).HasMaxLength(2);
        b.Property(x => x.ContactName).HasMaxLength(200);
        b.Property(x => x.ContactEmail).HasMaxLength(256);
        b.Property(x => x.ContactPhone).HasMaxLength(32);
        b.Property(x => x.CommissionPercent).HasPrecision(5, 2);
        b.Property(x => x.Notes).HasMaxLength(2000);
        b.HasOne<SourceOfBusiness>().WithMany().HasForeignKey(x => x.DefaultSourceOfBusinessId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BusinessSegment>().WithMany().HasForeignKey(x => x.DefaultBusinessSegmentId).OnDelete(DeleteBehavior.Restrict);
    }
}
