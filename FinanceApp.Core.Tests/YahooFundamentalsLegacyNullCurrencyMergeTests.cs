using System.Globalization;
using System.Net;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FinanceApp.Core.Tests;

public class YahooFundamentalsLegacyNullCurrencyMergeTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    private const string DefaultSummaryDetail =
        """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"priceToBook":{"raw":3},"currency":"USD"}""";

    private const string DefaultFinancialData =
        """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"USD"}""";

    private const string DefaultKeyStatistics =
        """{"enterpriseValue":{"raw":900}}""";

    // T1: legacy currency NULL + Timeseries USD -> merge and adopt USD.
    [Fact]
    public async Task T1_LegacyNullCurrency_TimeseriesUsd_MergesAndAdoptsUsd()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", currency: null, revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.FinancialCurrency);
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Equal(50m, period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("known currency adopted", StringComparison.Ordinal));
    }

    // T2: legacy currency NULL + Timeseries EUR -> merge and adopt EUR (no hardcoded USD).
    [Fact]
    public async Task T2_LegacyNullCurrency_TimeseriesEur_MergesAndAdoptsEur()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"EUR"}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", currency: null, revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "EUR", "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal("EUR", period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Equal(50m, period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("known currency adopted", StringComparison.Ordinal) &&
            message.Contains("providerCurrency=EUR", StringComparison.Ordinal));
    }

    // T2b: legacy currency NULL + Timeseries EUR without declared financialCurrency -> EUR is derived from periods.
    [Fact]
    public async Task T2b_LegacyNullCurrency_TimeseriesEurWithoutDeclaredFinancialCurrency_DerivesEur()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: "{}",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", currency: null, revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "EUR", "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal("EUR", period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Equal(50m, period.FreeCashFlow);
    }

    // T3: legacy USD + Timeseries USD -> merge.
    [Fact]
    public async Task T3_LegacyUsd_TimeseriesUsd_Merges()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", "USD", revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Equal(50m, period.FreeCashFlow);
        Assert.DoesNotContain(logger.Messages, message =>
            message.Contains("currency conflict", StringComparison.Ordinal));
    }

    // T4: legacy USD + Timeseries EUR -> currency protection blocks the merge.
    [Fact]
    public async Task T4_LegacyUsd_TimeseriesEur_IsBlockedAndValuesPreserved()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", "USD", revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "EUR", "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Null(period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("currency conflict", StringComparison.Ordinal) &&
            message.Contains("existingCurrency=USD", StringComparison.Ordinal) &&
            message.Contains("providerCurrency=EUR", StringComparison.Ordinal));
    }

    // Legacy NULL + Timeseries USD conflicting with trusted financialCurrency EUR -> do not adopt or merge.
    [Fact]
    public async Task LegacyNullCurrency_TimeseriesUsdConflictsWithTrustedFinancialCurrencyEur_SkipsMerge()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"EUR"}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", currency: null, revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Null(period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Null(period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("existingCurrency=unknown", StringComparison.Ordinal) &&
            message.Contains("financialCurrency=EUR", StringComparison.Ordinal) &&
            message.Contains("providerCurrency=USD", StringComparison.Ordinal));
    }

    // T5: legacy EUR + Timeseries NULL currency -> reliable legacy currency is preserved.
    [Fact]
    public async Task T5_LegacyEur_TimeseriesMissingCurrency_PreservesEur()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"EUR"}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", "EUR", revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", currency: null, "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal("EUR", period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Null(period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("currencyCode is missing", StringComparison.Ordinal));
    }

    // T6: both legacy and Timeseries currency NULL -> currency remains unknown.
    [Fact]
    public async Task T6_BothLegacyAndTimeseriesCurrencyNull_RemainsUnknown()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: "{}",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", currency: null, revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", currency: null, "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Null(snapshot.FinancialCurrency);
        var period = Assert.Single(snapshot.Periods);
        Assert.Null(period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Null(period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("currencyCode is missing", StringComparison.Ordinal));
    }

    // T7: non-matching periods are not merged and do not relabel the legacy period.
    [Fact]
    public async Task T7_LegacyNullCurrency_TimeseriesDifferentPeriod_DoesNotMerge()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: "{}",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-06-30", currency: null, revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(2, snapshot.Periods.Count);
        var legacyPeriod = Assert.Single(snapshot.Periods, period =>
            period.PeriodEndDate == new DateTime(2026, 6, 30));
        Assert.Null(legacyPeriod.ReportedCurrency);
        Assert.Equal(100m, legacyPeriod.Revenue);
        Assert.Null(legacyPeriod.FreeCashFlow);
        var timeseriesPeriod = Assert.Single(snapshot.Periods, period =>
            period.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal("USD", timeseriesPeriod.ReportedCurrency);
        Assert.Equal(50m, timeseriesPeriod.FreeCashFlow);
        Assert.DoesNotContain(logger.Messages, message =>
            message.Contains("known currency adopted", StringComparison.Ordinal));
    }

    // T8: multiple NULL-currency quarters are all merged and attributed from Timeseries.
    [Fact]
    public async Task T8_MultipleLegacyNullCurrencyQuarters_AllMergedWithTimeseriesUsd()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-12-31", currency: null, revenue: 10m),
                IncomeStatement("2026-03-31", currency: null, revenue: 20m),
                IncomeStatement("2026-06-30", currency: null, revenue: 30m),
                IncomeStatement("2026-09-30", currency: null, revenue: 40m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2025-12-31", 1m),
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-03-31", 2m),
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-06-30", 3m),
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-09-30", 4m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(4, snapshot.Periods.Count);
        Assert.All(snapshot.Periods, period => Assert.Equal("USD", period.ReportedCurrency));
        var byDate = snapshot.Periods.ToDictionary(period => period.PeriodEndDate!.Value);
        Assert.Equal(10m, byDate[new DateTime(2025, 12, 31)].Revenue);
        Assert.Equal(1m, byDate[new DateTime(2025, 12, 31)].FreeCashFlow);
        Assert.Equal(20m, byDate[new DateTime(2026, 3, 31)].Revenue);
        Assert.Equal(2m, byDate[new DateTime(2026, 3, 31)].FreeCashFlow);
        Assert.Equal(30m, byDate[new DateTime(2026, 6, 30)].Revenue);
        Assert.Equal(3m, byDate[new DateTime(2026, 6, 30)].FreeCashFlow);
        Assert.Equal(40m, byDate[new DateTime(2026, 9, 30)].Revenue);
        Assert.Equal(4m, byDate[new DateTime(2026, 9, 30)].FreeCashFlow);
        Assert.Equal("USD", snapshot.FinancialCurrency);
    }

    // T10: four same-currency quarters -> successful TTM after NULL legacy currencies are attributed.
    [Fact]
    public async Task T10_FourQuartersAfterCurrencyAdoption_CalculateTtm()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-12-31", currency: null, revenue: 10m, netIncome: 1m),
                IncomeStatement("2026-03-31", currency: null, revenue: 20m, netIncome: 2m),
                IncomeStatement("2026-06-30", currency: null, revenue: 30m, netIncome: 3m),
                IncomeStatement("2026-09-30", currency: null, revenue: 40m, netIncome: 4m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2025-12-31", 1m),
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-03-31", 2m),
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-06-30", 3m),
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-09-30", 4m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.FinancialCurrency);
        Assert.Equal(100m, snapshot.RevenueTtm);
        Assert.Equal(10m, snapshot.NetIncomeTtm);
        Assert.Equal(10m, snapshot.FreeCashFlowTtm);
        var metadata = result.UpdateMetadata!;
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.NetIncomeTtm));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.FreeCashFlowTtm));
    }

    // T11: mixed-currency TTM is blocked by the strict currency guard.
    [Fact]
    public async Task T11_MixedCurrencyQuarters_TtmIsBlocked()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-12-31", "USD", revenue: 10m, netIncome: 1m),
                IncomeStatement("2026-03-31", "USD", revenue: 20m, netIncome: 2m),
                IncomeStatement("2026-06-30", "EUR", revenue: 30m, netIncome: 3m),
                IncomeStatement("2026-09-30", "EUR", revenue: 40m, netIncome: 4m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.FinancialCurrency);
        Assert.Null(snapshot.NetIncomeTtm);
        Assert.Equal(
            FundamentalsFieldUpdateState.RejectedCurrencyConflict,
            result.UpdateMetadata!.GetState(FundamentalsSnapshotField.NetIncomeTtm));
        Assert.Contains(logger.Messages, message =>
            message.Contains("income TTM omitted", StringComparison.Ordinal) &&
            message.Contains("PeriodCurrencyMismatch", StringComparison.Ordinal));
    }

    // T12: existing known currencies are preserved when Timeseries carries missing currency entries.
    [Fact]
    public async Task T12_KnownCurrencies_TimeseriesMissingCurrency_PreservesKnownCurrencies()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: "{}",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2026-03-31", "EUR", revenue: 30m),
                IncomeStatement("2026-06-30", "USD", revenue: 40m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", currency: null, "2026-06-30", 50m),
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-09-30", 60m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        var eurPeriod = Assert.Single(snapshot.Periods, period =>
            period.PeriodEndDate == new DateTime(2026, 3, 31));
        Assert.Equal("EUR", eurPeriod.ReportedCurrency);
        Assert.Equal(30m, eurPeriod.Revenue);
        var usdPeriod = Assert.Single(snapshot.Periods, period =>
            period.PeriodEndDate == new DateTime(2026, 6, 30));
        Assert.Equal("USD", usdPeriod.ReportedCurrency);
        Assert.Equal(40m, usdPeriod.Revenue);
        Assert.Null(usdPeriod.FreeCashFlow);
        var newPeriod = Assert.Single(snapshot.Periods, period =>
            period.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal("USD", newPeriod.ReportedCurrency);
        Assert.Equal(60m, newPeriod.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("currencyCode is missing", StringComparison.Ordinal));
    }

    private static async Task<YahooFundamentalsResult> GetFundamentalsAsync(
        string legacyPayload,
        string? timeseriesPayload = null,
        ILogger<YahooFundamentalsService>? logger = null,
        DateTimeOffset? now = null)
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacyPayload);
        if (timeseriesPayload is not null)
        {
            coordinator.Enqueue(HttpStatusCode.OK, timeseriesPayload);
        }

        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(
                new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = new YahooFundamentalsService(
            coordinator,
            sessions,
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<YahooFundamentalsService>.Instance,
            new FixedTimeProvider(now ?? FixedNow));
        return await service.GetFundamentalsAsync("TEST");
    }

    private static string BuildLegacyPayload(
        string summaryDetail = DefaultSummaryDetail,
        string financialData = DefaultFinancialData,
        string defaultKeyStatistics = DefaultKeyStatistics,
        string? incomeQuarterly = null,
        string? incomeAnnual = null,
        string? balanceQuarterly = null,
        string? balanceAnnual = null,
        string? cashflowQuarterly = null,
        string? cashflowAnnual = null)
    {
        var modules = new List<string>
        {
            $"\"summaryDetail\":{summaryDetail}",
            $"\"financialData\":{financialData}",
            $"\"defaultKeyStatistics\":{defaultKeyStatistics}"
        };
        AddModule(modules, "incomeStatementHistoryQuarterly", incomeQuarterly);
        AddModule(modules, "incomeStatementHistory", incomeAnnual);
        AddModule(modules, "balanceSheetHistoryQuarterly", balanceQuarterly);
        AddModule(modules, "balanceSheetHistory", balanceAnnual);
        AddModule(modules, "cashflowStatementHistoryQuarterly", cashflowQuarterly);
        AddModule(modules, "cashflowStatementHistory", cashflowAnnual);
        return "{\"quoteSummary\":{\"result\":[{" + string.Join(",", modules) + "}]}}";
    }

    private static void AddModule(List<string> modules, string moduleName, string? moduleJson)
    {
        if (moduleJson is not null)
        {
            modules.Add($"\"{moduleName}\":{moduleJson}");
        }
    }

    private static string IncomeModule(params string[] entries) =>
        "{\"incomeStatementHistory\":[" + string.Join(",", entries) + "]}";

    private static string IncomeStatement(
        string endDate,
        string? currency = "USD",
        decimal? revenue = null,
        decimal? netIncome = null,
        string? reportedCurrency = null)
    {
        var fields = new List<string> { $"\"endDate\":\"{endDate}\"" };
        AddRawString(fields, "currencyCode", currency);
        AddRawString(fields, "reportedCurrency", reportedCurrency);
        AddDecimal(fields, "totalRevenue", revenue);
        AddDecimal(fields, "netIncome", netIncome);
        return "{" + string.Join(",", fields) + "}";
    }

    private static string Timeseries(params string[] entries) =>
        "{\"timeseries\":{\"error\":null,\"result\":[" + string.Join(",", entries) + "]}}";

    private static string TimeseriesEntry(
        string typeName,
        string periodType,
        string? currency,
        string asOfDate,
        decimal value)
    {
        var currencyField = currency is null
            ? string.Empty
            : "\"currencyCode\":\"" + currency + "\",";
        return "{\"meta\":{\"type\":[\"" + typeName + "\"]},\"" + typeName + "\":[{" +
               "\"asOfDate\":\"" + asOfDate + "\"," +
               "\"periodType\":\"" + periodType + "\"," +
               currencyField +
               "\"reportedValue\":{\"raw\":" + value.ToString(CultureInfo.InvariantCulture) + "}}]}";
    }

    private static void AddRawString(List<string> fields, string name, string? value)
    {
        if (value is not null)
        {
            fields.Add($"\"{name}\":\"{value}\"");
        }
    }

    private static void AddDecimal(List<string> fields, string name, decimal? value)
    {
        if (value.HasValue)
        {
            fields.Add($"\"{name}\":{{\"raw\":{value.Value.ToString(CultureInfo.InvariantCulture)}}}");
        }
    }

    private sealed class StubYahooRequestCoordinator : IYahooRequestCoordinator
    {
        private readonly Queue<YahooHttpResponse> _responses = new();

        public void Enqueue(HttpStatusCode statusCode, string content) =>
            _responses.Enqueue(new YahooHttpResponse(statusCode, content));

        public Task<YahooHttpResponse> GetAsync(
            string url,
            string requestLabel,
            YahooRequestExecutionOptions executionOptions,
            CancellationToken cancellationToken = default,
            IReadOnlyDictionary<string, string>? additionalHeaders = null)
        {
            if (_responses.Count == 0)
            {
                return Task.FromResult(new YahooHttpResponse(
                    HttpStatusCode.OK,
                    """{"timeseries":{"result":[],"error":null}}"""));
            }

            return Task.FromResult(_responses.Dequeue());
        }
    }

    private sealed class StubYahooSessionService(YahooSessionAcquisitionResult sessionResult) : IYahooSessionService
    {
        private readonly Queue<YahooSessionAcquisitionResult> _results = new([sessionResult]);

        public Task<YahooSessionAcquisitionResult> GetSessionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_results.Dequeue());

        public Task InvalidateSessionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
