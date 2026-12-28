using FinanceApp.Core.Services;
using Xunit;

namespace FinanceApp.Core.Tests;

public class CurrencyCodeNormalizerTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("\t\n", null)]
    [InlineData("USD", "USD")]
    [InlineData(" usd ", "USD")]
    [InlineData("usd", "USD")]
    [InlineData("Eur", "EUR")]
    [InlineData(" chf ", "CHF")]
    [InlineData("GBP", "GBP")]
    [InlineData(" gbp ", "GBP")]
    [InlineData("GBp", "GBp")]
    [InlineData(" GBp ", "GBp")]
    [InlineData("GBX", "GBX")]
    [InlineData(" gbx ", "GBX")]
    [InlineData("XYZ", "XYZ")]
    [InlineData(" xyz ", "XYZ")]
    public void Normalize_ReturnsExpected(string? input, string? expected)
    {
        Assert.Equal(expected, CurrencyCodeNormalizer.Normalize(input));
    }

    [Theory]
    [InlineData("GBp")]
    [InlineData("GBX")]
    public void Normalize_DoesNotConvertPenceCodesToPounds(string penceCode)
    {
        var normalized = CurrencyCodeNormalizer.Normalize(penceCode);

        Assert.Equal(penceCode, normalized);
        Assert.NotEqual("GBP", normalized);
    }

    [Fact]
    public void Normalize_PreservesPenceCodeDistinctFromPounds()
    {
        var pence = CurrencyCodeNormalizer.Normalize("GBp");
        var pounds = CurrencyCodeNormalizer.Normalize("GBP");

        Assert.NotEqual(pence, pounds);
    }

    [Fact]
    public void Normalize_DoesNotSubstituteDefaultCurrency()
    {
        Assert.Null(CurrencyCodeNormalizer.Normalize(null));
        Assert.Null(CurrencyCodeNormalizer.Normalize(string.Empty));
        Assert.Null(CurrencyCodeNormalizer.Normalize("   "));
    }

    [Fact]
    public void Normalize_IsDeterministicAndIdempotent()
    {
        var inputs = new[] { null, "", " usd ", "GBp", "GBX", " xyz " };

        foreach (var input in inputs)
        {
            var first = CurrencyCodeNormalizer.Normalize(input);
            var second = CurrencyCodeNormalizer.Normalize(input);
            var repeated = CurrencyCodeNormalizer.Normalize(first);

            Assert.Equal(first, second);
            Assert.Equal(first, repeated);
        }
    }
}
