using System.Globalization;
using System.Net;
using System.Diagnostics;
using System.Text.Json;
using FinanceApp.Core.Models;
using Microsoft.AspNetCore.Http;

namespace FinanceApp.API.Services;

public interface IYahooFundamentalsService
{
    Task<YahooFundamentalsResult> GetFundamentalsAsync(string symbol, CancellationToken cancellationToken = default);
}

public sealed record YahooFundamentalsResult(
    CompanyFundamentalsSnapshot? Snapshot,
    int StatusCode,
    string? ErrorMessage,
    YahooFundamentalsFailureCategory FailureCategory = YahooFundamentalsFailureCategory.None,
    bool IsComplete = false,
    YahooFundamentalsModuleReport? ModuleReport = null)
{
    public bool IsSuccess => Snapshot is not null;

    public static YahooFundamentalsResult Success(
        CompanyFundamentalsSnapshot snapshot,
        bool? isComplete = null,
        YahooFundamentalsModuleReport? moduleReport = null) =>
        new(
            snapshot,
            StatusCodes.Status200OK,
            null,
            YahooFundamentalsFailureCategory.None,
            isComplete ?? moduleReport?.IsComplete ?? FundamentalsCompleteness.IsComplete(snapshot),
            moduleReport);

    public static YahooFundamentalsResult Failure(
        int statusCode,
        string errorMessage,
        YahooFundamentalsFailureCategory failureCategory = YahooFundamentalsFailureCategory.ProviderRequestFailed) =>
        new(null, statusCode, errorMessage, failureCategory, false);
}

public enum YahooFundamentalsFailureCategory
{
    None = 0,
    ProviderUnauthorized,
    ProviderForbidden,
    ProviderNotFound,
    ProviderRateLimited,
    ProviderServerError,
    ProviderRequestFailed,
    ProviderTimeout,
    InvalidProviderResponse,
    ProviderConsentFailure,
    SessionInitializationFailed
}

public sealed class YahooFundamentalsService : IYahooFundamentalsService
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan RetryBaseDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RetryMaxDelay = TimeSpan.FromSeconds(20);
    private const string ProviderName = "Yahoo Finance";
    private const string Modules =
        "summaryDetail,financialData,defaultKeyStatistics,incomeStatementHistory,incomeStatementHistoryQuarterly,earningsHistory,earningsTrend,cashflowStatementHistory,cashflowStatementHistoryQuarterly,balanceSheetHistory,balanceSheetHistoryQuarterly,calendarEvents";
    private static readonly string[] RequestedModules = Modules.Split(',');

    private readonly IYahooRequestCoordinator _yahooRequestCoordinator;
    private readonly IYahooSessionService _yahooSessionService;
    private readonly ILogger<YahooFundamentalsService> _logger;
    private readonly TimeProvider _timeProvider;

    public YahooFundamentalsService(
        IYahooRequestCoordinator yahooRequestCoordinator,
        IYahooSessionService yahooSessionService,
        ILogger<YahooFundamentalsService> logger,
        TimeProvider? timeProvider = null)
    {
        _yahooRequestCoordinator = yahooRequestCoordinator;
        _yahooSessionService = yahooSessionService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<YahooFundamentalsResult> GetFundamentalsAsync(string symbol, CancellationToken cancellationToken = default)
    {
        var safeSymbol = SanitizeForLog(symbol);
        var requestLabel = $"fundamentals:{safeSymbol}";
        var startedAt = _timeProvider.GetTimestamp();

        try
        {
            var initialSession = await _yahooSessionService.GetSessionAsync(cancellationToken);
            if (!initialSession.IsSuccess || initialSession.Session is null)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals session initialization failed for {Symbol}; category={Category} status={StatusCode}.",
                    safeSymbol,
                    initialSession.FailureCategory,
                    initialSession.StatusCode);
                return MapSessionFailure(initialSession);
            }

            var activeSession = initialSession.Session;
            var response = await SendQuoteSummaryAsync(symbol, requestLabel, activeSession, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized && IsUnauthorizedOrInvalidCrumb(response.Content))
            {
                await _yahooSessionService.InvalidateSessionAsync(cancellationToken);
                var refreshedSession = await _yahooSessionService.GetSessionAsync(cancellationToken);
                if (!refreshedSession.IsSuccess || refreshedSession.Session is null)
                {
                    return MapSessionFailure(refreshedSession);
                }

                activeSession = refreshedSession.Session;
                response = await SendQuoteSummaryAsync(symbol, requestLabel, activeSession, cancellationToken);
                if (response.StatusCode == HttpStatusCode.Unauthorized && IsUnauthorizedOrInvalidCrumb(response.Content))
                {
                    _logger.LogWarning(
                        "Yahoo fundamentals request failed for {Symbol}; status={StatusCode}; sessionRefresh=failed-second-401.",
                        safeSymbol,
                        (int)response.StatusCode);
                    return YahooFundamentalsResult.Failure(
                        StatusCodes.Status502BadGateway,
                        "Fundamentals provider authorization failed.",
                        YahooFundamentalsFailureCategory.ProviderUnauthorized);
                }
            }

            var parsedError = TryParseYahooErrorEnvelope(response.Content);
            if (response.IsRateLimited)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals request rate limit exceeded for {Symbol}; cooldownUntilUtc={CooldownUntilUtc}.",
                    safeSymbol,
                    response.CooldownUntilUtc);
                return YahooFundamentalsResult.Failure(
                    StatusCodes.Status429TooManyRequests,
                    "Fundamentals provider rate limit exceeded.",
                    YahooFundamentalsFailureCategory.ProviderRateLimited);
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals request failed for {Symbol}: status={StatusCode} providerCode={ProviderCode}.",
                    safeSymbol,
                    (int)response.StatusCode,
                    parsedError?.Code);
                return MapFailureResponse(response.StatusCode);
            }

            if (string.IsNullOrWhiteSpace(response.Content))
            {
                _logger.LogWarning("Yahoo fundamentals returned empty response for {Symbol}.", safeSymbol);
                return YahooFundamentalsResult.Failure(
                    StatusCodes.Status502BadGateway,
                    "Fundamentals provider returned an invalid response.",
                    YahooFundamentalsFailureCategory.InvalidProviderResponse);
            }

            var timeseriesResult = await FetchBalanceSheetTimeseriesAsync(symbol, safeSymbol, activeSession, cancellationToken);
            return ParseFundamentals(symbol, response.Content, _timeProvider, timeseriesResult);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Yahoo fundamentals request timed out for {Symbol}; exceptionType={ExceptionType}.",
                safeSymbol,
                ex.GetType().Name);
            return YahooFundamentalsResult.Failure(
                StatusCodes.Status504GatewayTimeout,
                "Fundamentals provider request timed out.",
                YahooFundamentalsFailureCategory.ProviderTimeout);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(
                "Yahoo fundamentals request failed for {Symbol}; httpRequestError={RequestError}.",
                safeSymbol,
                ex.HttpRequestError);
            return YahooFundamentalsResult.Failure(
                StatusCodes.Status502BadGateway,
                "Fundamentals provider request failed.",
                YahooFundamentalsFailureCategory.ProviderRequestFailed);
        }
        finally
        {
            var elapsedMs = _timeProvider.GetElapsedTime(startedAt).TotalMilliseconds;
            _logger.LogInformation("Yahoo fundamentals finished for {Symbol}; durationMs={DurationMs}.", safeSymbol, (int)elapsedMs);
        }
    }

    private async Task<YahooHttpResponse> SendQuoteSummaryAsync(
        string symbol,
        string requestLabel,
        YahooSession session,
        CancellationToken cancellationToken)
    {
        var url = BuildQuoteSummaryUrl(symbol, session.Crumb);
        return await _yahooRequestCoordinator.GetAsync(
            url,
            requestLabel,
            new YahooRequestExecutionOptions(
                MaxAttempts,
                RetryBaseDelay,
                RetryMaxDelay,
                null,
                ContainsSensitiveQueryParameters: true),
            cancellationToken,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Cookie"] = session.CookieHeader
            });
    }

    private static string BuildQuoteSummaryUrl(string symbol, string crumb) =>
        $"https://query2.finance.yahoo.com/v10/finance/quoteSummary/{Uri.EscapeDataString(symbol)}?modules={Uri.EscapeDataString(Modules)}&crumb={Uri.EscapeDataString(crumb)}";

    private async Task<YahooBalanceSheetTimeseriesResult> FetchBalanceSheetTimeseriesAsync(
        string symbol,
        string safeSymbol,
        YahooSession session,
        CancellationToken cancellationToken)
    {
        var requestLabel = $"fundamentals-timeseries:{safeSymbol}";
        try
        {
            var url = BuildTimeseriesUrl(symbol, session.Crumb, _timeProvider.GetUtcNow());
            var response = await _yahooRequestCoordinator.GetAsync(
                url,
                requestLabel,
                new YahooRequestExecutionOptions(
                    MaxAttempts,
                    RetryBaseDelay,
                    RetryMaxDelay,
                    null,
                    ContainsSensitiveQueryParameters: true),
                cancellationToken,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Cookie"] = session.CookieHeader
                });

            if (response.IsRateLimited)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals-timeseries rate limit exceeded for {Symbol}; cooldownUntilUtc={CooldownUntilUtc}; legacy fundamentals data preserved.",
                    safeSymbol,
                    response.CooldownUntilUtc);
                return YahooBalanceSheetTimeseriesResult.Failure("Timeseries provider rate limit exceeded.");
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals-timeseries request failed for {Symbol}; status={StatusCode}; legacy fundamentals data preserved.",
                    safeSymbol,
                    (int)response.StatusCode);
                return YahooBalanceSheetTimeseriesResult.Failure(
                    $"Timeseries provider returned HTTP {(int)response.StatusCode}.");
            }

            if (string.IsNullOrWhiteSpace(response.Content))
            {
                _logger.LogWarning(
                    "Yahoo fundamentals-timeseries returned an empty response for {Symbol}; legacy fundamentals data preserved.",
                    safeSymbol);
                return YahooBalanceSheetTimeseriesResult.Failure("Empty timeseries response.");
            }

            var parsed = YahooFundamentalsTimeseriesParser.Parse(response.Content, safeSymbol, _logger);
            if (parsed.BalanceSheetStatus == YahooFundamentalsModuleStatus.Failed)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals-timeseries returned unusable Balance Sheet data for {Symbol}; legacy fundamentals data preserved.",
                    safeSymbol);
            }

            if (parsed.CashFlowStatus == YahooFundamentalsModuleStatus.Failed)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals-timeseries returned unusable Cash Flow data for {Symbol}; Balance Sheet data is preserved.",
                    safeSymbol);
            }

            return parsed;
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Yahoo fundamentals-timeseries request timed out for {Symbol}; exceptionType={ExceptionType}; legacy fundamentals data preserved.",
                safeSymbol,
                ex.GetType().Name);
            return YahooBalanceSheetTimeseriesResult.Failure("Timeseries provider request timed out.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(
                "Yahoo fundamentals-timeseries request failed for {Symbol}; httpRequestError={RequestError}; legacy fundamentals data preserved.",
                safeSymbol,
                ex.HttpRequestError);
            return YahooBalanceSheetTimeseriesResult.Failure("Timeseries provider request failed.");
        }
    }

    private static string BuildTimeseriesUrl(string symbol, string crumb, DateTimeOffset nowUtc)
    {
        var period1 = nowUtc.AddYears(-10).ToUnixTimeSeconds();
        var period2 = nowUtc.AddDays(2).ToUnixTimeSeconds();
        var escapedSymbol = Uri.EscapeDataString(symbol);
        return $"{YahooFundamentalsTimeseries.UrlBase}{escapedSymbol}" +
               $"?symbol={escapedSymbol}" +
               $"&type={YahooFundamentalsTimeseries.RequestedTypesCsv}" +
               $"&period1={period1}" +
               $"&period2={period2}" +
               $"&merge=false" +
               $"&crumb={Uri.EscapeDataString(crumb)}";
    }

    private static bool IsUnauthorizedOrInvalidCrumb(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return false;
        }

        var parsed = TryParseYahooErrorEnvelope(payload);
        if (parsed?.Code?.Equals("Unauthorized", StringComparison.OrdinalIgnoreCase) == true)
        {
            return true;
        }

        return payload.IndexOf("Invalid Crumb", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static YahooProviderError? TryParseYahooErrorEnvelope(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.TryGetProperty("finance", out var finance) &&
                finance.TryGetProperty("error", out var error))
            {
                return new YahooProviderError(
                    error.TryGetProperty("code", out var code) ? code.GetString() : null,
                    error.TryGetProperty("description", out var description) ? description.GetString() : null);
            }
        }
        catch (JsonException)
        {
            // ignored
        }

        return null;
    }

    private static YahooFundamentalsResult MapSessionFailure(YahooSessionAcquisitionResult sessionResult) =>
        sessionResult.FailureCategory switch
        {
            YahooSessionFailureCategory.Timeout => YahooFundamentalsResult.Failure(
                sessionResult.StatusCode,
                sessionResult.ErrorMessage,
                YahooFundamentalsFailureCategory.ProviderTimeout),
            YahooSessionFailureCategory.RateLimited => YahooFundamentalsResult.Failure(
                sessionResult.StatusCode,
                sessionResult.ErrorMessage,
                YahooFundamentalsFailureCategory.ProviderRateLimited),
            YahooSessionFailureCategory.Unauthorized => YahooFundamentalsResult.Failure(
                sessionResult.StatusCode,
                sessionResult.ErrorMessage,
                YahooFundamentalsFailureCategory.ProviderUnauthorized),
            YahooSessionFailureCategory.Forbidden => YahooFundamentalsResult.Failure(
                sessionResult.StatusCode,
                sessionResult.ErrorMessage,
                YahooFundamentalsFailureCategory.ProviderForbidden),
            YahooSessionFailureCategory.NotFound => YahooFundamentalsResult.Failure(
                sessionResult.StatusCode,
                sessionResult.ErrorMessage,
                YahooFundamentalsFailureCategory.ProviderNotFound),
            YahooSessionFailureCategory.ConsentFailure => YahooFundamentalsResult.Failure(
                sessionResult.StatusCode,
                sessionResult.ErrorMessage,
                YahooFundamentalsFailureCategory.ProviderConsentFailure),
            _ => YahooFundamentalsResult.Failure(
                sessionResult.StatusCode,
                sessionResult.ErrorMessage,
                YahooFundamentalsFailureCategory.SessionInitializationFailed)
        };

    private static YahooFundamentalsResult MapFailureResponse(HttpStatusCode statusCode) =>
        statusCode switch
        {
            HttpStatusCode.Unauthorized => YahooFundamentalsResult.Failure(
                StatusCodes.Status502BadGateway,
                "Fundamentals provider authorization failed.",
                YahooFundamentalsFailureCategory.ProviderUnauthorized),
            HttpStatusCode.Forbidden => YahooFundamentalsResult.Failure(
                StatusCodes.Status502BadGateway,
                "Fundamentals provider access is forbidden.",
                YahooFundamentalsFailureCategory.ProviderForbidden),
            HttpStatusCode.NotFound => YahooFundamentalsResult.Failure(
                StatusCodes.Status502BadGateway,
                "Fundamentals provider endpoint not found.",
                YahooFundamentalsFailureCategory.ProviderNotFound),
            HttpStatusCode.TooManyRequests => YahooFundamentalsResult.Failure(
                StatusCodes.Status429TooManyRequests,
                "Fundamentals provider rate limit exceeded.",
                YahooFundamentalsFailureCategory.ProviderRateLimited),
            var status when (int)status >= 500 => YahooFundamentalsResult.Failure(
                StatusCodes.Status502BadGateway,
                "Fundamentals provider request failed.",
                YahooFundamentalsFailureCategory.ProviderServerError),
            _ => YahooFundamentalsResult.Failure(
                StatusCodes.Status502BadGateway,
                "Fundamentals provider request failed.",
                YahooFundamentalsFailureCategory.ProviderRequestFailed)
        };

    private YahooFundamentalsResult ParseFundamentals(
        string symbol,
        string payload,
        TimeProvider timeProvider,
        YahooBalanceSheetTimeseriesResult timeseriesResult)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (!TryGetQuoteSummaryResult(document.RootElement, out var result))
            {
                return YahooFundamentalsResult.Failure(
                    StatusCodes.Status502BadGateway,
                    "Fundamentals provider returned an invalid response.",
                    YahooFundamentalsFailureCategory.InvalidProviderResponse);
            }

            var fetchedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
            var legacyPeriods = BuildPeriods(result, fetchedAtUtc);
            var earningsEvents = BuildEarningsEvents(result, fetchedAtUtc);
            var moduleReport = AssessFundamentalsModules(result, timeseriesResult);

            var summaryDetail = GetModule(result, "summaryDetail");
            var financialData = GetModule(result, "financialData");
            var defaultKeyStatistics = GetModule(result, "defaultKeyStatistics");

            // Income-statement TTM is calculated from the legacy period set only.
            // Timeseries-only Cash Flow or Balance Sheet periods must never change or
            // null out Revenue, Net Income, EBITDA or Operating Income TTM.
            var revenueTtm = TtmCalculator.Calculate(legacyPeriods, x => x.Revenue, fetchedAtUtc);
            var netIncomeTtm = TtmCalculator.Calculate(legacyPeriods, x => x.NetIncome, fetchedAtUtc);
            var ebitdaTtm = TtmCalculator.Calculate(legacyPeriods, x => x.Ebitda, fetchedAtUtc);
            var operatingIncomeTtm = TtmCalculator.Calculate(legacyPeriods, x => x.OperatingIncome, fetchedAtUtc);

            var periods = MergeTimeseriesPeriods(
                legacyPeriods,
                timeseriesResult.Periods,
                fetchedAtUtc,
                SanitizeForLog(symbol));

            var latestBalancePeriod = SelectLatestBalancePeriod(periods);
            var snapshotCurrency =
                GetOptionalString(summaryDetail, "currency")
                ?? GetOptionalString(financialData, "financialCurrency")
                ?? GetOptionalString(defaultKeyStatistics, "financialCurrency");

            // FCF TTM is calculated exclusively from periods that actually carry
            // Cash Flow indicators. Balance Sheet-only periods cannot interfere with it,
            // and periods in an incompatible currency are never mixed into the snapshot.
            var freeCashFlowTtm = CalculateFreeCashFlowTtm(
                periods,
                snapshotCurrency,
                fetchedAtUtc,
                SanitizeForLog(symbol));

            // financialData carries trailing figures in financialCurrency. Only use
            // them as a fallback when that currency is compatible with Snapshot.Currency;
            // never convert or silently relabel a different reporting currency.
            var financialDataCurrency = GetOptionalString(financialData, "financialCurrency");
            var canUseFinancialDataSnapshotValues =
                IsFinancialDataCurrencyCompatible(financialDataCurrency, snapshotCurrency);
            var rawFinancialDataRevenue = GetRawDecimal(financialData, "totalRevenue");
            var rawFinancialDataEbitda = GetRawDecimal(financialData, "ebitda");
            var rawFinancialDataFreeCashFlow = GetRawDecimal(financialData, "freeCashflow");
            if (!canUseFinancialDataSnapshotValues &&
                (rawFinancialDataRevenue.HasValue ||
                 rawFinancialDataEbitda.HasValue ||
                 rawFinancialDataFreeCashFlow.HasValue))
            {
                _logger.LogWarning(
                    "Yahoo fundamentals financialData indicators omitted for {Symbol}: snapshotCurrency={SnapshotCurrency} financialCurrency={FinancialCurrency}; no currency conversion is applied.",
                    SanitizeForLog(symbol),
                    snapshotCurrency ?? "none",
                    financialDataCurrency ?? "none");
            }

            var (financialDataRevenue, financialDataEbitda, financialDataFreeCashFlow) =
                ApplyFinancialDataCurrencyCompatibility(
                    financialDataCurrency,
                    snapshotCurrency,
                    rawFinancialDataRevenue,
                    rawFinancialDataEbitda,
                    rawFinancialDataFreeCashFlow);

            if (revenueTtm.HasValue && financialDataRevenue.HasValue && revenueTtm.Value != financialDataRevenue.Value)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals financialData totalRevenue differs from calculated TTM for {Symbol}; calculated TTM is preserved.",
                    SanitizeForLog(symbol));
            }
            if (ebitdaTtm.HasValue && financialDataEbitda.HasValue && ebitdaTtm.Value != financialDataEbitda.Value)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals financialData ebitda differs from calculated TTM for {Symbol}; calculated TTM is preserved.",
                    SanitizeForLog(symbol));
            }
            if (freeCashFlowTtm.HasValue && financialDataFreeCashFlow.HasValue && freeCashFlowTtm.Value != financialDataFreeCashFlow.Value)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals financialData freeCashflow differs from calculated TTM for {Symbol}; calculated TTM is preserved.",
                    SanitizeForLog(symbol));
            }

            revenueTtm ??= financialDataRevenue;
            ebitdaTtm ??= financialDataEbitda;
            freeCashFlowTtm ??= financialDataFreeCashFlow;
            var useBalanceSheetForSnapshot =
                !string.IsNullOrWhiteSpace(snapshotCurrency) &&
                latestBalancePeriod is not null &&
                !string.IsNullOrWhiteSpace(latestBalancePeriod.ReportedCurrency) &&
                snapshotCurrency.Equals(latestBalancePeriod.ReportedCurrency, StringComparison.OrdinalIgnoreCase);
            if (latestBalancePeriod is not null && !useBalanceSheetForSnapshot)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals snapshot balance sheet aggregates omitted for {Symbol} {PeriodType}:{PeriodEndDate:yyyy-MM-dd}: snapshotCurrency={SnapshotCurrency} balanceCurrency={BalanceCurrency}.",
                    SanitizeForLog(symbol),
                    latestBalancePeriod.PeriodType,
                    latestBalancePeriod.PeriodEndDate,
                    snapshotCurrency ?? "none",
                    string.IsNullOrWhiteSpace(latestBalancePeriod.ReportedCurrency)
                        ? "none"
                        : latestBalancePeriod.ReportedCurrency);
            }

            var snapshot = new CompanyFundamentalsSnapshot
            {
                SourceSymbol = symbol,
                MarketCap = GetRawDecimal(summaryDetail, "marketCap"),
                EnterpriseValue = GetRawDecimal(defaultKeyStatistics, "enterpriseValue") ?? GetRawDecimal(summaryDetail, "enterpriseValue"),
                TotalDebt = GetRawDecimal(financialData, "totalDebt"),
                CashAndEquivalents = GetRawDecimal(financialData, "totalCash"),
                RevenueTtm = revenueTtm,
                NetIncomeTtm = netIncomeTtm,
                EbitdaTtm = ebitdaTtm,
                OperatingIncomeTtm = operatingIncomeTtm,
                FreeCashFlowTtm = freeCashFlowTtm,
                TotalAssets = useBalanceSheetForSnapshot ? latestBalancePeriod!.TotalAssets : null,
                TotalLiabilities = useBalanceSheetForSnapshot ? latestBalancePeriod!.TotalLiabilities : null,
                PeRatio = GetRawDecimal(summaryDetail, "trailingPE"),
                ForwardPeRatio = GetRawDecimal(summaryDetail, "forwardPE"),
                PbRatio = GetRawDecimal(summaryDetail, "priceToBook") ?? GetRawDecimal(defaultKeyStatistics, "priceToBook"),
                DividendYield = GetRawDecimal(summaryDetail, "dividendYield"),
                Currency = snapshotCurrency,
                Source = ProviderName,
                AsOfDate = ResolveAsOfDate(periods, earningsEvents),
                FetchedAtUtc = fetchedAtUtc,
                Periods = periods,
                EarningsEvents = earningsEvents
            };

            if (!HasMeaningfulFundamentalsData(snapshot))
            {
                return YahooFundamentalsResult.Failure(
                    StatusCodes.Status502BadGateway,
                    "Fundamentals provider returned an empty or incomplete response.",
                    YahooFundamentalsFailureCategory.InvalidProviderResponse);
            }

            return YahooFundamentalsResult.Success(snapshot, moduleReport.IsComplete, moduleReport);
        }
        catch (JsonException)
        {
            return YahooFundamentalsResult.Failure(
                StatusCodes.Status502BadGateway,
                "Fundamentals provider returned an invalid response.",
                YahooFundamentalsFailureCategory.InvalidProviderResponse);
        }
    }

    internal static bool IsFinancialDataCurrencyCompatible(
        string? financialDataCurrency,
        string? snapshotCurrency) =>
        string.IsNullOrWhiteSpace(financialDataCurrency) ||
        (!string.IsNullOrWhiteSpace(snapshotCurrency) &&
         financialDataCurrency.Equals(snapshotCurrency, StringComparison.OrdinalIgnoreCase));

    internal static (decimal? RevenueTtm, decimal? EbitdaTtm, decimal? FreeCashFlowTtm)
        ApplyFinancialDataCurrencyCompatibility(
            string? financialDataCurrency,
            string? snapshotCurrency,
            decimal? totalRevenue,
            decimal? ebitda,
            decimal? freeCashFlow) =>
        IsFinancialDataCurrencyCompatible(financialDataCurrency, snapshotCurrency)
            ? (totalRevenue, ebitda, freeCashFlow)
            : (null, null, null);

    internal static FinancialPeriod? SelectLatestBalancePeriod(IEnumerable<FinancialPeriod> periods) =>
        periods
            .Where(x => x.TotalAssets.HasValue || x.TotalLiabilities.HasValue)
            .OrderByDescending(x => x.PeriodEndDate)
            .ThenByDescending(x => x.PeriodType == PeriodType.Quarterly)
            .FirstOrDefault();

    private List<FinancialPeriod> MergeTimeseriesPeriods(
        IReadOnlyList<FinancialPeriod> legacyPeriods,
        IReadOnlyList<YahooBalanceSheetPeriod> timeseriesPeriods,
        DateTime fetchedAtUtc,
        string safeSymbol)
    {
        var providerPeriods = timeseriesPeriods
            .Where(x =>
                x.TotalAssets.HasValue ||
                x.TotalLiabilities.HasValue ||
                x.TotalDebt.HasValue ||
                x.OperatingCashFlow.HasValue ||
                x.CapitalExpenditures.HasValue ||
                x.FreeCashFlow.HasValue)
            .ToList();
        if (providerPeriods.Count == 0)
        {
            return legacyPeriods.ToList();
        }

        var periodMap = legacyPeriods
            .Where(x => x.PeriodEndDate.HasValue)
            .ToDictionary(
                x => CreatePeriodKey(x.PeriodType, x.PeriodEndDate!.Value.Date),
                StringComparer.Ordinal);

        foreach (var providerPeriod in providerPeriods)
        {
            var key = CreatePeriodKey(providerPeriod.PeriodType, providerPeriod.PeriodEndDate.Date);
            if (!periodMap.TryGetValue(key, out var existing))
            {
                periodMap[key] = new FinancialPeriod
                {
                    PeriodType = providerPeriod.PeriodType,
                    PeriodEndDate = providerPeriod.PeriodEndDate.Date,
                    ReportedCurrency = providerPeriod.Currency,
                    TotalAssets = providerPeriod.TotalAssets,
                    TotalLiabilities = providerPeriod.TotalLiabilities,
                    TotalDebt = providerPeriod.TotalDebt,
                    OperatingCashFlow = providerPeriod.OperatingCashFlow,
                    CapitalExpenditures = providerPeriod.CapitalExpenditures,
                    FreeCashFlow = ResolveFreeCashFlow(providerPeriod),
                    Source = ProviderName,
                    AsOfDate = providerPeriod.PeriodEndDate.Date,
                    FetchedAtUtc = fetchedAtUtc
                };
                continue;
            }

            if (!string.IsNullOrWhiteSpace(existing.ReportedCurrency) &&
                !existing.ReportedCurrency.Equals(providerPeriod.Currency, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning(
                    "Yahoo fundamentals-timeseries currency conflict for {Symbol} on {PeriodType}:{PeriodEndDate:yyyy-MM-dd}; existingCurrency={ExistingCurrency} providerCurrency={ProviderCurrency}; existing values preserved.",
                    safeSymbol,
                    providerPeriod.PeriodType,
                    providerPeriod.PeriodEndDate,
                    existing.ReportedCurrency,
                    providerPeriod.Currency);
                continue;
            }

            if (string.IsNullOrWhiteSpace(existing.ReportedCurrency))
            {
                existing.ReportedCurrency = providerPeriod.Currency;
            }

            ApplyBalanceSheetValue(
                existing,
                providerPeriod,
                safeSymbol,
                "TotalAssets",
                existingValue => existingValue.TotalAssets,
                value => existing.TotalAssets = value,
                providerPeriod.TotalAssets);
            ApplyBalanceSheetValue(
                existing,
                providerPeriod,
                safeSymbol,
                "TotalLiabilities",
                existingValue => existingValue.TotalLiabilities,
                value => existing.TotalLiabilities = value,
                providerPeriod.TotalLiabilities);
            ApplyBalanceSheetValue(
                existing,
                providerPeriod,
                safeSymbol,
                "TotalDebt",
                existingValue => existingValue.TotalDebt,
                value => existing.TotalDebt = value,
                providerPeriod.TotalDebt);
            ApplyCashFlowValues(existing, providerPeriod, safeSymbol);
        }

        return periodMap.Values
            .Where(x => x.PeriodEndDate.HasValue)
            .OrderByDescending(x => x.PeriodEndDate)
            .ThenByDescending(x => x.PeriodType)
            .ToList();
    }

    private void ApplyCashFlowValues(
        FinancialPeriod existing,
        YahooBalanceSheetPeriod providerPeriod,
        string safeSymbol)
    {
        var hasProviderCashFlow =
            providerPeriod.OperatingCashFlow.HasValue ||
            providerPeriod.CapitalExpenditures.HasValue ||
            providerPeriod.FreeCashFlow.HasValue;
        if (!hasProviderCashFlow)
        {
            return;
        }

        if (providerPeriod.OperatingCashFlow.HasValue)
        {
            if (existing.OperatingCashFlow.HasValue &&
                existing.OperatingCashFlow.Value != providerPeriod.OperatingCashFlow.Value)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals-timeseries value conflict for {Symbol} {PeriodType}:{PeriodEndDate:yyyy-MM-dd} field {Field}; the provider value replaces the legacy value.",
                    safeSymbol,
                    providerPeriod.PeriodType,
                    providerPeriod.PeriodEndDate,
                    "OperatingCashFlow");
            }

            existing.OperatingCashFlow = providerPeriod.OperatingCashFlow.Value;
        }

        if (providerPeriod.CapitalExpenditures.HasValue)
        {
            if (existing.CapitalExpenditures.HasValue &&
                existing.CapitalExpenditures.Value != providerPeriod.CapitalExpenditures.Value)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals-timeseries value conflict for {Symbol} {PeriodType}:{PeriodEndDate:yyyy-MM-dd} field {Field}; the provider value replaces the legacy value.",
                    safeSymbol,
                    providerPeriod.PeriodType,
                    providerPeriod.PeriodEndDate,
                    "CapitalExpenditures");
            }

            existing.CapitalExpenditures = providerPeriod.CapitalExpenditures.Value;
        }

        // New authoritative Cash Flow data for this period fully determines FCF:
        // direct FCF wins; otherwise OCF + CapEx only when both components exist.
        // A stale legacy FCF must not survive when the new components are insufficient.
        var resolvedFreeCashFlow = ResolveFreeCashFlow(providerPeriod);
        if (existing.FreeCashFlow.HasValue && resolvedFreeCashFlow != existing.FreeCashFlow)
        {
            _logger.LogWarning(
                "Yahoo fundamentals-timeseries value conflict for {Symbol} {PeriodType}:{PeriodEndDate:yyyy-MM-dd} field {Field}; the provider result replaces the legacy value.",
                safeSymbol,
                providerPeriod.PeriodType,
                providerPeriod.PeriodEndDate,
                "FreeCashFlow");
        }

        existing.FreeCashFlow = resolvedFreeCashFlow;
    }

    internal static decimal? ResolveFreeCashFlow(YahooBalanceSheetPeriod period) =>
        ResolveFreeCashFlow(period.OperatingCashFlow, period.CapitalExpenditures, period.FreeCashFlow);

    internal static decimal? ResolveFreeCashFlow(
        decimal? operatingCashFlow,
        decimal? capitalExpenditures,
        decimal? reportedFreeCashFlow)
    {
        if (reportedFreeCashFlow.HasValue)
        {
            return reportedFreeCashFlow;
        }

        if (operatingCashFlow.HasValue && capitalExpenditures.HasValue)
        {
            return operatingCashFlow.Value + capitalExpenditures.Value;
        }

        return null;
    }

    internal static bool IsPeriodCurrencyCompatibleWithSnapshot(
        string? periodCurrency,
        string? snapshotCurrency)
    {
        if (string.IsNullOrWhiteSpace(periodCurrency))
        {
            // Legacy statement modules sometimes omit currencyCode; keep existing behavior.
            return true;
        }

        return !string.IsNullOrWhiteSpace(snapshotCurrency) &&
               periodCurrency.Equals(snapshotCurrency, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool HasCashFlowIndicator(FinancialPeriod period) =>
        period.OperatingCashFlow.HasValue ||
        period.CapitalExpenditures.HasValue ||
        period.FreeCashFlow.HasValue;

    private decimal? CalculateFreeCashFlowTtm(
        IReadOnlyList<FinancialPeriod> periods,
        string? snapshotCurrency,
        DateTime fetchedAtUtc,
        string safeSymbol)
    {
        var cashFlowPeriods = periods
            .Where(HasCashFlowIndicator)
            .ToList();
        if (cashFlowPeriods.Count == 0)
        {
            return null;
        }

        var quarterlyTtm = TtmCalculator.CalculateQuarterly(
            cashFlowPeriods,
            x => x.FreeCashFlow,
            fetchedAtUtc);
        if (quarterlyTtm.HasValue)
        {
            // Only the four quarters that actually form the TTM are subject to the
            // currency check; older periods must not block the calculation.
            var latestQuarters = TtmCalculator.GetLatestConsecutiveQuarters(cashFlowPeriods);
            if (latestQuarters.Any(period =>
                    !IsPeriodCurrencyCompatibleWithSnapshot(period.ReportedCurrency, snapshotCurrency)))
            {
                _logger.LogWarning(
                    "Yahoo fundamentals FCF TTM omitted for {Symbol}: Cash Flow periods have a currency incompatible with snapshotCurrency={SnapshotCurrency}; no currency conversion is applied.",
                    safeSymbol,
                    snapshotCurrency ?? "none");
                return null;
            }

            var distinctCurrencies = latestQuarters
                .Select(period => NormalizeCurrency(period.ReportedCurrency))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            if (distinctCurrencies > 1)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals FCF TTM omitted for {Symbol}: the latest four quarterly Cash Flow periods do not share one currency.",
                    safeSymbol);
                return null;
            }

            return quarterlyTtm;
        }

        var annualTtm = TtmCalculator.Calculate(
            cashFlowPeriods,
            x => x.FreeCashFlow,
            fetchedAtUtc);
        if (!annualTtm.HasValue)
        {
            return null;
        }

        // Annual fallback validates only the period actually selected by TtmCalculator;
        // earlier periods in another currency do not participate in the TTM.
        var selectedAnnualPeriods = FindSelectedAnnualPeriods(cashFlowPeriods, fetchedAtUtc);
        if (selectedAnnualPeriods is null)
        {
            return null;
        }

        if (selectedAnnualPeriods.Any(period =>
                !IsPeriodCurrencyCompatibleWithSnapshot(period.ReportedCurrency, snapshotCurrency)))
        {
            _logger.LogWarning(
                "Yahoo fundamentals FCF TTM omitted for {Symbol}: Cash Flow periods have a currency incompatible with snapshotCurrency={SnapshotCurrency}; no currency conversion is applied.",
                safeSymbol,
                snapshotCurrency ?? "none");
            return null;
        }

        return annualTtm;
    }

    private static IReadOnlyList<FinancialPeriod>? FindSelectedAnnualPeriods(
        IReadOnlyList<FinancialPeriod> cashFlowPeriods,
        DateTime fetchedAtUtc)
    {
        var annualEndDates = cashFlowPeriods
            .Where(period => period.PeriodType == PeriodType.Annual && period.PeriodEndDate.HasValue)
            .Select(period => period.PeriodEndDate!.Value.Date)
            .Distinct()
            .OrderByDescending(date => date)
            .ToList();

        foreach (var annualEndDate in annualEndDates)
        {
            // Probe TtmCalculator with a single annual group so its own selection and
            // validation rules determine which annual period is actually used.
            var candidatePeriods = cashFlowPeriods
                .Where(period =>
                    period.PeriodType != PeriodType.Annual ||
                    period.PeriodEndDate.HasValue &&
                    period.PeriodEndDate.Value.Date == annualEndDate)
                .ToList();

            if (!TtmCalculator.Calculate(candidatePeriods, x => x.FreeCashFlow, fetchedAtUtc).HasValue)
            {
                continue;
            }

            return candidatePeriods
                .Where(period =>
                    period.PeriodType == PeriodType.Annual &&
                    period.PeriodEndDate.HasValue &&
                    period.PeriodEndDate.Value.Date == annualEndDate)
                .ToList();
        }

        return null;
    }

    private static string NormalizeCurrency(string? currency) =>
        string.IsNullOrWhiteSpace(currency) ? string.Empty : currency.Trim().ToUpperInvariant();

    private void ApplyBalanceSheetValue(
        FinancialPeriod existing,
        YahooBalanceSheetPeriod providerPeriod,
        string safeSymbol,
        string fieldName,
        Func<FinancialPeriod, decimal?> getExisting,
        Action<decimal?> setExisting,
        decimal? providerValue)
    {
        if (!providerValue.HasValue)
        {
            return;
        }

        var existingValue = getExisting(existing);
        if (existingValue.HasValue && existingValue.Value != providerValue.Value)
        {
            _logger.LogWarning(
                "Yahoo fundamentals-timeseries value conflict for {Symbol} {PeriodType}:{PeriodEndDate:yyyy-MM-dd} field {Field}; the provider value replaces the legacy value.",
                safeSymbol,
                providerPeriod.PeriodType,
                providerPeriod.PeriodEndDate,
                fieldName);
        }

        setExisting(providerValue.Value);
    }

    private static bool HasMeaningfulFundamentalsData(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.MarketCap.HasValue ||
        snapshot.EnterpriseValue.HasValue ||
        snapshot.TotalDebt.HasValue ||
        snapshot.CashAndEquivalents.HasValue ||
        snapshot.RevenueTtm.HasValue ||
        snapshot.NetIncomeTtm.HasValue ||
        snapshot.EbitdaTtm.HasValue ||
        snapshot.OperatingIncomeTtm.HasValue ||
        snapshot.FreeCashFlowTtm.HasValue ||
        snapshot.TotalAssets.HasValue ||
        snapshot.TotalLiabilities.HasValue ||
        snapshot.PeRatio.HasValue ||
        snapshot.ForwardPeRatio.HasValue ||
        snapshot.PbRatio.HasValue ||
        snapshot.DividendYield.HasValue ||
        snapshot.Periods.Any(HasMeaningfulPeriodData) ||
        snapshot.EarningsEvents.Any(HasMeaningfulEarningsData);

    private static bool HasMeaningfulPeriodData(FinancialPeriod period) =>
        period.Revenue.HasValue ||
        period.OperatingIncome.HasValue ||
        period.NetIncome.HasValue ||
        period.EpsReported.HasValue ||
        period.EpsEstimate.HasValue ||
        period.Ebitda.HasValue ||
        period.TotalDebt.HasValue ||
        period.TotalAssets.HasValue ||
        period.TotalLiabilities.HasValue ||
        period.OperatingCashFlow.HasValue ||
        period.CapitalExpenditures.HasValue ||
        period.FreeCashFlow.HasValue;

    private static bool HasMeaningfulEarningsData(EarningsEvent earningsEvent) =>
        earningsEvent.ReportDate.HasValue ||
        earningsEvent.EpsEstimate.HasValue ||
        earningsEvent.EpsReported.HasValue ||
        earningsEvent.RevenueEstimate.HasValue ||
        earningsEvent.RevenueReported.HasValue;

    private static bool TryGetQuoteSummaryResult(JsonElement root, out JsonElement result)
    {
        result = default;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("quoteSummary", out var quoteSummary) ||
            quoteSummary.ValueKind != JsonValueKind.Object ||
            !quoteSummary.TryGetProperty("result", out var resultArray) ||
            resultArray.ValueKind != JsonValueKind.Array ||
            resultArray.GetArrayLength() == 0 ||
            resultArray[0].ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        result = resultArray[0];
        return true;
    }

    private static List<FinancialPeriod> BuildPeriods(JsonElement result, DateTime fetchedAtUtc)
    {
        var periods = new Dictionary<string, FinancialPeriod>(StringComparer.Ordinal);

        MergeIncomeStatements(periods, GetStatementArray(result, "incomeStatementHistory", "incomeStatementHistory"), PeriodType.Annual, fetchedAtUtc);
        MergeIncomeStatements(periods, GetStatementArray(result, "incomeStatementHistoryQuarterly", "incomeStatementHistory"), PeriodType.Quarterly, fetchedAtUtc);
        MergeBalanceSheets(periods, GetStatementArray(result, "balanceSheetHistory", "balanceSheetStatements"), PeriodType.Annual, fetchedAtUtc);
        MergeBalanceSheets(periods, GetStatementArray(result, "balanceSheetHistoryQuarterly", "balanceSheetStatements"), PeriodType.Quarterly, fetchedAtUtc);
        MergeCashflows(periods, GetStatementArray(result, "cashflowStatementHistory", "cashflowStatements"), PeriodType.Annual, fetchedAtUtc);
        MergeCashflows(periods, GetStatementArray(result, "cashflowStatementHistoryQuarterly", "cashflowStatements"), PeriodType.Quarterly, fetchedAtUtc);

        return periods.Values
            .Where(x => x.PeriodEndDate.HasValue)
            .OrderByDescending(x => x.PeriodEndDate)
            .ThenByDescending(x => x.PeriodType)
            .ToList();
    }

    private static void MergeIncomeStatements(
        IDictionary<string, FinancialPeriod> periods,
        JsonElement? statements,
        PeriodType periodType,
        DateTime fetchedAtUtc)
    {
        if (statements is not { ValueKind: JsonValueKind.Array })
        {
            return;
        }

        foreach (var statement in statements.Value.EnumerateArray())
        {
            var period = GetOrCreatePeriod(periods, statement, periodType, fetchedAtUtc);
            if (period is null)
            {
                continue;
            }

            period.ReportedCurrency ??= GetOptionalString(statement, "currencyCode") ?? GetOptionalString(statement, "reportedCurrency");
            period.Revenue = GetRawDecimal(statement, "totalRevenue") ?? period.Revenue;
            period.OperatingIncome = GetRawDecimal(statement, "operatingIncome") ?? period.OperatingIncome;
            period.NetIncome = GetRawDecimal(statement, "netIncome") ?? period.NetIncome;
            period.Ebitda = GetRawDecimal(statement, "ebitda") ?? period.Ebitda;
        }
    }

    private static void MergeBalanceSheets(
        IDictionary<string, FinancialPeriod> periods,
        JsonElement? statements,
        PeriodType periodType,
        DateTime fetchedAtUtc)
    {
        if (statements is not { ValueKind: JsonValueKind.Array })
        {
            return;
        }

        foreach (var statement in statements.Value.EnumerateArray())
        {
            var period = GetOrCreatePeriod(periods, statement, periodType, fetchedAtUtc);
            if (period is null)
            {
                continue;
            }

            period.ReportedCurrency ??= GetOptionalString(statement, "currencyCode") ?? GetOptionalString(statement, "reportedCurrency");
            period.TotalDebt = GetRawDecimal(statement, "totalDebt") ?? period.TotalDebt;
            period.TotalAssets = GetRawDecimal(statement, "totalAssets") ?? period.TotalAssets;
            period.TotalLiabilities = GetRawDecimal(statement, "totalLiab")
                ?? GetRawDecimal(statement, "totalLiabilities")
                ?? period.TotalLiabilities;
        }
    }

    private static void MergeCashflows(
        IDictionary<string, FinancialPeriod> periods,
        JsonElement? statements,
        PeriodType periodType,
        DateTime fetchedAtUtc)
    {
        if (statements is not { ValueKind: JsonValueKind.Array })
        {
            return;
        }

        foreach (var statement in statements.Value.EnumerateArray())
        {
            var period = GetOrCreatePeriod(periods, statement, periodType, fetchedAtUtc);
            if (period is null)
            {
                continue;
            }

            period.ReportedCurrency ??= GetOptionalString(statement, "currencyCode") ?? GetOptionalString(statement, "reportedCurrency");
            var operatingCashFlow = GetRawDecimal(statement, "totalCashFromOperatingActivities");
            var capitalExpenditures = GetRawDecimal(statement, "capitalExpenditures");
            var reportedFreeCashFlow = GetRawDecimal(statement, "freeCashFlow");
            var freeCashFlow = ResolveFreeCashFlow(
                operatingCashFlow,
                capitalExpenditures,
                reportedFreeCashFlow);

            period.OperatingCashFlow = operatingCashFlow ?? period.OperatingCashFlow;
            period.CapitalExpenditures = capitalExpenditures ?? period.CapitalExpenditures;
            period.FreeCashFlow = freeCashFlow ?? period.FreeCashFlow;
        }
    }

    private static FinancialPeriod? GetOrCreatePeriod(
        IDictionary<string, FinancialPeriod> periods,
        JsonElement statement,
        PeriodType periodType,
        DateTime fetchedAtUtc)
    {
        var periodEndDate = GetRawDateTime(statement, "endDate");
        if (!periodEndDate.HasValue)
        {
            return null;
        }

        var periodIdentity = ResolveFiscalIdentity(statement, periodType);
        var key = CreatePeriodKey(periodType, periodEndDate.Value);
        if (periods.TryGetValue(key, out var existing))
        {
            ApplyFiscalIdentity(existing, periodIdentity);
            return existing;
        }

        var period = new FinancialPeriod
        {
            PeriodType = periodType,
            PeriodEndDate = periodEndDate.Value.Date,
            Source = ProviderName,
            AsOfDate = periodEndDate.Value.Date,
            FetchedAtUtc = fetchedAtUtc
        };
        ApplyFiscalIdentity(period, periodIdentity);

        periods[key] = period;
        return period;
    }

    private static (int? FiscalYear, int? FiscalQuarter) ResolveFiscalIdentity(
        JsonElement statement,
        PeriodType periodType)
    {
        // Yahoo quoteSummary statement modules do not carry fiscalYear/fiscalQuarter.
        // Accept them only when the provider explicitly supplies them; never infer
        // fiscal identity from period end dates or from earningsHistory.
        var directFiscalYear = GetRawInt(statement, "fiscalYear");
        var directFiscalQuarter = GetRawInt(statement, "fiscalQuarter");
        if (directFiscalYear is int fiscalYear &&
            fiscalYear is >= 1900 and <= 2200)
        {
            if (periodType == PeriodType.Annual)
            {
                return (fiscalYear, null);
            }

            if (directFiscalQuarter is int fiscalQuarter && fiscalQuarter is >= 1 and <= 4)
            {
                return (fiscalYear, fiscalQuarter);
            }
        }

        return (null, null);
    }

    private static void ApplyFiscalIdentity(
        FinancialPeriod period,
        (int? FiscalYear, int? FiscalQuarter) identity)
    {
        if (!identity.FiscalYear.HasValue && !identity.FiscalQuarter.HasValue)
        {
            return;
        }

        var hasExistingIdentity = period.FiscalYear.HasValue || period.FiscalQuarter.HasValue;
        if (!hasExistingIdentity)
        {
            period.FiscalYear = identity.FiscalYear;
            period.FiscalQuarter = identity.FiscalQuarter;
            return;
        }

        if (period.FiscalYear != identity.FiscalYear ||
            period.FiscalQuarter != identity.FiscalQuarter)
        {
            // Provider modules disagree about the identity of the same period end date.
            period.FiscalYear = null;
            period.FiscalQuarter = null;
        }
    }

    private static int? GetRawInt(JsonElement? element, params string[] propertyPath)
    {
        if (element is null)
        {
            return null;
        }

        var current = element.Value;
        foreach (var propertyName in propertyPath)
        {
            if (current.ValueKind != JsonValueKind.Object ||
                !current.TryGetProperty(propertyName, out current))
            {
                return null;
            }
        }

        return GetIntFromElement(current);
    }

    private static int? GetIntFromElement(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("raw", out var raw))
        {
            return GetIntFromElement(raw);
        }

        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetInt32(out var value) => value,
            JsonValueKind.String when int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    private static List<EarningsEvent> BuildEarningsEvents(JsonElement result, DateTime fetchedAtUtc)
    {
        var earnings = new Dictionary<string, EarningsEvent>(StringComparer.Ordinal);

        var earningsHistory = GetStatementArray(result, "earningsHistory", "history");
        if (earningsHistory is { ValueKind: JsonValueKind.Array })
        {
            foreach (var entry in earningsHistory.Value.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var periodEnd = GetRawDateTime(entry, "quarter")?.Date;
                var fiscalPeriod = GetOptionalString(entry, "quarter", "fmt");
                var key = CreateEarningsKey(periodEnd, fiscalPeriod);
                earnings[key] = new EarningsEvent
                {
                    FiscalPeriodEnd = periodEnd,
                    ReportDate = null,
                    DateStatus = GetRawDecimal(entry, "epsActual").HasValue ? EarningsDateStatus.Confirmed : EarningsDateStatus.Unknown,
                    EpsEstimate = GetRawDecimal(entry, "epsEstimate"),
                    EpsReported = GetRawDecimal(entry, "epsActual"),
                    RevenueEstimate = GetRawDecimal(entry, "revenueEstimate"),
                    RevenueReported = GetRawDecimal(entry, "revenueActual"),
                    FiscalPeriod = fiscalPeriod,
                    Source = ProviderName,
                    FetchedAtUtc = fetchedAtUtc
                };
            }
        }

        var earningsTrend = GetStatementArray(result, "earningsTrend", "trend");
        if (earningsTrend is { ValueKind: JsonValueKind.Array })
        {
            foreach (var entry in earningsTrend.Value.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var fiscalPeriod = GetOptionalString(entry, "period");
                if (string.IsNullOrWhiteSpace(fiscalPeriod))
                {
                    continue;
                }

                var periodEnd = GetRawDateTime(entry, "endDate")?.Date;
                var key = CreateEarningsKey(periodEnd, fiscalPeriod);
                if (!earnings.TryGetValue(key, out var existing))
                {
                    existing = new EarningsEvent
                    {
                        FiscalPeriodEnd = periodEnd,
                        ReportDate = null,
                        FiscalPeriod = fiscalPeriod,
                        Source = ProviderName,
                        FetchedAtUtc = fetchedAtUtc
                    };
                    earnings[key] = existing;
                }

                existing.DateStatus = existing.DateStatus == EarningsDateStatus.Confirmed
                    ? EarningsDateStatus.Confirmed
                    : EarningsDateStatus.Estimated;
                existing.EpsEstimate ??= GetRawDecimal(entry, "earningsEstimate", "avg");
                existing.RevenueEstimate ??= GetRawDecimal(entry, "revenueEstimate", "avg");
            }
        }

        var calendarEventDates = GetStatementArray(result, "calendarEvents", "earnings", "earningsDate");
        if (calendarEventDates is { ValueKind: JsonValueKind.Array } && calendarEventDates.Value.GetArrayLength() > 0)
        {
            var dates = calendarEventDates.Value
                .EnumerateArray()
                .Select(x => GetDateFromElement(x)?.Date)
                .Where(x => x.HasValue)
                .Select(x => x!.Value)
                .OrderBy(x => x)
                .ToList();

            if (dates.Count > 0)
            {
                var reportDate = dates[0];

                // Yahoo reports the fiscal period end in history/trend and the actual release
                // date in calendarEvents. Attach the release date to the most recent period
                // that ends before it instead of creating a second, unrelated row.
                var existing = earnings.Values
                    .Where(x => x.FiscalPeriodEnd is DateTime periodEnd && periodEnd <= reportDate)
                    .OrderByDescending(x => x.FiscalPeriodEnd)
                    .FirstOrDefault();

                if (existing is null)
                {
                    var key = CreateEarningsKey(reportDate, null);
                    if (!earnings.TryGetValue(key, out existing))
                    {
                        existing = new EarningsEvent
                        {
                            ReportDate = reportDate,
                            Source = ProviderName,
                            FetchedAtUtc = fetchedAtUtc
                        };
                        earnings[key] = existing;
                    }
                }

                existing.ReportDate = reportDate;
                existing.ReportDateEnd = dates[^1];
                if (existing.DateStatus != EarningsDateStatus.Confirmed)
                {
                    existing.DateStatus = EarningsDateStatus.Estimated;
                }
            }
        }

        return earnings.Values
            .OrderBy(x => x.ReportDate ?? x.FiscalPeriodEnd ?? DateTime.MaxValue)
            .ThenBy(x => x.FiscalPeriod)
            .ToList();
    }

    private static YahooFundamentalsModuleReport AssessFundamentalsModules(
        JsonElement result,
        YahooBalanceSheetTimeseriesResult timeseriesResult)
    {
        var statuses = new Dictionary<string, YahooFundamentalsModuleStatus>(StringComparer.Ordinal);
        foreach (var moduleName in RequestedModules)
        {
            statuses[moduleName] = YahooFundamentalsModuleStatus.Missing;
        }

        statuses["balanceSheetTimeseries"] = timeseriesResult.BalanceSheetStatus;
        statuses["cashFlowTimeseries"] = timeseriesResult.CashFlowStatus;

        statuses["summaryDetail"] = AssessFlatModule(
            result,
            "summaryDetail",
            module => HasAnyRawDecimal(module, "marketCap", "enterpriseValue", "trailingPE", "forwardPE", "priceToBook", "dividendYield"),
            module => HasAllRawDecimals(module, "marketCap", "trailingPE", "priceToBook"));
        statuses["defaultKeyStatistics"] = AssessFlatModule(
            result,
            "defaultKeyStatistics",
            module => HasAnyRawDecimal(module, "enterpriseValue", "priceToBook"),
            module => HasAllRawDecimals(module, "enterpriseValue", "priceToBook"));
        statuses["financialData"] = AssessFlatModule(
            result,
            "financialData",
            module => HasAnyRawDecimal(module, "totalDebt", "totalCash", "totalRevenue", "freeCashflow", "ebitda"),
            module => HasAllRawDecimals(module, "totalDebt", "totalCash"));

        statuses["incomeStatementHistory"] = AssessStatementModule(
            result,
            "incomeStatementHistory",
            "incomeStatementHistory",
            IsUsefulIncomeStatementEntry,
            IsCompleteIncomeStatementEntry);
        statuses["incomeStatementHistoryQuarterly"] = AssessStatementModule(
            result,
            "incomeStatementHistoryQuarterly",
            "incomeStatementHistory",
            IsUsefulIncomeStatementEntry,
            IsCompleteIncomeStatementEntry);
        statuses["balanceSheetHistory"] = AssessStatementModule(
            result,
            "balanceSheetHistory",
            "balanceSheetStatements",
            IsUsefulBalanceSheetEntry,
            IsCompleteBalanceSheetEntry);
        statuses["balanceSheetHistoryQuarterly"] = AssessStatementModule(
            result,
            "balanceSheetHistoryQuarterly",
            "balanceSheetStatements",
            IsUsefulBalanceSheetEntry,
            IsCompleteBalanceSheetEntry);
        statuses["cashflowStatementHistory"] = AssessStatementModule(
            result,
            "cashflowStatementHistory",
            "cashflowStatements",
            IsUsefulCashFlowEntry,
            IsCompleteCashFlowEntry);
        statuses["cashflowStatementHistoryQuarterly"] = AssessStatementModule(
            result,
            "cashflowStatementHistoryQuarterly",
            "cashflowStatements",
            IsUsefulCashFlowEntry,
            IsCompleteCashFlowEntry);
        statuses["earningsHistory"] = AssessStatementModule(
            result,
            "earningsHistory",
            "history",
            IsUsefulEarningsHistoryEntry,
            IsCompleteEarningsHistoryEntry);
        statuses["earningsTrend"] = AssessStatementModule(
            result,
            "earningsTrend",
            "trend",
            IsUsefulEarningsTrendEntry,
            IsCompleteEarningsTrendEntry);
        statuses["calendarEvents"] = AssessCalendarEventsModule(result);

        var summaryDetail = GetModule(result, "summaryDetail");
        var defaultKeyStatistics = GetModule(result, "defaultKeyStatistics");
        var financialData = GetModule(result, "financialData");

        var hasValuationMetrics =
            HasAnyRawDecimal(summaryDetail, "marketCap", "enterpriseValue", "trailingPE", "forwardPE", "priceToBook", "dividendYield") ||
            HasAnyRawDecimal(defaultKeyStatistics, "enterpriseValue", "priceToBook");
        var hasFinancialData =
            GetRawDecimal(financialData, "totalDebt").HasValue ||
            GetRawDecimal(financialData, "totalCash").HasValue;
        var hasIncomeStatementData =
            YahooFundamentalsModuleReport.IsUsableStatus(statuses["incomeStatementHistory"]) ||
            YahooFundamentalsModuleReport.IsUsableStatus(statuses["incomeStatementHistoryQuarterly"]);
        var legacyHasBalanceSheetData =
            YahooFundamentalsModuleReport.IsUsableStatus(statuses["balanceSheetHistory"]) ||
            YahooFundamentalsModuleReport.IsUsableStatus(statuses["balanceSheetHistoryQuarterly"]);
        var hasBalanceSheetData =
            legacyHasBalanceSheetData ||
            timeseriesResult.HasBalanceSheetData;
        var legacyHasCashFlowData =
            YahooFundamentalsModuleReport.IsUsableStatus(statuses["cashflowStatementHistory"]) ||
            YahooFundamentalsModuleReport.IsUsableStatus(statuses["cashflowStatementHistoryQuarterly"]);
        var hasCashFlowData =
            legacyHasCashFlowData ||
            timeseriesResult.HasCashFlowData;
        var hasEarningsData =
            YahooFundamentalsModuleReport.IsUsableStatus(statuses["earningsHistory"]) ||
            YahooFundamentalsModuleReport.IsUsableStatus(statuses["earningsTrend"]) ||
            YahooFundamentalsModuleReport.IsUsableStatus(statuses["calendarEvents"]);

        return new YahooFundamentalsModuleReport(
            statuses,
            hasValuationMetrics,
            hasFinancialData,
            hasIncomeStatementData,
            hasBalanceSheetData,
            hasCashFlowData,
            hasEarningsData);
    }

    private static YahooFundamentalsModuleStatus AssessFlatModule(
        JsonElement result,
        string moduleName,
        Func<JsonElement, bool> hasUsefulData,
        Func<JsonElement, bool> isComplete)
    {
        if (!TryGetPresentModule(result, moduleName, out var module))
        {
            return YahooFundamentalsModuleStatus.Missing;
        }

        if (module.ValueKind == JsonValueKind.Null)
        {
            return YahooFundamentalsModuleStatus.Empty;
        }

        if (module.ValueKind != JsonValueKind.Object)
        {
            return YahooFundamentalsModuleStatus.Failed;
        }

        if (hasUsefulData(module))
        {
            return isComplete(module)
                ? YahooFundamentalsModuleStatus.Available
                : YahooFundamentalsModuleStatus.PartialData;
        }

        return HasModuleError(module)
            ? YahooFundamentalsModuleStatus.Failed
            : YahooFundamentalsModuleStatus.Empty;
    }

    private static YahooFundamentalsModuleStatus AssessStatementModule(
        JsonElement result,
        string moduleName,
        string arrayProperty,
        Func<JsonElement, bool> hasUsefulEntry,
        Func<JsonElement, bool> isCompleteEntry)
    {
        if (!TryGetPresentModule(result, moduleName, out var module))
        {
            return YahooFundamentalsModuleStatus.Missing;
        }

        if (module.ValueKind == JsonValueKind.Null)
        {
            return YahooFundamentalsModuleStatus.Empty;
        }

        if (module.ValueKind != JsonValueKind.Object)
        {
            return YahooFundamentalsModuleStatus.Failed;
        }

        var hasError = HasModuleError(module);
        if (!module.TryGetProperty(arrayProperty, out var statements) ||
            statements.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return hasError
                ? YahooFundamentalsModuleStatus.Failed
                : YahooFundamentalsModuleStatus.Empty;
        }

        if (statements.ValueKind != JsonValueKind.Array)
        {
            return YahooFundamentalsModuleStatus.Failed;
        }

        if (statements.GetArrayLength() == 0)
        {
            return hasError
                ? YahooFundamentalsModuleStatus.Failed
                : YahooFundamentalsModuleStatus.Empty;
        }

        var objectCount = 0;
        var usefulCount = 0;
        var hasCompleteEntry = false;
        foreach (var entry in statements.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            objectCount++;
            if (!hasUsefulEntry(entry))
            {
                continue;
            }

            usefulCount++;
            if (isCompleteEntry(entry))
            {
                hasCompleteEntry = true;
            }
        }

        if (usefulCount > 0)
        {
            return hasCompleteEntry
                ? YahooFundamentalsModuleStatus.Available
                : YahooFundamentalsModuleStatus.PartialData;
        }

        if (objectCount == 0)
        {
            return YahooFundamentalsModuleStatus.Failed;
        }

        return hasError
            ? YahooFundamentalsModuleStatus.Failed
            : YahooFundamentalsModuleStatus.Empty;
    }

    private static YahooFundamentalsModuleStatus AssessCalendarEventsModule(JsonElement result)
    {
        if (!TryGetPresentModule(result, "calendarEvents", out var module))
        {
            return YahooFundamentalsModuleStatus.Missing;
        }

        if (module.ValueKind == JsonValueKind.Null)
        {
            return YahooFundamentalsModuleStatus.Empty;
        }

        if (module.ValueKind != JsonValueKind.Object)
        {
            return YahooFundamentalsModuleStatus.Failed;
        }

        var hasError = HasModuleError(module);
        if (!module.TryGetProperty("earnings", out var earnings) ||
            earnings.ValueKind == JsonValueKind.Null)
        {
            return hasError
                ? YahooFundamentalsModuleStatus.Failed
                : YahooFundamentalsModuleStatus.Empty;
        }

        if (earnings.ValueKind != JsonValueKind.Object)
        {
            return YahooFundamentalsModuleStatus.Failed;
        }

        if (!earnings.TryGetProperty("earningsDate", out var dates) ||
            dates.ValueKind == JsonValueKind.Null)
        {
            return hasError
                ? YahooFundamentalsModuleStatus.Failed
                : YahooFundamentalsModuleStatus.Empty;
        }

        if (dates.ValueKind != JsonValueKind.Array)
        {
            return YahooFundamentalsModuleStatus.Failed;
        }

        var total = dates.GetArrayLength();
        if (total == 0)
        {
            return hasError
                ? YahooFundamentalsModuleStatus.Failed
                : YahooFundamentalsModuleStatus.Empty;
        }

        var validCount = dates.EnumerateArray().Count(entry => GetDateFromElement(entry).HasValue);
        if (validCount == 0)
        {
            return hasError
                ? YahooFundamentalsModuleStatus.Failed
                : YahooFundamentalsModuleStatus.Empty;
        }

        return validCount == total
            ? YahooFundamentalsModuleStatus.Available
            : YahooFundamentalsModuleStatus.PartialData;
    }

    private static bool IsUsefulIncomeStatementEntry(JsonElement entry) =>
        GetRawDateTime(entry, "endDate").HasValue &&
        HasAnyRawDecimal(entry, "totalRevenue", "operatingIncome", "netIncome", "ebitda");

    private static bool IsCompleteIncomeStatementEntry(JsonElement entry) =>
        IsUsefulIncomeStatementEntry(entry) &&
        HasAllRawDecimals(entry, "totalRevenue", "operatingIncome", "netIncome");

    private static bool IsUsefulBalanceSheetEntry(JsonElement entry) =>
        GetRawDateTime(entry, "endDate").HasValue &&
        HasAnyRawDecimal(entry, "totalDebt", "totalAssets", "totalLiab", "totalLiabilities");

    private static bool IsCompleteBalanceSheetEntry(JsonElement entry) =>
        IsUsefulBalanceSheetEntry(entry) &&
        GetRawDecimal(entry, "totalAssets").HasValue &&
        (GetRawDecimal(entry, "totalLiab").HasValue || GetRawDecimal(entry, "totalLiabilities").HasValue);

    private static bool IsUsefulCashFlowEntry(JsonElement entry) =>
        GetRawDateTime(entry, "endDate").HasValue &&
        HasAnyRawDecimal(entry, "freeCashFlow", "totalCashFromOperatingActivities", "capitalExpenditures");

    private static bool IsCompleteCashFlowEntry(JsonElement entry) =>
        IsUsefulCashFlowEntry(entry) &&
        (GetRawDecimal(entry, "freeCashFlow").HasValue ||
         (GetRawDecimal(entry, "totalCashFromOperatingActivities").HasValue &&
          GetRawDecimal(entry, "capitalExpenditures").HasValue));

    private static bool IsUsefulEarningsHistoryEntry(JsonElement entry) =>
        HasAnyRawDecimal(entry, "epsActual", "epsEstimate", "revenueActual", "revenueEstimate");

    private static bool IsCompleteEarningsHistoryEntry(JsonElement entry) =>
        IsUsefulEarningsHistoryEntry(entry) &&
        HasAllRawDecimals(entry, "epsActual", "epsEstimate", "revenueActual", "revenueEstimate");

    private static bool IsUsefulEarningsTrendEntry(JsonElement entry) =>
        !string.IsNullOrWhiteSpace(GetOptionalString(entry, "period")) &&
        (GetRawDecimal(entry, "earningsEstimate", "avg").HasValue ||
         GetRawDecimal(entry, "revenueEstimate", "avg").HasValue);

    private static bool IsCompleteEarningsTrendEntry(JsonElement entry) =>
        IsUsefulEarningsTrendEntry(entry) &&
        GetRawDateTime(entry, "endDate").HasValue &&
        GetRawDecimal(entry, "earningsEstimate", "avg").HasValue &&
        GetRawDecimal(entry, "revenueEstimate", "avg").HasValue;

    private static bool TryGetPresentModule(JsonElement result, string moduleName, out JsonElement module)
    {
        module = default;
        return result.ValueKind == JsonValueKind.Object &&
               result.TryGetProperty(moduleName, out module);
    }

    private static bool HasModuleError(JsonElement module) =>
        module.ValueKind == JsonValueKind.Object &&
        module.TryGetProperty("error", out var error) &&
        error.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    private static bool HasAnyRawDecimal(JsonElement? element, params string[] propertyNames) =>
        propertyNames.Any(propertyName => GetRawDecimal(element, propertyName).HasValue);

    private static bool HasAllRawDecimals(JsonElement? element, params string[] propertyNames) =>
        propertyNames.All(propertyName => GetRawDecimal(element, propertyName).HasValue);

    private static JsonElement? GetModule(JsonElement result, string moduleName)
    {
        if (result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty(moduleName, out var module) ||
            module.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return module;
    }

    private static JsonElement? GetStatementArray(JsonElement result, string moduleName, params string[] propertyPath)
    {
        var current = GetModule(result, moduleName);
        if (current is null)
        {
            return null;
        }

        foreach (var path in propertyPath)
        {
            if (current.Value.ValueKind != JsonValueKind.Object ||
                !current.Value.TryGetProperty(path, out var next))
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    private static decimal? GetRawDecimal(JsonElement? element, params string[] propertyPath)
    {
        if (element is null)
        {
            return null;
        }

        var current = element.Value;
        foreach (var propertyName in propertyPath)
        {
            if (current.ValueKind != JsonValueKind.Object ||
                !current.TryGetProperty(propertyName, out current))
            {
                return null;
            }
        }

        return GetDecimalFromElement(current);
    }

    private static decimal? GetDecimalFromElement(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("raw", out var raw))
        {
            return GetDecimalFromElement(raw);
        }

        return element.ValueKind switch
        {
            JsonValueKind.Number when element.TryGetDecimal(out var value) => value,
            JsonValueKind.String when decimal.TryParse(element.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    private static DateTime? GetRawDateTime(JsonElement element, params string[] propertyPath)
    {
        var current = element;
        foreach (var propertyName in propertyPath)
        {
            if (current.ValueKind != JsonValueKind.Object ||
                !current.TryGetProperty(propertyName, out current))
            {
                return null;
            }
        }

        return GetDateFromElement(current);
    }

    private static DateTime? GetDateFromElement(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("raw", out var raw))
        {
            return GetDateFromElement(raw);
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var unixSeconds) && unixSeconds > 0)
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
        }

        if (element.ValueKind == JsonValueKind.String &&
            DateTime.TryParse(
                element.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static string? GetOptionalString(JsonElement? element, params string[] propertyPath)
    {
        if (element is null)
        {
            return null;
        }

        var current = element.Value;
        foreach (var propertyName in propertyPath)
        {
            if (current.ValueKind != JsonValueKind.Object ||
                !current.TryGetProperty(propertyName, out current))
            {
                return null;
            }
        }

        if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("fmt", out var fmt) && fmt.ValueKind == JsonValueKind.String)
        {
            return fmt.GetString();
        }

        return current.ValueKind == JsonValueKind.String ? current.GetString() : null;
    }

    private static DateTime? ResolveAsOfDate(
        IEnumerable<FinancialPeriod> periods,
        IEnumerable<EarningsEvent> earningsEvents)
    {
        var periodDate = periods
            .Where(x => x.PeriodEndDate.HasValue)
            .MaxBy(x => x.PeriodEndDate)?
            .PeriodEndDate;

        var earningsDate = earningsEvents
            .Select(x => x.ReportDate ?? x.FiscalPeriodEnd)
            .Where(x => x.HasValue)
            .Max();

        if (periodDate is null)
        {
            return earningsDate;
        }

        if (earningsDate is null)
        {
            return periodDate;
        }

        return periodDate >= earningsDate ? periodDate : earningsDate;
    }

    private static string CreatePeriodKey(PeriodType periodType, DateTime periodEndDate) =>
        $"{periodType}:{periodEndDate:yyyyMMdd}";

    private static string CreateEarningsKey(DateTime? reportDate, string? fiscalPeriod) =>
        $"{reportDate:yyyyMMdd}:{fiscalPeriod ?? string.Empty}";

    private static string SanitizeForLog(string value) =>
        value.Replace('\r', '_').Replace('\n', '_');

    private sealed record YahooProviderError(string? Code, string? Description);
}
