using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using Xunit;

namespace FinanceApp.Core.Tests;

public class TtmCalculatorTests
{
    private static readonly DateTime AsOf = new(2026, 2, 15);

    [Fact]
    public void Calculate_FourConsecutiveQuarters_SumsValues()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, netIncome: 1m, ebitda: 2m, operatingIncome: 3m, freeCashFlow: 4m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, netIncome: 2m, ebitda: 3m, operatingIncome: 4m, freeCashFlow: 5m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, netIncome: 3m, ebitda: 4m, operatingIncome: 5m, freeCashFlow: 6m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, netIncome: 4m, ebitda: 5m, operatingIncome: 6m, freeCashFlow: 7m)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
        Assert.Equal(10m, TtmCalculator.Calculate(periods, period => period.NetIncome, AsOf));
        Assert.Equal(14m, TtmCalculator.Calculate(periods, period => period.Ebitda, AsOf));
        Assert.Equal(18m, TtmCalculator.Calculate(periods, period => period.OperatingIncome, AsOf));
        Assert.Equal(22m, TtmCalculator.Calculate(periods, period => period.FreeCashFlow, AsOf));
    }

    [Fact]
    public void Calculate_ThreeQuarters_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_TwoQuarters_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 9, 30), revenue: 20m),
            Quarter(new DateTime(2025, 12, 31), revenue: 30m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_MissingQuarterInSequence_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m),
            Quarter(new DateTime(2024, 12, 31), revenue: 5m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_DuplicateQuarter_DoesNotInflateTtm()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_ConflictingDuplicateQuarter_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 6, 30), revenue: 25m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_OutOfOrderQuarters_ReturnsCorrectTtm()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 3, 31), revenue: 10m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_DifferentQuarterLengths_AcceptsValidSequence()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 1, 31), revenue: 10m),
            Quarter(new DateTime(2025, 4, 25), revenue: 20m), // 84 days
            Quarter(new DateTime(2025, 7, 25), revenue: 30m), // 91 days
            Quarter(new DateTime(2025, 11, 1), revenue: 40m)  // 99 days
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_AnnualFallback_UsedWhenQuarterlyIsIncomplete()
    {
        var periods = new[]
        {
            Annual(new DateTime(2025, 12, 31), revenue: 100m, netIncome: 15m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
        Assert.Equal(15m, TtmCalculator.Calculate(periods, period => period.NetIncome, AsOf));
    }

    [Fact]
    public void Calculate_StaleAnnualFallback_ReturnsNull()
    {
        var periods = new[]
        {
            Annual(new DateTime(2023, 12, 31), revenue: 100m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_AnnualFallbackWithoutQuarterlyData_IsValidatedAgainstAsOfDate()
    {
        var recentAnnual = new[] { Annual(new DateTime(2025, 12, 31), revenue: 100m) };
        var staleAnnual = new[] { Annual(new DateTime(2023, 12, 31), revenue: 100m) };

        Assert.Equal(100m, TtmCalculator.Calculate(recentAnnual, period => period.Revenue, AsOf));
        Assert.Null(TtmCalculator.Calculate(staleAnnual, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_RevenueCompleteButNetIncomeMissingOneQuarter_CalculatesOnlyRevenue()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, netIncome: 1m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, netIncome: null),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, netIncome: 3m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, netIncome: 4m)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
        Assert.Null(TtmCalculator.Calculate(periods, period => period.NetIncome, AsOf));
    }

    [Fact]
    public void Calculate_EbitdaAndOperatingIncome_AreIndependent()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), ebitda: null, operatingIncome: 1m),
            Quarter(new DateTime(2025, 6, 30), ebitda: 2m, operatingIncome: 2m),
            Quarter(new DateTime(2025, 9, 30), ebitda: 3m, operatingIncome: 3m),
            Quarter(new DateTime(2025, 12, 31), ebitda: 4m, operatingIncome: 4m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Ebitda, AsOf));
        Assert.Equal(10m, TtmCalculator.Calculate(periods, period => period.OperatingIncome, AsOf));
    }

    [Fact]
    public void Calculate_IncompleteData_ReturnsNullNotEmptyZero()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 0m),
            Quarter(new DateTime(2025, 6, 30), revenue: 0m),
            Quarter(new DateTime(2025, 9, 30), revenue: 0m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_FourRealZeroQuarters_ReturnsZero()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 0m),
            Quarter(new DateTime(2025, 6, 30), revenue: 0m),
            Quarter(new DateTime(2025, 9, 30), revenue: 0m),
            Quarter(new DateTime(2025, 12, 31), revenue: 0m)
        };

        Assert.Equal(0m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_DoesNotCombineAnnualAndQuarterlyValues()
    {
        var periods = new[]
        {
            Annual(new DateTime(2025, 12, 31), revenue: 100m),
            Quarter(new DateTime(2025, 3, 31), revenue: 10m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void GetLatestConsecutiveQuarters_ReturnsLatestFourInDescendingOrderOrEmptyForGap()
    {
        var valid = new[]
        {
            Quarter(new DateTime(2025, 3, 31)),
            Quarter(new DateTime(2025, 6, 30)),
            Quarter(new DateTime(2025, 9, 30)),
            Quarter(new DateTime(2025, 12, 31)),
            Quarter(new DateTime(2024, 12, 31))
        };
        var withGap = new[]
        {
            Quarter(new DateTime(2025, 3, 31)),
            Quarter(new DateTime(2025, 6, 30)),
            Quarter(new DateTime(2025, 12, 31)),
            Quarter(new DateTime(2024, 12, 31))
        };

        var latest = TtmCalculator.GetLatestConsecutiveQuarters(valid);
        Assert.Equal(
            new[] { new DateTime(2025, 12, 31), new DateTime(2025, 9, 30), new DateTime(2025, 6, 30), new DateTime(2025, 3, 31) },
            latest.Select(period => period.PeriodEndDate!.Value));
        Assert.Empty(TtmCalculator.GetLatestConsecutiveQuarters(withGap));
    }

    private static FinancialPeriod Quarter(
        DateTime endDate,
        decimal? revenue = null,
        decimal? netIncome = null,
        decimal? ebitda = null,
        decimal? operatingIncome = null,
        decimal? freeCashFlow = null) =>
        new()
        {
            PeriodType = PeriodType.Quarterly,
            PeriodEndDate = endDate,
            Revenue = revenue,
            NetIncome = netIncome,
            Ebitda = ebitda,
            OperatingIncome = operatingIncome,
            FreeCashFlow = freeCashFlow
        };

    private static FinancialPeriod Annual(
        DateTime endDate,
        decimal? revenue = null,
        decimal? netIncome = null,
        decimal? ebitda = null,
        decimal? operatingIncome = null,
        decimal? freeCashFlow = null) =>
        new()
        {
            PeriodType = PeriodType.Annual,
            PeriodEndDate = endDate,
            Revenue = revenue,
            NetIncome = netIncome,
            Ebitda = ebitda,
            OperatingIncome = operatingIncome,
            FreeCashFlow = freeCashFlow
        };
}
