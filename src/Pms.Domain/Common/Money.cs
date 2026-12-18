namespace Pms.Domain.Common;

/// <summary>
/// Amount + ISO 4217 currency. Stored as numeric(18,2) + char(3). Rounds half away from zero to 2 dp.
/// Arithmetic between different currencies throws.
/// </summary>
public sealed record Money
{
    public decimal Amount { get; }
    public string CurrencyCode { get; }

    public Money(decimal amount, string currencyCode)
    {
        if (string.IsNullOrWhiteSpace(currencyCode) || currencyCode.Length != 3 || !currencyCode.All(char.IsAsciiLetter))
            throw new DomainException($"'{currencyCode}' is not a valid ISO 4217 currency code.");

        Amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        CurrencyCode = currencyCode.ToUpperInvariant();
    }

    public static Money Zero(string currencyCode) => new(0m, currencyCode);

    public Money Add(Money other) => new(Amount + Same(other).Amount, CurrencyCode);
    public Money Subtract(Money other) => new(Amount - Same(other).Amount, CurrencyCode);
    public Money Multiply(decimal factor) => new(Amount * factor, CurrencyCode);
    public Money Negate() => new(-Amount, CurrencyCode);

    public static Money operator +(Money a, Money b) => a.Add(b);
    public static Money operator -(Money a, Money b) => a.Subtract(b);
    public static Money operator *(Money a, decimal factor) => a.Multiply(factor);
    public static Money operator -(Money a) => a.Negate();

    private Money Same(Money other)
    {
        if (!string.Equals(CurrencyCode, other.CurrencyCode, StringComparison.Ordinal))
            throw new DomainException($"Cannot combine {CurrencyCode} with {other.CurrencyCode}.");
        return other;
    }

    public override string ToString() => $"{CurrencyCode} {Amount:0.00}";
}
