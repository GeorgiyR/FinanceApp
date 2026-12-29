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
    public void Calculate_DuplicateQuarterWithoutConfirmedIdentity_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_DuplicateQuarterWithConfirmedFiscalIdentity_DoesNotInflateTtm()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_ConflictingDuplicateQuarterWithoutIdentity_ReturnsNull()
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
    public void Calculate_ConflictingDuplicateQuarterWithConfirmedIdentity_OnlyAffectsConflictingIndicator()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, netIncome: 1m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, netIncome: 2m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 6, 30), revenue: 25m, netIncome: 2m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, netIncome: 3m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, netIncome: 4m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
        Assert.Equal(10m, TtmCalculator.Calculate(periods, period => period.NetIncome, AsOf));
    }

    [Fact]
    public void Calculate_DuplicateQuarterWithConflictingFiscalIdentities_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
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

    [Fact]
    public void Calculate_FiscalIdentityAcrossFiscalYearBoundary_AcceptsConsecutiveQuarters()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 7, 31), revenue: 40m, fiscalYear: 2026, fiscalQuarter: 2),
            Quarter(new DateTime(2024, 10, 31), revenue: 10m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 4, 30), revenue: 30m, fiscalYear: 2026, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 1, 31), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, new DateTime(2025, 9, 15)));
    }

    [Fact]
    public void Calculate_FiscalIdentityWithNonStandardCalendarIntervals_CalculatesTtm()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 1, 15), revenue: 10m, fiscalYear: 2025, fiscalQuarter: 1),
            // 110 days after Q1: 20 days off a calendar +3 month heuristic, but fiscal identity is consecutive.
            Quarter(new DateTime(2025, 5, 5), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 8, 10), revenue: 30m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 11, 15), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_WithoutConfirmedFiscalIdentity_UsesConservativeDateCheck()
    {
        var nonStandardDates = new[]
        {
            Quarter(new DateTime(2025, 1, 15), revenue: 10m),
            Quarter(new DateTime(2025, 5, 5), revenue: 20m),
            Quarter(new DateTime(2025, 8, 10), revenue: 30m),
            Quarter(new DateTime(2025, 11, 15), revenue: 40m)
        };

        Assert.Null(TtmCalculator.Calculate(nonStandardDates, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_FiscalIdentityWithDatesContradictingSequence_ReturnsNull()
    {
        var periods = new[]
        {
            // Dates are sorted descending, but the fiscal order is reversed.
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        // Ordinals descending Q1, Q2, Q3, Q4 are not contiguous in the required descending direction.
        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_FiscalIdentityWithGap_ReturnsNullEvenWhenDatesLookQuarterly()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, fiscalYear: 2024, fiscalQuarter: 4),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_DuplicateFiscalQuarterIdentityOnDistinctDates_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_FiftyThreeWeekFiscalYear_CalculatesTtm()
    {
        // Fiscal year 2025 is a 53-week year: 371 days spanning February 2025 - February 2026.
        // Q4 contains the extra 14th week (98 days from 2025-11-01 to 2026-02-07).
        var periods = new[]
        {
            Quarter(new DateTime(2025, 5, 3), revenue: 10m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 8, 2), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 11, 1), revenue: 30m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2026, 2, 7), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };
        var asOf = new DateTime(2026, 2, 20);

        Assert.Equal(98, (new DateTime(2026, 2, 7) - new DateTime(2025, 11, 1)).Days);
        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, asOf));
        Assert.Equal(4, TtmCalculator.GetLatestConsecutiveQuarters(periods).Count);
    }

    [Fact]
    public void Calculate_FiftyThreeWeekFiscalYearWithMissingQuarter_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 1, 25), revenue: 5m, fiscalYear: 2024, fiscalQuarter: 4),
            Quarter(new DateTime(2025, 5, 3), revenue: 10m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 8, 2), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            // Q3 (ending 2025-11-01) is missing; Q4 of the 53-week year follows Q2.
            Quarter(new DateTime(2026, 2, 7), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, new DateTime(2026, 2, 20)));
    }

    [Fact]
    public void Calculate_FiftyThreeWeekFiscalYearWithDuplicateQuarter_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 5, 3), revenue: 10m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 8, 2), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 11, 1), revenue: 30m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 11, 8), revenue: 35m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2026, 2, 7), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, new DateTime(2026, 2, 20)));
    }

    [Fact]
    public void Calculate_MixedFiscalIdentityPresence_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_DateFallback_RejectsWideDayGapsNotAlignedToQuarterMonths()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2024, 1, 1), revenue: 10m),
            Quarter(new DateTime(2024, 4, 20), revenue: 20m), // 110 days, 19 days after +3 months
            Quarter(new DateTime(2024, 8, 8), revenue: 30m),  // 110 days
            Quarter(new DateTime(2024, 11, 26), revenue: 40m) // 110 days
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, new DateTime(2025, 2, 15)));
    }

    [Fact]
    public void Calculate_FutureQuarterDate_ReturnsNull()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 6, 30), revenue: 10m),
            Quarter(new DateTime(2025, 9, 30), revenue: 20m),
            Quarter(new DateTime(2025, 12, 31), revenue: 30m),
            Quarter(new DateTime(2026, 3, 31), revenue: 40m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, new DateTime(2026, 2, 15)));
    }

    [Fact]
    public void Calculate_AnnualFallbackOlderThanTwelveMonthsWithinFifteenMonths_ReturnsNull()
    {
        var periods = new[]
        {
            Annual(new DateTime(2024, 12, 31), revenue: 100m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m)
        };

        // 13.5 months old as of 2026-02-15: accepted by the old 15-month cap, rejected now.
        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_FutureAnnualPeriod_ReturnsNull()
    {
        var periods = new[]
        {
            Annual(new DateTime(2026, 12, 31), revenue: 100m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_AnnualFallbackOlderThanLatestQuarter_ReturnsNull()
    {
        var periods = new[]
        {
            Annual(new DateTime(2025, 6, 30), revenue: 100m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_AnnualFallbackDuplicateIdentity_RequiresConfirmedFiscalYear()
    {
        var confirmedPeriods = new[]
        {
            Annual(new DateTime(2025, 12, 31), revenue: 100m, fiscalYear: 2025),
            Annual(new DateTime(2025, 12, 31), revenue: 100m, fiscalYear: 2025)
        };
        var unconfirmedPeriods = new[]
        {
            Annual(new DateTime(2025, 12, 31), revenue: 100m),
            Annual(new DateTime(2025, 12, 31), revenue: 100m)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(confirmedPeriods, period => period.Revenue, AsOf));
        Assert.Null(TtmCalculator.Calculate(unconfirmedPeriods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_IncompleteQuarterlyWithStaleAnnual_ReturnsNullForMissingIndicatorOnly()
    {
        var periods = new[]
        {
            Annual(new DateTime(2024, 12, 31), revenue: 100m, netIncome: 20m),
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, netIncome: 1m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, netIncome: 3m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, netIncome: 4m)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
        Assert.Null(TtmCalculator.Calculate(periods, period => period.NetIncome, AsOf));
    }

    [Fact]
    public void Calculate_AnnualFallbackFiscalYearConsistency_AcceptsFiscalYearEndingNextCalendarYear()
    {
        // FY2025 starts in 2025 and ends in January 2026 (crosses the calendar year boundary).
        var periods = new[]
        {
            Annual(new DateTime(2026, 1, 31), revenue: 100m, netIncome: 15m, fiscalYear: 2025)
        };
        var asOf = new DateTime(2026, 2, 15);

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, asOf));
        Assert.Equal(15m, TtmCalculator.Calculate(periods, period => period.NetIncome, asOf));
    }

    [Fact]
    public void Calculate_AnnualFallbackFiscalYearInconsistentWithPeriodEnd_ReturnsNull()
    {
        var staleLabel = new[]
        {
            Annual(new DateTime(2025, 12, 31), revenue: 100m, fiscalYear: 2023)
        };
        var futureLabel = new[]
        {
            Annual(new DateTime(2025, 12, 31), revenue: 100m, fiscalYear: 2027)
        };
        var incompleteIdentity = new[]
        {
            Annual(new DateTime(2025, 12, 31), revenue: 100m, fiscalQuarter: 4)
        };

        Assert.Null(TtmCalculator.Calculate(staleLabel, period => period.Revenue, AsOf));
        Assert.Null(TtmCalculator.Calculate(futureLabel, period => period.Revenue, AsOf));
        Assert.Null(TtmCalculator.Calculate(incompleteIdentity, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_AnnualFallbackWithNewerFiscalYearQuarter_ReturnsNullEvenWithinDateTolerance()
    {
        var periods = new[]
        {
            Annual(new DateTime(2026, 1, 31), revenue: 100m, fiscalYear: 2025),
            // Only 7 days after annual end, but already Q1 of the next fiscal year.
            Quarter(new DateTime(2026, 2, 7), revenue: 10m, fiscalYear: 2026, fiscalQuarter: 1)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, new DateTime(2026, 2, 15)));
    }

    [Fact]
    public void Calculate_AnnualFallbackWithUnconfirmedAnnualIdentityAgainstIdentifiedQuarter_ReturnsNull()
    {
        var periods = new[]
        {
            Annual(new DateTime(2025, 12, 31), revenue: 100m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_AnnualFallbackDuplicateWithConflictingFiscalYears_ReturnsNull()
    {
        var periods = new[]
        {
            Annual(new DateTime(2025, 12, 31), revenue: 100m, fiscalYear: 2025),
            Annual(new DateTime(2025, 12, 31), revenue: 100m, fiscalYear: 2024)
        };

        Assert.Null(TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void Calculate_AnnualFallbackSelectsLatestAnnualAndIgnoresFuturePeriod()
    {
        var periods = new[]
        {
            Annual(new DateTime(2026, 12, 31), revenue: 200m, fiscalYear: 2026),
            Annual(new DateTime(2025, 12, 31), revenue: 100m, fiscalYear: 2025),
            Annual(new DateTime(2024, 12, 31), revenue: 90m, fiscalYear: 2024)
        };

        Assert.Equal(100m, TtmCalculator.Calculate(periods, period => period.Revenue, AsOf));
    }

    [Fact]
    public void CalculateQuarterlyWithSelection_FourConsecutiveQuarters_ReturnsSelectedPeriodsAndKind()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m),
            Quarter(new DateTime(2024, 12, 31), revenue: 999m)
        };

        var result = TtmCalculator.CalculateQuarterlyWithSelection(periods, p => p.Revenue, AsOf);

        Assert.Equal(100m, result.Value);
        Assert.Equal(TtmSelectionKind.Quarterly, result.Kind);
        Assert.Equal(4, result.SelectedPeriods.Count);
        Assert.DoesNotContain(result.SelectedPeriods, p => p.PeriodEndDate == new DateTime(2024, 12, 31));
        Assert.All(periods.Take(4), expected => Assert.Contains(expected, result.SelectedPeriods));
    }

    [Fact]
    public void CalculateQuarterlyWithSelection_InsufficientHistory_ReturnsEmptySelection()
    {
        var threeQuarters = new[]
        {
            Quarter(new DateTime(2025, 6, 30), revenue: 10m),
            Quarter(new DateTime(2025, 9, 30), revenue: 20m),
            Quarter(new DateTime(2025, 12, 31), revenue: 30m)
        };

        var result = TtmCalculator.CalculateQuarterlyWithSelection(threeQuarters, p => p.Revenue, AsOf);

        Assert.Null(result.Value);
        Assert.Equal(TtmSelectionKind.None, result.Kind);
        Assert.Empty(result.SelectedPeriods);
    }

    [Fact]
    public void CalculateQuarterlyWithSelection_MissingIndicatorExposesSelectedPeriods()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, netIncome: 1m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, netIncome: null),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, netIncome: 3m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, netIncome: 4m)
        };

        var revenue = TtmCalculator.CalculateQuarterlyWithSelection(periods, p => p.Revenue, AsOf);
        var netIncome = TtmCalculator.CalculateQuarterlyWithSelection(periods, p => p.NetIncome, AsOf);

        Assert.Equal(100m, revenue.Value);
        Assert.Equal(TtmSelectionKind.Quarterly, revenue.Kind);
        Assert.Equal(4, revenue.SelectedPeriods.Count);
        Assert.Null(netIncome.Value);
        Assert.Equal(TtmSelectionKind.Quarterly, netIncome.Kind);
        Assert.Equal(4, netIncome.SelectedPeriods.Count);
    }

    [Fact]
    public void CalculateQuarterlyWithSelection_ConfirmedDuplicateQuarter_IncludesAllDuplicateRecords()
    {
        var periods = new[]
        {
            Quarter(new DateTime(2025, 3, 31), revenue: 10m, fiscalYear: 2025, fiscalQuarter: 1),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m, fiscalYear: 2025, fiscalQuarter: 2),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m, fiscalYear: 2025, fiscalQuarter: 3),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m, fiscalYear: 2025, fiscalQuarter: 4)
        };

        var result = TtmCalculator.CalculateQuarterlyWithSelection(periods, p => p.Revenue, AsOf);

        Assert.Equal(100m, result.Value);
        Assert.Equal(TtmSelectionKind.Quarterly, result.Kind);
        Assert.Equal(5, result.SelectedPeriods.Count);
        Assert.Equal(2, result.SelectedPeriods.Count(p => p.PeriodEndDate == new DateTime(2025, 6, 30)));
    }

    [Fact]
    public void CalculateWithSelection_AnnualFallback_ReturnsAnnualPeriodAndKind()
    {
        var annual = Annual(new DateTime(2025, 12, 31), revenue: 100m, netIncome: 15m);
        var periods = new[]
        {
            annual,
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m)
        };

        var result = TtmCalculator.CalculateWithSelection(periods, p => p.Revenue, AsOf);

        Assert.Equal(100m, result.Value);
        Assert.Equal(TtmSelectionKind.Annual, result.Kind);
        var selected = Assert.Single(result.SelectedPeriods);
        Assert.Same(annual, selected);
    }

    [Fact]
    public void CalculateWithSelection_QuarterlyWinsOverAnnualFallback()
    {
        var periods = new[]
        {
            Annual(new DateTime(2025, 12, 31), revenue: 999m),
            Quarter(new DateTime(2025, 3, 31), revenue: 10m),
            Quarter(new DateTime(2025, 6, 30), revenue: 20m),
            Quarter(new DateTime(2025, 9, 30), revenue: 30m),
            Quarter(new DateTime(2025, 12, 31), revenue: 40m)
        };

        var result = TtmCalculator.CalculateWithSelection(periods, p => p.Revenue, AsOf);

        Assert.Equal(100m, result.Value);
        Assert.Equal(TtmSelectionKind.Quarterly, result.Kind);
        Assert.Equal(4, result.SelectedPeriods.Count);
    }

    [Fact]
    public void CalculateWithSelection_NoUsablePeriods_ReturnsEmpty()
    {
        var result = TtmCalculator.CalculateWithSelection(
            Array.Empty<FinancialPeriod>(),
            p => p.Revenue,
            AsOf);
        var nullPeriods = TtmCalculator.CalculateWithSelection(null, p => p.Revenue, AsOf);

        Assert.Null(result.Value);
        Assert.Equal(TtmSelectionKind.None, result.Kind);
        Assert.Empty(result.SelectedPeriods);
        Assert.Null(nullPeriods.Value);
        Assert.Equal(TtmSelectionKind.None, nullPeriods.Kind);
        Assert.Empty(nullPeriods.SelectedPeriods);
    }

    private static FinancialPeriod Quarter(
        DateTime endDate,
        decimal? revenue = null,
        decimal? netIncome = null,
        decimal? ebitda = null,
        decimal? operatingIncome = null,
        decimal? freeCashFlow = null,
        int? fiscalYear = null,
        int? fiscalQuarter = null) =>
        new()
        {
            PeriodType = PeriodType.Quarterly,
            PeriodEndDate = endDate,
            FiscalYear = fiscalYear,
            FiscalQuarter = fiscalQuarter,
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
        decimal? freeCashFlow = null,
        int? fiscalYear = null,
        int? fiscalQuarter = null) =>
        new()
        {
            PeriodType = PeriodType.Annual,
            PeriodEndDate = endDate,
            FiscalYear = fiscalYear,
            FiscalQuarter = fiscalQuarter,
            Revenue = revenue,
            NetIncome = netIncome,
            Ebitda = ebitda,
            OperatingIncome = operatingIncome,
            FreeCashFlow = freeCashFlow
        };
}
