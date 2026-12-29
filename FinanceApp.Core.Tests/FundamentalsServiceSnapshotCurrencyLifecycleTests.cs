using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceApp.Core.Tests;

public class FundamentalsServiceSnapshotCurrencyLifecycleTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Refresh_OldUsdUsd_NewUsdUsd_UpdatesCurrenciesAndMetrics()
    {
        var existing = CreateExistingSnapshot("USD", "USD", "USD");
        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 200m,
            EnterpriseValue = 180m,
            TotalDebt = 60m,
            CashAndEquivalents = 25m,
            RevenueTtm = 90m,
            NetIncomeTtm = 12m,
            EbitdaTtm = 35m,
            OperatingIncomeTtm = 28m,
            FreeCashFlowTtm = 18m,
            TotalAssets = 220m,
            TotalLiabilities = 130m,
            PeRatio = 15m,
            ForwardPeRatio = 14m,
            PbRatio = 3m,
            DividendYield = 0.02m,
            QuoteCurrency = "USD",
            FinancialCurrency = "USD",
            Currency = "USD",
            FetchedAtUtc = FixedNow.UtcDateTime
        };
        var metadata = AllPresentMetadata();

        var persisted = await RefreshAsync(existing, providerSnapshot, metadata);

        AssertCurrencies(persisted, "USD", "USD", "USD");
        Assert.Equal(200m, persisted.MarketCap);
        Assert.Equal(180m, persisted.EnterpriseValue);
        Assert.Equal(60m, persisted.TotalDebt);
        Assert.Equal(25m, persisted.CashAndEquivalents);
        Assert.Equal(90m, persisted.RevenueTtm);
        Assert.Equal(12m, persisted.NetIncomeTtm);
        Assert.Equal(35m, persisted.EbitdaTtm);
        Assert.Equal(28m, persisted.OperatingIncomeTtm);
        Assert.Equal(18m, persisted.FreeCashFlowTtm);
        Assert.Equal(220m, persisted.TotalAssets);
        Assert.Equal(130m, persisted.TotalLiabilities);
        Assert.Equal(15m, persisted.PeRatio);
        Assert.Equal(14m, persisted.ForwardPeRatio);
        Assert.Equal(3m, persisted.PbRatio);
        Assert.Equal(0.02m, persisted.DividendYield);
    }

    [Fact]
    public async Task Refresh_OldUsdEur_NewUsdEur_UpdatesWithoutMixingCurrencies()
    {
        var existing = CreateExistingSnapshot("USD", "EUR", "USD");
        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 200m,
            EnterpriseValue = 180m,
            TotalDebt = 60m,
            CashAndEquivalents = 25m,
            RevenueTtm = 90m,
            NetIncomeTtm = 12m,
            EbitdaTtm = 35m,
            OperatingIncomeTtm = 28m,
            FreeCashFlowTtm = 18m,
            TotalAssets = 220m,
            TotalLiabilities = 130m,
            PeRatio = 15m,
            ForwardPeRatio = 14m,
            PbRatio = 3m,
            DividendYield = 0.02m,
            QuoteCurrency = "USD",
            FinancialCurrency = "EUR",
            Currency = "USD",
            FetchedAtUtc = FixedNow.UtcDateTime
        };
        var metadata = AllPresentMetadata();

        var persisted = await RefreshAsync(existing, providerSnapshot, metadata);

        AssertCurrencies(persisted, "USD", "EUR", "USD");
        Assert.Equal(200m, persisted.MarketCap);
        Assert.Equal(180m, persisted.EnterpriseValue);
        Assert.Equal(60m, persisted.TotalDebt);
        Assert.Equal(25m, persisted.CashAndEquivalents);
        Assert.Equal(90m, persisted.RevenueTtm);
        Assert.Equal(12m, persisted.NetIncomeTtm);
        Assert.Equal(35m, persisted.EbitdaTtm);
        Assert.Equal(28m, persisted.OperatingIncomeTtm);
        Assert.Equal(18m, persisted.FreeCashFlowTtm);
        Assert.Equal(220m, persisted.TotalAssets);
        Assert.Equal(130m, persisted.TotalLiabilities);
    }

    [Fact]
    public async Task Refresh_OldUsdEur_NewUsdGbp_ClearsStaleEurFinancialMetrics()
    {
        var existing = CreateExistingSnapshot("USD", "EUR", "USD");
        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            TotalDebt = 60m,
            RevenueTtm = 90m,
            QuoteCurrency = "USD",
            FinancialCurrency = "GBP",
            Currency = "USD",
            FetchedAtUtc = FixedNow.UtcDateTime
        };
        var metadata = Metadata(
            (FundamentalsSnapshotField.TotalDebt, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.RevenueTtm, FundamentalsFieldUpdateState.Present));

        var persisted = await RefreshAsync(existing, providerSnapshot, metadata);

        AssertCurrencies(persisted, "USD", "GBP", "USD");
        Assert.Equal(60m, persisted.TotalDebt);
        Assert.Equal(90m, persisted.RevenueTtm);
        Assert.Null(persisted.CashAndEquivalents);
        Assert.Null(persisted.NetIncomeTtm);
        Assert.Null(persisted.EbitdaTtm);
        Assert.Null(persisted.OperatingIncomeTtm);
        Assert.Null(persisted.FreeCashFlowTtm);
        Assert.Null(persisted.TotalAssets);
        Assert.Null(persisted.TotalLiabilities);
        Assert.Equal(100m, persisted.MarketCap);
        Assert.Equal(90m, persisted.EnterpriseValue);
        Assert.Equal(12m, persisted.PeRatio);
        Assert.Equal(11m, persisted.ForwardPeRatio);
        Assert.Equal(2m, persisted.PbRatio);
        Assert.Equal(0.01m, persisted.DividendYield);
    }

    [Fact]
    public async Task Refresh_NewQuoteCurrencyOnly_UpdatesQuoteCurrencyAndClearsStaleQuoteMetricsOnly()
    {
        var existing = CreateExistingSnapshot("USD", "USD", "USD");
        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 111m,
            QuoteCurrency = "EUR",
            FinancialCurrency = null,
            Currency = "EUR",
            FetchedAtUtc = FixedNow.UtcDateTime
        };
        var metadata = Metadata(
            (FundamentalsSnapshotField.MarketCap, FundamentalsFieldUpdateState.Present));

        var persisted = await RefreshAsync(existing, providerSnapshot, metadata);

        AssertCurrencies(persisted, "EUR", "USD", "EUR");
        Assert.Equal(111m, persisted.MarketCap);
        Assert.Null(persisted.EnterpriseValue);
        Assert.Equal(50m, persisted.TotalDebt);
        Assert.Equal(20m, persisted.CashAndEquivalents);
        Assert.Equal(80m, persisted.RevenueTtm);
        Assert.Equal(10m, persisted.NetIncomeTtm);
        Assert.Equal(30m, persisted.EbitdaTtm);
        Assert.Equal(25m, persisted.OperatingIncomeTtm);
        Assert.Equal(15m, persisted.FreeCashFlowTtm);
        Assert.Equal(200m, persisted.TotalAssets);
        Assert.Equal(120m, persisted.TotalLiabilities);
        Assert.Equal(12m, persisted.PeRatio);
        Assert.Equal(11m, persisted.ForwardPeRatio);
        Assert.Equal(2m, persisted.PbRatio);
        Assert.Equal(0.01m, persisted.DividendYield);
    }

    [Fact]
    public async Task Refresh_NewFinancialCurrencyOnly_UpdatesFinancialCurrencyAndClearsStaleFinancialMetrics()
    {
        var existing = CreateExistingSnapshot("USD", "USD", "USD");
        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            RevenueTtm = 222m,
            QuoteCurrency = null,
            FinancialCurrency = "EUR",
            Currency = "EUR",
            FetchedAtUtc = FixedNow.UtcDateTime
        };
        var metadata = Metadata(
            (FundamentalsSnapshotField.RevenueTtm, FundamentalsFieldUpdateState.Present));

        var persisted = await RefreshAsync(existing, providerSnapshot, metadata);

        AssertCurrencies(persisted, "USD", "EUR", "USD");
        Assert.Equal(222m, persisted.RevenueTtm);
        Assert.Null(persisted.TotalDebt);
        Assert.Null(persisted.CashAndEquivalents);
        Assert.Null(persisted.NetIncomeTtm);
        Assert.Null(persisted.EbitdaTtm);
        Assert.Null(persisted.OperatingIncomeTtm);
        Assert.Null(persisted.FreeCashFlowTtm);
        Assert.Null(persisted.TotalAssets);
        Assert.Null(persisted.TotalLiabilities);
        Assert.Equal(100m, persisted.MarketCap);
        Assert.Equal(90m, persisted.EnterpriseValue);
        Assert.Equal(12m, persisted.PeRatio);
        Assert.Equal(11m, persisted.ForwardPeRatio);
        Assert.Equal(2m, persisted.PbRatio);
        Assert.Equal(0.01m, persisted.DividendYield);
    }

    [Fact]
    public async Task Refresh_NeitherCurrencyProvided_PreservesOldCurrenciesAndSuppressesUnverifiedFinancialValues()
    {
        var existing = CreateExistingSnapshot("USD", "EUR", "USD");
        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 333m,
            RevenueTtm = 999m,
            TotalDebt = 777m,
            QuoteCurrency = null,
            FinancialCurrency = null,
            Currency = null,
            FetchedAtUtc = FixedNow.UtcDateTime
        };

        var persisted = await RefreshAsync(existing, providerSnapshot, updateMetadata: null);

        AssertCurrencies(persisted, "USD", "EUR", "USD");
        Assert.Equal(333m, persisted.MarketCap);
        Assert.Equal(90m, persisted.EnterpriseValue);
        Assert.Equal(50m, persisted.TotalDebt);
        Assert.Equal(20m, persisted.CashAndEquivalents);
        Assert.Equal(80m, persisted.RevenueTtm);
        Assert.Equal(10m, persisted.NetIncomeTtm);
        Assert.Equal(30m, persisted.EbitdaTtm);
        Assert.Equal(25m, persisted.OperatingIncomeTtm);
        Assert.Equal(15m, persisted.FreeCashFlowTtm);
        Assert.Equal(200m, persisted.TotalAssets);
        Assert.Equal(120m, persisted.TotalLiabilities);
    }

    [Fact]
    public async Task Refresh_TtmCurrencyConflict_ClearsRejectedTtmFieldsOnly()
    {
        var existing = CreateExistingSnapshot("USD", "USD", "USD");
        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            QuoteCurrency = "USD",
            FinancialCurrency = "USD",
            Currency = "USD",
            FetchedAtUtc = FixedNow.UtcDateTime
        };
        var metadata = Metadata(
            (FundamentalsSnapshotField.RevenueTtm, FundamentalsFieldUpdateState.RejectedCurrencyConflict),
            (FundamentalsSnapshotField.NetIncomeTtm, FundamentalsFieldUpdateState.RejectedCurrencyConflict),
            (FundamentalsSnapshotField.FreeCashFlowTtm, FundamentalsFieldUpdateState.RejectedCurrencyConflict));

        var persisted = await RefreshAsync(existing, providerSnapshot, metadata);

        AssertCurrencies(persisted, "USD", "USD", "USD");
        Assert.Null(persisted.RevenueTtm);
        Assert.Null(persisted.NetIncomeTtm);
        Assert.Null(persisted.FreeCashFlowTtm);
        Assert.Equal(100m, persisted.MarketCap);
        Assert.Equal(90m, persisted.EnterpriseValue);
        Assert.Equal(50m, persisted.TotalDebt);
        Assert.Equal(20m, persisted.CashAndEquivalents);
        Assert.Equal(30m, persisted.EbitdaTtm);
        Assert.Equal(25m, persisted.OperatingIncomeTtm);
        Assert.Equal(200m, persisted.TotalAssets);
        Assert.Equal(120m, persisted.TotalLiabilities);
        Assert.Equal(12m, persisted.PeRatio);
        Assert.Equal(11m, persisted.ForwardPeRatio);
        Assert.Equal(2m, persisted.PbRatio);
        Assert.Equal(0.01m, persisted.DividendYield);
    }

    [Fact]
    public async Task Refresh_OrdinaryPartialResponse_PreservesAllUnmentionedDataAndCurrencies()
    {
        var existing = CreateExistingSnapshot("USD", "EUR", "USD");
        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 222m,
            QuoteCurrency = null,
            FinancialCurrency = null,
            Currency = null,
            FetchedAtUtc = FixedNow.UtcDateTime
        };
        var metadata = Metadata(
            (FundamentalsSnapshotField.MarketCap, FundamentalsFieldUpdateState.Present));

        var persisted = await RefreshAsync(existing, providerSnapshot, metadata);

        AssertCurrencies(persisted, "USD", "EUR", "USD");
        Assert.Equal(222m, persisted.MarketCap);
        Assert.Equal(90m, persisted.EnterpriseValue);
        Assert.Equal(50m, persisted.TotalDebt);
        Assert.Equal(20m, persisted.CashAndEquivalents);
        Assert.Equal(80m, persisted.RevenueTtm);
        Assert.Equal(10m, persisted.NetIncomeTtm);
        Assert.Equal(30m, persisted.EbitdaTtm);
        Assert.Equal(25m, persisted.OperatingIncomeTtm);
        Assert.Equal(15m, persisted.FreeCashFlowTtm);
        Assert.Equal(200m, persisted.TotalAssets);
        Assert.Equal(120m, persisted.TotalLiabilities);
        Assert.Equal(12m, persisted.PeRatio);
        Assert.Equal(11m, persisted.ForwardPeRatio);
        Assert.Equal(2m, persisted.PbRatio);
        Assert.Equal(0.01m, persisted.DividendYield);
    }

    [Fact]
    public async Task Refresh_ValidCurrenciesWithSomeMetricsMissing_UpdatesPresentAndPreservesMissing()
    {
        var existing = CreateExistingSnapshot("USD", "USD", "USD");
        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 333m,
            RevenueTtm = 85m,
            QuoteCurrency = "USD",
            FinancialCurrency = "USD",
            Currency = "USD",
            FetchedAtUtc = FixedNow.UtcDateTime
        };
        var metadata = Metadata(
            (FundamentalsSnapshotField.MarketCap, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.RevenueTtm, FundamentalsFieldUpdateState.Present));

        var persisted = await RefreshAsync(existing, providerSnapshot, metadata);

        AssertCurrencies(persisted, "USD", "USD", "USD");
        Assert.Equal(333m, persisted.MarketCap);
        Assert.Equal(85m, persisted.RevenueTtm);
        Assert.Equal(90m, persisted.EnterpriseValue);
        Assert.Equal(50m, persisted.TotalDebt);
        Assert.Equal(20m, persisted.CashAndEquivalents);
        Assert.Equal(10m, persisted.NetIncomeTtm);
        Assert.Equal(30m, persisted.EbitdaTtm);
        Assert.Equal(25m, persisted.OperatingIncomeTtm);
        Assert.Equal(15m, persisted.FreeCashFlowTtm);
        Assert.Equal(200m, persisted.TotalAssets);
        Assert.Equal(120m, persisted.TotalLiabilities);
        Assert.Equal(12m, persisted.PeRatio);
        Assert.Equal(11m, persisted.ForwardPeRatio);
        Assert.Equal(2m, persisted.PbRatio);
        Assert.Equal(0.01m, persisted.DividendYield);
    }

    [Fact]
    public async Task Refresh_RepeatedSameResponse_PreservesValidDataOnEveryUpdate()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateExistingSnapshot("USD", "EUR", "USD"));
        await context.SaveChangesAsync();

        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 222m,
            RevenueTtm = 85m,
            QuoteCurrency = "USD",
            FinancialCurrency = "EUR",
            Currency = "USD",
            FetchedAtUtc = FixedNow.UtcDateTime
        };
        var metadata = Metadata(
            (FundamentalsSnapshotField.MarketCap, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.RevenueTtm, FundamentalsFieldUpdateState.Present));
        var provider = new StubYahooFundamentalsService(_ =>
            YahooFundamentalsResult.Success(providerSnapshot, isComplete: true, updateMetadata: metadata));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);
        var afterFirst = await ReloadSnapshotAsync(context);
        await service.RefreshFundamentalsAsync(1);
        var afterSecond = await ReloadSnapshotAsync(context);

        AssertCurrencies(afterFirst, "USD", "EUR", "USD");
        AssertCurrencies(afterSecond, "USD", "EUR", "USD");
        Assert.Equal(222m, afterSecond.MarketCap);
        Assert.Equal(85m, afterSecond.RevenueTtm);
        Assert.Equal(90m, afterSecond.EnterpriseValue);
        Assert.Equal(50m, afterSecond.TotalDebt);
        Assert.Equal(20m, afterSecond.CashAndEquivalents);
        Assert.Equal(10m, afterSecond.NetIncomeTtm);
        Assert.Equal(30m, afterSecond.EbitdaTtm);
        Assert.Equal(25m, afterSecond.OperatingIncomeTtm);
        Assert.Equal(15m, afterSecond.FreeCashFlowTtm);
        Assert.Equal(200m, afterSecond.TotalAssets);
        Assert.Equal(120m, afterSecond.TotalLiabilities);
        Assert.Equal(12m, afterSecond.PeRatio);
        Assert.Equal(2m, afterSecond.PbRatio);
    }

    [Fact]
    public async Task Refresh_LegacyCurrencyOnlySnapshot_BackfillsSplitAttributionWithoutDataLoss()
    {
        var existing = CreateExistingSnapshot(null, null, "USD");
        var providerSnapshot = new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 222m,
            QuoteCurrency = "USD",
            FinancialCurrency = "USD",
            Currency = "USD",
            FetchedAtUtc = FixedNow.UtcDateTime
        };
        var metadata = Metadata(
            (FundamentalsSnapshotField.MarketCap, FundamentalsFieldUpdateState.Present));

        var persisted = await RefreshAsync(existing, providerSnapshot, metadata);

        AssertCurrencies(persisted, "USD", "USD", "USD");
        Assert.Equal(222m, persisted.MarketCap);
        Assert.Equal(50m, persisted.TotalDebt);
        Assert.Equal(80m, persisted.RevenueTtm);
        Assert.Equal(15m, persisted.FreeCashFlowTtm);
        Assert.Equal(200m, persisted.TotalAssets);
    }

    private static async Task<CompanyFundamentalsSnapshot> RefreshAsync(
        CompanyFundamentalsSnapshot existing,
        CompanyFundamentalsSnapshot providerSnapshot,
        FundamentalsSnapshotUpdateMetadata? updateMetadata)
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ =>
            YahooFundamentalsResult.Success(providerSnapshot, isComplete: true, updateMetadata: updateMetadata));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);
        return await ReloadSnapshotAsync(context);
    }

    private static FundamentalsSnapshotUpdateMetadata Metadata(
        params (FundamentalsSnapshotField Field, FundamentalsFieldUpdateState State)[] states) =>
        new(states.ToDictionary(x => x.Field, x => x.State));

    private static FundamentalsSnapshotUpdateMetadata AllPresentMetadata() =>
        Metadata(
            (FundamentalsSnapshotField.MarketCap, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.EnterpriseValue, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.TotalDebt, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.CashAndEquivalents, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.RevenueTtm, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.NetIncomeTtm, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.EbitdaTtm, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.OperatingIncomeTtm, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.FreeCashFlowTtm, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.TotalAssets, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.TotalLiabilities, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.PeRatio, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.ForwardPeRatio, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.PbRatio, FundamentalsFieldUpdateState.Present),
            (FundamentalsSnapshotField.DividendYield, FundamentalsFieldUpdateState.Present));

    private static void AssertCurrencies(
        CompanyFundamentalsSnapshot snapshot,
        string expectedQuoteCurrency,
        string expectedFinancialCurrency,
        string expectedLegacyCurrency)
    {
        Assert.Equal(expectedQuoteCurrency, snapshot.QuoteCurrency);
        Assert.Equal(expectedFinancialCurrency, snapshot.FinancialCurrency);
        Assert.Equal(expectedLegacyCurrency, snapshot.Currency);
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
        IYahooFundamentalsService provider) =>
        new(
            context,
            provider,
            Options.Create(new YahooFinanceOptions
            {
                FundamentalsCacheDuration = TimeSpan.FromHours(24),
                EarningsCacheDuration = TimeSpan.FromHours(6)
            }),
            new FixedTimeProvider(FixedNow),
            NullLogger<FundamentalsService>.Instance);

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

    private static CompanyFundamentalsSnapshot CreateExistingSnapshot(
        string? quoteCurrency,
        string? financialCurrency,
        string legacyCurrency) =>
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
            QuoteCurrency = quoteCurrency,
            FinancialCurrency = financialCurrency,
            Currency = legacyCurrency,
            Source = "Yahoo Finance",
            AsOfDate = new DateTime(2026, 12, 28),
            FetchedAtUtc = FixedNow.AddDays(-1).UtcDateTime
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
}
