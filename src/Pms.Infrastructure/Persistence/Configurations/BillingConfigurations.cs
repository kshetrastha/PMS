using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Pms.Domain.Billing;
using Pms.Domain.Guests;
using Pms.Domain.Properties;
using Pms.Domain.Reservations;

namespace Pms.Infrastructure.Persistence.Configurations;

internal static class MoneyColumns
{
    public static PropertyBuilder<decimal> Money(this PropertyBuilder<decimal> p) => p.HasPrecision(18, 2);
    public static PropertyBuilder<decimal?> Money(this PropertyBuilder<decimal?> p) => p.HasPrecision(18, 2);
}

internal sealed class TransactionCodeConfiguration : IEntityTypeConfiguration<TransactionCode>
{
    public void Configure(EntityTypeBuilder<TransactionCode> b)
    {
        b.ToTable("transaction_codes");
        b.Property(x => x.Code).HasMaxLength(16).IsRequired();
        b.Property(x => x.Name).HasMaxLength(128).IsRequired();
        b.Property(x => x.Category).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Side).HasConversion<string>().HasMaxLength(8);
        b.Property(x => x.TaxCategory).HasConversion<int>();
        b.Property(x => x.RevenueAccountCode).HasMaxLength(32);
        b.Property(x => x.SystemKey).HasMaxLength(64);
        b.Ignore(x => x.IsSystem);
        b.Ignore(x => x.IsCharge);
        b.HasIndex(x => new { x.PropertyId, x.Code }).IsUnique();
        b.HasIndex(x => new { x.PropertyId, x.SystemKey }).IsUnique().HasFilter("system_key IS NOT NULL");
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FolioConfiguration : IEntityTypeConfiguration<Folio>
{
    public void Configure(EntityTypeBuilder<Folio> b)
    {
        b.ToTable("folios", t => t.HasCheckConstraint("ck_folios_owner",
            "(kind = 'Reservation' AND reservation_id IS NOT NULL AND reservation_room_id IS NOT NULL) OR (kind = 'GroupMaster' AND group_id IS NOT NULL)"));
        b.Property(x => x.Number).HasMaxLength(32).IsRequired();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(8);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.HasIndex(x => new { x.PropertyId, x.Number }).IsUnique();
        b.HasIndex(x => x.ReservationRoomId).IsUnique().HasFilter("reservation_room_id IS NOT NULL");
        b.HasIndex(x => x.GroupId).IsUnique().HasFilter("kind = 'GroupMaster'");
        b.HasIndex(x => x.ReservationId);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ReservationRoom>().WithMany().HasForeignKey(x => x.ReservationRoomId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Group>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Windows).WithOne().HasForeignKey(x => x.FolioId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Windows).HasField("_windows").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class FolioWindowConfiguration : IEntityTypeConfiguration<FolioWindow>
{
    public void Configure(EntityTypeBuilder<FolioWindow> b)
    {
        b.ToTable("folio_windows", t =>
        {
            t.HasCheckConstraint("ck_folio_windows_number", $"number BETWEEN 1 AND {Folio.MaxWindows}");
            t.HasCheckConstraint("ck_folio_windows_payee",
                "(payee_type = 'Guest' AND payee_guest_id IS NOT NULL AND payee_company_id IS NULL) OR (payee_type = 'Company' AND payee_company_id IS NOT NULL AND payee_guest_id IS NULL)");
        });
        b.Property(x => x.PayeeType).HasConversion<string>().HasMaxLength(8);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(8);
        b.Ignore(x => x.IsOpen);
        b.HasIndex(x => new { x.FolioId, x.Number }).IsUnique();
        b.HasIndex(x => x.PayeeGuestId);
        b.HasOne<Guest>().WithMany().HasForeignKey(x => x.PayeeGuestId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CompanyProfile>().WithMany().HasForeignKey(x => x.PayeeCompanyId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RoutingRuleConfiguration : IEntityTypeConfiguration<RoutingRule>
{
    public void Configure(EntityTypeBuilder<RoutingRule> b)
    {
        b.ToTable("routing_rules", t => t.HasCheckConstraint("ck_routing_rules_owner", "reservation_id IS NOT NULL OR group_id IS NOT NULL"));
        b.Property(x => x.Description).HasMaxLength(128).IsRequired();
        b.Property(x => x.Categories).HasConversion(
                v => string.Join(',', v.Select(c => c.ToString())),
                v => v.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<TransactionCategory>).ToList())
            .HasMaxLength(256)
            .Metadata.SetValueComparer(new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<List<TransactionCategory>>(
                (a, c) => a!.SequenceEqual(c!), v => v.Aggregate(0, (h, x) => HashCode.Combine(h, x)), v => v.ToList()));
        b.Property(x => x.TransactionCodeIds);
        b.HasIndex(x => x.ReservationId);
        b.HasIndex(x => x.GroupId);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ReservationRoom>().WithMany().HasForeignKey(x => x.ReservationRoomId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Group>().WithMany().HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Folio>().WithMany().HasForeignKey(x => x.TargetFolioId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class FolioEntryConfiguration : IEntityTypeConfiguration<FolioEntry>
{
    public void Configure(EntityTypeBuilder<FolioEntry> b)
    {
        b.ToTable("folio_entries", t =>
        {
            t.HasCheckConstraint("ck_folio_entries_one_side", "debit = 0 OR credit = 0");
            t.HasCheckConstraint("ck_folio_entries_quantity", "quantity > 0");
        });
        b.Property(x => x.Sequence).UseIdentityAlwaysColumn();
        b.HasAlternateKey(x => x.Sequence);
        b.Property(x => x.Code).HasMaxLength(16).IsRequired();
        b.Property(x => x.Description).HasMaxLength(FolioEntry.MaxDescriptionLength).IsRequired();
        b.Property(x => x.Category).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Debit).Money();
        b.Property(x => x.Credit).Money();
        b.Property(x => x.UnitPrice).Money();
        b.Property(x => x.Quantity).HasPrecision(10, 3);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.ActorType).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Reference).HasMaxLength(FolioEntry.MaxReferenceLength);
        b.Property(x => x.SourceSystem).HasMaxLength(FolioEntry.MaxReferenceLength);
        b.Property(x => x.Reason).HasMaxLength(FolioEntry.MaxReasonLength);
        b.Property(x => x.PostingKey).HasMaxLength(160);
        b.Property(x => x.TaxCode).HasMaxLength(32);
        b.Property(x => x.PaymentMethod).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.GatewayReference).HasMaxLength(FolioEntry.MaxReferenceLength);
        b.Property(x => x.AuthorizationCode).HasMaxLength(32);
        b.Property(x => x.CardBrand).HasMaxLength(20);
        b.Property(x => x.CardLast4).HasMaxLength(4).IsFixedLength();
        b.Ignore(x => x.Net);
        b.Ignore(x => x.IsDebit);
        b.Ignore(x => x.Amount);
        b.Ignore(x => x.AuditAction);

        b.HasIndex(x => new { x.PropertyId, x.PostingKey }).IsUnique().HasFilter("posting_key IS NOT NULL");
        // One void per entry, ever (two parallel voids cannot both succeed).
        b.HasIndex(x => x.VoidOfEntryId).IsUnique().HasFilter("void_of_entry_id IS NOT NULL");
        b.HasIndex(x => new { x.WindowId, x.Sequence });
        b.HasIndex(x => x.FolioId);
        b.HasIndex(x => x.ParentEntryId);
        b.HasIndex(x => x.TransferOfEntryId);
        b.HasIndex(x => x.RefundOfEntryId);
        b.HasIndex(x => x.AdjustmentOfEntryId);
        b.HasIndex(x => new { x.PropertyId, x.BusinessDate });
        b.HasIndex(x => x.ReservationRoomId);

        b.HasOne<Folio>().WithMany().HasForeignKey(x => x.FolioId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FolioWindow>().WithMany().HasForeignKey(x => x.WindowId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TransactionCode>().WithMany().HasForeignKey(x => x.TransactionCodeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FolioEntry>().WithMany().HasForeignKey(x => x.ParentEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FolioEntry>().WithMany().HasForeignKey(x => x.VoidOfEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FolioEntry>().WithMany().HasForeignKey(x => x.AdjustmentOfEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FolioEntry>().WithMany().HasForeignKey(x => x.TransferOfEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FolioEntry>().WithMany().HasForeignKey(x => x.RefundOfEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AdvanceDepositEntryConfiguration : IEntityTypeConfiguration<AdvanceDepositEntry>
{
    public void Configure(EntityTypeBuilder<AdvanceDepositEntry> b)
    {
        b.ToTable("advance_deposit_entries");
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Amount).Money();
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.Method).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.ActorType).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Reference).HasMaxLength(FolioEntry.MaxReferenceLength);
        b.Property(x => x.Reason).HasMaxLength(FolioEntry.MaxReasonLength);
        b.Property(x => x.GatewayReference).HasMaxLength(FolioEntry.MaxReferenceLength);
        b.Property(x => x.AuthorizationCode).HasMaxLength(32);
        b.Property(x => x.CardBrand).HasMaxLength(20);
        b.Property(x => x.CardLast4).HasMaxLength(4).IsFixedLength();
        b.Ignore(x => x.AuditAction);
        b.HasIndex(x => x.ReservationId);
        b.HasIndex(x => x.RelatedEntryId).IsUnique().HasFilter("kind = 'Void'");
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<AdvanceDepositEntry>().WithMany().HasForeignKey(x => x.RelatedEntryId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FolioEntry>().WithMany().HasForeignKey(x => x.FolioEntryId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> b)
    {
        b.ToTable("invoices");
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.FolioNumber).HasMaxLength(32).IsRequired();
        b.Property(x => x.ConfirmationNumber).HasMaxLength(32);
        b.Property(x => x.GuestName).HasMaxLength(256);
        b.Property(x => x.RoomNumber).HasMaxLength(16);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.PayeeType).HasConversion<string>().HasMaxLength(8);
        b.Property(x => x.PayeeName).HasMaxLength(256).IsRequired();
        b.Property(x => x.PayeeAddress).HasMaxLength(600);
        b.Property(x => x.PayeeRegistrationNo).HasMaxLength(64);
        b.Property(x => x.PayeeSstRegistrationNo).HasMaxLength(64);
        b.Property(x => x.PayeeEmail).HasMaxLength(256);
        b.Property(x => x.SellerName).HasMaxLength(256).IsRequired();
        b.Property(x => x.SellerAddress).HasMaxLength(600);
        b.Property(x => x.SellerRegistrationNo).HasMaxLength(64);
        b.Property(x => x.SellerSstRegistrationNo).HasMaxLength(64);
        b.Property(x => x.SellerTourismTaxRegistrationNo).HasMaxLength(64);
        b.Property(x => x.Reason).HasMaxLength(FolioEntry.MaxReasonLength);
        b.Property(x => x.Subtotal).Money();
        b.Property(x => x.TaxTotal).Money();
        b.Property(x => x.Total).Money();
        b.Property(x => x.Settled).Money();
        b.Property(x => x.BalanceDue).Money();
        b.HasIndex(x => new { x.PropertyId, x.Number }).IsUnique();
        b.HasIndex(x => new { x.PropertyId, x.Type, x.SequenceYear, x.SequenceNumber }).IsUnique();
        // An invoice is credited at most once.
        b.HasIndex(x => x.CreditedInvoiceId).IsUnique().HasFilter("credited_invoice_id IS NOT NULL");
        b.HasIndex(x => x.WindowId);
        b.HasIndex(x => x.ReservationId);
        b.HasOne<Folio>().WithMany().HasForeignKey(x => x.FolioId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<FolioWindow>().WithMany().HasForeignKey(x => x.WindowId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Invoice>().WithMany().HasForeignKey(x => x.CreditedInvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasMany(x => x.TaxLines).WithOne().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.TaxLines).HasField("_taxLines").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class InvoiceLineConfiguration : IEntityTypeConfiguration<InvoiceLine>
{
    public void Configure(EntityTypeBuilder<InvoiceLine> b)
    {
        b.ToTable("invoice_lines");
        b.Property(x => x.Code).HasMaxLength(16).IsRequired();
        b.Property(x => x.Description).HasMaxLength(FolioEntry.MaxDescriptionLength).IsRequired();
        b.Property(x => x.Quantity).HasPrecision(10, 3);
        b.Property(x => x.UnitPrice).Money();
        b.Property(x => x.Amount).Money();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.TaxCode).HasMaxLength(32);
        b.HasIndex(x => new { x.InvoiceId, x.LineNumber }).IsUnique();
        b.HasIndex(x => x.FolioEntryId);
        b.HasOne<FolioEntry>().WithMany().HasForeignKey(x => x.FolioEntryId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class InvoiceTaxLineConfiguration : IEntityTypeConfiguration<InvoiceTaxLine>
{
    public void Configure(EntityTypeBuilder<InvoiceTaxLine> b)
    {
        b.ToTable("invoice_tax_lines");
        b.Property(x => x.TaxCode).HasMaxLength(32).IsRequired();
        b.Property(x => x.Name).HasMaxLength(FolioEntry.MaxDescriptionLength).IsRequired();
        b.Property(x => x.Amount).Money();
        b.HasIndex(x => new { x.InvoiceId, x.TaxCode }).IsUnique();
    }
}

internal sealed class DocumentSequenceConfiguration : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> b)
    {
        b.ToTable("document_sequences");
        b.HasKey(x => new { x.PropertyId, x.DocumentType, x.Year });
        b.Property(x => x.DocumentType).HasMaxLength(8);
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
    }
}
