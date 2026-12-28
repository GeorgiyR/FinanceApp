using System.Net;
using FinanceApp.API.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FinanceApp.Core.Tests;

public class YahooFundamentalsBalanceSheetCashFlowSeparationTests
{
    private const string DefaultSummaryDetail =
        """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"priceToBook":{"raw":3},"currency":"USD"}""";

    private const string DefaultFinancialData =
        """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"USD"}""";

    private const string DefaultKeyStatistics =
        """{"enterpriseValue":{"raw":900},"priceToBook":{"raw":3}}""";

    private const string DefaultIncomeQuarterly =
        """{"incomeStatementHistory":[{"endDate":"2026-03-31","currencyCode":"USD","totalRevenue":{"raw":100},"operatingIncome":{"raw":20},"netIncome":{"raw":10}}]}""";

    [Fact]
    public async Task Regression_OnlyOcfCapexAndFreeCashFlow_DoesNotSetHasBalanceSheetData()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            BuildTimeseries(
                TimeseriesEntry("annualOperatingCashFlow", "12M", "USD", "2026-09-30", "145097000000"),
                TimeseriesEntry("annualCapitalExpenditure", "12M", "USD", "2026-09-30", "-9041000000"),
                TimeseriesEntry("annualFreeCashFlow", "12M", "USD", "2026-09-30", "136056000000")));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.ModuleReport);
        var report = result.ModuleReport!;
        Assert.False(report.HasBalanceSheetData);
        Assert.True(report.HasCashFlowData);
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, report.GetStatus("balanceSheetTimeseries"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, report.GetStatus("cashFlowTimeseries"));
        Assert.False(report.IsComplete);
        Assert.False(result.IsComplete);
        Assert.All(result.Snapshot!.Periods, period =>
        {
            Assert.Null(period.TotalAssets);
            Assert.Null(period.TotalLiabilities);
            Assert.Null(period.TotalDebt);
        });
    }

    [Fact]
    public async Task Regression_OnlyOcfAndFreeCashFlowWithoutCapex_DoesNotSetHasBalanceSheetData()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            BuildTimeseries(
                TimeseriesEntry("annualOperatingCashFlow", "12M", "USD", "2026-09-30", "145097000000"),
                TimeseriesEntry("annualFreeCashFlow", "12M", "USD", "2026-09-30", "136056000000")));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.ModuleReport);
        var report = result.ModuleReport!;
        Assert.False(report.HasBalanceSheetData);
        Assert.True(report.HasCashFlowData);
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, report.GetStatus("balanceSheetTimeseries"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, report.GetStatus("cashFlowTimeseries"));
        Assert.False(result.IsComplete);
        Assert.All(result.Snapshot!.Periods, period =>
        {
            Assert.Null(period.TotalAssets);
            Assert.Null(period.TotalLiabilities);
            Assert.Null(period.TotalDebt);
        });
    }

    [Fact]
    public async Task Regression_OnlyBalanceSheet_SetsHasBalanceSheetDataAndNoCashFlowData()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            BuildTimeseries(
                TimeseriesEntry("quarterlyTotalAssets", "3M", "USD", "2026-09-30", "700"),
                TimeseriesEntry("quarterlyTotalLiabilitiesNetMinorityInterest", "3M", "USD", "2026-09-30", "350"),
                TimeseriesEntry("quarterlyTotalDebt", "3M", "USD", "2026-09-30", "100")));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.ModuleReport);
        var report = result.ModuleReport!;
        Assert.True(report.HasBalanceSheetData);
        Assert.False(report.HasCashFlowData);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, report.GetStatus("balanceSheetTimeseries"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, report.GetStatus("cashFlowTimeseries"));
        Assert.True(report.IsComplete);
        Assert.True(result.IsComplete);
        Assert.Equal(700m, result.Snapshot!.TotalAssets);
        Assert.Equal(350m, result.Snapshot.TotalLiabilities);
    }

    [Fact]
    public async Task Regression_BalanceSheetAndCashFlowTogether_AreAssessedIndependently()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            BuildTimeseries(
                TimeseriesEntry("annualTotalAssets", "12M", "USD", "2026-09-30", "1000"),
                TimeseriesEntry("annualTotalLiabilitiesNetMinorityInterest", "12M", "USD", "2026-09-30", "400"),
                TimeseriesEntry("annualTotalDebt", "12M", "USD", "2026-09-30", "200"),
                TimeseriesEntry("annualOperatingCashFlow", "12M", "USD", "2026-09-30", "150"),
                TimeseriesEntry("annualCapitalExpenditure", "12M", "USD", "2026-09-30", "-30"),
                TimeseriesEntry("annualFreeCashFlow", "12M", "USD", "2026-09-30", "120")));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.ModuleReport);
        var report = result.ModuleReport!;
        Assert.True(report.HasBalanceSheetData);
        Assert.True(report.HasCashFlowData);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, report.GetStatus("balanceSheetTimeseries"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, report.GetStatus("cashFlowTimeseries"));
        Assert.True(report.IsComplete);
        Assert.True(result.IsComplete);
        Assert.Contains(result.Snapshot!.Periods, period =>
            period.PeriodEndDate == new DateTime(2026, 9, 30) &&
            period.TotalAssets == 1000m &&
            period.TotalLiabilities == 400m &&
            period.TotalDebt == 200m);
    }

    [Fact]
    public async Task Regression_CashFlowOnlyWithoutLegacyBalanceSheet_IsNotComplete()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            BuildTimeseries(
                TimeseriesEntry("quarterlyOperatingCashFlow", "3M", "USD", "2026-09-30", "150"),
                TimeseriesEntry("quarterlyCapitalExpenditure", "3M", "USD", "2026-09-30", "-30"),
                TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-09-30", "120")));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.ModuleReport);
        var report = result.ModuleReport!;
        Assert.False(report.HasBalanceSheetData);
        Assert.True(report.HasCashFlowData);
        Assert.False(report.IsComplete);
        Assert.False(result.IsComplete);
        Assert.False(FundamentalsCompleteness.IsComplete(result.Snapshot));
        Assert.False(FundamentalsCompleteness.HasBalanceSheetData(result.Snapshot!));
    }

    [Fact]
    public async Task Regression_CashFlowLoadError_DoesNotClearBalanceSheetData()
    {
        var legacy = BuildLegacyPayload(
            balanceQuarterly: """{"balanceSheetStatements":[{"endDate":"2026-03-31","currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200}}]}""");
        var timeseries = BuildTimeseries(
            TimeseriesEntry("quarterlyTotalAssets", "3M", "USD", "2026-09-30", "700"),
            TimeseriesEntry("quarterlyTotalLiabilitiesNetMinorityInterest", "3M", "USD", "2026-09-30", "350"),
            TimeseriesEntry("quarterlyOperatingCashFlow", "3M", "USD", "2026-09-30", "\"not-a-number\""));

        var result = await GetFundamentalsAsync(legacy, timeseries);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.ModuleReport);
        var report = result.ModuleReport!;
        Assert.True(report.HasBalanceSheetData);
        Assert.False(report.HasCashFlowData);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, report.GetStatus("balanceSheetTimeseries"));
        Assert.Equal(YahooFundamentalsModuleStatus.Failed, report.GetStatus("cashFlowTimeseries"));
        Assert.True(report.IsComplete);
        Assert.Equal(700m, result.Snapshot!.TotalAssets);
        Assert.Equal(350m, result.Snapshot.TotalLiabilities);
        Assert.Contains(result.Snapshot.Periods, period =>
            period.PeriodEndDate == new DateTime(2026, 3, 31) &&
            period.TotalAssets == 500m &&
            period.TotalLiabilities == 200m);
    }

    [Fact]
    public async Task Regression_BalanceSheetTimeseriesError_DoesNotClearLegacyBalanceSheetData()
    {
        var legacy = BuildLegacyPayload(
            balanceQuarterly: """{"balanceSheetStatements":[{"endDate":"2026-03-31","currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200}}]}""");

        var result = await GetFundamentalsAsync(
            legacy,
            timeseriesPayload: "{}",
            timeseriesStatusCode: HttpStatusCode.InternalServerError);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.ModuleReport);
        var report = result.ModuleReport!;
        Assert.True(report.HasBalanceSheetData);
        Assert.False(report.HasCashFlowData);
        Assert.Equal(YahooFundamentalsModuleStatus.Failed, report.GetStatus("balanceSheetTimeseries"));
        Assert.True(report.IsComplete);
        Assert.True(result.IsComplete);
        Assert.Equal(500m, result.Snapshot!.TotalAssets);
        Assert.Equal(200m, result.Snapshot.TotalLiabilities);
    }

    private static async Task<YahooFundamentalsResult> GetFundamentalsAsync(
        string legacyPayload,
        string timeseriesPayload,
        HttpStatusCode timeseriesStatusCode = HttpStatusCode.OK)
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacyPayload);
        coordinator.Enqueue(timeseriesStatusCode, timeseriesPayload);
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(
                new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = new YahooFundamentalsService(
            coordinator,
            sessions,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<YahooFundamentalsService>.Instance,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero)));
        return await service.GetFundamentalsAsync("STX");
    }

    private static string BuildLegacyPayload(
        string? balanceQuarterly = null,
        string? cashflowQuarterly = null)
    {
        var modules = new List<string>
        {
            $"\"summaryDetail\":{DefaultSummaryDetail}",
            $"\"financialData\":{DefaultFinancialData}",
            $"\"defaultKeyStatistics\":{DefaultKeyStatistics}",
            $"\"incomeStatementHistoryQuarterly\":{DefaultIncomeQuarterly}"
        };

        if (balanceQuarterly is not null)
        {
            modules.Add($"\"balanceSheetHistoryQuarterly\":{balanceQuarterly}");
        }

        if (cashflowQuarterly is not null)
        {
            modules.Add($"\"cashflowStatementHistoryQuarterly\":{cashflowQuarterly}");
        }

        return "{\"quoteSummary\":{\"result\":[{" + string.Join(",", modules) + "}]}}";
    }

    private static string BuildTimeseries(params string[] entries) =>
        "{\"timeseries\":{\"error\":null,\"result\":[" + string.Join(",", entries) + "]}}";

    private static string TimeseriesEntry(
        string typeName,
        string periodType,
        string currency,
        string asOfDate,
        string rawJson) =>
        "{\"meta\":{\"type\":[\"" + typeName + "\"]},\"" + typeName + "\":[{" +
        "\"asOfDate\":\"" + asOfDate + "\"," +
        "\"periodType\":\"" + periodType + "\"," +
        "\"currencyCode\":\"" + currency + "\"," +
        "\"reportedValue\":{\"raw\":" + rawJson + "}}]}";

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
            IReadOnlyDictionary<string, string>? additionalHeaders = null) =>
            Task.FromResult(_responses.Dequeue());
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
}
