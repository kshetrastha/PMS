using Pms.Domain.Common;
using Shouldly;

namespace Pms.UnitTests;

public class MoneyTests
{
    [Theory]
    [InlineData("10.005", "10.01")]   // half away from zero
    [InlineData("10.004", "10.00")]
    [InlineData("-2.345", "-2.35")]
    public void Rounds_half_away_from_zero_to_two_decimals(string input, string expected) =>
        new Money(decimal.Parse(input), "MYR").Amount.ShouldBe(decimal.Parse(expected));

    [Fact]
    public void Normalises_currency_code() => new Money(1m, "myr").CurrencyCode.ShouldBe("MYR");

    [Theory]
    [InlineData("")]
    [InlineData("MY")]
    [InlineData("MYRR")]
    [InlineData("M1R")]
    public void Rejects_invalid_currency(string code) => Should.Throw<DomainException>(() => new Money(1m, code));

    [Fact]
    public void Adds_same_currency()
    {
        (new Money(10.10m, "MYR") + new Money(0.95m, "MYR")).ShouldBe(new Money(11.05m, "MYR"));
        (new Money(10m, "MYR") * 0.06m).Amount.ShouldBe(0.60m);
        (-new Money(5m, "MYR")).Amount.ShouldBe(-5m);
    }

    [Fact]
    public void Refuses_to_mix_currencies() =>
        Should.Throw<DomainException>(() => new Money(1m, "MYR") + new Money(1m, "USD"));
}
