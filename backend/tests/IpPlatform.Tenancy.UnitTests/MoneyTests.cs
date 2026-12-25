using IpPlatform.BuildingBlocks.Domain;
using Xunit;

namespace IpPlatform.Tenancy.UnitTests;

public sealed class MoneyTests
{
    [Fact]
    public void FromMinorUnits_NormalizesCurrencyToUppercase()
    {
        var money = Money.FromMinorUnits(50_000, "usd");
        Assert.Equal(50_000, money.AmountMinorUnits);
        Assert.Equal("USD", money.Currency);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("US")]
    [InlineData("US1")]
    [InlineData("USDD")]
    public void FromMinorUnits_RejectsInvalidCurrency(string currency)
    {
        var ex = Assert.Throws<DomainException>(() => Money.FromMinorUnits(100, currency));
        Assert.Equal("INVALID_CURRENCY", ex.Code);
    }

    [Fact]
    public void FromMinorUnits_RejectsNegativeAmount()
    {
        var ex = Assert.Throws<DomainException>(() => Money.FromMinorUnits(-1, "USD"));
        Assert.Equal("INVALID_MONEY_AMOUNT", ex.Code);
    }

    [Fact]
    public void AdditionAndSubtraction_WorkForMatchingCurrencies()
    {
        var a = Money.Usd(50_000);
        var b = Money.Usd(15_000);

        Assert.Equal(Money.Usd(65_000), a + b);
        Assert.Equal(Money.Usd(35_000), a - b);
    }

    [Fact]
    public void Addition_ThrowsOnCurrencyMismatch()
    {
        var usd = Money.Usd(50_000);
        var eur = Money.FromMinorUnits(50_000, "EUR");

        var ex = Assert.Throws<DomainException>(() => _ = usd + eur);
        Assert.Equal("CURRENCY_MISMATCH", ex.Code);
    }

    [Fact]
    public void Subtraction_ThrowsWhenResultWouldBeNegative()
    {
        var ex = Assert.Throws<DomainException>(() => _ = Money.Usd(100) - Money.Usd(200));
        Assert.Equal("NEGATIVE_MONEY_RESULT", ex.Code);
    }
}
