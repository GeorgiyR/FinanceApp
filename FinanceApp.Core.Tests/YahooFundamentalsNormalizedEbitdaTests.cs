using System.Globalization;
using System.Net;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceApp.Core.Tests;

public class YahooFundamentalsNormalizedEbitdaTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

    private static readonly string[] FourQuarterDates =
    {
        "2025-12-31",
        "2026-03-31",
        "2026-06-30",
        "2026-09-30"
    };

    private const string DefaultSummaryDetail =
        """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"currency":"USD"}""";

    private const string DefaultFinancialData =
        """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"USD"}""";

    private const string DefaultKeyStatistics =
        """{"enterpriseValue":{"raw":900},"priceToBook":{"raw":3}}""";

    [Fact]
    public void Parser_QuarterlyAndAnnualNormalizedEbitda_ExtractsRawValuesPeriodTypeAndCurrency()
    {
        var payload = Timeseries(
            TimeseriesItemWithTimestamps(
                "annualNormalizedEBITDA",
                new[] { 1767139200L },
                EbitdaEntry("2025-12-31", "12M", "USD", "250.5")),
            TimeseriesItem(
                "quarterlyNormalizedEBITDA",
                EbitdaEntry("2026-09-30", "3M", "USD", "60"),
                EbitdaEntry("2026-06-30", "3M", "USD", "50")),
            TimeseriesItem("annualEBITDA", EbitdaEntry("2025-12-31", "12M", "USD", "200")),
            TimeseriesItem("trailingNormalizedEBITDA", EbitdaEntry("2026-09-30", "TTM", "USD", "100")));
        var logger = new ListLogger<YahooFundamentalsNormalizedEbitdaTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, parsed.Status);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, parsed.EbitdaStatus);
        Assert.Equal(3, parsed.Periods.Count);

        var annual = Assert.Single(parsed.Periods, x => x.PeriodType == PeriodType.Annual);
        Assert.Equal(new DateTime(2025, 12, 31), annual.PeriodEndDate);
        Assert.Equal("USD", annual.Currency);
        Assert.Equal(250.5m, annual.NormalizedEbitda);
        Assert.Null(annual.OperatingIncome);
        Assert.Null(annual.TotalAssets);

        var latestQuarter = Assert.Single(parsed.Periods, x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal("USD", latestQuarter.Currency);
        Assert.Equal(60m, latestQuarter.NormalizedEbitda);
        Assert.Null(latestQuarter.TotalAssets);
        Assert.Contains(parsed.Periods, x =>
            x.PeriodType == PeriodType.Quarterly &&
            x.PeriodEndDate == new DateTime(2026, 6, 30) &&
            x.NormalizedEbitda == 50m);

        Assert.Contains(logger.Messages, x => x.Contains("ignored unknown type annualEBITDA", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("ignored unknown type trailingNormalizedEBITDA", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_NormalizedEbitdaRejectsUnexpectedPeriodTypeAndMissingCurrency()
    {
        var payload = Timeseries(
            TimeseriesItem(
                "quarterlyNormalizedEBITDA",
                EbitdaEntry("2026-09-30", "12M", "USD", "60"),
                EbitdaEntry("2026-06-30", "3M", null, "50")),
            TimeseriesItem(
                "annualNormalizedEBITDA",
                EbitdaEntry("2025-12-31", "3M", "USD", "250")));
        var logger = new ListLogger<YahooFundamentalsNormalizedEbitdaTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        Assert.Empty(parsed.Periods);
        Assert.Equal(YahooFundamentalsModuleStatus.Failed, parsed.EbitdaStatus);
        Assert.Contains(logger.Messages, x => x.Contains("unexpected periodType", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("currencyCode is missing", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_NormalizedEbitdaNullAndMetaOnly_ReturnsEmptyNotZero()
    {
        var payload = Timeseries(
            TimeseriesItem(
                "quarterlyNormalizedEBITDA",
                EbitdaEntry("2026-09-30", "3M", "USD", "null"),
                "{\"asOfDate\":\"2026-06-30\",\"periodType\":\"3M\",\"currencyCode\":\"USD\"}"),
            "{\"meta\":{\"type\":[\"annualNormalizedEBITDA\"]}}");
        var logger = new ListLogger<YahooFundamentalsNormalizedEbitdaTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        Assert.Equal(YahooFundamentalsModuleStatus.Empty, parsed.Status);
        Assert.Equal(YahooFundamentalsModuleStatus.Empty, parsed.EbitdaStatus);
        Assert.Empty(parsed.Periods);
    }

    [Fact]
    public void Parser_NormalizedEbitdaCurrencyConflict_DiscardsOnlyEbitdaAndKeepsOtherMetrics()
    {
        var payload = Timeseries(
            TimeseriesItem(
                "quarterlyTotalAssets",
                EbitdaEntry("2026-09-30", "3M", "USD", "700")),
            TimeseriesItem(
                "quarterlyNormalizedEBITDA",
                EbitdaEntry("2026-09-30", "3M", "EUR", "60")));
        var logger = new ListLogger<YahooFundamentalsNormalizedEbitdaTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        var period = Assert.Single(parsed.Periods);
        Assert.Equal("USD", period.Currency);
        Assert.Equal(700m, period.TotalAssets);
        Assert.Null(period.NormalizedEbitda);
        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, parsed.BalanceSheetStatus);
        Assert.Contains(logger.Messages, x =>
            x.Contains("conflicting currencies", StringComparison.Ordinal) &&
            x.Contains("normalized EBITDA values are ignored", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesNormalizedEbitda_MergesIntoExistingLegacyPeriodWithoutChangingOtherMetrics()
    {
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2026-09-30", Revenue: 40m, NetIncome: 4m, OperatingIncome: 5m));
        var timeseries = Timeseries(
            TimeseriesItem(
                "quarterlyNormalizedEBITDA",
                EbitdaEntry("2026-09-30", "3M", "USD", "75")));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal(new DateTime(2026, 9, 30), period.PeriodEndDate);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(75m, period.Ebitda);
        Assert.Equal(40m, period.Revenue);
        Assert.Equal(4m, period.NetIncome);
        Assert.Equal(5m, period.OperatingIncome);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport!.GetStatus("normalizedEbitdaTimeseries"));
        var request = Assert.Single(coordinator.Requests, x => x.Url.Contains("/fundamentals-timeseries/", StringComparison.Ordinal));
        Assert.Contains("annualNormalizedEBITDA", request.Url, StringComparison.Ordinal);
        Assert.Contains("quarterlyNormalizedEBITDA", request.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("annualEBITDA", request.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetFundamentalsAsync_MissingTimeseriesNormalizedEbitda_KeepsExistingValueAndNewPeriodNull()
    {
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2026-09-30", Revenue: 40m, NetIncome: 4m, Ebitda: 66m));
        var timeseries = Timeseries(
            TimeseriesItem(
                "quarterlyTotalAssets",
                EbitdaEntry("2026-09-30", "3M", "USD", "700")),
            "{\"meta\":{\"type\":[\"quarterlyNormalizedEBITDA\"]}}");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal(66m, period.Ebitda);
        Assert.Equal(700m, period.TotalAssets);
        Assert.Equal(YahooFundamentalsModuleStatus.Empty, result.ModuleReport!.GetStatus("normalizedEbitdaTimeseries"));
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesOnlyNormalizedEbitda_CreatesPeriodsAndDoesNotChangeFinancialDataEbitdaTtm()
    {
        var financialData = """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"ebitda":{"raw":888},"financialCurrency":"USD"}""";
        var timeseries = BuildQuarterlyNormalizedEbitdaTimeseries("USD", 10m, 20m, 30m, 40m);
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(financialData: financialData, incomeQuarterly: null));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(888m, snapshot.EbitdaTtm);
        Assert.Equal(FundamentalsFieldUpdateState.Present, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.EbitdaTtm));
        Assert.Equal(4, snapshot.Periods.Count);
        Assert.All(snapshot.Periods, period =>
        {
            Assert.Equal(PeriodType.Quarterly, period.PeriodType);
            Assert.Equal("USD", period.ReportedCurrency);
            Assert.NotNull(period.Ebitda);
            Assert.Null(period.Revenue);
            Assert.Null(period.OperatingIncome);
        });
        Assert.Equal(new[] { 10m, 20m, 30m, 40m }, snapshot.Periods
            .OrderBy(x => x.PeriodEndDate)
            .Select(x => x.Ebitda!.Value)
            .ToArray());
    }

    [Fact]
    public async Task GetFundamentalsAsync_LegacyEbitdaTtmIsPreservedWhenTimeseriesNormalizedEbitdaDiffers()
    {
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2025-12-31", Revenue: 10m, NetIncome: 1m, Ebitda: 3m),
            new IncomeQuarter("2026-03-31", Revenue: 20m, NetIncome: 2m, Ebitda: 4m),
            new IncomeQuarter("2026-06-30", Revenue: 30m, NetIncome: 3m, Ebitda: 5m),
            new IncomeQuarter("2026-09-30", Revenue: 40m, NetIncome: 4m, Ebitda: 6m));
        var timeseries = BuildQuarterlyNormalizedEbitdaTimeseries("USD", 10m, 20m, 30m, 40m);
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(18m, snapshot.EbitdaTtm);
        Assert.Equal(
            new[] { 10m, 20m, 30m, 40m },
            snapshot.Periods.OrderBy(x => x.PeriodEndDate).Select(x => x.Ebitda!.Value).ToArray());
    }

    [Fact]
    public async Task GetFundamentalsAsync_AnnualAndQuarterlyNormalizedEbitda_UseProperPeriodTypesAndCurrencies()
    {
        var timeseries = Timeseries(
            TimeseriesItem(
                "annualNormalizedEBITDA",
                EbitdaEntry("2025-12-31", "12M", "EUR", "123")),
            TimeseriesItem(
                "quarterlyNormalizedEBITDA",
                EbitdaEntry("2026-09-30", "3M", "EUR", "45")));
        var financialData = """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"EUR"}""";
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(financialData: financialData, incomeQuarterly: null));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var annual = Assert.Single(result.Snapshot!.Periods, x => x.PeriodType == PeriodType.Annual);
        Assert.Equal(new DateTime(2025, 12, 31), annual.PeriodEndDate);
        Assert.Equal("EUR", annual.ReportedCurrency);
        Assert.Equal(123m, annual.Ebitda);
        var quarterly = Assert.Single(result.Snapshot.Periods, x => x.PeriodType == PeriodType.Quarterly);
        Assert.Equal(new DateTime(2026, 9, 30), quarterly.PeriodEndDate);
        Assert.Equal("EUR", quarterly.ReportedCurrency);
        Assert.Equal(45m, quarterly.Ebitda);
    }

    [Fact]
    public async Task GetFundamentalsAsync_CurrencyConflictBetweenLegacyPeriodAndTimeseriesNormalizedEbitda_PreservesExistingValues()
    {
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2026-09-30", Revenue: 40m, NetIncome: 4m, Ebitda: 66m));
        var timeseries = Timeseries(
            TimeseriesItem(
                "quarterlyNormalizedEBITDA",
                EbitdaEntry("2026-09-30", "3M", "EUR", "75")));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(66m, period.Ebitda);
        Assert.Contains(logger.Messages, x => x.Contains("currency conflict", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Refresh_NormalizedEbitda_PersistsPeriodsAndRepeatedRefreshIsIdempotent()
    {
        var legacy = BuildLegacyPayload(
            financialData: """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"USD"}""",
            incomeQuarterly: null);
        var timeseries = BuildQuarterlyNormalizedEbitdaTimeseries("USD", 10m, 20m, 30m, 40m);
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);

        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(79, "STX"));
        await context.SaveChangesAsync();
        var yahooService = CreateService(
            coordinator,
            new StubYahooSessionService(),
            new ListLogger<YahooFundamentalsService>(),
            new FixedTimeProvider(FixedNow));
        var fundamentalsService = CreateFundamentalsService(context, yahooService);

        var first = await fundamentalsService.RefreshFundamentalsAsync(79);
        var afterFirst = await ReloadSnapshotAsync(context);

        Assert.Equal(FundamentalsState.Stale, first.State);
        Assert.Equal(4, afterFirst.Periods.Count);
        Assert.Equal(
            new[] { 10m, 20m, 30m, 40m },
            afterFirst.Periods.OrderBy(x => x.PeriodEndDate).Select(x => x.Ebitda!.Value).ToArray());
        Assert.Null(afterFirst.EbitdaTtm);
        var firstIds = afterFirst.Periods.Select(x => x.Id).OrderBy(x => x).ToArray();

        var second = await fundamentalsService.RefreshFundamentalsAsync(79);
        var afterSecond = await ReloadSnapshotAsync(context);

        Assert.Equal(FundamentalsState.Stale, second.State);
        Assert.Equal(4, afterSecond.Periods.Count);
        Assert.Equal(firstIds, afterSecond.Periods.Select(x => x.Id).OrderBy(x => x).ToArray());
        Assert.Equal(0, afterSecond.Periods.GroupBy(x => (x.PeriodType, x.PeriodEndDate)).Count(group => group.Count() > 1));
        Assert.Equal(
            new[] { 10m, 20m, 30m, 40m },
            afterSecond.Periods.OrderBy(x => x.PeriodEndDate).Select(x => x.Ebitda!.Value).ToArray());
        Assert.All(afterSecond.Periods, period => Assert.Equal("USD", period.ReportedCurrency));
    }

    private sealed record IncomeQuarter(
        string EndDate,
        decimal? Revenue = null,
        decimal? NetIncome = null,
        decimal? Ebitda = null,
        decimal? OperatingIncome = null);

    private static string BuildQuarterlyNormalizedEbitdaTimeseries(string currency, params decimal?[] values)
    {
        var entries = new string[FourQuarterDates.Length];
        for (var index = 0; index < FourQuarterDates.Length; index++)
        {
            var value = index < values.Length ? values[index] : null;
            var raw = value.HasValue
                ? value.Value.ToString(CultureInfo.InvariantCulture)
                : "null";
            entries[index] = EbitdaEntry(FourQuarterDates[index], "3M", currency, raw);
        }

        return Timeseries(TimeseriesItem("quarterlyNormalizedEBITDA", entries));
    }

    private static string Timeseries(params string[] items) =>
        "{\"timeseries\":{\"error\":null,\"result\":[" + string.Join(",", items) + "]}}";

    private static string TimeseriesItem(string typeName, params string[] entries) =>
        "{\"meta\":{\"type\":[\"" + typeName + "\"]},\"" + typeName + "\":[" +
        string.Join(",", entries) + "]}";

    private static string TimeseriesItemWithTimestamps(
        string typeName,
        IEnumerable<long> timestamps,
        params string[] entries) =>
        "{\"meta\":{\"type\":[\"" + typeName + "\"]},\"timestamp\":[" +
        string.Join(",", timestamps.Select(x => x.ToString(CultureInfo.InvariantCulture))) + "],\"" +
        typeName + "\":[" + string.Join(",", entries) + "]}";

    private static string EbitdaEntry(
        string asOfDate,
        string periodType,
        string? currency,
        string rawValue)
    {
        var fields = new List<string>
        {
            $"\"asOfDate\":\"{asOfDate}\"",
            $"\"periodType\":\"{periodType}\""
        };
        if (currency is not null)
        {
            fields.Add($"\"currencyCode\":\"{currency}\"");
        }

        fields.Add($"\"reportedValue\":{{\"raw\":{rawValue}}}");
        return "{" + string.Join(",", fields) + "}";
    }

    private static string BuildLegacyPayload(
        string summaryDetail = DefaultSummaryDetail,
        string? financialData = DefaultFinancialData,
        string? defaultKeyStatistics = DefaultKeyStatistics,
        string? incomeQuarterly = null)
    {
        var modules = new List<string>();
        AddModule(modules, "summaryDetail", summaryDetail);
        AddModule(modules, "financialData", financialData);
        AddModule(modules, "defaultKeyStatistics", defaultKeyStatistics);
        AddModule(modules, "incomeStatementHistoryQuarterly", incomeQuarterly);
        return "{\"quoteSummary\":{\"result\":[{" + string.Join(",", modules) + "}]}}";
    }

    private static void AddModule(List<string> modules, string moduleName, string? moduleJson)
    {
        if (moduleJson is not null)
        {
            modules.Add($"\"{moduleName}\":{moduleJson}");
        }
    }

    private static string BuildIncomeModule(string? currency, params IncomeQuarter[] quarters)
    {
        var entries = quarters.Select(quarter =>
        {
            var fields = new List<string> { $"\"endDate\":\"{quarter.EndDate}\"" };
            if (currency is not null)
            {
                fields.Add($"\"currencyCode\":\"{currency}\"");
            }

            AddDecimalField(fields, "totalRevenue", quarter.Revenue);
            AddDecimalField(fields, "netIncome", quarter.NetIncome);
            AddDecimalField(fields, "ebitda", quarter.Ebitda);
            AddDecimalField(fields, "operatingIncome", quarter.OperatingIncome);
            return "{" + string.Join(",", fields) + "}";
        });
        return "{\"incomeStatementHistory\":[" + string.Join(",", entries) + "]}";
    }

    private static void AddDecimalField(List<string> fields, string name, decimal? value)
    {
        if (value.HasValue)
        {
            fields.Add($"\"{name}\":{{\"raw\":{value.Value.ToString(CultureInfo.InvariantCulture)}}}");
        }
    }

    private static YahooFundamentalsService CreateService(
        StubYahooRequestCoordinator coordinator,
        ListLogger<YahooFundamentalsService> logger,
        TimeProvider timeProvider) =>
        CreateService(coordinator, new StubYahooSessionService(), logger, timeProvider);

    private static YahooFundamentalsService CreateService(
        StubYahooRequestCoordinator coordinator,
        StubYahooSessionService sessions,
        ListLogger<YahooFundamentalsService> logger,
        TimeProvider timeProvider) =>
        new(coordinator, sessions, logger, timeProvider);

    private static FundamentalsService CreateFundamentalsService(
        AppDbContext context,
        IYahooFundamentalsService yahooService) =>
        new(
            context,
            yahooService,
            Options.Create(new YahooFinanceOptions
            {
                FundamentalsCacheDuration = TimeSpan.FromHours(24),
                EarningsCacheDuration = TimeSpan.FromHours(6)
            }),
            new FixedTimeProvider(FixedNow),
            NullLogger<FundamentalsService>.Instance);

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new AppDbContext(options);
    }

    private static Task<CompanyFundamentalsSnapshot> ReloadSnapshotAsync(AppDbContext context) =>
        context.FundamentalsSnapshots
            .AsNoTracking()
            .Include(x => x.Periods)
            .SingleAsync(x => x.StockId == 79);

    private static Stock CreateStock(int id, string ticker) =>
        new()
        {
            Id = id,
            Ticker = ticker,
            Exchange = StockExchanges.Nyse,
            Name = ticker,
            CommonName = ticker
        };

    private sealed class StubYahooRequestCoordinator : IYahooRequestCoordinator
    {
        private readonly Queue<StubReply> _replies = new();

        public List<YahooRequest> Requests { get; } = [];

        public void Enqueue(HttpStatusCode statusCode, string content) =>
            _replies.Enqueue(new StubReply(new YahooHttpResponse(statusCode, content), null));

        public Task<YahooHttpResponse> GetAsync(
            string url,
            string requestLabel,
            YahooRequestExecutionOptions executionOptions,
            CancellationToken cancellationToken = default,
            IReadOnlyDictionary<string, string>? additionalHeaders = null)
        {
            Requests.Add(new YahooRequest(url, requestLabel));
            if (_replies.Count == 0)
            {
                throw new InvalidOperationException("No response configured.");
            }

            var reply = _replies.Dequeue();
            if (reply.Exception is not null)
            {
                throw reply.Exception;
            }

            return Task.FromResult(reply.Response!);
        }
    }

    private sealed record StubReply(YahooHttpResponse? Response, Exception? Exception);

    private sealed record YahooRequest(string Url, string RequestLabel);

    private sealed class StubYahooSessionService : IYahooSessionService
    {
        public Task<YahooSessionAcquisitionResult> GetSessionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(YahooSessionAcquisitionResult.Success(new YahooSession(
                "A1=sessionCookie",
                "crumb",
                DateTimeOffset.UtcNow.AddMinutes(20))));

        public Task InvalidateSessionAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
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
