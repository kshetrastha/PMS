using Pms.Domain.Billing;
using Pms.Domain.Common;
using Pms.Domain.Taxes;
using Shouldly;

namespace Pms.UnitTests;

/// <summary>Phase 5 domain rules: ledger entries, voids, adjustments, transfers, refunds, taxes, routing, windows and invoice numbering.</summary>
public sealed class BillingRulesTests
{
    private static readonly Guid P = Guid.NewGuid();
    private static readonly DateOnly Today = new(2027, 3, 1);
    private static readonly PostingContext Ctx = new(P, Today, new DateTime(2027, 3, 1, 10, 0, 0, DateTimeKind.Utc), Guid.NewGuid(), ActorType.User);

    private static readonly TransactionCode Fb = new(P, "2000", "Food and beverage", TransactionCategory.FoodAndBeverage, EntrySide.Debit,
        ChargeCategory.FoodAndBeverage, "4100-FB");
    private static readonly TransactionCode Cash = new(P, "9000", "Cash", TransactionCategory.Payment, EntrySide.Credit, ChargeCategory.None, "1000-CASH",
        SystemCodeKeys.Payment(PaymentMethod.Cash), manualPosting: false);
    private static readonly TransactionCode Refund = new(P, "9100", "Refund cash", TransactionCategory.Refund, EntrySide.Debit, ChargeCategory.None,
        "1000-CASH", SystemCodeKeys.Refund(PaymentMethod.Cash), manualPosting: false);
    private static readonly TransactionCode Transfer = new(P, "6090", "Balance transfer", TransactionCategory.Adjustment, EntrySide.Either,
        ChargeCategory.None, "1200", SystemCodeKeys.BalanceTransfer, manualPosting: false);

    private static Folio NewFolio() => Folio.ForReservationRoom(P, "T-F000001", "MYR", Guid.NewGuid(), Guid.NewGuid(), PayeeType.Guest, Guid.NewGuid());

    private static FolioEntry Charge(Folio f, decimal amount, FolioWindow? w = null, PostingContext? ctx = null) =>
        FolioEntry.Create(new EntrySpec { Folio = f, Window = w ?? f.Window(1), Code = Fb, Kind = EntryKind.Charge, Amount = amount }, ctx ?? Ctx);

    private static FolioEntry Pay(Folio f, decimal amount) =>
        FolioEntry.Create(new EntrySpec { Folio = f, Window = f.Window(1), Code = Cash, Kind = EntryKind.Payment, Amount = amount,
            Payment = new PaymentDetails(PaymentMethod.Cash) }, Ctx);

    private static TaxDefinition Percent(string code, decimal rate, int order, bool compound = false, ChargeCategory applies = ChargeCategory.FoodAndBeverage,
        bool inclusive = false)
    {
        var t = new TaxDefinition(P, code, code, TaxType.Percentage, rate, null, new DateOnly(2020, 1, 1), null, applies, order);
        t.Update(code, code, TaxType.Percentage, rate, null, new DateOnly(2020, 1, 1), null, applies, order, compound, inclusive, null);
        return t;
    }

    // ---------- Entries ----------

    [Fact]
    public void Charges_post_in_the_code_column_rounded_and_payments_are_credits()
    {
        var f = NewFolio();
        var c = Charge(f, 10.005m);
        c.Debit.ShouldBe(10.01m);
        c.Credit.ShouldBe(0m);
        c.BusinessDate.ShouldBe(Today);
        c.PostedBy.ShouldBe(Ctx.ActorId);
        Pay(f, 50m).Credit.ShouldBe(50m);
        Should.Throw<DomainException>(() => Charge(f, -1m));
    }

    [Fact]
    public void Either_side_codes_need_a_side_and_closed_windows_refuse_postings()
    {
        var f = NewFolio();
        Should.Throw<InvalidOperationException>(() =>
            FolioEntry.Create(new EntrySpec { Folio = f, Window = f.Window(1), Code = Transfer, Kind = EntryKind.Transfer, Amount = 5m }, Ctx));
        FolioEntry.Create(new EntrySpec { Folio = f, Window = f.Window(1), Code = Transfer, Kind = EntryKind.Transfer, Amount = 5m, Side = EntrySide.Credit }, Ctx)
            .Credit.ShouldBe(5m);

        var w2 = f.AddWindow(PayeeType.Guest, Guid.NewGuid());
        w2.Close(0m, Ctx.NowUtc);
        Should.Throw<DomainException>(() => Charge(f, 5m, w2)).Code.ShouldBe("window_closed");
    }

    [Fact]
    public void A_window_closes_only_at_zero_and_a_folio_has_at_most_eight_windows()
    {
        var f = NewFolio();
        Should.Throw<DomainException>(() => f.Window(1).Close(0.01m, Ctx.NowUtc)).Code.ShouldBe("balance_not_zero");
        for (var i = 2; i <= Folio.MaxWindows; i++) f.AddWindow(PayeeType.Guest, Guid.NewGuid()).Number.ShouldBe(i);
        Should.Throw<DomainException>(() => f.AddWindow(PayeeType.Guest, Guid.NewGuid()));
    }

    // ---------- Voids, adjustments, transfers ----------

    [Fact]
    public void A_void_mirrors_the_entry_with_the_opposite_sign_and_keeps_the_balance_formula()
    {
        var f = NewFolio();
        var c = Charge(f, 120m);
        var v = FolioEntry.VoidOf(c, Ctx, "Wrong room", null);
        v.Debit.ShouldBe(-120m);
        v.Credit.ShouldBe(0m);
        v.Code.ShouldBe(c.Code);
        v.VoidOfEntryId.ShouldBe(c.Id);
        v.Kind.ShouldBe(EntryKind.Void);
        LedgerRules.Balance([c, v]).ShouldBe(0m);
        Should.Throw<DomainException>(() => FolioEntry.VoidOf(c, Ctx, " ", null));
        Should.Throw<DomainException>(() => FolioEntry.VoidOf(v, Ctx, "again", null));
    }

    [Fact]
    public void Voids_are_allowed_only_on_the_posting_business_date_and_once()
    {
        var c = Charge(NewFolio(), 50m);
        Should.NotThrow(() => LedgerRules.EnsureVoidable(c, Today, false, false, false));
        Should.Throw<DomainException>(() => LedgerRules.EnsureVoidable(c, Today.AddDays(1), false, false, false)).Code.ShouldBe("not_same_business_date");
        Should.Throw<DomainException>(() => LedgerRules.EnsureVoidable(c, Today, true, false, false)).Code.ShouldBe("already_voided");
        Should.Throw<DomainException>(() => LedgerRules.EnsureVoidable(c, Today, false, false, true)).Code.ShouldBe("invoiced_entry");
        Should.Throw<DomainException>(() => LedgerRules.EnsureVoidable(c, Today, false, true, false));
    }

    [Fact]
    public void Adjustments_carry_a_reason_and_cannot_take_a_charge_below_zero()
    {
        var f = NewFolio();
        var c = Charge(f, 100m);
        var a = FolioEntry.AdjustmentOf(c, f.Window(1), -40m, Ctx with { BusinessDate = Today.AddDays(2) }, "Half portion", null);
        a.Debit.ShouldBe(-40m);
        a.AdjustmentOfEntryId.ShouldBe(c.Id);
        a.Reason.ShouldBe("Half portion");
        LedgerRules.Balance([c, a]).ShouldBe(60m);
        Should.Throw<DomainException>(() => LedgerRules.EnsureAdjustable(c, -60.01m, [a], false, false, false));
        Should.NotThrow(() => LedgerRules.EnsureAdjustable(c, -60m, [a], false, false, false));
        Should.Throw<DomainException>(() => FolioEntry.AdjustmentOf(c, f.Window(1), 0m, Ctx, "zero", null));
    }

    [Fact]
    public void A_transfer_cancels_at_the_source_and_reposts_at_the_target()
    {
        var f = NewFolio();
        var w2 = f.AddWindow(PayeeType.Guest, Guid.NewGuid());
        var c = Charge(f, 75m);
        var id = Guid.NewGuid();
        var outE = FolioEntry.TransferOut(c, f.Window(1), Ctx, "Company pays", id, null);
        var inE = FolioEntry.TransferIn(c, f, w2, Ctx, "Company pays", id, null);
        outE.Debit.ShouldBe(-75m);
        inE.Debit.ShouldBe(75m);
        inE.WindowNumber.ShouldBe(2);
        outE.TransferId.ShouldBe(id);
        inE.TransferOfEntryId.ShouldBe(c.Id);
        LedgerRules.Balance([c, outE]).ShouldBe(0m);
        LedgerRules.Balance([c, outE, inE]).ShouldBe(75m);
    }

    [Fact]
    public void Refundable_is_the_payment_less_refunds_and_zero_after_a_void()
    {
        var f = NewFolio();
        var p = Pay(f, 300m);
        var r1 = FolioEntry.Create(new EntrySpec { Folio = f, Window = f.Window(1), Code = Refund, Kind = EntryKind.Refund, Amount = 120m,
            RefundOfEntryId = p.Id, Payment = new PaymentDetails(PaymentMethod.Cash) }, Ctx);
        LedgerRules.Refundable(p, [r1]).ShouldBe(180m);
        LedgerRules.Refundable(p, [r1, FolioEntry.VoidOf(r1, Ctx, "mistake", null)]).ShouldBe(300m);
        LedgerRules.Refundable(p, [FolioEntry.VoidOf(p, Ctx, "mistake", null)]).ShouldBe(0m);
        Should.Throw<DomainException>(() => LedgerRules.Refundable(Charge(f, 1m), []));
    }

    // ---------- Taxes ----------

    [Fact]
    public void Exclusive_taxes_are_added_in_order_with_compounding_and_half_away_from_zero()
    {
        var taxes = new[] { Percent("SC", 10m, 10), Percent("SST", 8m, 20, compound: true) };
        var r = ChargeTaxCalculator.Calculate(100.05m, ChargeCategory.FoodAndBeverage, false, taxes, Today, null);
        r.Net.ShouldBe(100.05m);
        r.Taxes.Select(t => (t.TaxCode, t.Amount)).ShouldBe([("SC", 10.01m), ("SST", 8.80m)]);
        r.Gross.ShouldBe(118.86m);
    }

    [Fact]
    public void Inclusive_prices_are_split_into_net_and_taxes_that_add_back_to_the_price()
    {
        var taxes = new[] { Percent("SC", 10m, 10, inclusive: true), Percent("SST", 8m, 20, compound: true, inclusive: true) };
        var r = ChargeTaxCalculator.Calculate(118.80m, ChargeCategory.FoodAndBeverage, true, taxes, Today, null);
        r.Gross.ShouldBe(118.80m);
        r.Net.ShouldBe(100m);
        r.Taxes.ShouldAllBe(t => t.IncludedInPrice);

        // Inclusive taxes are added on top when the code's price is net.
        ChargeTaxCalculator.Calculate(100m, ChargeCategory.FoodAndBeverage, false, taxes, Today, null).Gross.ShouldBe(118.80m);
    }

    [Fact]
    public void Taxes_follow_the_category_effective_dates_and_nationality_exemptions()
    {
        var sst = Percent("SST", 8m, 20, applies: ChargeCategory.Minibar);
        ChargeTaxCalculator.Calculate(10m, ChargeCategory.FoodAndBeverage, false, [sst], Today, null).Taxes.ShouldBeEmpty();
        ChargeTaxCalculator.Calculate(10m, ChargeCategory.None, false, [sst], Today, null).Taxes.ShouldBeEmpty();

        var old = Percent("OLD", 6m, 10);
        old.Update("OLD", "OLD", TaxType.Percentage, 6m, null, new DateOnly(2020, 1, 1), new DateOnly(2026, 12, 31), ChargeCategory.FoodAndBeverage, 10,
            false, false, null);
        ChargeTaxCalculator.Calculate(10m, ChargeCategory.FoodAndBeverage, false, [old], Today, null).Taxes.ShouldBeEmpty();

        var local = Percent("LOC", 5m, 10);
        local.SetExemption(TaxExemptionKind.NationalityIn, ["MY"]);
        ChargeTaxCalculator.Calculate(10m, ChargeCategory.FoodAndBeverage, false, [local], Today, "MY").Taxes.ShouldBeEmpty();
        ChargeTaxCalculator.Calculate(10m, ChargeCategory.FoodAndBeverage, false, [local], Today, "GB").Taxes.Single().Amount.ShouldBe(0.50m);
    }

    // ---------- Routing ----------

    [Fact]
    public void Routing_rules_match_by_category_or_code_and_never_route_payments()
    {
        var res = Guid.NewGuid();
        var room = Guid.NewGuid();
        var rule = new RoutingRule(P, res, room, null, "Incidentals to the guest", [TransactionCategory.FoodAndBeverage], [], null, null, Guid.NewGuid(), 2);
        rule.Matches(Fb, Today, res, room, null).ShouldBeTrue();
        rule.Matches(Fb, Today, res, Guid.NewGuid(), null).ShouldBeFalse();
        rule.Matches(Cash, Today, res, room, null).ShouldBeFalse();
        rule.Specificity.ShouldBe(3);

        var dated = new RoutingRule(P, res, null, null, "Stay week only", [], [Fb.Id], Today, Today.AddDays(6), Guid.NewGuid(), 1);
        dated.Matches(Fb, Today.AddDays(6), res, room, null).ShouldBeTrue();
        dated.Matches(Fb, Today.AddDays(7), res, room, null).ShouldBeFalse();
        dated.Specificity.ShouldBe(2);
    }

    // ---------- Invoice numbers ----------

    [Fact]
    public void Invoice_and_credit_note_numbers_have_the_property_type_year_and_six_digits()
    {
        Invoice.FormatNumber("kul", InvoiceType.Invoice, 2027, 42).ShouldBe("KUL-INV-2027-000042");
        Invoice.FormatNumber("KUL", InvoiceType.CreditNote, 2027, 1).ShouldBe("KUL-CN-2027-000001");
    }
}
