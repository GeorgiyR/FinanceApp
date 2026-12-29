using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using Xunit;

namespace FinanceApp.Core.Tests;

public class TtmCurrencyGuardTests
{
    private static readonly DateTime AsOf = new(2026, 2, 15);

    [Fact]
    public void Calculate_FourConsecutiveQuartersSameCurrency_ReturnsValueAndSelectedPeriods()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), "EUR", 10m),
            Quarter(new DateTime(2025, 6, 30), "EUR", 20m),
            Quarter(new DateTime(2025, 9, 30), "EUR", 30m),
            Quarter(new DateTime(2025, 12, 31), "EUR", 40m)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, "EUR", AsOf);

        Assert.False(result.IsRejected);
        Assert.Equal(TtmCurrencyRejectionReason.None, result.RejectionReason);
        Assert.Equal(100m, result.Value);
        Assert.Equal(TtmSelectionKind.Quarterly, result.Kind);
        Assert.Equal(4, result.SelectedPeriods.Count);
        Assert.Empty(result.RejectedPeriods);
    }

    [Fact]
    public void Calculate_SelectedPeriodWithNullCurrency_RejectsAsUnknown()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), "EUR", 10m),
            Quarter(new DateTime(2025, 6, 30), "EUR", 20m),
            Quarter(new DateTime(2025, 9, 30), "EUR", 30m),
            Quarter(new DateTime(2025, 12, 31), null, 40m)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, "EUR", AsOf);

        Assert.True(result.IsRejected);
        Assert.Equal(TtmCurrencyRejectionReason.PeriodCurrencyUnknown, result.RejectionReason);
        Assert.Null(result.Value);
        var rejected = Assert.Single(result.RejectedPeriods);
        Assert.Equal(new DateTime(2025, 12, 31), rejected.PeriodEndDate);
        Assert.Equal(4, result.SelectedPeriods.Count);
    }

    [Fact]
    public void Calculate_SelectedPeriodWithDifferentCurrency_RejectsAsMismatch()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), "EUR", 10m),
            Quarter(new DateTime(2025, 6, 30), "USD", 20m),
            Quarter(new DateTime(2025, 9, 30), "EUR", 30m),
            Quarter(new DateTime(2025, 12, 31), "EUR", 40m)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, "EUR", AsOf);

        Assert.True(result.IsRejected);
        Assert.Equal(TtmCurrencyRejectionReason.PeriodCurrencyMismatch, result.RejectionReason);
        Assert.Null(result.Value);
        var rejected = Assert.Single(result.RejectedPeriods);
        Assert.Equal("USD", rejected.ReportedCurrency);
    }

    [Fact]
    public void Calculate_MixedUnknownAndMismatchedSelectedPeriods_ReportsMismatchAndAllRejected()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), "EUR", 10m),
            Quarter(new DateTime(2025, 6, 30), null, 20m),
            Quarter(new DateTime(2025, 9, 30), "USD", 30m),
            Quarter(new DateTime(2025, 12, 31), "EUR", 40m)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, "EUR", AsOf);

        Assert.Equal(TtmCurrencyRejectionReason.PeriodCurrencyMismatch, result.RejectionReason);
        Assert.Null(result.Value);
        Assert.Equal(2, result.RejectedPeriods.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Calculate_RequiredCurrencyUnknown_RejectsValidSelection(string? requiredCurrency)
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), "USD", 10m),
            Quarter(new DateTime(2025, 6, 30), "USD", 20m),
            Quarter(new DateTime(2025, 9, 30), "USD", 30m),
            Quarter(new DateTime(2025, 12, 31), "USD", 40m)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, requiredCurrency, AsOf);

        Assert.True(result.IsRejected);
        Assert.Equal(TtmCurrencyRejectionReason.RequiredCurrencyUnknown, result.RejectionReason);
        Assert.Null(result.Value);
        Assert.Equal(4, result.RejectedPeriods.Count);
    }

    [Fact]
    public void Calculate_ValueNull_IsNotRejectedOnCurrency()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 6, 30), "EUR", 20m),
            Quarter(new DateTime(2025, 9, 30), "EUR", 30m),
            Quarter(new DateTime(2025, 12, 31), "EUR", 40m)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, "EUR", AsOf);

        Assert.False(result.IsRejected);
        Assert.Equal(TtmCurrencyRejectionReason.None, result.RejectionReason);
        Assert.Null(result.Value);
        Assert.Equal(TtmSelectionKind.None, result.Kind);
        Assert.Empty(result.RejectedPeriods);
    }

    [Fact]
    public void Calculate_UnselectedOlderPeriodWithDifferentCurrency_DoesNotBlockCalculation()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), "EUR", 999m),
            Quarter(new DateTime(2025, 6, 30), "USD", 10m),
            Quarter(new DateTime(2025, 9, 30), "USD", 20m),
            Quarter(new DateTime(2025, 12, 31), "USD", 30m),
            Quarter(new DateTime(2026, 3, 31), "USD", 40m)
        };

        var result = TtmCurrencyGuard.Calculate(
            periods,
            p => p.Revenue,
            "USD",
            new DateTime(2026, 6, 15));

        Assert.False(result.IsRejected);
        Assert.Equal(100m, result.Value);
        Assert.Equal(4, result.SelectedPeriods.Count);
    }

    [Fact]
    public void Calculate_AnnualFallback_ChecksOnlySelectedAnnualPeriod()
    {
        var periods = new[]
        {
            Annual(new DateTime(2024, 12, 31), "EUR", 555m),
            Annual(new DateTime(2025, 12, 31), "USD", 100m)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, "USD", AsOf);

        Assert.False(result.IsRejected);
        Assert.Equal(100m, result.Value);
        Assert.Equal(TtmSelectionKind.Annual, result.Kind);
        var selected = Assert.Single(result.SelectedPeriods);
        Assert.Equal(new DateTime(2025, 12, 31), selected.PeriodEndDate);
    }

    [Fact]
    public void Calculate_AnnualFallbackSelectedAnnualWithOtherCurrency_IsRejected()
    {
        var periods = new[]
        {
            Annual(new DateTime(2025, 12, 31), "EUR", 100m)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, "USD", AsOf);

        Assert.True(result.IsRejected);
        Assert.Equal(TtmCurrencyRejectionReason.PeriodCurrencyMismatch, result.RejectionReason);
        Assert.Null(result.Value);
        Assert.Equal(TtmSelectionKind.Annual, result.Kind);
        Assert.Single(result.RejectedPeriods);
    }

    [Theory]
    [InlineData("GBp", "GBP", TtmCurrencyRejectionReason.PeriodCurrencyMismatch)]
    [InlineData("GBX", "GBP", TtmCurrencyRejectionReason.PeriodCurrencyMismatch)]
    [InlineData("GBp", "GBX", TtmCurrencyRejectionReason.PeriodCurrencyMismatch)]
    [InlineData("GBP", "GBp", TtmCurrencyRejectionReason.PeriodCurrencyMismatch)]
    [InlineData("GBp", "GBp", TtmCurrencyRejectionReason.None)]
    [InlineData("GBX", "GBX", TtmCurrencyRejectionReason.None)]
    [InlineData("GBP", "GBP", TtmCurrencyRejectionReason.None)]
    [InlineData(" gbp ", "GBP", TtmCurrencyRejectionReason.None)]
    [InlineData("GBp", " gbp ", TtmCurrencyRejectionReason.PeriodCurrencyMismatch)]
    public void Calculate_PenceAndPoundCurrencies_RemainDistinct(
        string periodCurrency,
        string requiredCurrency,
        TtmCurrencyRejectionReason expectedReason)
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), periodCurrency, 10m),
            Quarter(new DateTime(2025, 6, 30), periodCurrency, 20m),
            Quarter(new DateTime(2025, 9, 30), periodCurrency, 30m),
            Quarter(new DateTime(2025, 12, 31), periodCurrency, 40m)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, requiredCurrency, AsOf);

        Assert.Equal(expectedReason, result.RejectionReason);
        if (expectedReason == TtmCurrencyRejectionReason.None)
        {
            Assert.Equal(100m, result.Value);
        }
        else
        {
            Assert.Null(result.Value);
        }
    }

    [Fact]
    public void Calculate_DuplicateQuarterWithConfirmedIdentity_IncludesAllDuplicatesInCurrencyCheck()
    {
        var duplicateDifferentCurrency = new[]
        {
            Quarter(new DateTime(2025, 3, 31), "EUR", 10m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 6, 30), "EUR", 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 6, 30), "USD", 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 9, 30), "EUR", 30m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 12, 31), "EUR", 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        var result = TtmCurrencyGuard.Calculate(duplicateDifferentCurrency, p => p.Revenue, "EUR", AsOf);

        Assert.True(result.IsRejected);
        Assert.Equal(TtmCurrencyRejectionReason.PeriodCurrencyMismatch, result.RejectionReason);
        Assert.Null(result.Value);
        Assert.Equal(5, result.SelectedPeriods.Count);
        var rejected = Assert.Single(result.RejectedPeriods);
        Assert.Equal("USD", rejected.ReportedCurrency);
    }

    [Fact]
    public void Calculate_DuplicateQuarterSameCurrency_DoesNotInflateValue()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), "EUR", 10m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 6, 30), "EUR", 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 6, 30), "EUR", 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 9, 30), "EUR", 30m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 12, 31), "EUR", 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, "EUR", AsOf);

        Assert.False(result.IsRejected);
        Assert.Equal(100m, result.Value);
        Assert.Equal(5, result.SelectedPeriods.Count);
    }

    [Fact]
    public void Calculate_ThreeAndTwoQuarters_AreNeverSummed()
    {
        var threeQuarters = new[]
        {
            Quarter(new DateTime(2025, 6, 30), "USD", 10m),
            Quarter(new DateTime(2025, 12, 31), "USD", 20m),
            Quarter(new DateTime(2026, 3, 31), "USD", 30m)
        };
        var twoQuarters = new[]
        {
            Quarter(new DateTime(2025, 12, 31), "USD", 20m),
            Quarter(new DateTime(2026, 3, 31), "USD", 30m)
        };
        var asOf = new DateTime(2026, 6, 15);

        var threeResult = TtmCurrencyGuard.Calculate(threeQuarters, p => p.Revenue, "USD", asOf);
        var twoResult = TtmCurrencyGuard.Calculate(twoQuarters, p => p.Revenue, "USD", asOf);

        Assert.Null(threeResult.Value);
        Assert.Equal(TtmSelectionKind.None, threeResult.Kind);
        Assert.False(threeResult.IsRejected);
        Assert.Null(twoResult.Value);
        Assert.Equal(TtmSelectionKind.None, twoResult.Kind);
        Assert.False(twoResult.IsRejected);
    }

    [Fact]
    public void Calculate_CaseInsensitiveOrdinaryCodeMatchesAfterNormalization()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), " eur ", 10m),
            Quarter(new DateTime(2025, 6, 30), "EUR", 20m),
            Quarter(new DateTime(2025, 9, 30), "Eur", 30m),
            Quarter(new DateTime(2025, 12, 31), "EUR", 40m)
        };

        var result = TtmCurrencyGuard.Calculate(periods, p => p.Revenue, "eur", AsOf);

        Assert.False(result.IsRejected);
        Assert.Equal(100m, result.Value);
    }

    private static FinancialPeriod Quarter(
        DateTime endDate,
        string? currency,
        decimal? revenue = null,
        int? fiscalYear = null,
        int? fiscalQuarter = null) =>
        new()
        {
            PeriodType = PeriodType.Quarterly,
            PeriodEndDate = endDate,
            ReportedCurrency = currency,
            Revenue = revenue,
            FiscalYear = fiscalYear,
            FiscalQuarter = fiscalQuarter
        };

    private static FinancialPeriod Annual(
        DateTime endDate,
        string? currency,
        decimal? revenue = null) =>
        new()
        {
            PeriodType = PeriodType.Annual,
            PeriodEndDate = endDate,
            ReportedCurrency = currency,
            Revenue = revenue
        };
}
