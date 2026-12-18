using Pms.Domain.Common;
using Pms.Domain.Rates.Pricing;
using Pms.Domain.Taxes;

namespace Pms.Domain.Billing;

/// <summary>A tax or service-charge line computed for a charge.</summary>
public sealed record TaxAmount(string TaxCode, string Name, decimal Amount, bool IncludedInPrice, string? RevenueAccountCode);

/// <summary>The net amount of a charge and its tax lines.</summary>
public sealed record ChargeTaxes(decimal Net, IReadOnlyList<TaxAmount> Taxes)
{
    public decimal Gross => Net + Taxes.Sum(t => t.Amount);
}

/// <summary>
/// Tax lines for ancillary charges (F&amp;B, minibar, merchandise, misc). Uses the Phase 2 tax definitions with the same order, compounding,
/// exemptions and rounding as <see cref="RateCalculator.Allocate"/>. Fixed per-night and per-stay taxes belong to room nights only.
/// </summary>
public static class ChargeTaxCalculator
{
    public static ChargeTaxes Calculate(decimal amount, ChargeCategory category, bool amountIncludesTax, IReadOnlyList<TaxDefinition> taxes,
        DateOnly date, string? nationality)
    {
        amount = FolioEntry.Round(amount);
        if (category == ChargeCategory.None || amount == 0m) return new ChargeTaxes(amount, []);
        var applicable = taxes
            .Where(t => t.Type == TaxType.Percentage && t.AppliesTo.HasFlag(category) && t.IsEffectiveOn(date) && !Exempt(t, nationality))
            .OrderBy(t => t.CalculationOrder).ThenBy(t => t.Code, StringComparer.Ordinal).ToList();
        if (applicable.Count == 0) return new ChargeTaxes(amount, []);

        bool Carved(TaxDefinition t) => amountIncludesTax && t.IsInclusive;

        decimal[] Evaluate(decimal net)
        {
            var result = new decimal[applicable.Count];
            for (var i = 0; i < applicable.Count; i++)
            {
                var t = applicable[i];
                var taxable = net + (t.CompoundOnPriorTaxes ? result.Take(i).Sum() : 0m);
                result[i] = taxable * t.Rate!.Value / 100m;
            }
            return result;
        }

        decimal CarvedSum(decimal[] v) => v.Where((_, i) => Carved(applicable[i])).Sum();
        var at0 = CarvedSum(Evaluate(0m));
        var slope = 1m + CarvedSum(Evaluate(1m)) - at0;
        var net = (amount - at0) / slope;
        var raw = Evaluate(net);
        var lines = applicable.Select((t, i) => new TaxAmount(t.Code, t.Name, FolioEntry.Round(raw[i]), Carved(t), t.RevenueAccountCode))
            .Where(l => l.Amount != 0m).ToList();
        var finalNet = amount - lines.Where(l => l.IncludedInPrice).Sum(l => l.Amount);
        return new ChargeTaxes(finalNet, lines);
    }

    private static bool Exempt(TaxDefinition tax, string? nationality)
    {
        if (tax.ExemptionKind == TaxExemptionKind.None || string.IsNullOrWhiteSpace(nationality)) return false;
        var listed = tax.ExemptionCountries.Contains(nationality.Trim().ToUpperInvariant());
        return tax.ExemptionKind == TaxExemptionKind.NationalityIn ? listed : !listed;
    }
}

/// <summary>The lines one room night posts (Phase 5 plan, "Nightly room charges").</summary>
public sealed record NightPosting(decimal RoomRevenue, IReadOnlyList<ComponentLine> Components, IReadOnlyList<TaxLine> Taxes)
{
    public decimal Total => RoomRevenue + Components.Sum(c => c.Amount) + Taxes.Sum(t => t.Amount);
}

public static class NightPostingCalculator
{
    /// <summary>
    /// Splits a stored night price into room revenue, the stored package components and the taxes in force on the night (approved defaults 2
    /// and 3). The lines always add up to the price plus any taxes added on top.
    /// </summary>
    public static NightPosting Calculate(decimal price, IReadOnlyList<ComponentLine> storedComponents, IReadOnlyList<TaxDefinition> taxes,
        bool taxInclusive, DateOnly night, DateOnly arrival, int persons, string? nationality, string currency)
    {
        var specs = storedComponents
            .Select(c => new Rates.PackageComponentSpec(c.Name, c.Category, Rates.ComponentValueType.Amount, c.Amount, Rates.PostingFrequency.PerNight,
                c.RevenueAccountCode))
            .ToList();
        var b = RateCalculator.Allocate(price, specs, taxes, taxInclusive, night, arrival, night == arrival, persons, nationality, currency);
        return new NightPosting(b.RoomRevenue, b.Components, b.Taxes);
    }
}

/// <summary>Correction rules that need the other entries of the folio (pure, unit-tested).</summary>
public static class LedgerRules
{
    /// <summary>What is left to refund of a payment: payment − voids − earlier refunds.</summary>
    public static decimal Refundable(FolioEntry payment, IEnumerable<FolioEntry> related)
    {
        if (payment.Kind != EntryKind.Payment) throw new DomainException("Only a payment can be refunded.");
        var list = related.ToList();
        if (list.Any(e => e.Kind == EntryKind.Void && e.VoidOfEntryId == payment.Id)) return 0m;
        var refunded = list.Where(e => e.Kind == EntryKind.Refund && e.RefundOfEntryId == payment.Id).Sum(e => e.Debit);
        var refundVoids = list.Where(e => e.Kind == EntryKind.Void && list.Any(r => r.Id == e.VoidOfEntryId && r.Kind == EntryKind.Refund
            && r.RefundOfEntryId == payment.Id)).Sum(e => -e.Debit);
        return Math.Max(0m, payment.Credit - refunded + refundVoids);
    }

    /// <summary>Checks a void of <paramref name="original"/> against the business date, earlier voids, transfers and invoices.</summary>
    public static void EnsureVoidable(FolioEntry original, DateOnly businessDate, bool alreadyVoided, bool transferred, bool invoiced)
    {
        if (original.Kind == EntryKind.Void) throw new DomainException("A void cannot be voided.", "already_voided");
        if (original.ParentEntryId is not null && original.Kind == EntryKind.Child)
            throw new DomainException("Void the charge this line belongs to; its tax lines are voided with it.");
        if (alreadyVoided) throw new DomainException("This entry is already voided.", "already_voided");
        if (original.Kind == EntryKind.Transfer || transferred) throw new DomainException("A transferred entry cannot be voided; transfer it back instead.");
        if (invoiced) throw new DomainException("This entry is on an issued invoice; issue a credit note first.", "invoiced_entry");
        if (original.BusinessDate != businessDate)
            throw new DomainException("An entry can be voided only on the business date it was posted; post an adjustment instead.", "not_same_business_date");
    }

    /// <summary>An adjustment can never take a charge (plus its earlier adjustments) below zero, or above zero for a negative line.</summary>
    public static void EnsureAdjustable(FolioEntry original, decimal signedAmount, IEnumerable<FolioEntry> earlierAdjustments, bool voided, bool transferred,
        bool invoiced)
    {
        if (original.Kind is not (EntryKind.Charge or EntryKind.Child)) throw new DomainException("Only charges can be adjusted.");
        if (original.Kind == EntryKind.Child) throw new DomainException("Adjust the charge this line belongs to; its tax lines are adjusted with it.");
        if (voided) throw new DomainException("This entry is voided.", "already_voided");
        if (transferred) throw new DomainException("This entry was transferred; adjust it where it now is.");
        if (invoiced) throw new DomainException("This entry is on an issued invoice; issue a credit note first.", "invoiced_entry");
        var after = original.Amount + earlierAdjustments.Sum(a => a.Amount) + signedAmount;
        if (after < 0m) throw new DomainException($"The adjustment would take the charge below zero (at most {-(original.Amount + earlierAdjustments.Sum(a => a.Amount)):0.00}).");
    }

    /// <summary>Σ debit − Σ credit.</summary>
    public static decimal Balance(IEnumerable<FolioEntry> entries) => entries.Sum(e => e.Debit) - entries.Sum(e => e.Credit);
}
