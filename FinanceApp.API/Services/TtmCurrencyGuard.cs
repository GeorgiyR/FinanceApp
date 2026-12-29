using FinanceApp.Core.Models;
using FinanceApp.Core.Services;

namespace FinanceApp.API.Services;

public enum TtmCurrencyRejectionReason
{
    None,
    RequiredCurrencyUnknown,
    SelectedPeriodsMissing,
    PeriodCurrencyUnknown,
    PeriodCurrencyMismatch
}

public sealed record TtmCurrencyGuardResult(
    decimal? Value,
    TtmSelectionResult Selection,
    TtmCurrencyRejectionReason RejectionReason,
    IReadOnlyList<FinancialPeriod> RejectedPeriods)
{
    public bool IsRejected => RejectionReason != TtmCurrencyRejectionReason.None;

    public IReadOnlyList<FinancialPeriod> SelectedPeriods => Selection.SelectedPeriods;

    public TtmSelectionKind Kind => Selection.Kind;
}

/// <summary>
/// Wraps <see cref="TtmCalculator"/> selection with a strict currency check:
/// every period actually selected by the calculator (including duplicate records
/// on the same period end date) must carry a known normalized currency equal to the
/// required financial currency. Unknown currencies never match a known currency and
/// <c>GBp</c>/<c>GBX</c>/<c>GBP</c> remain distinct.
/// </summary>
public static class TtmCurrencyGuard
{
    public static TtmCurrencyGuardResult Calculate(
        IEnumerable<FinancialPeriod>? periods,
        Func<FinancialPeriod, decimal?> selector,
        string? requiredCurrency,
        DateTime? asOfUtc = null)
    {
        var selection = TtmCalculator.CalculateWithSelection(periods, selector, asOfUtc);
        if (!selection.Value.HasValue)
        {
            // No calculation took place, so there is nothing to reject on currency.
            return new TtmCurrencyGuardResult(
                null,
                selection,
                TtmCurrencyRejectionReason.None,
                Array.Empty<FinancialPeriod>());
        }

        var normalizedRequiredCurrency = CurrencyCodeNormalizer.Normalize(requiredCurrency);
        if (normalizedRequiredCurrency is null)
        {
            return new TtmCurrencyGuardResult(
                null,
                selection,
                TtmCurrencyRejectionReason.RequiredCurrencyUnknown,
                selection.SelectedPeriods);
        }

        if (selection.SelectedPeriods.Count == 0)
        {
            return new TtmCurrencyGuardResult(
                null,
                selection,
                TtmCurrencyRejectionReason.SelectedPeriodsMissing,
                Array.Empty<FinancialPeriod>());
        }

        var unknownCurrencyPeriods = new List<FinancialPeriod>();
        var mismatchedCurrencyPeriods = new List<FinancialPeriod>();
        foreach (var period in selection.SelectedPeriods)
        {
            var periodCurrency = CurrencyCodeNormalizer.Normalize(period.ReportedCurrency);
            if (periodCurrency is null)
            {
                unknownCurrencyPeriods.Add(period);
                continue;
            }

            if (!string.Equals(periodCurrency, normalizedRequiredCurrency, StringComparison.Ordinal))
            {
                mismatchedCurrencyPeriods.Add(period);
            }
        }

        if (unknownCurrencyPeriods.Count > 0 || mismatchedCurrencyPeriods.Count > 0)
        {
            var rejectionReason = mismatchedCurrencyPeriods.Count > 0
                ? TtmCurrencyRejectionReason.PeriodCurrencyMismatch
                : TtmCurrencyRejectionReason.PeriodCurrencyUnknown;
            return new TtmCurrencyGuardResult(
                null,
                selection,
                rejectionReason,
                unknownCurrencyPeriods.Concat(mismatchedCurrencyPeriods).ToList());
        }

        return new TtmCurrencyGuardResult(
            selection.Value,
            selection,
            TtmCurrencyRejectionReason.None,
            Array.Empty<FinancialPeriod>());
    }
}
