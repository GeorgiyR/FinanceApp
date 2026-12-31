using System.Globalization;
using System.Text.Json;
using FinanceApp.Core.Models;
using FinanceApp.Core.Services;
using Microsoft.Extensions.Logging;

namespace FinanceApp.API.Services;

internal sealed record YahooBalanceSheetPeriod(
    PeriodType PeriodType,
    DateTime PeriodEndDate,
    string Currency,
    decimal? TotalAssets,
    decimal? TotalLiabilities,
    decimal? TotalDebt,
    decimal? OperatingCashFlow,
    decimal? CapitalExpenditures,
    decimal? FreeCashFlow,
    decimal? OperatingIncome,
    decimal? NormalizedEbitda);

internal sealed class YahooBalanceSheetTimeseriesResult
{
    public YahooBalanceSheetTimeseriesResult(
        IReadOnlyList<YahooBalanceSheetPeriod> periods,
        YahooFundamentalsModuleStatus status,
        YahooFundamentalsModuleStatus balanceSheetStatus,
        YahooFundamentalsModuleStatus cashFlowStatus,
        YahooFundamentalsModuleStatus operatingIncomeStatus,
        YahooFundamentalsModuleStatus ebitdaStatus,
        string? errorMessage = null)
    {
        Periods = periods;
        Status = status;
        BalanceSheetStatus = balanceSheetStatus;
        CashFlowStatus = cashFlowStatus;
        OperatingIncomeStatus = operatingIncomeStatus;
        EbitdaStatus = ebitdaStatus;
        ErrorMessage = errorMessage;
    }

    public IReadOnlyList<YahooBalanceSheetPeriod> Periods { get; }

    /// <summary>
    /// Combined response status retained for diagnostics. Balance Sheet completeness
    /// is evaluated separately through <see cref="BalanceSheetStatus"/> and
    /// <see cref="HasBalanceSheetData"/>.
    /// </summary>
    public YahooFundamentalsModuleStatus Status { get; }

    public YahooFundamentalsModuleStatus BalanceSheetStatus { get; }

    public YahooFundamentalsModuleStatus CashFlowStatus { get; }

    public YahooFundamentalsModuleStatus OperatingIncomeStatus { get; }

    public YahooFundamentalsModuleStatus EbitdaStatus { get; }

    public bool HasBalanceSheetData =>
        Periods.Any(x => x.TotalAssets.HasValue || x.TotalLiabilities.HasValue || x.TotalDebt.HasValue);

    public bool HasCashFlowData =>
        Periods.Any(x => x.OperatingCashFlow.HasValue || x.CapitalExpenditures.HasValue || x.FreeCashFlow.HasValue);

    public string? ErrorMessage { get; }

    public static YahooBalanceSheetTimeseriesResult Failure(string errorMessage) =>
        new(
            Array.Empty<YahooBalanceSheetPeriod>(),
            YahooFundamentalsModuleStatus.Failed,
            YahooFundamentalsModuleStatus.Failed,
            YahooFundamentalsModuleStatus.Failed,
            YahooFundamentalsModuleStatus.Failed,
            YahooFundamentalsModuleStatus.Failed,
            errorMessage);
}

internal static class YahooFundamentalsTimeseries
{
    public const string UrlBase = "https://query2.finance.yahoo.com/ws/fundamentals-timeseries/v1/finance/timeseries/";

    public const string RequestedTypesCsv =
        "annualTotalAssets,quarterlyTotalAssets,annualTotalLiabilitiesNetMinorityInterest,quarterlyTotalLiabilitiesNetMinorityInterest,annualTotalDebt,quarterlyTotalDebt,annualOperatingCashFlow,quarterlyOperatingCashFlow,annualCapitalExpenditure,quarterlyCapitalExpenditure,annualFreeCashFlow,quarterlyFreeCashFlow,annualOperatingIncome,quarterlyOperatingIncome,annualNormalizedEBITDA,quarterlyNormalizedEBITDA";
}

internal static class YahooFundamentalsTimeseriesParser
{
    private enum TimeseriesField
    {
        TotalAssets,
        TotalLiabilities,
        TotalDebt,
        OperatingCashFlow,
        CapitalExpenditures,
        FreeCashFlow,
        OperatingIncome,
        NormalizedEbitda
    }

    private readonly record struct TypeMapping(PeriodType PeriodType, TimeseriesField Field, string ExpectedPeriodType);

    private readonly record struct PeriodKey(PeriodType PeriodType, DateTime PeriodEndDate);

    private static readonly Dictionary<string, TypeMapping> KnownTypes = new(StringComparer.Ordinal)
    {
        ["annualTotalAssets"] = new(PeriodType.Annual, TimeseriesField.TotalAssets, "12M"),
        ["quarterlyTotalAssets"] = new(PeriodType.Quarterly, TimeseriesField.TotalAssets, "3M"),
        ["annualTotalLiabilitiesNetMinorityInterest"] = new(PeriodType.Annual, TimeseriesField.TotalLiabilities, "12M"),
        ["quarterlyTotalLiabilitiesNetMinorityInterest"] = new(PeriodType.Quarterly, TimeseriesField.TotalLiabilities, "3M"),
        ["annualTotalDebt"] = new(PeriodType.Annual, TimeseriesField.TotalDebt, "12M"),
        ["quarterlyTotalDebt"] = new(PeriodType.Quarterly, TimeseriesField.TotalDebt, "3M"),
        ["annualOperatingCashFlow"] = new(PeriodType.Annual, TimeseriesField.OperatingCashFlow, "12M"),
        ["quarterlyOperatingCashFlow"] = new(PeriodType.Quarterly, TimeseriesField.OperatingCashFlow, "3M"),
        ["annualCapitalExpenditure"] = new(PeriodType.Annual, TimeseriesField.CapitalExpenditures, "12M"),
        ["quarterlyCapitalExpenditure"] = new(PeriodType.Quarterly, TimeseriesField.CapitalExpenditures, "3M"),
        ["annualFreeCashFlow"] = new(PeriodType.Annual, TimeseriesField.FreeCashFlow, "12M"),
        ["quarterlyFreeCashFlow"] = new(PeriodType.Quarterly, TimeseriesField.FreeCashFlow, "3M"),
        ["annualOperatingIncome"] = new(PeriodType.Annual, TimeseriesField.OperatingIncome, "12M"),
        ["quarterlyOperatingIncome"] = new(PeriodType.Quarterly, TimeseriesField.OperatingIncome, "3M"),
        ["annualNormalizedEBITDA"] = new(PeriodType.Annual, TimeseriesField.NormalizedEbitda, "12M"),
        ["quarterlyNormalizedEBITDA"] = new(PeriodType.Quarterly, TimeseriesField.NormalizedEbitda, "3M")
    };

    private static bool IsCashFlowField(TimeseriesField field) =>
        field is TimeseriesField.OperatingCashFlow or
            TimeseriesField.CapitalExpenditures or
            TimeseriesField.FreeCashFlow;

    private static bool IsIncomeField(TimeseriesField field) =>
        field is TimeseriesField.OperatingIncome or TimeseriesField.NormalizedEbitda;

    public static YahooBalanceSheetTimeseriesResult Parse(string? payload, string safeSymbol, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            logger.LogWarning("Yahoo fundamentals-timeseries returned an empty response for {Symbol}.", safeSymbol);
            return YahooBalanceSheetTimeseriesResult.Failure("Empty timeseries response.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            logger.LogWarning("Yahoo fundamentals-timeseries returned invalid JSON for {Symbol}.", safeSymbol);
            return YahooBalanceSheetTimeseriesResult.Failure("Invalid timeseries JSON.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("timeseries", out var timeseries) ||
                timeseries.ValueKind != JsonValueKind.Object)
            {
                logger.LogWarning("Yahoo fundamentals-timeseries response is missing the timeseries object for {Symbol}.", safeSymbol);
                return YahooBalanceSheetTimeseriesResult.Failure("Missing timeseries envelope.");
            }

            if (timeseries.TryGetProperty("error", out var error) &&
                error.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                var code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var codeElement)
                    ? codeElement.ToString()
                    : null;
                logger.LogWarning(
                    "Yahoo fundamentals-timeseries returned provider error for {Symbol}; providerCode={ProviderCode}.",
                    safeSymbol,
                    SanitizeToken(code));
                return YahooBalanceSheetTimeseriesResult.Failure("Timeseries provider error.");
            }

            if (!timeseries.TryGetProperty("result", out var resultArray) ||
                resultArray.ValueKind != JsonValueKind.Array)
            {
                logger.LogWarning("Yahoo fundamentals-timeseries response has no result array for {Symbol}.", safeSymbol);
                return YahooBalanceSheetTimeseriesResult.Failure("Missing timeseries result array.");
            }

            var accumulators = new Dictionary<PeriodKey, PeriodAccumulator>();
            var recognizedTypeSeen = false;
            var malformedEntrySeen = false;
            var recognizedBalanceSheetTypeSeen = false;
            var recognizedCashFlowTypeSeen = false;
            var recognizedIncomeTypeSeen = false;
            var recognizedEbitdaTypeSeen = false;
            var malformedBalanceSheetEntrySeen = false;
            var malformedCashFlowEntrySeen = false;
            var malformedIncomeEntrySeen = false;
            var malformedEbitdaEntrySeen = false;
            var malformedUnclassifiedEntrySeen = false;
            var hadResultItems = resultArray.GetArrayLength() > 0;

            void MarkMalformed(TimeseriesField field)
            {
                malformedEntrySeen = true;
                if (IsCashFlowField(field))
                {
                    malformedCashFlowEntrySeen = true;
                }
                else if (field == TimeseriesField.NormalizedEbitda)
                {
                    malformedEbitdaEntrySeen = true;
                }
                else if (IsIncomeField(field))
                {
                    malformedIncomeEntrySeen = true;
                }
                else
                {
                    malformedBalanceSheetEntrySeen = true;
                }
            }

            foreach (var item in resultArray.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    malformedEntrySeen = true;
                    malformedUnclassifiedEntrySeen = true;
                    logger.LogWarning("Yahoo fundamentals-timeseries ignored a non-object result item for {Symbol}.", safeSymbol);
                    continue;
                }

                var typeNames = GetTypeNames(item, out var missingMetaType);
                if (missingMetaType)
                {
                    malformedEntrySeen = true;
                    malformedUnclassifiedEntrySeen = true;
                    logger.LogWarning("Yahoo fundamentals-timeseries result item has no meta.type for {Symbol}.", safeSymbol);
                    continue;
                }

                JsonElement? timestamps = item.TryGetProperty("timestamp", out var timestampElement) &&
                                          timestampElement.ValueKind == JsonValueKind.Array
                    ? timestampElement
                    : null;

                foreach (var typeName in typeNames)
                {
                    if (!KnownTypes.TryGetValue(typeName, out var mapping))
                    {
                        logger.LogWarning(
                            "Yahoo fundamentals-timeseries ignored unknown type {TypeName} for {Symbol}.",
                            SanitizeToken(typeName),
                            safeSymbol);
                        continue;
                    }

                    recognizedTypeSeen = true;
                    if (IsCashFlowField(mapping.Field))
                    {
                        recognizedCashFlowTypeSeen = true;
                    }
                    else if (mapping.Field == TimeseriesField.NormalizedEbitda)
                    {
                        recognizedEbitdaTypeSeen = true;
                    }
                    else if (IsIncomeField(mapping.Field))
                    {
                        recognizedIncomeTypeSeen = true;
                    }
                    else
                    {
                        recognizedBalanceSheetTypeSeen = true;
                    }

                    if (!item.TryGetProperty(typeName, out var values) ||
                        values.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    {
                        continue;
                    }

                    if (values.ValueKind != JsonValueKind.Array)
                    {
                        MarkMalformed(mapping.Field);
                        logger.LogWarning(
                            "Yahoo fundamentals-timeseries type {TypeName} is not an array for {Symbol}.",
                            SanitizeToken(typeName),
                            safeSymbol);
                        continue;
                    }

                    var entryIndex = 0;
                    foreach (var entry in values.EnumerateArray())
                    {
                        var currentIndex = entryIndex++;
                        if (entry.ValueKind != JsonValueKind.Object)
                        {
                            MarkMalformed(mapping.Field);
                            logger.LogWarning(
                                "Yahoo fundamentals-timeseries ignored a non-object entry for {TypeName} and {Symbol}.",
                                SanitizeToken(typeName),
                                safeSymbol);
                            continue;
                        }

                        if (!TryReadAsOfDate(entry, out var periodEndDate))
                        {
                            MarkMalformed(mapping.Field);
                            logger.LogWarning(
                                "Yahoo fundamentals-timeseries ignored an entry with an invalid asOfDate for {TypeName} and {Symbol}.",
                                SanitizeToken(typeName),
                                safeSymbol);
                            continue;
                        }

                        if (HasTimestampMismatch(timestamps, currentIndex, periodEndDate))
                        {
                            MarkMalformed(mapping.Field);
                            logger.LogWarning(
                                "Yahoo fundamentals-timeseries ignored {TypeName} for {Symbol} on {PeriodEndDate:yyyy-MM-dd}: timestamp disagrees with asOfDate.",
                                SanitizeToken(typeName),
                                safeSymbol,
                                periodEndDate);
                            continue;
                        }

                        if (!TryReadPeriodType(entry, out var reportedPeriodType) ||
                            !reportedPeriodType.Equals(mapping.ExpectedPeriodType, StringComparison.OrdinalIgnoreCase))
                        {
                            MarkMalformed(mapping.Field);
                            logger.LogWarning(
                                "Yahoo fundamentals-timeseries ignored an entry with an unexpected periodType for {TypeName} and {Symbol} on {PeriodEndDate:yyyy-MM-dd}.",
                                SanitizeToken(typeName),
                                safeSymbol,
                                periodEndDate);
                            continue;
                        }

                        if (!TryReadRawValue(entry, out var rawValue, out var rawWasMalformed))
                        {
                            if (rawWasMalformed)
                            {
                                MarkMalformed(mapping.Field);
                                logger.LogWarning(
                                    "Yahoo fundamentals-timeseries ignored a non-numeric reportedValue.raw for {TypeName} and {Symbol} on {PeriodEndDate:yyyy-MM-dd}.",
                                    SanitizeToken(typeName),
                                    safeSymbol,
                                    periodEndDate);
                            }

                            continue;
                        }

                        if (!TryReadCurrency(entry, out var currency))
                        {
                            MarkMalformed(mapping.Field);
                            logger.LogWarning(
                                "Yahoo fundamentals-timeseries ignored {TypeName} for {Symbol} on {PeriodEndDate:yyyy-MM-dd}: currencyCode is missing.",
                                SanitizeToken(typeName),
                                safeSymbol,
                                periodEndDate);
                            continue;
                        }

                        var key = new PeriodKey(mapping.PeriodType, periodEndDate.Date);
                        if (!accumulators.TryGetValue(key, out var accumulator))
                        {
                            accumulator = new PeriodAccumulator();
                            accumulators[key] = accumulator;
                        }

                        if (IsIncomeField(mapping.Field))
                        {
                            if (accumulator.TrySetIncomeCurrency(currency, out var incomeCurrencyConflict))
                            {
                                var incomeFieldLabel = mapping.Field == TimeseriesField.NormalizedEbitda
                                    ? "normalized EBITDA"
                                    : "operating income";
                                logger.LogWarning(
                                    "Yahoo fundamentals-timeseries detected conflicting currencies in one period for {Symbol} on {PeriodType}:{PeriodEndDate:yyyy-MM-dd}; {IncomeField} values are ignored.",
                                    safeSymbol,
                                    key.PeriodType,
                                    key.PeriodEndDate,
                                    incomeFieldLabel);
                                continue;
                            }

                            if (incomeCurrencyConflict || accumulator.HasIncomeCurrencyConflict)
                            {
                                continue;
                            }
                        }
                        else if (IsCashFlowField(mapping.Field))
                        {
                            if (accumulator.TrySetCashFlowCurrency(currency, out var cashFlowCurrencyConflict))
                            {
                                logger.LogWarning(
                                    "Yahoo fundamentals-timeseries detected conflicting currencies in one period for {Symbol} on {PeriodType}:{PeriodEndDate:yyyy-MM-dd}; cash flow values are ignored.",
                                    safeSymbol,
                                    key.PeriodType,
                                    key.PeriodEndDate);
                                continue;
                            }

                            if (cashFlowCurrencyConflict || accumulator.HasCashFlowCurrencyConflict)
                            {
                                continue;
                            }

                            if (accumulator.InvalidateIncomeForCurrencyMismatch(currency))
                            {
                                logger.LogWarning(
                                    "Yahoo fundamentals-timeseries detected conflicting currencies in one period for {Symbol} on {PeriodType}:{PeriodEndDate:yyyy-MM-dd}; operating income values are ignored.",
                                    safeSymbol,
                                    key.PeriodType,
                                    key.PeriodEndDate);
                            }
                        }
                        else
                        {
                            if (accumulator.TrySetBalanceCurrency(currency, out var balanceCurrencyConflict))
                            {
                                logger.LogWarning(
                                    "Yahoo fundamentals-timeseries detected conflicting currencies in one period for {Symbol} on {PeriodType}:{PeriodEndDate:yyyy-MM-dd}; the period is ignored.",
                                    safeSymbol,
                                    key.PeriodType,
                                    key.PeriodEndDate);
                                continue;
                            }

                            if (balanceCurrencyConflict || accumulator.HasBalanceCurrencyConflict)
                            {
                                continue;
                            }

                            if (accumulator.TryDiscardCashFlowForBalanceCurrencyMismatch())
                            {
                                logger.LogWarning(
                                    "Yahoo fundamentals-timeseries detected conflicting currencies in one period for {Symbol} on {PeriodType}:{PeriodEndDate:yyyy-MM-dd}; cash flow values are ignored.",
                                    safeSymbol,
                                    key.PeriodType,
                                    key.PeriodEndDate);
                            }

                            if (accumulator.InvalidateIncomeForCurrencyMismatch(currency))
                            {
                                logger.LogWarning(
                                    "Yahoo fundamentals-timeseries detected conflicting currencies in one period for {Symbol} on {PeriodType}:{PeriodEndDate:yyyy-MM-dd}; operating income values are ignored.",
                                    safeSymbol,
                                    key.PeriodType,
                                    key.PeriodEndDate);
                            }
                        }

                        if (accumulator.AddValue(mapping.Field, rawValue!.Value))
                        {
                            logger.LogWarning(
                                "Yahoo fundamentals-timeseries detected conflicting values for {Symbol} {PeriodType}:{PeriodEndDate:yyyy-MM-dd} field {Field}; the field is ignored.",
                                safeSymbol,
                                key.PeriodType,
                                key.PeriodEndDate,
                                mapping.Field);
                        }
                    }
                }
            }

            var periods = new List<YahooBalanceSheetPeriod>();
            foreach (var pair in accumulators)
            {
                var accumulator = pair.Value;
                if (accumulator.HasBalanceCurrencyConflict)
                {
                    continue;
                }

                var values = accumulator.BuildValues();
                if (!values.TotalAssets.HasValue &&
                    !values.TotalLiabilities.HasValue &&
                    !values.TotalDebt.HasValue &&
                    !values.OperatingCashFlow.HasValue &&
                    !values.CapitalExpenditures.HasValue &&
                    !values.FreeCashFlow.HasValue &&
                    !values.OperatingIncome.HasValue &&
                    !values.NormalizedEbitda.HasValue)
                {
                    continue;
                }

                periods.Add(new YahooBalanceSheetPeriod(
                    pair.Key.PeriodType,
                    pair.Key.PeriodEndDate,
                    accumulator.Currency!,
                    values.TotalAssets,
                    values.TotalLiabilities,
                    values.TotalDebt,
                    values.OperatingCashFlow,
                    values.CapitalExpenditures,
                    values.FreeCashFlow,
                    values.OperatingIncome,
                    values.NormalizedEbitda));
            }

            periods = periods
                .OrderByDescending(x => x.PeriodEndDate)
                .ThenByDescending(x => x.PeriodType)
                .ToList();

            YahooFundamentalsModuleStatus status;
            if (periods.Any(x => x.TotalAssets.HasValue && x.TotalLiabilities.HasValue))
            {
                status = YahooFundamentalsModuleStatus.Available;
            }
            else if (periods.Count > 0)
            {
                status = YahooFundamentalsModuleStatus.PartialData;
            }
            else if (!hadResultItems)
            {
                status = YahooFundamentalsModuleStatus.Empty;
            }
            else if (!recognizedTypeSeen)
            {
                status = malformedEntrySeen
                    ? YahooFundamentalsModuleStatus.Failed
                    : YahooFundamentalsModuleStatus.Missing;
            }
            else
            {
                status = malformedEntrySeen
                    ? YahooFundamentalsModuleStatus.Failed
                    : YahooFundamentalsModuleStatus.Empty;
            }

            var hasBalanceSheetValues = periods.Any(x =>
                x.TotalAssets.HasValue ||
                x.TotalLiabilities.HasValue ||
                x.TotalDebt.HasValue);
            var hasCompleteBalanceSheetValue = periods.Any(x =>
                x.TotalAssets.HasValue &&
                x.TotalLiabilities.HasValue);
            var balanceSheetStatus = ResolveCategoryStatus(
                hasBalanceSheetValues,
                hasCompleteBalanceSheetValue,
                recognizedBalanceSheetTypeSeen,
                malformedBalanceSheetEntrySeen || malformedUnclassifiedEntrySeen,
                hadResultItems);

            var hasCashFlowValues = periods.Any(x =>
                x.OperatingCashFlow.HasValue ||
                x.CapitalExpenditures.HasValue ||
                x.FreeCashFlow.HasValue);
            var hasCompleteCashFlowValue = periods.Any(x =>
                x.FreeCashFlow.HasValue ||
                (x.OperatingCashFlow.HasValue && x.CapitalExpenditures.HasValue));
            var cashFlowStatus = ResolveCategoryStatus(
                hasCashFlowValues,
                hasCompleteCashFlowValue,
                recognizedCashFlowTypeSeen,
                malformedCashFlowEntrySeen || malformedUnclassifiedEntrySeen,
                hadResultItems);

            var hasOperatingIncomeValues = periods.Any(x => x.OperatingIncome.HasValue);
            var operatingIncomeStatus = ResolveCategoryStatus(
                hasOperatingIncomeValues,
                hasOperatingIncomeValues,
                recognizedIncomeTypeSeen,
                malformedIncomeEntrySeen || malformedUnclassifiedEntrySeen,
                hadResultItems);

            var hasEbitdaValues = periods.Any(x => x.NormalizedEbitda.HasValue);
            var ebitdaStatus = ResolveCategoryStatus(
                hasEbitdaValues,
                hasEbitdaValues,
                recognizedEbitdaTypeSeen,
                malformedEbitdaEntrySeen || malformedUnclassifiedEntrySeen,
                hadResultItems);

            return new YahooBalanceSheetTimeseriesResult(
                periods,
                status,
                balanceSheetStatus,
                cashFlowStatus,
                operatingIncomeStatus,
                ebitdaStatus);
        }
    }

    private static YahooFundamentalsModuleStatus ResolveCategoryStatus(
        bool hasAnyValue,
        bool hasCompleteValue,
        bool recognizedTypeSeen,
        bool malformedEntrySeen,
        bool hadResultItems)
    {
        if (hasAnyValue)
        {
            return hasCompleteValue
                ? YahooFundamentalsModuleStatus.Available
                : YahooFundamentalsModuleStatus.PartialData;
        }

        if (!hadResultItems)
        {
            return YahooFundamentalsModuleStatus.Empty;
        }

        if (!recognizedTypeSeen)
        {
            return malformedEntrySeen
                ? YahooFundamentalsModuleStatus.Failed
                : YahooFundamentalsModuleStatus.Missing;
        }

        return malformedEntrySeen
            ? YahooFundamentalsModuleStatus.Failed
            : YahooFundamentalsModuleStatus.Empty;
    }

    private static List<string> GetTypeNames(JsonElement item, out bool missingMetaType)
    {
        missingMetaType = false;
        var typeNames = new List<string>();
        if (!item.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object)
        {
            missingMetaType = true;
            return typeNames;
        }

        if (!meta.TryGetProperty("type", out var typeElement))
        {
            missingMetaType = true;
            return typeNames;
        }

        if (typeElement.ValueKind == JsonValueKind.String)
        {
            var singleType = typeElement.GetString();
            if (!string.IsNullOrWhiteSpace(singleType))
            {
                typeNames.Add(singleType);
            }
        }
        else if (typeElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in typeElement.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String)
                {
                    var typeName = entry.GetString();
                    if (!string.IsNullOrWhiteSpace(typeName))
                    {
                        typeNames.Add(typeName);
                    }
                }
            }
        }

        if (typeNames.Count == 0)
        {
            missingMetaType = true;
        }

        return typeNames;
    }

    private static bool TryReadAsOfDate(JsonElement entry, out DateTime periodEndDate)
    {
        periodEndDate = default;
        if (!entry.TryGetProperty("asOfDate", out var dateElement) ||
            dateElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var text = dateElement.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (DateTime.TryParseExact(
                text,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var exactDate))
        {
            periodEndDate = exactDate.Date;
            return true;
        }

        return DateTime.TryParse(
                   text,
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                   out var parsedDate) &&
               parsedDate.Year is >= 1900 and <= 2200 &&
               (periodEndDate = parsedDate.Date) != default;
    }

    private static bool HasTimestampMismatch(JsonElement? timestamps, int index, DateTime periodEndDate)
    {
        if (timestamps is null ||
            index < 0 ||
            index >= timestamps.Value.GetArrayLength())
        {
            return false;
        }

        var timestamp = timestamps.Value[index];
        if (timestamp.ValueKind != JsonValueKind.Number ||
            !timestamp.TryGetInt64(out var unixSeconds) ||
            unixSeconds <= 0)
        {
            return false;
        }

        DateTime timestampUtc;
        try
        {
            timestampUtc = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
        }
        catch (ArgumentOutOfRangeException)
        {
            return true;
        }

        return timestampUtc.Date != periodEndDate.Date;
    }

    private static bool TryReadPeriodType(JsonElement entry, out string periodType)
    {
        periodType = string.Empty;
        if (!entry.TryGetProperty("periodType", out var periodTypeElement) ||
            periodTypeElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var value = periodTypeElement.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        periodType = value;
        return true;
    }

    private static bool TryReadRawValue(JsonElement entry, out decimal? rawValue, out bool malformed)
    {
        rawValue = null;
        malformed = false;
        if (!entry.TryGetProperty("reportedValue", out var reportedValue) ||
            reportedValue.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return false;
        }

        if (reportedValue.ValueKind != JsonValueKind.Object ||
            !reportedValue.TryGetProperty("raw", out var rawElement) ||
            rawElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return false;
        }

        if (TryParseDecimal(rawElement, out var value))
        {
            rawValue = value;
            return true;
        }

        malformed = true;
        return false;
    }

    private static bool TryParseDecimal(JsonElement element, out decimal value)
    {
        value = 0m;
        if (element.ValueKind == JsonValueKind.Number)
        {
            if (element.TryGetDecimal(out value))
            {
                return true;
            }

            return decimal.TryParse(
                element.GetRawText(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString();
            return !string.IsNullOrWhiteSpace(text) &&
                   decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        return false;
    }

    private static bool TryReadCurrency(JsonElement entry, out string currency)
    {
        currency = string.Empty;
        if (!entry.TryGetProperty("currencyCode", out var currencyElement) ||
            currencyElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var value = CurrencyCodeNormalizer.Normalize(currencyElement.GetString());
        if (value is null)
        {
            return false;
        }

        currency = value;
        return true;
    }

    private static string SanitizeToken(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "none";
        }

        var sanitized = value.Replace('\r', '_').Replace('\n', '_');
        return sanitized.Length <= 80 ? sanitized : sanitized[..80];
    }

    private sealed class PeriodAccumulator
    {
        private readonly Dictionary<TimeseriesField, FieldAccumulator> _fields = new();

        public string? BalanceCurrency { get; private set; }

        public string? CashFlowCurrency { get; private set; }

        public string? IncomeCurrency { get; private set; }

        public bool HasBalanceCurrencyConflict { get; private set; }

        public bool HasCashFlowCurrencyConflict { get; private set; }

        public bool HasIncomeCurrencyConflict { get; private set; }

        public string? Currency
        {
            get
            {
                if (HasBalanceCurrencyConflict)
                {
                    return null;
                }

                if (BalanceCurrency is not null)
                {
                    return BalanceCurrency;
                }

                if (!HasCashFlowCurrencyConflict && CashFlowCurrency is not null)
                {
                    return CashFlowCurrency;
                }

                if (!HasIncomeCurrencyConflict && IncomeCurrency is not null)
                {
                    return IncomeCurrency;
                }

                return null;
            }
        }

        public bool TrySetBalanceCurrency(string currency, out bool conflictDetected)
        {
            conflictDetected = false;
            if (HasBalanceCurrencyConflict)
            {
                return false;
            }

            if (BalanceCurrency is null)
            {
                BalanceCurrency = currency;
                return false;
            }

            if (!BalanceCurrency.Equals(currency, StringComparison.Ordinal))
            {
                HasBalanceCurrencyConflict = true;
                conflictDetected = true;
                return true;
            }

            return false;
        }

        public bool TrySetCashFlowCurrency(string currency, out bool conflictDetected)
        {
            conflictDetected = false;
            if (HasCashFlowCurrencyConflict)
            {
                return false;
            }

            if (BalanceCurrency is not null &&
                !BalanceCurrency.Equals(currency, StringComparison.Ordinal))
            {
                HasCashFlowCurrencyConflict = true;
                conflictDetected = true;
                return true;
            }

            if (CashFlowCurrency is null)
            {
                CashFlowCurrency = currency;
                return false;
            }

            if (!CashFlowCurrency.Equals(currency, StringComparison.Ordinal))
            {
                HasCashFlowCurrencyConflict = true;
                conflictDetected = true;
                return true;
            }

            return false;
        }

        public bool TrySetIncomeCurrency(string currency, out bool conflictDetected)
        {
            conflictDetected = false;
            if (HasIncomeCurrencyConflict)
            {
                return false;
            }

            if (BalanceCurrency is not null &&
                !BalanceCurrency.Equals(currency, StringComparison.Ordinal))
            {
                HasIncomeCurrencyConflict = true;
                conflictDetected = true;
                return true;
            }

            if (!HasCashFlowCurrencyConflict &&
                CashFlowCurrency is not null &&
                !CashFlowCurrency.Equals(currency, StringComparison.Ordinal))
            {
                HasIncomeCurrencyConflict = true;
                conflictDetected = true;
                return true;
            }

            if (IncomeCurrency is null)
            {
                IncomeCurrency = currency;
                return false;
            }

            if (!IncomeCurrency.Equals(currency, StringComparison.Ordinal))
            {
                HasIncomeCurrencyConflict = true;
                conflictDetected = true;
                return true;
            }

            return false;
        }

        public bool InvalidateIncomeForCurrencyMismatch(string currency)
        {
            if (HasIncomeCurrencyConflict ||
                IncomeCurrency is null ||
                IncomeCurrency.Equals(currency, StringComparison.Ordinal))
            {
                return false;
            }

            HasIncomeCurrencyConflict = true;
            return true;
        }

        public bool TryDiscardCashFlowForBalanceCurrencyMismatch()
        {
            if (HasCashFlowCurrencyConflict ||
                BalanceCurrency is null ||
                CashFlowCurrency is null)
            {
                return false;
            }

            if (BalanceCurrency.Equals(CashFlowCurrency, StringComparison.Ordinal))
            {
                return false;
            }

            HasCashFlowCurrencyConflict = true;
            return true;
        }

        public bool AddValue(TimeseriesField field, decimal value)
        {
            if (!_fields.TryGetValue(field, out var accumulator))
            {
                accumulator = new FieldAccumulator();
                _fields[field] = accumulator;
            }

            return accumulator.Add(value);
        }

        public (
            decimal? TotalAssets,
            decimal? TotalLiabilities,
            decimal? TotalDebt,
            decimal? OperatingCashFlow,
            decimal? CapitalExpenditures,
            decimal? FreeCashFlow,
            decimal? OperatingIncome,
            decimal? NormalizedEbitda) BuildValues() =>
            (GetValue(TimeseriesField.TotalAssets),
             GetValue(TimeseriesField.TotalLiabilities),
             GetValue(TimeseriesField.TotalDebt),
             GetValue(TimeseriesField.OperatingCashFlow),
             GetValue(TimeseriesField.CapitalExpenditures),
             GetValue(TimeseriesField.FreeCashFlow),
             GetValue(TimeseriesField.OperatingIncome),
             GetValue(TimeseriesField.NormalizedEbitda));

        private decimal? GetValue(TimeseriesField field)
        {
            if (IsCashFlowField(field) && HasCashFlowCurrencyConflict)
            {
                return null;
            }

            if (IsIncomeField(field) && HasIncomeCurrencyConflict)
            {
                return null;
            }

            return _fields.TryGetValue(field, out var accumulator) && !accumulator.Conflicted
                ? accumulator.Value
                : null;
        }
    }

    private sealed class FieldAccumulator
    {
        public decimal? Value { get; private set; }

        public bool Conflicted { get; private set; }

        public bool Add(decimal value)
        {
            if (Conflicted)
            {
                return false;
            }

            if (!Value.HasValue)
            {
                Value = value;
                return false;
            }

            if (Value.Value != value)
            {
                Value = null;
                Conflicted = true;
                return true;
            }

            return false;
        }
    }
}
