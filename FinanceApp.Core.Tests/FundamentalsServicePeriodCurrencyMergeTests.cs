using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Core.Services;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceApp.Core.Tests;

public class FundamentalsServicePeriodCurrencyMergeTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);

    public static IEnumerable<object?[]> CurrencyMergeCases()
    {
        yield return new object?[] { "EUR", "EUR", true, "EUR" };
        yield return new object?[] { "USD", "USD", true, "USD" };
        yield return new object?[] { " eur ", "EUR", true, "EUR" };
        yield return new object?[] { "EUR", "USD", false, "EUR" };
        yield return new object?[] { "USD", "EUR", false, "USD" };
        yield return new object?[] { "GBP", "GBp", false, "GBP" };
        yield return new object?[] { "GBP", "GBX", false, "GBP" };
        yield return new object?[] { "GBp", "GBX", false, "GBp" };
        yield return new object?[] { "GBX", "GBP", false, "GBX" };
        yield return new object?[] { "GBp", "GBp", true, "GBp" };
        yield return new object?[] { "GBX", "GBX", true, "GBX" };
        yield return new object?[] { "USD", null, false, "USD" };
        yield return new object?[] { null, "USD", true, "USD" };
        yield return new object?[] { null, "EUR", false, null };
        yield return new object?[] { null, null, false, null };
        yield return new object?[] { "", "USD", true, "USD" };
        yield return new object?[] { "USD", "  ", false, "USD" };
    }

    [Theory]
    [MemberData(nameof(CurrencyMergeCases))]
    public async Task MergePeriod_RequiresBothKnownEqualNormalizedCurrencies(
        string? existingCurrency,
        string? providerCurrency,
        bool shouldMerge,
        string? expectedStoredCurrency)
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateExistingSnapshot(existingCurrency));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            new CompanyFundamentalsSnapshot
            {
                SourceSymbol = "AAPL",
                MarketCap = 222m,
                Currency = "USD",
                FetchedAtUtc = FixedNow.UtcDateTime,
                Periods =
                [
                    new FinancialPeriod
                    {
                        PeriodType = PeriodType.Quarterly,
                        PeriodEndDate = new DateTime(2026, 6, 30),
                        ReportedCurrency = providerCurrency,
                        Revenue = 82m,
                        Ebitda = 32m,
                        FetchedAtUtc = FixedNow.UtcDateTime
                    }
                ]
            }));
        var logger = new CollectingLogger();
        var service = CreateService(context, provider, logger);

        await service.RefreshFundamentalsAsync(1);

        var persisted = await ReloadSnapshotAsync(context);
        var period = Assert.Single(persisted.Periods);
        Assert.Equal(expectedStoredCurrency, period.ReportedCurrency);
        Assert.Equal(shouldMerge ? 82m : 80m, period.Revenue);
        Assert.Equal(shouldMerge ? 32m : 30m, period.Ebitda);
        Assert.Equal(25m, period.OperatingIncome);
        Assert.Equal(10m, period.NetIncome);
        Assert.Equal(50m, period.TotalDebt);
        Assert.Equal(200m, period.TotalAssets);
        Assert.Equal(120m, period.TotalLiabilities);
        Assert.Equal(15m, period.FreeCashFlow);

        if (shouldMerge)
        {
            Assert.DoesNotContain(logger.Messages, message =>
                message.Contains("currency-conflicting", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(logger.Messages, message =>
                message.Contains("currency-conflicting", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(" eur ", "EUR")]
    [InlineData("GBp", "GBp")]
    [InlineData("GBX", "GBX")]
    [InlineData("  ", null)]
    public async Task MergePeriods_NewProviderPeriod_NormalizesReportedCurrency(
        string rawProviderCurrency,
        string? expectedCurrency)
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateExistingSnapshot("USD"));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            new CompanyFundamentalsSnapshot
            {
                SourceSymbol = "AAPL",
                MarketCap = 222m,
                Currency = "USD",
                FetchedAtUtc = FixedNow.UtcDateTime,
                Periods =
                [
                    new FinancialPeriod
                    {
                        PeriodType = PeriodType.Quarterly,
                        PeriodEndDate = new DateTime(2026, 9, 30),
                        ReportedCurrency = rawProviderCurrency,
                        Revenue = 85m,
                        FreeCashFlow = 17m,
                        FetchedAtUtc = FixedNow.UtcDateTime
                    }
                ]
            }));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);

        var persisted = await ReloadSnapshotAsync(context);
        var added = Assert.Single(persisted.Periods, period =>
            period.PeriodType == PeriodType.Quarterly &&
            period.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal(expectedCurrency, added.ReportedCurrency);
        Assert.Equal(85m, added.Revenue);
        Assert.Equal(17m, added.FreeCashFlow);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_RepeatedRefreshAfterNullCurrencyAdoption_IsIdempotent()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateExistingSnapshot(reportedCurrency: null));
        await context.SaveChangesAsync();

        var providerCalls = 0;
        var provider = new StubYahooFundamentalsService(_ =>
        {
            providerCalls++;
            return YahooFundamentalsResult.Success(
                new CompanyFundamentalsSnapshot
                {
                    SourceSymbol = "AAPL",
                    MarketCap = 222m,
                    Currency = "USD",
                    FetchedAtUtc = FixedNow.UtcDateTime,
                    Periods =
                    [
                        new FinancialPeriod
                        {
                            PeriodType = PeriodType.Quarterly,
                            PeriodEndDate = new DateTime(2026, 6, 30),
                            ReportedCurrency = "USD",
                            Revenue = 82m,
                            Ebitda = 32m,
                            FetchedAtUtc = FixedNow.UtcDateTime
                        }
                    ]
                });
        });
        var logger = new CollectingLogger();
        var service = CreateService(context, provider, logger);

        await service.RefreshFundamentalsAsync(1);
        var afterFirst = await ReloadSnapshotAsync(context);
        var firstPeriod = Assert.Single(afterFirst.Periods);
        var firstPeriodId = firstPeriod.Id;

        await service.RefreshFundamentalsAsync(1);
        var afterSecond = await ReloadSnapshotAsync(context);

        Assert.Equal(2, providerCalls);
        var secondPeriod = Assert.Single(afterSecond.Periods);
        Assert.Equal(firstPeriodId, secondPeriod.Id);
        Assert.Equal("USD", secondPeriod.ReportedCurrency);
        Assert.Equal(82m, secondPeriod.Revenue);
        Assert.Equal(32m, secondPeriod.Ebitda);
        Assert.Equal(25m, secondPeriod.OperatingIncome);
        Assert.Equal(10m, secondPeriod.NetIncome);
        Assert.Equal(50m, secondPeriod.TotalDebt);
        Assert.Equal(200m, secondPeriod.TotalAssets);
        Assert.Equal(120m, secondPeriod.TotalLiabilities);
        Assert.Equal(15m, secondPeriod.FreeCashFlow);
        Assert.Single(afterSecond.Periods
            .Select(period => (period.PeriodType, period.PeriodEndDate))
            .Distinct());
        Assert.DoesNotContain(logger.Messages, message =>
            message.Contains("currency-conflicting", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_NullStoredCurrencyWithSnapshotCurrencyChange_SkipsMerge()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var existing = CreateExistingSnapshot(reportedCurrency: null);
        existing.FinancialCurrency = "EUR";
        existing.QuoteCurrency = "EUR";
        existing.Currency = "EUR";
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            new CompanyFundamentalsSnapshot
            {
                SourceSymbol = "AAPL",
                MarketCap = 222m,
                Currency = "USD",
                FetchedAtUtc = FixedNow.UtcDateTime,
                Periods =
                [
                    new FinancialPeriod
                    {
                        PeriodType = PeriodType.Quarterly,
                        PeriodEndDate = new DateTime(2026, 6, 30),
                        ReportedCurrency = "USD",
                        Revenue = 82m,
                        Ebitda = 32m,
                        FetchedAtUtc = FixedNow.UtcDateTime
                    }
                ]
            }));
        var logger = new CollectingLogger();
        var service = CreateService(context, provider, logger);

        await service.RefreshFundamentalsAsync(1);

        var persisted = await ReloadSnapshotAsync(context);
        var period = Assert.Single(persisted.Periods);
        Assert.Null(period.ReportedCurrency);
        Assert.Equal(80m, period.Revenue);
        Assert.Equal(30m, period.Ebitda);
        Assert.Contains(logger.Messages, message =>
            message.Contains("currency-conflicting", StringComparison.Ordinal) &&
            message.Contains("financialCurrency=EUR", StringComparison.Ordinal));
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
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<FundamentalsService>.Instance);

    private static Task<CompanyFundamentalsSnapshot> ReloadSnapshotAsync(AppDbContext context) =>
        context.FundamentalsSnapshots
            .AsNoTracking()
            .Include(x => x.Periods)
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

    private static CompanyFundamentalsSnapshot CreateExistingSnapshot(string? reportedCurrency) =>
        new()
        {
            StockId = 1,
            SourceSymbol = "AAPL",
            MarketCap = 100m,
            EnterpriseValue = 90m,
            TotalDebt = 50m,
            CashAndEquivalents = 20m,
            RevenueTtm = 80m,
            NetIncomeTtm = 10m,
            EbitdaTtm = 30m,
            OperatingIncomeTtm = 25m,
            FreeCashFlowTtm = 15m,
            TotalAssets = 200m,
            TotalLiabilities = 120m,
            PeRatio = 12m,
            ForwardPeRatio = 11m,
            PbRatio = 2m,
            DividendYield = 0.01m,
            Currency = "USD",
            QuoteCurrency = "USD",
            FinancialCurrency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = new DateTime(2026, 6, 30),
            FetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime,
            Periods =
            [
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 6, 30),
                    FiscalYear = 2026,
                    FiscalQuarter = 2,
                    ReportedCurrency = reportedCurrency,
                    Revenue = 80m,
                    OperatingIncome = 25m,
                    NetIncome = 10m,
                    Ebitda = 30m,
                    TotalDebt = 50m,
                    TotalAssets = 200m,
                    TotalLiabilities = 120m,
                    FreeCashFlow = 15m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 6, 30),
                    FetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime
                }
            ]
        };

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

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class CollectingLogger : ILogger<FundamentalsService>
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
