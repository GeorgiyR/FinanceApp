using FinanceApp.Core.Models;

namespace FinanceApp.API.Services;

/// <summary>
/// Calculates trailing-twelve-months values from quarterly or annual financial periods.
/// Quarterly TTM is produced only when the latest four quarters form a confirmed
/// consecutive sequence and every quarter contains a value for the selected indicator.
/// When reliable fiscal identities are unavailable, a cautious calendar-quarter date
/// check is used. Otherwise a recent annual period may be used as a separate fallback.
/// </summary>
public enum TtmSelectionKind
{
    None,
    Quarterly,
    Annual
}

public sealed record TtmSelectionResult(
    decimal? Value,
    IReadOnlyList<FinancialPeriod> SelectedPeriods,
    TtmSelectionKind Kind)
{
    public static TtmSelectionResult Empty { get; } =
        new(null, Array.Empty<FinancialPeriod>(), TtmSelectionKind.None);
}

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
        DateTime? asOfUtc = null) =>
        CalculateQuarterlyWithSelection(periods, selector, asOfUtc).Value;

    /// <summary>
    /// Calculates quarterly TTM and returns the periods actually selected for the
    /// calculation. The selected list includes every period in the four selected
    /// quarter groups, including confirmed duplicates on the same period end date.
    /// </summary>
    public static TtmSelectionResult CalculateQuarterlyWithSelection(
        IEnumerable<FinancialPeriod>? periods,
        Func<FinancialPeriod, decimal?> selector,
        DateTime? asOfUtc = null)
    {
        if (periods is null || selector is null)
        {
            return TtmSelectionResult.Empty;
        }

        var sequence = ResolveQuarterSequence(periods.ToList(), asOfUtc);
        if (sequence is null)
        {
            return TtmSelectionResult.Empty;
        }

        var selectedPeriods = sequence
            .SelectMany(group => group.Periods)
            .ToList();
        decimal sum = 0m;
        foreach (var group in sequence)
        {
            var value = GetQuarterValue(group, selector);
            if (!value.HasValue)
            {
                return new TtmSelectionResult(null, selectedPeriods, TtmSelectionKind.Quarterly);
            }

            sum += value.Value;
        }

        return new TtmSelectionResult(sum, selectedPeriods, TtmSelectionKind.Quarterly);
    }

    /// <summary>
    /// Calculates TTM for a single indicator: four consecutive quarters first, then a
    /// separate, validated annual period as a fallback. Annual and quarterly values
    /// are never summed.
    /// </summary>
    public static decimal? Calculate(
        IEnumerable<FinancialPeriod>? periods,
        Func<FinancialPeriod, decimal?> selector,
        DateTime? asOfUtc = null) =>
        CalculateWithSelection(periods, selector, asOfUtc).Value;

    /// <summary>
    /// Calculates TTM (quarterly first, then annual fallback) and returns the periods
    /// actually selected for the calculation together with the selection kind.
    /// </summary>
    public static TtmSelectionResult CalculateWithSelection(
        IEnumerable<FinancialPeriod>? periods,
        Func<FinancialPeriod, decimal?> selector,
        DateTime? asOfUtc = null)
    {
        if (periods is null || selector is null)
        {
            return TtmSelectionResult.Empty;
        }

        var periodList = periods.ToList();
        var quarterly = CalculateQuarterlyWithSelection(periodList, selector, asOfUtc);
        if (quarterly.Value.HasValue)
        {
            return quarterly;
        }

        return CalculateAnnualFallbackWithSelection(periodList, selector, asOfUtc);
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
        if (quarters.Count != RequiredQuarterCount)
        {
            return false;
        }

        var ordinals = new List<int>(RequiredQuarterCount);
        for (var index = 0; index < quarters.Count; index++)
        {
            var quarter = quarters[index];
            if (!IsPlausibleDate(quarter.EndDate) || quarter.Identity is not { } identity)
            {
                return false;
            }

            if (identity.FiscalYear is < MinPlausibleYear or > MaxPlausibleYear ||
                identity.FiscalQuarter is < 1 or > 4)
            {
                return false;
            }

            // Groups are ordered by descending date. Dates must remain strictly ordered and
            // must not disagree with the fiscal sequence.
            if (index > 0 && quarter.EndDate >= quarters[index - 1].EndDate)
            {
                return false;
            }

            ordinals.Add(identity.Ordinal);
        }

        if (ordinals.Distinct().Count() != RequiredQuarterCount)
        {
            return false;
        }

        for (var index = 0; index < ordinals.Count - 1; index++)
        {
            // Reliable fiscal identities are sufficient on their own: consecutive quarters
            // may have non-standard calendar intervals (13/14-week quarters, 4-4-5, etc.).
            // Q4 -> Q1 across the fiscal-year boundary is contiguous in this ordinal scheme.
            if (ordinals[index] - ordinals[index + 1] != 1)
            {
                return false;
            }
        }

        return true;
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

    private static TtmSelectionResult CalculateAnnualFallbackWithSelection(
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
            return TtmSelectionResult.Empty;
        }

        var latestAnnualGroup = annualGroups[0];
        var latestAnnualPeriods = latestAnnualGroup.ToList();
        if (!TryResolveAnnualFiscalYear(latestAnnualPeriods, out var annualFiscalYear))
        {
            return TtmSelectionResult.Empty;
        }

        if (!IsCurrentAnnualPeriod(latestAnnualGroup.Key, referenceDate))
        {
            return TtmSelectionResult.Empty;
        }

        if (annualFiscalYear.HasValue &&
            !IsAnnualFiscalYearConsistentWithPeriodEnd(annualFiscalYear.Value, latestAnnualGroup.Key))
        {
            return TtmSelectionResult.Empty;
        }

        if (!IsAnnualCurrentAgainstQuarterlyData(periods, referenceDate, latestAnnualGroup.Key, annualFiscalYear))
        {
            return TtmSelectionResult.Empty;
        }

        return new TtmSelectionResult(
            GetAnnualValue(latestAnnualPeriods, selector),
            latestAnnualPeriods,
            TtmSelectionKind.Annual);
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

    private static bool TryResolveAnnualFiscalYear(
        IReadOnlyList<FinancialPeriod> periods,
        out int? fiscalYear)
    {
        fiscalYear = null;
        if (!periods.Any(period => period.FiscalYear.HasValue || period.FiscalQuarter.HasValue))
        {
            return true;
        }

        int? resolvedYear = null;
        foreach (var period in periods)
        {
            if (period.FiscalYear is not int year ||
                year < MinPlausibleYear ||
                year > MaxPlausibleYear)
            {
                return false;
            }

            if (period.FiscalQuarter is int quarter && (quarter < 1 || quarter > 4))
            {
                return false;
            }

            if (resolvedYear.HasValue && resolvedYear.Value != year)
            {
                return false;
            }

            resolvedYear = year;
        }

        fiscalYear = resolvedYear;
        return true;
    }

    private static bool IsAnnualFiscalYearConsistentWithPeriodEnd(int fiscalYear, DateTime annualEndDate)
    {
        // Company labels commonly refer either to the calendar year in which the fiscal
        // year ends (FY2025 ending 2025) or in which it starts (FY2025 ending early 2026).
        var endYear = annualEndDate.Year;
        return endYear == fiscalYear || endYear == fiscalYear + 1;
    }

    private static bool IsAnnualCurrentAgainstQuarterlyData(
        IReadOnlyList<FinancialPeriod> periods,
        DateTime referenceDate,
        DateTime annualEndDate,
        int? annualFiscalYear)
    {
        var quarterlyPeriods = periods
            .Where(period =>
                period.PeriodType == PeriodType.Quarterly &&
                period.PeriodEndDate.HasValue &&
                IsPlausibleDate(period.PeriodEndDate.Value.Date) &&
                period.PeriodEndDate.Value.Date <= referenceDate)
            .ToList();

        if (quarterlyPeriods.Count == 0)
        {
            return true;
        }

        // An annual period that is older than the latest reported quarter does not
        // describe trailing twelve months as of the current reporting cycle.
        var latestQuarterlyDate = quarterlyPeriods
            .Select(period => period.PeriodEndDate!.Value.Date)
            .Max();
        if (latestQuarterlyDate > annualEndDate.AddDays(MaxQuarterEndCalendarDriftDays))
        {
            return false;
        }

        var identifiedQuarters = new List<FiscalIdentity>();
        foreach (var period in quarterlyPeriods)
        {
            var (state, identity) = ReadFiscalIdentity(period);
            if (state == FiscalIdentityState.Invalid)
            {
                return false;
            }

            if (state == FiscalIdentityState.Valid && identity.HasValue)
            {
                identifiedQuarters.Add(identity.Value);
            }
        }

        if (identifiedQuarters.Count == 0)
        {
            return true;
        }

        // Reliable quarterly fiscal identities cannot be reconciled with an annual period
        // whose own fiscal year is unknown.
        if (!annualFiscalYear.HasValue)
        {
            return false;
        }

        // Annual fiscal year Y covers up to Q4 of Y. Any already-reported quarter from a
        // later fiscal year is fresher data and must not be replaced by the annual fallback.
        var latestAnnualQuarterOrdinal = annualFiscalYear.Value * 4 + (RequiredQuarterCount - 1);
        return identifiedQuarters.All(quarter => quarter.Ordinal <= latestAnnualQuarterOrdinal);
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
