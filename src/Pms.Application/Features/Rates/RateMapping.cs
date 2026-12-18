using FluentValidation;
using Pms.Application.Common.Interfaces;
using Pms.Domain.Rates;
using Pms.Domain.Rates.Pricing;
using Microsoft.EntityFrameworkCore;
using W = Pms.Contracts.Rates;
using D = Pms.Domain.Rates;
using DT = Pms.Domain.Taxes;

namespace Pms.Application.Features.Rates;

/// <summary>Wire ⇄ domain mapping for the Rates module. Wire enums mirror the domain values; flags travel as lists.</summary>
internal static class RateMapping
{
    public const string CodePattern = "^[A-Za-z0-9_-]{1,32}$";
    public const string CodeMessage = "Code must be 1–32 letters, digits, _ or -.";

    public static TTo Map<TTo>(this Enum value) where TTo : struct, Enum => (TTo)Enum.ToObject(typeof(TTo), Convert.ToInt32(value));

    public static DT.ChargeCategory ToFlags(this IEnumerable<W.ChargeCategory> list) =>
        list.Aggregate(DT.ChargeCategory.None, (acc, c) => acc | (DT.ChargeCategory)(int)c);

    public static IReadOnlyList<W.ChargeCategory> ToList(this DT.ChargeCategory flags) =>
        Enum.GetValues<W.ChargeCategory>().Where(c => flags.HasFlag((DT.ChargeCategory)(int)c)).ToList();

    public static SalesChannels ToFlags(this IEnumerable<W.SalesChannel> list) =>
        list.Aggregate(SalesChannels.None, (acc, c) => acc | (SalesChannels)(int)c);

    public static IReadOnlyList<W.SalesChannel> ToList(this SalesChannels flags) =>
        Enum.GetValues<W.SalesChannel>().Where(c => flags.HasFlag((SalesChannels)(int)c)).ToList();

    public static DaysOfWeek ToFlags(this IEnumerable<DayOfWeek> days) =>
        days.Aggregate(DaysOfWeek.None, (acc, d) => acc | DynamicPricingRule.ToFlag(d));

    public static IReadOnlyList<DayOfWeek> ToList(this DaysOfWeek flags) =>
        Enum.GetValues<DayOfWeek>().Where(d => flags.HasFlag(DynamicPricingRule.ToFlag(d))).ToList();

    public static bool OnDay(this IReadOnlyCollection<DayOfWeek> days, DateOnly date) => days.Count == 0 || days.Contains(date.DayOfWeek);

    /// <summary>The selected property's currency (rate plans and fixed taxes use it).</summary>
    public static async Task<string> PropertyCurrencyAsync(this IPmsDbContext db, Guid propertyId, CancellationToken ct) =>
        await db.Properties.Where(p => p.Id == propertyId).Select(p => p.CurrencyCode).SingleAsync(ct);

    public static IRuleBuilderOptions<T, string> ValidCode<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().Matches(CodePattern).WithMessage(CodeMessage);

    public static W.QuoteTaxDto ToDto(this TaxLine t) => new(t.Code, t.Name, t.Amount, t.IncludedInPrice, t.Conditional, t.RevenueAccountCode);

    public static W.QuoteComponentDto ToDto(this ComponentLine c) => new(c.Name, (W.ChargeCategory)(int)c.Category, c.Amount, c.RevenueAccountCode);

    public static W.QuoteIssueDto ToDto(this QuoteIssue i) => new(i.Code, i.Message, i.Date);

    public static PackageComponentSpec ToSpec(this W.PackageComponentDto c) =>
        new(c.Name, (DT.ChargeCategory)(int)c.Category, c.ValueType.Map<ComponentValueType>(), c.Value, c.Frequency.Map<PostingFrequency>(), c.RevenueAccountCode);

    public static W.PackageComponentDto ToDto(this PackageComponent c) =>
        new(c.Name, (W.ChargeCategory)(int)c.Category, c.ValueType.Map<W.ComponentValueType>(), c.Value, c.Frequency.Map<W.PostingFrequency>(), c.RevenueAccountCode);

    public static string DepositSummary(D.DepositType type, decimal value, int nights, D.DepositDue due, int days, string currency)
    {
        var what = type switch
        {
            D.DepositType.FixedAmount => $"{currency} {value:0.00}",
            D.DepositType.PercentOfStay => $"{value:0.##}% of the stay",
            D.DepositType.FirstNights => nights == 1 ? "the first night" : $"the first {nights} nights",
            _ => "no deposit",
        };
        if (type == D.DepositType.None) return "No deposit required";
        return due == D.DepositDue.AtBooking ? $"{what}, due at booking" : $"{what}, due {days} day(s) before arrival";
    }

    public static string CancellationSummary(int hours, D.PenaltyType penalty, decimal value, D.PenaltyType noShow, decimal noShowValue, string currency)
    {
        static string P(D.PenaltyType t, decimal v, string cur) => t switch
        {
            D.PenaltyType.FirstNight => "first night",
            D.PenaltyType.PercentOfStay => $"{v:0.##}% of the stay",
            D.PenaltyType.FixedAmount => $"{cur} {v:0.00}",
            _ => "no charge",
        };
        var window = hours == 0 ? "Free cancellation until check-in time" : $"Free cancellation until {hours} h before check-in";
        return $"{window}; later: {P(penalty, value, currency)}; no-show: {P(noShow, noShowValue, currency)}";
    }
}
