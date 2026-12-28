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

public class FundamentalsServiceCashFlowMergeTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTime OriginalFetchedAtUtc = FixedNow.AddHours(-12).UtcDateTime;
    private static readonly DateTime QuarterEnd = new(2026, 6, 30);

    [Fact]
    public async Task RefreshFundamentalsAsync_PartialResponseWithoutCashFlow_PreservesOldCashFlowAndTtm()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateExistingSnapshot(1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            CreateProviderSnapshot(
                null,
                ProviderPeriod(
                    PeriodType.Quarterly,
                    QuarterEnd,
                    revenue: 150m,
                    totalAssets: 210m,
                    totalLiabilities: 115m)),
            isComplete: false));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await ReloadSnapshotAsync(context);

        Assert.Equal(FundamentalsState.Stale, result.State);
        Assert.Equal(OriginalFetchedAtUtc, persisted.FetchedAtUtc);
        Assert.Equal(100m, persisted.FreeCashFlowTtm);
        var period = Assert.Single(persisted.Periods);
        Assert.Equal(150m, period.Revenue);
        Assert.Equal(100m, period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Equal(100m, period.FreeCashFlow);
        Assert.Equal(OriginalFetchedAtUtc, period.FetchedAtUtc);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_CashFlowTimeseriesLoadError_PreservesOldCashFlowAndTtm()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateExistingSnapshot(1));
        await context.SaveChangesAsync();

        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyQuoteSummaryPayload());
        coordinator.Enqueue(HttpStatusCode.InternalServerError, "{}");
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(
                new YahooSession("A1=sessionCookie", "crumb", FixedNow.AddMinutes(20))));
        var logger = new ListLogger<YahooFundamentalsService>();
        var yahooService = new YahooFundamentalsService(
            coordinator,
            sessions,
            logger,
            new FixedTimeProvider(FixedNow));
        var service = CreateService(context, yahooService);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await ReloadSnapshotAsync(context);

        Assert.Equal(FundamentalsState.Fresh, result.State);
        Assert.Equal(100m, persisted.FreeCashFlowTtm);
        var period = Assert.Single(persisted.Periods);
        Assert.Equal(150m, period.Revenue);
        Assert.Equal(210m, period.TotalAssets);
        Assert.Equal(115m, period.TotalLiabilities);
        Assert.Equal(100m, period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Equal(100m, period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("legacy fundamentals data preserved", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_CorrectNewFreeCashFlow_ReplacesOldValueAndTtm()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateExistingSnapshot(1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            CreateProviderSnapshot(
                70m,
                ProviderPeriod(
                    PeriodType.Quarterly,
                    QuarterEnd,
                    ocf: 100m,
                    capex: -30m)),
            isComplete: true));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await ReloadSnapshotAsync(context);

        Assert.Equal(FundamentalsState.Fresh, result.State);
        Assert.Equal(70m, persisted.FreeCashFlowTtm);
        var period = Assert.Single(persisted.Periods);
        Assert.Equal(100m, period.OperatingCashFlow);
        Assert.Equal(-30m, period.CapitalExpenditures);
        Assert.Equal(70m, period.FreeCashFlow);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_IncompleteNewComponents_ClearStaleFreeCashFlow()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(
            CreateExistingSnapshot(1, capex: -30m, freeCashFlow: 70m, freeCashFlowTtm: 70m));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            CreateProviderSnapshot(
                null,
                ProviderPeriod(PeriodType.Quarterly, QuarterEnd, ocf: 120m)),
            isComplete: true));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await ReloadSnapshotAsync(context);

        Assert.Equal(FundamentalsState.Fresh, result.State);
        Assert.Null(persisted.FreeCashFlowTtm);
        var period = Assert.Single(persisted.Periods);
        Assert.Equal(120m, period.OperatingCashFlow);
        Assert.Equal(-30m, period.CapitalExpenditures);
        Assert.Null(period.FreeCashFlow);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_NewCashFlowPeriodsWithoutValidTtm_ClearOldSnapshotFreeCashFlowTtm()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateExistingSnapshot(1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            CreateProviderSnapshot(
                null,
                ProviderPeriod(PeriodType.Quarterly, new DateTime(2025, 12, 31), fcf: 10m),
                ProviderPeriod(PeriodType.Quarterly, new DateTime(2026, 3, 31), fcf: 10m),
                ProviderPeriod(PeriodType.Quarterly, QuarterEnd, fcf: 10m)),
            isComplete: true));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await ReloadSnapshotAsync(context);

        Assert.Equal(FundamentalsState.Fresh, result.State);
        Assert.Null(persisted.FreeCashFlowTtm);
        Assert.Equal(3, persisted.Periods.Count);
        var periods = persisted.Periods
            .OrderBy(period => period.PeriodEndDate)
            .ToList();
        Assert.Equal(
            new DateTime[] { new(2025, 12, 31), new(2026, 3, 31), QuarterEnd },
            periods.Select(period => period.PeriodEndDate!.Value));
        Assert.All(periods, period => Assert.Equal(10m, period.FreeCashFlow));
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_RepeatedRefresh_DoesNotCreateDuplicatePeriods()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateExistingSnapshot(1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            CreateProviderSnapshot(
                70m,
                ProviderPeriod(
                    PeriodType.Quarterly,
                    QuarterEnd,
                    revenue: 150m,
                    ocf: 100m,
                    capex: -30m),
                ProviderPeriod(
                    PeriodType.Quarterly,
                    new DateTime(2026, 9, 30),
                    ocf: 50m,
                    capex: -10m),
                ProviderPeriod(
                    PeriodType.Annual,
                    new DateTime(2025, 12, 31),
                    ocf: 80m,
                    capex: -30m,
                    fcf: 50m)),
            isComplete: true));
        var service = CreateService(context, provider);

        var first = await service.RefreshFundamentalsAsync(1);
        var afterFirst = await ReloadSnapshotAsync(context);
        var second = await service.RefreshFundamentalsAsync(1);
        var afterSecond = await ReloadSnapshotAsync(context);

        Assert.Equal(FundamentalsState.Fresh, first.State);
        Assert.Equal(FundamentalsState.Fresh, second.State);
        Assert.Equal(3, afterFirst.Periods.Count);
        Assert.Equal(3, afterSecond.Periods.Count);
        Assert.Equal(
            3,
            afterSecond.Periods
                .Select(period => (period.PeriodType, period.PeriodEndDate))
                .Distinct()
                .Count());
        var quarter = Assert.Single(afterSecond.Periods, period =>
            period.PeriodType == PeriodType.Quarterly &&
            period.PeriodEndDate == QuarterEnd);
        Assert.Equal(150m, quarter.Revenue);
        Assert.Equal(100m, quarter.OperatingCashFlow);
        Assert.Equal(-30m, quarter.CapitalExpenditures);
        Assert.Equal(70m, quarter.FreeCashFlow);
        var annual = Assert.Single(afterSecond.Periods, period =>
            period.PeriodType == PeriodType.Annual &&
            period.PeriodEndDate == new DateTime(2025, 12, 31));
        Assert.Equal(50m, annual.FreeCashFlow);
    }

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new AppDbContext(options);
    }

    private static FundamentalsService CreateService(
        AppDbContext context,
        IYahooFundamentalsService provider,
        ILogger<FundamentalsService>? logger = null) =>
        new(
            context,
            provider,
            Options.Create(new YahooFinanceOptions
            {
                FundamentalsCacheDuration = TimeSpan.FromHours(24),
                EarningsCacheDuration = TimeSpan.FromHours(6)
            }),
            new FixedTimeProvider(FixedNow),
            logger ?? NullLogger<FundamentalsService>.Instance);

    private static Task<CompanyFundamentalsSnapshot> ReloadSnapshotAsync(AppDbContext context) =>
        context.FundamentalsSnapshots
            .AsNoTracking()
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

    private static Stock CreateStock(int id) =>
        new()
        {
            Id = id,
            Ticker = "AAPL",
            Exchange = StockExchanges.Nyse,
            Name = "Apple",
            CommonName = "Apple"
        };

    private static CompanyFundamentalsSnapshot CreateExistingSnapshot(
        int stockId,
        decimal? capex = null,
        decimal? freeCashFlow = 100m,
        decimal? freeCashFlowTtm = 100m) =>
        new()
        {
            StockId = stockId,
            SourceSymbol = "AAPL",
            MarketCap = 100m,
            EnterpriseValue = 90m,
            TotalDebt = 50m,
            CashAndEquivalents = 20m,
            RevenueTtm = 80m,
            NetIncomeTtm = 10m,
            EbitdaTtm = 30m,
            OperatingIncomeTtm = 25m,
            FreeCashFlowTtm = freeCashFlowTtm,
            TotalAssets = 200m,
            TotalLiabilities = 120m,
            PeRatio = 12m,
            ForwardPeRatio = 11m,
            PbRatio = 2m,
            DividendYield = 0.01m,
            Currency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = QuarterEnd,
            FetchedAtUtc = OriginalFetchedAtUtc,
            Periods =
            [
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = QuarterEnd,
                    ReportedCurrency = "USD",
                    Revenue = 80m,
                    OperatingIncome = 25m,
                    NetIncome = 10m,
                    Ebitda = 30m,
                    TotalDebt = 50m,
                    TotalAssets = 200m,
                    TotalLiabilities = 120m,
                    OperatingCashFlow = 100m,
                    CapitalExpenditures = capex,
                    FreeCashFlow = freeCashFlow,
                    Source = "Yahoo Finance",
                    AsOfDate = QuarterEnd,
                    FetchedAtUtc = OriginalFetchedAtUtc
                }
            ]
        };

    private static CompanyFundamentalsSnapshot CreateProviderSnapshot(
        decimal? freeCashFlowTtm,
        params FinancialPeriod[] periods) =>
        new()
        {
            SourceSymbol = "AAPL",
            MarketCap = 110m,
            TotalDebt = 50m,
            CashAndEquivalents = 20m,
            FreeCashFlowTtm = freeCashFlowTtm,
            Currency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = FixedNow.UtcDateTime.Date,
            FetchedAtUtc = FixedNow.UtcDateTime,
            Periods = periods.ToList()
        };

    private static FinancialPeriod ProviderPeriod(
        PeriodType periodType,
        DateTime periodEndDate,
        decimal? revenue = null,
        decimal? totalAssets = null,
        decimal? totalLiabilities = null,
        decimal? ocf = null,
        decimal? capex = null,
        decimal? fcf = null) =>
        new()
        {
            PeriodType = periodType,
            PeriodEndDate = periodEndDate,
            ReportedCurrency = "USD",
            Revenue = revenue,
            TotalAssets = totalAssets,
            TotalLiabilities = totalLiabilities,
            OperatingCashFlow = ocf,
            CapitalExpenditures = capex,
            FreeCashFlow = fcf,
            Source = "Yahoo Finance",
            AsOfDate = periodEndDate,
            FetchedAtUtc = FixedNow.UtcDateTime
        };

    private static string BuildLegacyQuoteSummaryPayload() =>
        "{\"quoteSummary\":{\"result\":[{" +
        "\"summaryDetail\":{\"marketCap\":{\"raw\":1000},\"trailingPE\":{\"raw\":20},\"priceToBook\":{\"raw\":3},\"currency\":\"USD\"}," +
        "\"financialData\":{\"totalDebt\":{\"raw\":50},\"totalCash\":{\"raw\":20},\"financialCurrency\":\"USD\"}," +
        "\"incomeStatementHistoryQuarterly\":{\"incomeStatementHistory\":[{\"endDate\":\"2026-06-30\",\"currencyCode\":\"USD\",\"totalRevenue\":{\"raw\":150},\"operatingIncome\":{\"raw\":25},\"netIncome\":{\"raw\":10}}]}," +
        "\"balanceSheetHistoryQuarterly\":{\"balanceSheetStatements\":[{\"endDate\":\"2026-06-30\",\"currencyCode\":\"USD\",\"totalAssets\":{\"raw\":210},\"totalLiab\":{\"raw\":115}}]}" +
        "}]}}";

    private sealed class StubYahooFundamentalsService : IYahooFundamentalsService
    {
        private readonly Func<string, YahooFundamentalsResult> _resultFactory;

        public StubYahooFundamentalsService(Func<string, YahooFundamentalsResult> resultFactory)
        {
            _resultFactory = resultFactory;
        }

        public Task<YahooFundamentalsResult> GetFundamentalsAsync(
            string symbol,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_resultFactory(symbol));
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
