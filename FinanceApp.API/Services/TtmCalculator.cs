using FinanceApp.Core.Models;

namespace FinanceApp.API.Services;

/// <summary>
/// Calculates trailing-twelve-months values from quarterly or annual financial periods.
/// Quarterly TTM is produced only when the latest four quarters form a confirmed
/// consecutive sequence and every quarter contains a value for the selected indicator.
/// When reliable fiscal identities are unavailable, a cautious calendar-quarter date
/// check is used. Otherwise a recent annual period may be used as a separate fallback.
/// </summary>
public static class TtmCalculator
{
    public const int RequiredQuarterCount = 4;

    // A quarter end should be close to three calendar months after the previous one.
    // The tolerance accommodates 13-week, 4-4-5 and 52/53-week fiscal calendars.
    public const int MaxQuarterEndCalendarDriftDays = 14;

    // Annual fallback is only acceptable for the most recently completed fiscal year,
    // not merely for any annual period within a wider formal window.
    public const int MaxAnnualFallbackAgeMonths = 12;

    private const int MinPlausibleYear = 1900;
    private const int MaxPlausibleYear = 2200;

    /// <summary>
    /// Returns the latest four consecutive quarterly periods in descending date order,
    /// or an empty list when no reliable sequence exists.
    /// </summary>
    public static IReadOnlyList<FinancialPeriod> GetLatestConsecutiveQuarters(IEnumerable<FinancialPeriod>? periods)
    {
        if (periods is null)
        {
            return Array.Empty<FinancialPeriod>();
        }

        var sequence = ResolveQuarterSequence(periods.ToList(), asOfUtc: null);
        if (sequence is null)
        {
            return Array.Empty<FinancialPeriod>();
        }

        return sequence
            .Select(group => group.Periods[0])
            .ToList();
    }

    /// <summary>
    /// Calculates TTM for a single indicator from quarterly periods only.
    /// Returns null when there are fewer than four consecutive quarters, when fiscal or
    /// duplicate identity is ambiguous, or when any quarter lacks the indicator value.
    /// </summary>
    public static decimal? CalculateQuarterly(
        IEnumerable<FinancialPeriod>? periods,
        Func<FinancialPeriod, decimal?> selector,
        DateTime? asOfUtc = null)
    {
        if (periods is null || selector is null)
        {
            return null;
        }

        var sequence = ResolveQuarterSequence(periods.ToList(), asOfUtc);
        if (sequence is null)
        {
            return null;
        }

        decimal sum = 0m;
        foreach (var group in sequence)
        {
            var value = GetQuarterValue(group, selector);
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
    /// separate, validated annual period as a fallback. Annual and quarterly values
    /// are never summed.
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
        var quarterly = CalculateQuarterly(periodList, selector, asOfUtc);
        if (quarterly.HasValue)
        {
            return quarterly;
        }

        return CalculateAnnualFallback(periodList, selector, asOfUtc);
    }

    private static IReadOnlyList<QuarterGroup>? ResolveQuarterSequence(
        IReadOnlyList<FinancialPeriod> periods,
        DateTime? asOfUtc)
    {
        var groups = periods
            .Where(period => period.PeriodType == PeriodType.Quarterly && period.PeriodEndDate.HasValue)
            .GroupBy(period => period.PeriodEndDate!.Value.Date)
            .Select(group => CreateQuarterGroup(group.Key, group.ToList()))
            .OrderByDescending(group => group.EndDate)
            .ToList();

        if (groups.Count < RequiredQuarterCount)
        {
            return null;
        }

        if (asOfUtc.HasValue)
        {
            var referenceDate = asOfUtc.Value.Date;
            if (groups.Any(group => group.EndDate > referenceDate))
            {
                return null;
            }
        }

        var latest = groups.Take(RequiredQuarterCount).ToList();
        if (latest.Any(group =>
                !IsPlausibleDate(group.EndDate) ||
                group.IsAmbiguousDuplicate ||
                group.HasInvalidIdentity))
        {
            return null;
        }

        var identifiedCount = latest.Count(group => group.Identity.HasValue);
        if (identifiedCount == RequiredQuarterCount)
        {
            return ValidateFiscalSequence(latest) ? latest : null;
        }

        if (identifiedCount == 0)
        {
            return ValidateQuarterDateProgression(latest) ? latest : null;
        }

        // Mixed presence of fiscal identities and dates-only periods cannot reliably
        // confirm that all four records belong to the same consecutive fiscal sequence.
        return null;
    }

    private static QuarterGroup CreateQuarterGroup(DateTime endDate, IReadOnlyList<FinancialPeriod> periods)
    {
        var identities = periods
            .Select(ReadFiscalIdentity)
            .ToList();

        if (periods.Count == 1)
        {
            var (state, identity) = identities[0];
            return new QuarterGroup(endDate, periods)
            {
                Identity = identity,
                HasInvalidIdentity = state == FiscalIdentityState.Invalid
            };
        }

        var allValid = identities.All(item => item.State == FiscalIdentityState.Valid);
        var distinctIdentities = identities
            .Where(item => item.Identity.HasValue)
            .Select(item => item.Identity!.Value)
            .Distinct()
            .ToList();

        // Duplicate records on the same date are only safe when every record carries
        // the same valid fiscal identity. A matching date or matching value alone is
        // not sufficient confirmation of period identity.
        if (allValid && distinctIdentities.Count == 1)
        {
            return new QuarterGroup(endDate, periods)
            {
                Identity = distinctIdentities[0]
            };
        }

        return new QuarterGroup(endDate, periods)
        {
            IsAmbiguousDuplicate = true,
            HasInvalidIdentity = identities.Any(item => item.State == FiscalIdentityState.Invalid)
        };
    }

    private static (FiscalIdentityState State, FiscalIdentity? Identity) ReadFiscalIdentity(FinancialPeriod period)
    {
        if (!period.FiscalYear.HasValue && !period.FiscalQuarter.HasValue)
        {
            return (FiscalIdentityState.Missing, null);
        }

        if (period.FiscalYear is not int fiscalYear ||
            period.FiscalQuarter is not int fiscalQuarter ||
            fiscalYear < MinPlausibleYear ||
            fiscalYear > MaxPlausibleYear ||
            fiscalQuarter < 1 ||
            fiscalQuarter > 4)
        {
            return (FiscalIdentityState.Invalid, null);
        }

        return (FiscalIdentityState.Valid, new FiscalIdentity(fiscalYear, fiscalQuarter));
    }

    private static bool ValidateFiscalSequence(IReadOnlyList<QuarterGroup> quarters)
    {
        var ordinals = quarters
            .Select(quarter => quarter.Identity!.Value.Ordinal)
            .ToList();

        if (ordinals.Distinct().Count() != RequiredQuarterCount)
        {
            return false;
        }

        for (var index = 0; index < ordinals.Count - 1; index++)
        {
            if (ordinals[index] - ordinals[index + 1] != 1)
            {
                return false;
            }
        }

        return ValidateQuarterDateProgression(quarters);
    }

    private static bool ValidateQuarterDateProgression(IReadOnlyList<QuarterGroup> quarters)
    {
        for (var index = 0; index < quarters.Count - 1; index++)
        {
            var newer = quarters[index].EndDate;
            var older = quarters[index + 1].EndDate;
            if (newer <= older)
            {
                return false;
            }

            var expectedNewer = older.AddMonths(3);
            var driftDays = Math.Abs((newer - expectedNewer).TotalDays);
            if (driftDays > MaxQuarterEndCalendarDriftDays)
            {
                return false;
            }
        }

        return true;
    }

    private static decimal? GetQuarterValue(
        QuarterGroup group,
        Func<FinancialPeriod, decimal?> selector)
    {
        if (group.Periods.Count == 1)
        {
            return selector(group.Periods[0]);
        }

        return GetConsistentValue(group.Periods, selector);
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
        var referenceDate = (asOfUtc ?? DateTime.UtcNow).Date;

        var annualGroups = periods
            .Where(period =>
                period.PeriodType == PeriodType.Annual &&
                period.PeriodEndDate.HasValue)
            .GroupBy(period => period.PeriodEndDate!.Value.Date)
            .Where(group => IsPlausibleDate(group.Key) && group.Key <= referenceDate)
            .OrderByDescending(group => group.Key)
            .ToList();

        if (annualGroups.Count == 0)
        {
            return null;
        }

        var latestAnnualGroup = annualGroups[0];
        if (!IsCurrentAnnualPeriod(latestAnnualGroup.Key, referenceDate))
        {
            return null;
        }

        // An annual period that is older than the latest reported quarter does not
        // describe trailing twelve months as of the current reporting cycle.
        var latestQuarterlyDate = periods
            .Where(period => period.PeriodType == PeriodType.Quarterly && period.PeriodEndDate.HasValue)
            .Select(period => period.PeriodEndDate!.Value.Date)
            .Where(date => IsPlausibleDate(date) && date <= referenceDate)
            .DefaultIfEmpty(DateTime.MinValue)
            .Max();

        if (latestQuarterlyDate != DateTime.MinValue &&
            latestQuarterlyDate > latestAnnualGroup.Key.AddDays(MaxQuarterEndCalendarDriftDays))
        {
            return null;
        }

        return GetAnnualValue(latestAnnualGroup.ToList(), selector);
    }

    private static bool IsCurrentAnnualPeriod(DateTime annualEndDate, DateTime referenceDate)
    {
        if (annualEndDate > referenceDate)
        {
            return false;
        }

        var earliestAllowedDate = referenceDate.AddMonths(-MaxAnnualFallbackAgeMonths);
        return annualEndDate > earliestAllowedDate;
    }

    private static decimal? GetAnnualValue(
        IReadOnlyList<FinancialPeriod> periods,
        Func<FinancialPeriod, decimal?> selector)
    {
        if (periods.Count == 1)
        {
            return selector(periods[0]);
        }

        var fiscalYears = periods
            .Select(period => period.FiscalYear)
            .ToList();

        if (fiscalYears.Any(year =>
                !year.HasValue ||
                year.Value < MinPlausibleYear ||
                year.Value > MaxPlausibleYear) ||
            fiscalYears.Distinct().Count() != 1)
        {
            return null;
        }

        return GetConsistentValue(periods, selector);
    }

    private static bool IsPlausibleDate(DateTime date) =>
        date.Year >= MinPlausibleYear && date.Year <= MaxPlausibleYear;

    private enum FiscalIdentityState
    {
        Missing,
        Valid,
        Invalid
    }

    private readonly record struct FiscalIdentity(int FiscalYear, int FiscalQuarter)
    {
        public int Ordinal => FiscalYear * 4 + (FiscalQuarter - 1);
    }

    private sealed record QuarterGroup(DateTime EndDate, IReadOnlyList<FinancialPeriod> Periods)
    {
        public FiscalIdentity? Identity { get; init; }
        public bool IsAmbiguousDuplicate { get; init; }
        public bool HasInvalidIdentity { get; init; }
    }
}
