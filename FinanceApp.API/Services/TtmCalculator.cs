using FinanceApp.Core.Models;

namespace FinanceApp.API.Services;

/// <summary>
/// Calculates trailing-twelve-months values from quarterly or annual financial periods.
/// Quarterly TTM is only produced when the latest four distinct quarter-end dates form
/// a consecutive sequence and every one of those quarters contains a value for the
/// selected indicator. Otherwise a recent annual period may be used as a fallback.
/// </summary>
public static class TtmCalculator
{
    public const int RequiredQuarterCount = 4;

    // Financial quarters are not always exactly 90 days (13-week, 4-4-5, 52/53-week calendars).
    // These bounds accept normal quarter-to-quarter variation while rejecting skipped quarters.
    public const int MinQuarterGapDays = 70;
    public const int MaxQuarterGapDays = 120;
    public const int MinTrailingSpanDays = 240;
    public const int MaxTrailingSpanDays = 320;

    // An annual fallback that is older than this relative to the as-of date is considered stale.
    public const int MaxAnnualFallbackAgeMonths = 15;

    /// <summary>
    /// Returns the latest four consecutive quarterly periods (each distinct period-end date
    /// represented once), or an empty list when no valid sequence exists.
    /// </summary>
    public static IReadOnlyList<FinancialPeriod> GetLatestConsecutiveQuarters(IEnumerable<FinancialPeriod>? periods)
    {
        if (periods is null)
        {
            return Array.Empty<FinancialPeriod>();
        }

        var periodList = periods.ToList();
        var byDate = periodList
            .Where(period => period.PeriodType == PeriodType.Quarterly && period.PeriodEndDate.HasValue)
            .GroupBy(period => period.PeriodEndDate!.Value.Date)
            .ToDictionary(group => group.Key, group => group.ToList());

        var dates = GetLatestConsecutiveQuarterEndDates(byDate.Keys);
        if (dates.Count != RequiredQuarterCount)
        {
            return Array.Empty<FinancialPeriod>();
        }

        return dates
            .Select(date => byDate[date][0])
            .ToList();
    }

    /// <summary>
    /// Calculates TTM for a single indicator from quarterly periods only.
    /// Returns null when there are fewer than four consecutive quarters, when a quarter
    /// has no value for the indicator, or when duplicate quarters contain conflicting values.
    /// </summary>
    public static decimal? CalculateQuarterly(
        IEnumerable<FinancialPeriod>? periods,
        Func<FinancialPeriod, decimal?> selector)
    {
        if (periods is null || selector is null)
        {
            return null;
        }

        var periodList = periods.ToList();
        var byDate = periodList
            .Where(period => period.PeriodType == PeriodType.Quarterly && period.PeriodEndDate.HasValue)
            .GroupBy(period => period.PeriodEndDate!.Value.Date)
            .ToDictionary(group => group.Key, group => group.ToList());

        var dates = GetLatestConsecutiveQuarterEndDates(byDate.Keys);
        if (dates.Count != RequiredQuarterCount)
        {
            return null;
        }

        decimal sum = 0m;
        foreach (var date in dates)
        {
            var value = GetConsistentValue(byDate[date], selector);
            if (!value.HasValue)
            {
                return null;
            }

            sum += value.Value;
        }

        return sum;
    }

    /// <summary>
    /// Calculates TTM for a single indicator: four consecutive quarters first, then a
    /// recent annual period as a fallback. Annual and quarterly values are never summed.
    /// </summary>
    public static decimal? Calculate(
        IEnumerable<FinancialPeriod>? periods,
        Func<FinancialPeriod, decimal?> selector,
        DateTime? asOfUtc = null)
    {
        if (periods is null || selector is null)
        {
            return null;
        }

        var periodList = periods.ToList();
        var quarterly = CalculateQuarterly(periodList, selector);
        if (quarterly.HasValue)
        {
            return quarterly;
        }

        return CalculateAnnualFallback(periodList, selector, asOfUtc);
    }

    private static IReadOnlyList<DateTime> GetLatestConsecutiveQuarterEndDates(IEnumerable<DateTime> dates)
    {
        var latest = dates
            .Select(date => date.Date)
            .Distinct()
            .OrderByDescending(date => date)
            .Take(RequiredQuarterCount)
            .ToList();

        if (latest.Count != RequiredQuarterCount)
        {
            return Array.Empty<DateTime>();
        }

        var totalSpanDays = (latest[0] - latest[^1]).TotalDays;
        if (totalSpanDays < MinTrailingSpanDays || totalSpanDays > MaxTrailingSpanDays)
        {
            return Array.Empty<DateTime>();
        }

        for (var index = 0; index < latest.Count - 1; index++)
        {
            var gapDays = (latest[index] - latest[index + 1]).TotalDays;
            if (gapDays < MinQuarterGapDays || gapDays > MaxQuarterGapDays)
            {
                return Array.Empty<DateTime>();
            }
        }

        return latest;
    }

    private static decimal? GetConsistentValue(
        IReadOnlyList<FinancialPeriod> periods,
        Func<FinancialPeriod, decimal?> selector)
    {
        var values = periods
            .Select(selector)
            .Where(value => value.HasValue)
            .Select(value => value!.Value)
            .Distinct()
            .ToList();

        if (values.Count == 0 || values.Count > 1)
        {
            return null;
        }

        return values[0];
    }

    private static decimal? CalculateAnnualFallback(
        IReadOnlyList<FinancialPeriod> periods,
        Func<FinancialPeriod, decimal?> selector,
        DateTime? asOfUtc)
    {
        var annualPeriods = periods
            .Where(period =>
                period.PeriodType == PeriodType.Annual &&
                period.PeriodEndDate.HasValue)
            .GroupBy(period => period.PeriodEndDate!.Value.Date)
            .ToList();

        if (annualPeriods.Count == 0)
        {
            return null;
        }

        var latestAnnualDate = annualPeriods.Max(group => group.Key);
        var referenceDate = ResolveReferenceDate(periods, asOfUtc);
        var earliestAllowedAnnualDate = referenceDate.AddMonths(-MaxAnnualFallbackAgeMonths);
        if (latestAnnualDate < earliestAllowedAnnualDate)
        {
            return null;
        }

        return GetConsistentValue(annualPeriods.Single(group => group.Key == latestAnnualDate).ToList(), selector);
    }

    private static DateTime ResolveReferenceDate(
        IReadOnlyList<FinancialPeriod> periods,
        DateTime? asOfUtc)
    {
        var latestPeriodDate = periods
            .Where(period => period.PeriodEndDate.HasValue)
            .Select(period => period.PeriodEndDate!.Value.Date)
            .DefaultIfEmpty()
            .Max();

        if (asOfUtc.HasValue)
        {
            return asOfUtc.Value.Date >= latestPeriodDate
                ? asOfUtc.Value.Date
                : latestPeriodDate;
        }

        return latestPeriodDate == default
            ? DateTime.UtcNow.Date
            : latestPeriodDate;
    }
}
