using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceApp.Core.Tests;

public class FundamentalsServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 08, 14, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RefreshFundamentalsAsync_SameIsinPrefersNyseCanonicalSymbol()
    {
        await using var context = CreateContext();
        context.Stocks.AddRange(
            new Stock { Id = 1, Ticker = "847", Exchange = StockExchanges.Frankfurt, Name = "Seagate FRA", CommonName = "Seagate", Isin = "IE00BKVD2N49" },
            new Stock { Id = 2, Ticker = "STX", Exchange = StockExchanges.Nyse, Name = "Seagate NYSE", CommonName = "Seagate", Isin = "IE00BKVD2N49" });
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(symbol => SuccessSnapshot(symbol, FixedNow.UtcDateTime, 100m));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);

        Assert.Equal("STX", provider.RequestedSymbols.Single());
        Assert.Equal(FundamentalsState.Fresh, result.State);
        Assert.Equal("STX", result.Snapshot!.SourceSymbol);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FreshCache_PreventsProviderCall()
    {
        await using var context = CreateContext();
        context.Stocks.Add(new Stock { Id = 1, Ticker = "AAPL", Exchange = StockExchanges.Nyse, Name = "Apple", CommonName = "Apple" });
        context.FundamentalsSnapshots.Add(CreateSnapshotEntity("AAPL", FixedNow.AddHours(-1).UtcDateTime, 111m, stockId: 1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => throw new InvalidOperationException("Provider should not be called."));
        var service = CreateService(context, provider);

        var result = await service.GetFundamentalsAsync(1);

        Assert.Equal(FundamentalsState.Fresh, result.State);
        Assert.Empty(provider.RequestedSymbols);
        Assert.Equal(111m, result.Snapshot!.MarketCap);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_UpdatesCachedSnapshot()
    {
        await using var context = CreateContext();
        context.Stocks.Add(new Stock { Id = 1, Ticker = "AAPL", Exchange = StockExchanges.Nyse, Name = "Apple", CommonName = "Apple" });
        context.FundamentalsSnapshots.Add(CreateSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, 100m, stockId: 1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(symbol => SuccessSnapshot(symbol, FixedNow.UtcDateTime, 222m));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await context.FundamentalsSnapshots.Include(x => x.Periods).SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Fresh, result.State);
        Assert.Equal(222m, persisted.MarketCap);
        Assert.Equal(FixedNow.UtcDateTime, persisted.FetchedAtUtc);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_ProviderFailure_ReturnsStaleSnapshot()
    {
        await using var context = CreateContext();
        context.Stocks.Add(new Stock { Id = 1, Ticker = "AAPL", Exchange = StockExchanges.Nyse, Name = "Apple", CommonName = "Apple" });
        context.FundamentalsSnapshots.Add(CreateSnapshotEntity("AAPL", FixedNow.AddDays(-3).UtcDateTime, 100m, stockId: 1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Failure(502, "boom"));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await context.FundamentalsSnapshots.SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Stale, result.State);
        Assert.Equal(100m, result.Snapshot!.MarketCap);
        Assert.NotNull(result.WarningMessage);
        Assert.Equal(FundamentalsRefreshFailureCategory.ProviderFailure, result.FailureCategory);
        Assert.Equal(100m, persisted.MarketCap);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_NoCacheAndProviderFailure_ReturnsUnavailable()
    {
        await using var context = CreateContext();
        context.Stocks.Add(new Stock { Id = 1, Ticker = "AAPL", Exchange = StockExchanges.Nyse, Name = "Apple", CommonName = "Apple" });
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Failure(502, "boom"));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);

        Assert.Equal(FundamentalsState.Unavailable, result.State);
        Assert.Null(result.Snapshot);
        Assert.NotNull(result.WarningMessage);
        Assert.Equal(FundamentalsRefreshFailureCategory.ProviderFailure, result.FailureCategory);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_RateLimitedFailure_ExposesRateLimitCategory()
    {
        await using var context = CreateContext();
        context.Stocks.Add(new Stock { Id = 1, Ticker = "AAPL", Exchange = StockExchanges.Nyse, Name = "Apple", CommonName = "Apple" });
        context.FundamentalsSnapshots.Add(CreateSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, 100m, stockId: 1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Failure(
            429,
            "rate limited",
            YahooFundamentalsFailureCategory.ProviderRateLimited));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);

        Assert.Equal(FundamentalsState.Stale, result.State);
        Assert.Equal(FundamentalsRefreshFailureCategory.ProviderRateLimited, result.FailureCategory);
        Assert.Equal(100m, result.Snapshot!.MarketCap);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_PartialSnapshot_PreservesMissingValuesAndUpdatesProvidedOnes()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var existing = CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1);
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var originalAsOfDate = existing.AsOfDate;
        var originalFetchedAtUtc = existing.FetchedAtUtc;
        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 222m,
            FetchedAtUtc = FixedNow.UtcDateTime
        }));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Stale, result.State);
        Assert.NotNull(result.WarningMessage);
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
        Assert.Equal("USD", persisted.Currency);
        Assert.Equal("AAPL", persisted.SourceSymbol);
        Assert.Equal(originalAsOfDate, persisted.AsOfDate);
        Assert.Equal(originalFetchedAtUtc, persisted.FetchedAtUtc);
        Assert.Equal(2, persisted.Periods.Count);
        Assert.Equal(2, persisted.EarningsEvents.Count);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_PartialResponseWithoutExistingSnapshot_ReturnsStaleAndGetRetriesUntilComplete()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        await context.SaveChangesAsync();

        var callCount = 0;
        var provider = new StubYahooFundamentalsService(_ =>
        {
            callCount++;
            return callCount == 1
                ? YahooFundamentalsResult.Success(new CompanyFundamentalsSnapshot
                {
                    SourceSymbol = "AAPL",
                    MarketCap = 111m,
                    FetchedAtUtc = FixedNow.UtcDateTime
                })
                : SuccessSnapshot("AAPL", FixedNow.UtcDateTime, 222m);
        });
        var service = CreateService(context, provider);

        var first = await service.GetFundamentalsAsync(1);
        Assert.Equal(FundamentalsState.Stale, first.State);
        Assert.NotNull(first.WarningMessage);
        Assert.NotNull(first.Snapshot);
        Assert.Equal(111m, first.Snapshot!.MarketCap);
        Assert.Equal(DateTime.UnixEpoch, first.Snapshot.FetchedAtUtc);

        var second = await service.GetFundamentalsAsync(1);
        Assert.Equal(2, callCount);
        Assert.Equal(FundamentalsState.Fresh, second.State);
        Assert.Null(second.WarningMessage);
        Assert.Equal(222m, second.Snapshot!.MarketCap);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_IncompleteCurrentModules_ReturnsStaleEvenWhenSnapshotsAreStructurallyComplete()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var existing = CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1);
        var originalFetchedAtUtc = existing.FetchedAtUtc;
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var providerSnapshot = CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 333m, stockId: 1);
        var incompleteReport = CreateModuleReport(hasBalanceSheetData: false);
        var provider = new StubYahooFundamentalsService(_ =>
            YahooFundamentalsResult.Success(providerSnapshot, moduleReport: incompleteReport));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await context.FundamentalsSnapshots.SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Stale, result.State);
        Assert.NotNull(result.WarningMessage);
        Assert.Equal(333m, persisted.MarketCap);
        Assert.Equal(originalFetchedAtUtc, persisted.FetchedAtUtc);
        Assert.Equal(originalFetchedAtUtc, result.Snapshot!.FetchedAtUtc);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_PartialResponsePreservesDataAndFetchedAt_ThenCompleteResponseRestoresFresh()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var existing = CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1);
        var originalFetchedAtUtc = existing.FetchedAtUtc;
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var callCount = 0;
        var provider = new StubYahooFundamentalsService(_ =>
        {
            callCount++;
            if (callCount == 1)
            {
                return YahooFundamentalsResult.Success(
                    new CompanyFundamentalsSnapshot
                    {
                        SourceSymbol = "AAPL",
                        MarketCap = 333m,
                        FetchedAtUtc = FixedNow.UtcDateTime
                    },
                    moduleReport: CreateModuleReport(hasBalanceSheetData: false));
            }

            return YahooFundamentalsResult.Success(
                CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 444m, stockId: 1),
                moduleReport: CreateModuleReport());
        });
        var service = CreateService(context, provider);

        var first = await service.RefreshFundamentalsAsync(1);
        var afterPartial = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Stale, first.State);
        Assert.NotNull(first.WarningMessage);
        Assert.Equal(333m, afterPartial.MarketCap);
        Assert.Equal(50m, afterPartial.TotalDebt);
        Assert.Equal(20m, afterPartial.CashAndEquivalents);
        Assert.Equal(80m, afterPartial.RevenueTtm);
        Assert.Equal(2, afterPartial.Periods.Count);
        Assert.Equal(2, afterPartial.EarningsEvents.Count);
        Assert.Equal(originalFetchedAtUtc, afterPartial.FetchedAtUtc);

        var second = await service.RefreshFundamentalsAsync(1);
        var afterComplete = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Fresh, second.State);
        Assert.Null(second.WarningMessage);
        Assert.Equal(444m, afterComplete.MarketCap);
        Assert.Equal(FixedNow.UtcDateTime, afterComplete.FetchedAtUtc);
        Assert.Contains(afterComplete.Periods, period => period.Revenue == 80m);
        Assert.Contains(afterComplete.Periods, period => period.Revenue == 300m);
    }

    [Fact]
    public async Task GetFundamentalsAsync_IncompleteSnapshotWithinCacheDuration_RefreshesInsteadOfReturningFresh()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(new CompanyFundamentalsSnapshot
        {
            StockId = 1,
            SourceSymbol = "AAPL",
            MarketCap = 111m,
            Currency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = FixedNow.AddHours(-1).UtcDateTime.Date,
            FetchedAtUtc = FixedNow.AddHours(-1).UtcDateTime
        });
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => SuccessSnapshot("AAPL", FixedNow.UtcDateTime, 222m));
        var service = CreateService(context, provider);

        var result = await service.GetFundamentalsAsync(1);

        Assert.Single(provider.RequestedSymbols);
        Assert.Equal(FundamentalsState.Fresh, result.State);
        Assert.Equal(222m, result.Snapshot!.MarketCap);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_MissingStatementModules_DoesNotClearRelatedMetricsPeriodsOrEarnings()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 230m,
            Currency = "USD",
            FetchedAtUtc = FixedNow.UtcDateTime
        }));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(230m, persisted.MarketCap);
        Assert.Equal(50m, persisted.TotalDebt);
        Assert.Equal(20m, persisted.CashAndEquivalents);
        Assert.Equal(80m, persisted.RevenueTtm);
        Assert.Equal(15m, persisted.FreeCashFlowTtm);
        Assert.Equal(200m, persisted.TotalAssets);
        Assert.Equal(120m, persisted.TotalLiabilities);
        Assert.Equal(2, persisted.Periods.Count);
        Assert.Contains(persisted.Periods, x => x.Revenue == 80m && x.FreeCashFlow == 15m);
        Assert.Contains(persisted.Periods, x => x.Revenue == 300m && x.TotalAssets == 500m);
        Assert.Equal(2, persisted.EarningsEvents.Count);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_ResponseWithoutPeriods_PreservesExistingPeriods()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1));
        await context.SaveChangesAsync();

        var originalPeriodIds = await context.FinancialPeriods
            .Where(x => x.SnapshotId == 1)
            .Select(x => x.Id)
            .OrderBy(x => x)
            .ToArrayAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 222m,
            FetchedAtUtc = FixedNow.UtcDateTime
        }));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(2, persisted.Periods.Count);
        Assert.Equal(originalPeriodIds, persisted.Periods.Select(x => x.Id).OrderBy(x => x).ToArray());
        var quarterly = persisted.Periods.Single(x => x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30));
        var annual = persisted.Periods.Single(x => x.PeriodType == PeriodType.Annual && x.PeriodEndDate == new DateTime(2025, 12, 31));
        Assert.Equal(80m, quarterly.Revenue);
        Assert.Equal(15m, quarterly.FreeCashFlow);
        Assert.Equal(300m, annual.Revenue);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_NewPeriod_IsAddedWithoutRemovingExistingPeriods()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1));
        await context.SaveChangesAsync();

        var originalPeriodIds = await context.FinancialPeriods
            .Where(x => x.SnapshotId == 1)
            .Select(x => x.Id)
            .ToArrayAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 250m,
            FetchedAtUtc = FixedNow.UtcDateTime,
            Periods =
            [
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 9, 30),
                    FiscalYear = 2026,
                    FiscalQuarter = 3,
                    ReportedCurrency = "USD",
                    Revenue = 85m,
                    NetIncome = 11m,
                    FreeCashFlow = 17m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 9, 30),
                    FetchedAtUtc = FixedNow.UtcDateTime
                }
            ]
        }));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(3, persisted.Periods.Count);
        Assert.All(originalPeriodIds, id => Assert.Contains(persisted.Periods, x => x.Id == id));
        var added = persisted.Periods.Single(x => x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal(85m, added.Revenue);
        Assert.Equal(11m, added.NetIncome);
        Assert.Equal(17m, added.FreeCashFlow);
        Assert.Equal(80m, persisted.Periods.Single(x => x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30)).Revenue);
        Assert.Equal(300m, persisted.Periods.Single(x => x.PeriodType == PeriodType.Annual && x.PeriodEndDate == new DateTime(2025, 12, 31)).Revenue);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_ExistingPeriod_IsMergedWithoutDuplicate()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1));
        await context.SaveChangesAsync();

        var originalQuarterlyId = await context.FinancialPeriods
            .Where(x => x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30))
            .Select(x => x.Id)
            .SingleAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 222m,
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
                    Source = string.Empty,
                    AsOfDate = new DateTime(2026, 6, 30),
                    FetchedAtUtc = FixedNow.UtcDateTime
                },
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 6, 30),
                    ReportedCurrency = "USD",
                    Revenue = 82m,
                    Ebitda = 32m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 6, 30),
                    FetchedAtUtc = FixedNow.UtcDateTime
                }
            ]
        }));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(2, persisted.Periods.Count);
        var quarterly = Assert.Single(persisted.Periods, x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30));
        Assert.Equal(originalQuarterlyId, quarterly.Id);
        Assert.Equal(82m, quarterly.Revenue);
        Assert.Equal(32m, quarterly.Ebitda);
        Assert.Equal(10m, quarterly.NetIncome);
        Assert.Equal(15m, quarterly.FreeCashFlow);
        Assert.Equal("USD", quarterly.ReportedCurrency);
        Assert.Equal("Yahoo Finance", quarterly.Source);
        Assert.Equal(300m, persisted.Periods.Single(x => x.PeriodType == PeriodType.Annual).Revenue);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_ProviderPeriodCurrencyConflict_PreservesStoredPeriodCurrencyAndValues()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1));
        await context.SaveChangesAsync();

        var originalQuarterlyId = await context.FinancialPeriods
            .Where(x => x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30))
            .Select(x => x.Id)
            .SingleAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 250m,
            FetchedAtUtc = FixedNow.UtcDateTime,
            Periods =
            [
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 6, 30),
                    FiscalYear = 2026,
                    FiscalQuarter = 2,
                    ReportedCurrency = "EUR",
                    Revenue = 999m,
                    TotalAssets = 9999m,
                    TotalLiabilities = 8888m,
                    TotalDebt = 7777m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 6, 30),
                    FetchedAtUtc = FixedNow.UtcDateTime
                },
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 9, 30),
                    FiscalYear = 2026,
                    FiscalQuarter = 3,
                    ReportedCurrency = "USD",
                    Revenue = 85m,
                    TotalAssets = 250m,
                    TotalLiabilities = 150m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 9, 30),
                    FetchedAtUtc = FixedNow.UtcDateTime
                }
            ]
        }));
        var logger = new CollectingLogger();
        var service = CreateService(context, provider, logger);

        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .SingleAsync(x => x.StockId == 1);

        var storedQuarter = Assert.Single(persisted.Periods, x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30));
        Assert.Equal(originalQuarterlyId, storedQuarter.Id);
        Assert.Equal("USD", storedQuarter.ReportedCurrency);
        Assert.Equal(80m, storedQuarter.Revenue);
        Assert.Equal(200m, storedQuarter.TotalAssets);
        Assert.Equal(120m, storedQuarter.TotalLiabilities);
        Assert.Equal(50m, storedQuarter.TotalDebt);
        Assert.Equal(15m, storedQuarter.FreeCashFlow);

        var addedQuarter = Assert.Single(persisted.Periods, x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal("USD", addedQuarter.ReportedCurrency);
        Assert.Equal(85m, addedQuarter.Revenue);
        Assert.Equal(250m, addedQuarter.TotalAssets);
        Assert.Equal(3, persisted.Periods.Count);
        Assert.Contains(logger.Messages, message => message.Contains("currency-conflicting", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_ResponseWithoutEarnings_PreservesKnownEvents()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1));
        await context.SaveChangesAsync();

        var originalEventIds = await context.EarningsEvents
            .Where(x => x.SnapshotId == 1)
            .Select(x => x.Id)
            .OrderBy(x => x)
            .ToArrayAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 222m,
            FetchedAtUtc = FixedNow.UtcDateTime
        }));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(2, persisted.EarningsEvents.Count);
        Assert.Equal(originalEventIds, persisted.EarningsEvents.Select(x => x.Id).OrderBy(x => x).ToArray());
        var confirmed = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-06-30");
        Assert.Equal(new DateTime(2026, 7, 15), confirmed.ReportDate);
        Assert.Equal(EarningsDateStatus.Confirmed, confirmed.DateStatus);
        Assert.Equal(1.2m, confirmed.EpsReported);
        var estimated = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-09-30");
        Assert.Equal(new DateTime(2026, 10, 20), estimated.ReportDate);
        Assert.Equal(EarningsDateStatus.Estimated, estimated.DateStatus);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_PreservesKnownReportDateWhenProviderDropsIt()
    {
        await using var context = CreateContext();
        context.Stocks.Add(new Stock { Id = 1, Ticker = "AAPL", Exchange = StockExchanges.Nyse, Name = "Apple", CommonName = "Apple" });

        var existing = CreateSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, 100m, stockId: 1);
        existing.EarningsEvents.Clear();
        existing.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriodEnd = new DateTime(2026, 10, 31),
            FiscalPeriod = "2026-10-31",
            ReportDate = new DateTime(2026, 11, 18),
            ReportDateEnd = new DateTime(2026, 11, 18),
            DateStatus = EarningsDateStatus.Confirmed,
            EpsEstimate = 1.5m,
            RevenueEstimate = 50m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime,
        });
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var providerSnapshot = CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 222m, stockId: 1);
        providerSnapshot.EarningsEvents.Clear();
        providerSnapshot.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriodEnd = new DateTime(2026, 10, 31),
            FiscalPeriod = "2026-10-31",
            DateStatus = EarningsDateStatus.Estimated,
            EpsEstimate = 1.7m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.UtcDateTime,
        });

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(providerSnapshot));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);
        var earningsEvent = Assert.Single(persisted.EarningsEvents);
        Assert.Equal(new DateTime(2026, 11, 18), earningsEvent.ReportDate);
        Assert.Equal(new DateTime(2026, 10, 31), earningsEvent.FiscalPeriodEnd);
        Assert.Equal(1.7m, earningsEvent.EpsEstimate);
        Assert.Equal(50m, earningsEvent.RevenueEstimate);
        Assert.Equal(EarningsDateStatus.Confirmed, earningsEvent.DateStatus);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_FullResponse_UpdatesValuesPeriodsAndEarnings()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1));
        await context.SaveChangesAsync();

        var originalPeriodIds = await context.FinancialPeriods
            .Where(x => x.SnapshotId == 1)
            .Select(x => x.Id)
            .ToArrayAsync();
        var originalEventIds = await context.EarningsEvents
            .Where(x => x.SnapshotId == 1)
            .Select(x => x.Id)
            .ToArrayAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 300m,
            EnterpriseValue = 280m,
            TotalDebt = 60m,
            CashAndEquivalents = 30m,
            RevenueTtm = 85m,
            NetIncomeTtm = 12m,
            EbitdaTtm = 35m,
            OperatingIncomeTtm = 28m,
            FreeCashFlowTtm = 18m,
            TotalAssets = 210m,
            TotalLiabilities = 130m,
            PeRatio = 15m,
            ForwardPeRatio = 14m,
            PbRatio = 3m,
            DividendYield = 0.02m,
            Currency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = FixedNow.Date,
            FetchedAtUtc = FixedNow.UtcDateTime,
            Periods =
            [
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 6, 30),
                    FiscalYear = 2026,
                    FiscalQuarter = 2,
                    ReportedCurrency = "USD",
                    Revenue = 82m,
                    OperatingIncome = 27m,
                    NetIncome = 11m,
                    EpsReported = 1.3m,
                    EpsEstimate = 1.15m,
                    Ebitda = 32m,
                    TotalDebt = 55m,
                    TotalAssets = 205m,
                    TotalLiabilities = 125m,
                    FreeCashFlow = 16m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 6, 30),
                    FetchedAtUtc = FixedNow.UtcDateTime
                },
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 9, 30),
                    FiscalYear = 2026,
                    FiscalQuarter = 3,
                    ReportedCurrency = "USD",
                    Revenue = 90m,
                    OperatingIncome = 29m,
                    NetIncome = 13m,
                    EpsReported = 1.4m,
                    EpsEstimate = 1.35m,
                    Ebitda = 36m,
                    TotalDebt = 60m,
                    TotalAssets = 210m,
                    TotalLiabilities = 130m,
                    FreeCashFlow = 17m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 9, 30),
                    FetchedAtUtc = FixedNow.UtcDateTime
                },
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Annual,
                    PeriodEndDate = new DateTime(2025, 12, 31),
                    FiscalYear = 2025,
                    FiscalQuarter = 4,
                    ReportedCurrency = "USD",
                    Revenue = 320m,
                    OperatingIncome = 100m,
                    NetIncome = 40m,
                    EpsReported = 4m,
                    EpsEstimate = 3.9m,
                    Ebitda = 120m,
                    TotalDebt = 60m,
                    TotalAssets = 500m,
                    TotalLiabilities = 300m,
                    FreeCashFlow = 60m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2025, 12, 31),
                    FetchedAtUtc = FixedNow.UtcDateTime
                }
            ],
            EarningsEvents =
            [
                new EarningsEvent
                {
                    FiscalPeriodEnd = new DateTime(2026, 6, 30),
                    FiscalPeriod = "2026-06-30",
                    ReportDate = new DateTime(2026, 7, 15),
                    ReportDateEnd = new DateTime(2026, 7, 15),
                    DateStatus = EarningsDateStatus.Confirmed,
                    EpsEstimate = 1.15m,
                    EpsReported = 1.3m,
                    RevenueEstimate = 75m,
                    RevenueReported = 82m,
                    Source = "Yahoo Finance",
                    FetchedAtUtc = FixedNow.UtcDateTime
                },
                new EarningsEvent
                {
                    FiscalPeriodEnd = new DateTime(2026, 9, 30),
                    FiscalPeriod = "2026-09-30",
                    ReportDate = new DateTime(2026, 10, 20),
                    DateStatus = EarningsDateStatus.Estimated,
                    EpsEstimate = 1.35m,
                    RevenueEstimate = 90m,
                    Source = "Yahoo Finance",
                    FetchedAtUtc = FixedNow.UtcDateTime
                },
                new EarningsEvent
                {
                    FiscalPeriodEnd = new DateTime(2026, 12, 31),
                    FiscalPeriod = "2026-12-31",
                    ReportDate = new DateTime(2027, 2, 1),
                    DateStatus = EarningsDateStatus.Estimated,
                    EpsEstimate = 1.5m,
                    RevenueEstimate = 95m,
                    Source = "Yahoo Finance",
                    FetchedAtUtc = FixedNow.UtcDateTime
                }
            ]
        }));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Fresh, result.State);
        Assert.Null(result.WarningMessage);
        Assert.Equal(300m, persisted.MarketCap);
        Assert.Equal(280m, persisted.EnterpriseValue);
        Assert.Equal(60m, persisted.TotalDebt);
        Assert.Equal(30m, persisted.CashAndEquivalents);
        Assert.Equal(85m, persisted.RevenueTtm);
        Assert.Equal(12m, persisted.NetIncomeTtm);
        Assert.Equal(35m, persisted.EbitdaTtm);
        Assert.Equal(28m, persisted.OperatingIncomeTtm);
        Assert.Equal(18m, persisted.FreeCashFlowTtm);
        Assert.Equal(210m, persisted.TotalAssets);
        Assert.Equal(130m, persisted.TotalLiabilities);
        Assert.Equal(15m, persisted.PeRatio);
        Assert.Equal(14m, persisted.ForwardPeRatio);
        Assert.Equal(3m, persisted.PbRatio);
        Assert.Equal(0.02m, persisted.DividendYield);
        Assert.Equal("USD", persisted.Currency);
        Assert.Equal(FixedNow.Date, persisted.AsOfDate);
        Assert.Equal(FixedNow.UtcDateTime, persisted.FetchedAtUtc);

        Assert.Equal(3, persisted.Periods.Count);
        Assert.All(originalPeriodIds, id => Assert.Contains(persisted.Periods, x => x.Id == id));
        var updatedQuarter = persisted.Periods.Single(x => x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30));
        Assert.Equal(82m, updatedQuarter.Revenue);
        Assert.Equal(11m, updatedQuarter.NetIncome);
        Assert.Equal(16m, updatedQuarter.FreeCashFlow);
        var newQuarter = persisted.Periods.Single(x => x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal(90m, newQuarter.Revenue);
        Assert.Equal(13m, newQuarter.NetIncome);
        Assert.Equal(17m, newQuarter.FreeCashFlow);
        var updatedAnnual = persisted.Periods.Single(x => x.PeriodType == PeriodType.Annual && x.PeriodEndDate == new DateTime(2025, 12, 31));
        Assert.Equal(320m, updatedAnnual.Revenue);
        Assert.Equal(60m, updatedAnnual.FreeCashFlow);

        Assert.Equal(3, persisted.EarningsEvents.Count);
        Assert.All(originalEventIds, id => Assert.Contains(persisted.EarningsEvents, x => x.Id == id));
        var confirmedEvent = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-06-30");
        Assert.Equal(new DateTime(2026, 7, 15), confirmedEvent.ReportDate);
        Assert.Equal(1.3m, confirmedEvent.EpsReported);
        Assert.Equal(82m, confirmedEvent.RevenueReported);
        Assert.Equal(EarningsDateStatus.Confirmed, confirmedEvent.DateStatus);
        var estimatedEvent = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-09-30");
        Assert.Equal(new DateTime(2026, 10, 20), estimatedEvent.ReportDate);
        Assert.Equal(1.35m, estimatedEvent.EpsEstimate);
        Assert.Equal(90m, estimatedEvent.RevenueEstimate);
        var newEvent = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-12-31");
        Assert.Equal(new DateTime(2027, 2, 1), newEvent.ReportDate);
        Assert.Equal(1.5m, newEvent.EpsEstimate);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_RepeatedMatchingResponse_DoesNotDuplicatePeriodsOrEarnings()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(new CompanyFundamentalsSnapshot
        {
            SourceSymbol = "AAPL",
            MarketCap = 222m,
            FetchedAtUtc = FixedNow.UtcDateTime,
            Periods =
            [
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 6, 30),
                    ReportedCurrency = "USD",
                    Revenue = 82m,
                    Source = "Yahoo Finance",
                    FetchedAtUtc = FixedNow.UtcDateTime
                }
            ],
            EarningsEvents =
            [
                new EarningsEvent
                {
                    FiscalPeriodEnd = new DateTime(2026, 6, 30),
                    FiscalPeriod = "2026-06-30",
                    DateStatus = EarningsDateStatus.Estimated,
                    EpsEstimate = 1.25m,
                    Source = "Yahoo Finance",
                    FetchedAtUtc = FixedNow.UtcDateTime
                }
            ]
        }));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);
        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(2, persisted.Periods.Count);
        Assert.Equal(82m, persisted.Periods.Single(x => x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30)).Revenue);
        Assert.Equal(2, persisted.EarningsEvents.Count);
        var event2026Q2 = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-06-30");
        Assert.Equal(new DateTime(2026, 7, 15), event2026Q2.ReportDate);
        Assert.Equal(1.25m, event2026Q2.EpsEstimate);
        Assert.Equal(1.2m, event2026Q2.EpsReported);
        Assert.Equal(EarningsDateStatus.Confirmed, event2026Q2.DateStatus);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_DuplicateExistingPeriods_MergesIntoSameRowsWithoutDataLossOrNewDuplicates()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var snapshot = CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1);
        var originalQuarter = snapshot.Periods.Single(x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30));
        originalQuarter.Revenue = 70m;
        originalQuarter.Ebitda = null;
        originalQuarter.FreeCashFlow = null;
        originalQuarter.TotalAssets = null;
        originalQuarter.TotalLiabilities = null;
        snapshot.Periods.Add(new FinancialPeriod
        {
            PeriodType = PeriodType.Quarterly,
            PeriodEndDate = new DateTime(2026, 6, 30),
            FiscalYear = 2026,
            FiscalQuarter = 2,
            ReportedCurrency = "USD",
            Ebitda = 30m,
            TotalAssets = 200m,
            TotalLiabilities = 120m,
            FreeCashFlow = 15m,
            Source = "Yahoo Finance",
            AsOfDate = new DateTime(2026, 6, 30),
            FetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime
        });
        context.FundamentalsSnapshots.Add(snapshot);
        await context.SaveChangesAsync();

        var originalPeriodIds = await context.FinancialPeriods
            .Where(x => x.SnapshotId == snapshot.Id)
            .Select(x => x.Id)
            .OrderBy(x => x)
            .ToArrayAsync();
        Assert.Equal(3, originalPeriodIds.Length);

        var providerSnapshot = CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 222m, stockId: 1);
        providerSnapshot.EarningsEvents.Clear();
        var providerPeriod = providerSnapshot.Periods.Single();
        providerPeriod.PeriodEndDate = new DateTime(2026, 6, 30);
        providerPeriod.FiscalYear = 2026;
        providerPeriod.FiscalQuarter = 2;
        providerPeriod.Revenue = 82m;
        providerPeriod.NetIncome = 11m;
        providerPeriod.Ebitda = 32m;
        providerPeriod.TotalAssets = null;
        providerPeriod.FreeCashFlow = null;

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(providerSnapshot));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        Assert.Equal(FundamentalsState.Stale, result.State);

        for (var refresh = 0; refresh < 2; refresh++)
        {
            if (refresh > 0)
            {
                await service.RefreshFundamentalsAsync(1);
            }

            var persisted = await context.FundamentalsSnapshots
                .Include(x => x.Periods)
                .SingleAsync(x => x.StockId == 1);

            Assert.Equal(originalPeriodIds, persisted.Periods.Select(x => x.Id).OrderBy(x => x).ToArray());
            var duplicates = persisted.Periods
                .Where(x => x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30))
                .OrderBy(x => x.Id)
                .ToList();
            Assert.Equal(2, duplicates.Count);
            Assert.All(duplicates, period =>
            {
                Assert.Equal(82m, period.Revenue);
                Assert.Equal(11m, period.NetIncome);
                Assert.Equal(32m, period.Ebitda);
            });
            Assert.Equal(25m, duplicates[0].OperatingIncome);
            Assert.Equal(1.2m, duplicates[0].EpsReported);
            Assert.Equal(50m, duplicates[0].TotalDebt);
            Assert.Equal(15m, duplicates[1].FreeCashFlow);
            Assert.Equal(200m, duplicates[1].TotalAssets);
            Assert.Equal(120m, duplicates[1].TotalLiabilities);
        }
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_EarningsSameFiscalPeriodEnd_PreservesKnownReportDateAndMergesValues()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var existing = CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1);
        existing.EarningsEvents.Clear();
        existing.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriodEnd = new DateTime(2026, 6, 30),
            FiscalPeriod = "2026-06-30",
            ReportDate = new DateTime(2026, 7, 15),
            ReportDateEnd = new DateTime(2026, 7, 15),
            DateStatus = EarningsDateStatus.Confirmed,
            EpsEstimate = 1.1m,
            EpsReported = 1.2m,
            RevenueEstimate = 70m,
            RevenueReported = 80m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime
        });
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var providerSnapshot = CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 222m, stockId: 1);
        providerSnapshot.EarningsEvents.Clear();
        providerSnapshot.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriodEnd = new DateTime(2026, 6, 30),
            FiscalPeriod = null,
            ReportDate = null,
            DateStatus = EarningsDateStatus.Estimated,
            EpsEstimate = 1.3m,
            EpsReported = 1.25m,
            RevenueEstimate = 72m,
            RevenueReported = 82m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.UtcDateTime
        });

        var service = CreateService(context, new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(providerSnapshot)));

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Fresh, result.State);
        var earningsEvent = Assert.Single(persisted.EarningsEvents);
        Assert.Equal(new DateTime(2026, 6, 30), earningsEvent.FiscalPeriodEnd);
        Assert.Equal("2026-06-30", earningsEvent.FiscalPeriod);
        Assert.Equal(new DateTime(2026, 7, 15), earningsEvent.ReportDate);
        Assert.Equal(EarningsDateStatus.Confirmed, earningsEvent.DateStatus);
        Assert.Equal(1.3m, earningsEvent.EpsEstimate);
        Assert.Equal(1.25m, earningsEvent.EpsReported);
        Assert.Equal(72m, earningsEvent.RevenueEstimate);
        Assert.Equal(82m, earningsEvent.RevenueReported);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_EarningsSameFiscalPeriodWithoutPeriodEnd_PreservesReportDateAndMergesValues()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var existing = CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1);
        existing.EarningsEvents.Clear();
        existing.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriodEnd = new DateTime(2026, 6, 30),
            FiscalPeriod = "2026-06-30",
            ReportDate = new DateTime(2026, 7, 15),
            DateStatus = EarningsDateStatus.Confirmed,
            EpsReported = 1.2m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime
        });
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var providerSnapshot = CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 222m, stockId: 1);
        providerSnapshot.EarningsEvents.Clear();
        providerSnapshot.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriod = "2026-06-30",
            DateStatus = EarningsDateStatus.Estimated,
            EpsEstimate = 1.25m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.UtcDateTime
        });

        var service = CreateService(context, new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(providerSnapshot)));

        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        var earningsEvent = Assert.Single(persisted.EarningsEvents);
        Assert.Equal(new DateTime(2026, 6, 30), earningsEvent.FiscalPeriodEnd);
        Assert.Equal(new DateTime(2026, 7, 15), earningsEvent.ReportDate);
        Assert.Equal(EarningsDateStatus.Confirmed, earningsEvent.DateStatus);
        Assert.Equal(1.2m, earningsEvent.EpsReported);
        Assert.Equal(1.25m, earningsEvent.EpsEstimate);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_NewConfirmedReportDate_UpdatesExistingSameEvent()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var existing = CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1);
        existing.EarningsEvents.Clear();
        existing.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriodEnd = new DateTime(2026, 6, 30),
            FiscalPeriod = "2026-06-30",
            ReportDate = new DateTime(2026, 7, 15),
            ReportDateEnd = new DateTime(2026, 7, 15),
            DateStatus = EarningsDateStatus.Estimated,
            EpsEstimate = 1.1m,
            EpsReported = 1.05m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime
        });
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var providerSnapshot = CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 222m, stockId: 1);
        providerSnapshot.EarningsEvents.Clear();
        providerSnapshot.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriodEnd = new DateTime(2026, 6, 30),
            FiscalPeriod = "2026-06-30",
            ReportDate = new DateTime(2026, 7, 16),
            ReportDateEnd = new DateTime(2026, 7, 16),
            DateStatus = EarningsDateStatus.Confirmed,
            EpsEstimate = 1.2m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.UtcDateTime
        });

        var service = CreateService(context, new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(providerSnapshot)));

        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        var earningsEvent = Assert.Single(persisted.EarningsEvents);
        Assert.Equal(new DateTime(2026, 7, 16), earningsEvent.ReportDate);
        Assert.Equal(new DateTime(2026, 7, 16), earningsEvent.ReportDateEnd);
        Assert.Equal(EarningsDateStatus.Confirmed, earningsEvent.DateStatus);
        Assert.Equal(1.2m, earningsEvent.EpsEstimate);
        Assert.Equal(1.05m, earningsEvent.EpsReported);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_DifferentEventsWithSameReportDate_AreNotMergedAndDoNotDuplicate()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var existing = CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1);
        existing.EarningsEvents.Clear();
        existing.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriodEnd = new DateTime(2026, 6, 30),
            FiscalPeriod = "2026-06-30",
            ReportDate = new DateTime(2026, 7, 15),
            DateStatus = EarningsDateStatus.Confirmed,
            EpsReported = 1.2m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime
        });
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var providerSnapshot = CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 222m, stockId: 1);
        providerSnapshot.EarningsEvents.Clear();
        providerSnapshot.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriodEnd = new DateTime(2026, 9, 30),
            FiscalPeriod = "2026-09-30",
            ReportDate = new DateTime(2026, 7, 15),
            DateStatus = EarningsDateStatus.Estimated,
            EpsEstimate = 0.5m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.UtcDateTime
        });

        var service = CreateService(context, new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(providerSnapshot)));

        await service.RefreshFundamentalsAsync(1);
        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(2, persisted.EarningsEvents.Count);
        var juneEvent = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-06-30");
        Assert.Equal(new DateTime(2026, 7, 15), juneEvent.ReportDate);
        Assert.Equal(1.2m, juneEvent.EpsReported);
        var septemberEvent = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-09-30");
        Assert.Equal(new DateTime(2026, 7, 15), septemberEvent.ReportDate);
        Assert.Equal(0.5m, septemberEvent.EpsEstimate);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_DateOnlyProviderEvent_DoesNotMergeIntoFiscallyIdentifiedEvent()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var existing = CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1);
        existing.EarningsEvents.Clear();
        existing.EarningsEvents.Add(new EarningsEvent
        {
            FiscalPeriodEnd = new DateTime(2026, 6, 30),
            FiscalPeriod = "2026-06-30",
            ReportDate = new DateTime(2026, 7, 15),
            DateStatus = EarningsDateStatus.Confirmed,
            EpsEstimate = 1.1m,
            EpsReported = 1.2m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime
        });
        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var providerSnapshot = CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 222m, stockId: 1);
        providerSnapshot.EarningsEvents.Clear();
        providerSnapshot.EarningsEvents.Add(new EarningsEvent
        {
            ReportDate = new DateTime(2026, 7, 15),
            DateStatus = EarningsDateStatus.Estimated,
            EpsEstimate = 9.9m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.UtcDateTime
        });

        var service = CreateService(context, new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(providerSnapshot)));

        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        var earningsEvent = Assert.Single(persisted.EarningsEvents);
        Assert.Equal(new DateTime(2026, 6, 30), earningsEvent.FiscalPeriodEnd);
        Assert.Equal(new DateTime(2026, 7, 15), earningsEvent.ReportDate);
        Assert.Equal(EarningsDateStatus.Confirmed, earningsEvent.DateStatus);
        Assert.Equal(1.1m, earningsEvent.EpsEstimate);
        Assert.Equal(1.2m, earningsEvent.EpsReported);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_RepeatedDateOnlyProviderEvent_DoesNotDuplicate()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, 100m, stockId: 1));
        await context.SaveChangesAsync();

        var providerSnapshot = CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 222m, stockId: 1);
        providerSnapshot.EarningsEvents.Clear();
        providerSnapshot.EarningsEvents.Add(new EarningsEvent
        {
            ReportDate = new DateTime(2026, 8, 22),
            DateStatus = EarningsDateStatus.Estimated,
            EpsEstimate = 1.4m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.UtcDateTime
        });

        var service = CreateService(context, new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(providerSnapshot)));

        await service.RefreshFundamentalsAsync(1);
        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        var earningsEvent = Assert.Single(persisted.EarningsEvents);
        Assert.Equal(new DateTime(2026, 8, 22), earningsEvent.ReportDate);
        Assert.Equal(1.4m, earningsEvent.EpsEstimate);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_FullResponse_AdvancesSnapshotPeriodAndEarningsMetadata()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", FixedNow.AddDays(-2).UtcDateTime, stockId: 1));
        await context.SaveChangesAsync();

        var providerSnapshot = CreateSnapshotEntity("AAPL", FixedNow.UtcDateTime, 250m, stockId: 1);
        var providerQuarter = providerSnapshot.Periods.Single();
        providerQuarter.PeriodType = PeriodType.Quarterly;
        providerQuarter.PeriodEndDate = new DateTime(2026, 6, 30);
        providerQuarter.Revenue = 82m;
        providerSnapshot.EarningsEvents.Clear();
        providerSnapshot.EarningsEvents.Add(new EarningsEvent
        {
            ReportDate = new DateTime(2026, 7, 15),
            FiscalPeriodEnd = new DateTime(2026, 6, 30),
            FiscalPeriod = "2026-06-30",
            DateStatus = EarningsDateStatus.Confirmed,
            EpsEstimate = 1.4m,
            Source = "Yahoo Finance",
            FetchedAtUtc = FixedNow.UtcDateTime
        });
        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(providerSnapshot));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Fresh, result.State);
        Assert.Equal(FixedNow.UtcDateTime, persisted.FetchedAtUtc);
        var updatedQuarter = persisted.Periods.Single(x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30));
        Assert.Equal(FixedNow.UtcDateTime, updatedQuarter.FetchedAtUtc);
        var persistedEvent = persisted.EarningsEvents.Single(x =>
            x.FiscalPeriodEnd == new DateTime(2026, 6, 30));
        Assert.Equal(FixedNow.UtcDateTime, persistedEvent.FetchedAtUtc);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_PartialResponse_AddsNewRowsWithoutAdvancingMetadata()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var originalFetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime;
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", originalFetchedAtUtc, stockId: 1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            new CompanyFundamentalsSnapshot
            {
                SourceSymbol = "AAPL",
                MarketCap = 222m,
                FetchedAtUtc = FixedNow.UtcDateTime,
                Periods =
                [
                    new FinancialPeriod
                    {
                        PeriodType = PeriodType.Quarterly,
                        PeriodEndDate = new DateTime(2026, 6, 30),
                        ReportedCurrency = "USD",
                        Revenue = 82m,
                        NetIncome = null,
                        Source = "Yahoo Finance",
                        AsOfDate = new DateTime(2026, 6, 30),
                        FetchedAtUtc = FixedNow.UtcDateTime
                    },
                    new FinancialPeriod
                    {
                        PeriodType = PeriodType.Quarterly,
                        PeriodEndDate = new DateTime(2026, 9, 30),
                        ReportedCurrency = "USD",
                        Revenue = 90m,
                        FreeCashFlow = 17m,
                        Source = "Yahoo Finance",
                        AsOfDate = new DateTime(2026, 9, 30),
                        FetchedAtUtc = FixedNow.UtcDateTime
                    }
                ],
                EarningsEvents =
                [
                    new EarningsEvent
                    {
                        FiscalPeriodEnd = new DateTime(2026, 6, 30),
                        FiscalPeriod = "2026-06-30",
                        EpsEstimate = 1.3m,
                        Source = "Yahoo Finance",
                        FetchedAtUtc = FixedNow.UtcDateTime
                    },
                    new EarningsEvent
                    {
                        FiscalPeriodEnd = new DateTime(2026, 12, 31),
                        FiscalPeriod = "2026-12-31",
                        ReportDate = new DateTime(2027, 2, 1),
                        DateStatus = EarningsDateStatus.Estimated,
                        EpsEstimate = 1.5m,
                        Source = "Yahoo Finance",
                        FetchedAtUtc = FixedNow.UtcDateTime
                    }
                ]
            },
            moduleReport: CreateModuleReport(hasBalanceSheetData: false)));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Stale, result.State);
        Assert.Equal(originalFetchedAtUtc, persisted.FetchedAtUtc);
        Assert.Equal(3, persisted.Periods.Count);
        var updatedQuarter = persisted.Periods.Single(x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30));
        Assert.Equal(82m, updatedQuarter.Revenue);
        Assert.Equal(10m, updatedQuarter.NetIncome);
        Assert.Equal(originalFetchedAtUtc, updatedQuarter.FetchedAtUtc);
        var addedQuarter = persisted.Periods.Single(x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal(90m, addedQuarter.Revenue);
        Assert.Equal(17m, addedQuarter.FreeCashFlow);
        Assert.Equal(DateTime.UnixEpoch, addedQuarter.FetchedAtUtc);
        Assert.Contains(persisted.Periods, x =>
            x.PeriodType == PeriodType.Annual && x.PeriodEndDate == new DateTime(2025, 12, 31) && x.Revenue == 300m);
        Assert.All(persisted.Periods, period => Assert.True(period.FetchedAtUtc <= originalFetchedAtUtc));

        Assert.Equal(3, persisted.EarningsEvents.Count);
        var updatedEvent = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-06-30");
        Assert.Equal(1.3m, updatedEvent.EpsEstimate);
        Assert.Equal(1.2m, updatedEvent.EpsReported);
        Assert.Equal(originalFetchedAtUtc, updatedEvent.FetchedAtUtc);
        var addedEvent = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-12-31");
        Assert.Equal(new DateTime(2027, 2, 1), addedEvent.ReportDate);
        Assert.Equal(1.5m, addedEvent.EpsEstimate);
        Assert.Equal(DateTime.UnixEpoch, addedEvent.FetchedAtUtc);
        Assert.All(persisted.EarningsEvents, earningsEvent =>
            Assert.True(earningsEvent.FetchedAtUtc <= originalFetchedAtUtc));
        Assert.Equal(originalFetchedAtUtc, persisted.EarningsEvents.Max(x => x.FetchedAtUtc));
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_PartialProviderRowsWithNulls_PreserveExistingValues()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var originalFetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime;
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", originalFetchedAtUtc, stockId: 1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            new CompanyFundamentalsSnapshot
            {
                SourceSymbol = "AAPL",
                FetchedAtUtc = FixedNow.UtcDateTime,
                Periods =
                [
                    new FinancialPeriod
                    {
                        PeriodType = PeriodType.Quarterly,
                        PeriodEndDate = new DateTime(2026, 6, 30),
                        ReportedCurrency = "USD",
                        Revenue = null,
                        OperatingIncome = null,
                        NetIncome = null,
                        Ebitda = null,
                        TotalDebt = null,
                        TotalAssets = null,
                        TotalLiabilities = null,
                        FreeCashFlow = null,
                        FetchedAtUtc = FixedNow.UtcDateTime
                    }
                ],
                EarningsEvents =
                [
                    new EarningsEvent
                    {
                        FiscalPeriodEnd = new DateTime(2026, 6, 30),
                        FiscalPeriod = "2026-06-30",
                        ReportDate = null,
                        DateStatus = EarningsDateStatus.Unknown,
                        EpsEstimate = null,
                        EpsReported = null,
                        RevenueEstimate = null,
                        RevenueReported = null,
                        FetchedAtUtc = FixedNow.UtcDateTime
                    }
                ]
            },
            moduleReport: CreateModuleReport(hasBalanceSheetData: false)));
        var service = CreateService(context, provider);

        var result = await service.RefreshFundamentalsAsync(1);
        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Stale, result.State);
        Assert.Equal(originalFetchedAtUtc, persisted.FetchedAtUtc);
        Assert.Equal(100m, persisted.MarketCap);
        Assert.Equal(50m, persisted.TotalDebt);
        Assert.Equal(20m, persisted.CashAndEquivalents);
        Assert.Equal(80m, persisted.RevenueTtm);
        Assert.Equal(30m, persisted.EbitdaTtm);
        Assert.Equal(15m, persisted.FreeCashFlowTtm);
        var quarter = persisted.Periods.Single(x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 6, 30));
        Assert.Equal(80m, quarter.Revenue);
        Assert.Equal(25m, quarter.OperatingIncome);
        Assert.Equal(10m, quarter.NetIncome);
        Assert.Equal(30m, quarter.Ebitda);
        Assert.Equal(50m, quarter.TotalDebt);
        Assert.Equal(200m, quarter.TotalAssets);
        Assert.Equal(120m, quarter.TotalLiabilities);
        Assert.Equal(15m, quarter.FreeCashFlow);
        Assert.Equal(originalFetchedAtUtc, quarter.FetchedAtUtc);
        var earningsEvent = persisted.EarningsEvents.Single(x => x.FiscalPeriod == "2026-06-30");
        Assert.Equal(new DateTime(2026, 7, 15), earningsEvent.ReportDate);
        Assert.Equal(1.1m, earningsEvent.EpsEstimate);
        Assert.Equal(1.2m, earningsEvent.EpsReported);
        Assert.Equal(70m, earningsEvent.RevenueEstimate);
        Assert.Equal(80m, earningsEvent.RevenueReported);
        Assert.Equal(originalFetchedAtUtc, earningsEvent.FetchedAtUtc);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_EmptyOrFailedResponse_DoesNotAdvanceMetadata()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var originalFetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime;
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", originalFetchedAtUtc, stockId: 1));
        await context.SaveChangesAsync();

        var callCount = 0;
        var provider = new StubYahooFundamentalsService(_ =>
        {
            callCount++;
            return callCount == 1
                ? YahooFundamentalsResult.Failure(502, "empty or failed")
                : YahooFundamentalsResult.Success(
                    new CompanyFundamentalsSnapshot
                    {
                        SourceSymbol = "AAPL",
                        FetchedAtUtc = FixedNow.UtcDateTime
                    },
                    moduleReport: CreateModuleReport(
                        hasValuationMetrics: false,
                        hasFinancialData: false,
                        hasIncomeStatementData: false,
                        hasBalanceSheetData: false));
        });
        var service = CreateService(context, provider);

        var failed = await service.RefreshFundamentalsAsync(1);
        var afterFailure = await context.FundamentalsSnapshots
            .AsNoTracking()
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Stale, failed.State);
        Assert.Equal(originalFetchedAtUtc, afterFailure.FetchedAtUtc);
        Assert.All(afterFailure.Periods, period => Assert.Equal(originalFetchedAtUtc, period.FetchedAtUtc));
        Assert.All(afterFailure.EarningsEvents, earningsEvent => Assert.Equal(originalFetchedAtUtc, earningsEvent.FetchedAtUtc));
        Assert.Equal(2, afterFailure.Periods.Count);
        Assert.Equal(2, afterFailure.EarningsEvents.Count);

        var empty = await service.RefreshFundamentalsAsync(1);
        var afterEmpty = await context.FundamentalsSnapshots
            .AsNoTracking()
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Stale, empty.State);
        Assert.Equal(originalFetchedAtUtc, afterEmpty.FetchedAtUtc);
        Assert.All(afterEmpty.Periods, period => Assert.Equal(originalFetchedAtUtc, period.FetchedAtUtc));
        Assert.All(afterEmpty.EarningsEvents, earningsEvent => Assert.Equal(originalFetchedAtUtc, earningsEvent.FetchedAtUtc));
        Assert.Equal(2, afterEmpty.Periods.Count);
        Assert.Equal(2, afterEmpty.EarningsEvents.Count);
        Assert.Equal(100m, afterEmpty.MarketCap);
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_RepeatedPartialResponse_DoesNotDuplicateNewRows()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var originalFetchedAtUtc = FixedNow.AddDays(-2).UtcDateTime;
        context.FundamentalsSnapshots.Add(CreateRichSnapshotEntity("AAPL", originalFetchedAtUtc, stockId: 1));
        await context.SaveChangesAsync();

        var provider = new StubYahooFundamentalsService(_ => YahooFundamentalsResult.Success(
            new CompanyFundamentalsSnapshot
            {
                SourceSymbol = "AAPL",
                MarketCap = 222m,
                FetchedAtUtc = FixedNow.UtcDateTime,
                Periods =
                [
                    new FinancialPeriod
                    {
                        PeriodType = PeriodType.Quarterly,
                        PeriodEndDate = new DateTime(2026, 9, 30),
                        ReportedCurrency = "USD",
                        Revenue = 90m,
                        NetIncome = 13m,
                        FreeCashFlow = 17m,
                        Source = "Yahoo Finance",
                        AsOfDate = new DateTime(2026, 9, 30),
                        FetchedAtUtc = FixedNow.UtcDateTime
                    }
                ],
                EarningsEvents =
                [
                    new EarningsEvent
                    {
                        FiscalPeriodEnd = new DateTime(2026, 12, 31),
                        FiscalPeriod = "2026-12-31",
                        ReportDate = new DateTime(2027, 2, 1),
                        DateStatus = EarningsDateStatus.Estimated,
                        EpsEstimate = 1.5m,
                        RevenueEstimate = 95m,
                        Source = "Yahoo Finance",
                        FetchedAtUtc = FixedNow.UtcDateTime
                    }
                ]
            },
            moduleReport: CreateModuleReport(hasBalanceSheetData: false)));
        var service = CreateService(context, provider);

        await service.RefreshFundamentalsAsync(1);
        await service.RefreshFundamentalsAsync(1);

        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(3, persisted.Periods.Count);
        Assert.Single(persisted.Periods, x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal(3, persisted.EarningsEvents.Count);
        Assert.Single(persisted.EarningsEvents, x => x.FiscalPeriod == "2026-12-31");
        Assert.Equal(originalFetchedAtUtc, persisted.FetchedAtUtc);
        Assert.All(persisted.Periods, period => Assert.True(period.FetchedAtUtc <= originalFetchedAtUtc));
        Assert.All(persisted.EarningsEvents, earningsEvent =>
            Assert.True(earningsEvent.FetchedAtUtc <= originalFetchedAtUtc));
    }

    [Fact]
    public async Task RefreshFundamentalsAsync_PartialResponseWithNewEarnings_DoesNotBecomeFresh()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(1));
        var fiveHoursAgoUtc = FixedNow.AddHours(-5).UtcDateTime;
        var existing = CreateRichSnapshotEntity("AAPL", fiveHoursAgoUtc, stockId: 1);
        foreach (var earningsEvent in existing.EarningsEvents)
        {
            earningsEvent.FetchedAtUtc = FixedNow.AddDays(-10).UtcDateTime;
        }

        context.FundamentalsSnapshots.Add(existing);
        await context.SaveChangesAsync();

        var callCount = 0;
        var provider = new StubYahooFundamentalsService(_ =>
        {
            callCount++;
            if (callCount == 1)
            {
                return YahooFundamentalsResult.Success(
                    new CompanyFundamentalsSnapshot
                    {
                        SourceSymbol = "AAPL",
                        MarketCap = 222m,
                        FetchedAtUtc = FixedNow.UtcDateTime,
                        EarningsEvents =
                        [
                            new EarningsEvent
                            {
                                FiscalPeriodEnd = new DateTime(2026, 12, 31),
                                FiscalPeriod = "2026-12-31",
                                ReportDate = new DateTime(2027, 2, 1),
                                DateStatus = EarningsDateStatus.Estimated,
                                EpsEstimate = 1.5m,
                                Source = "Yahoo Finance",
                                FetchedAtUtc = FixedNow.UtcDateTime
                            }
                        ]
                    },
                    moduleReport: CreateModuleReport(hasBalanceSheetData: false));
            }

            return SuccessSnapshot("AAPL", FixedNow.UtcDateTime, 333m);
        });
        var service = CreateService(context, provider);

        var first = await service.RefreshFundamentalsAsync(1);
        var afterPartial = await context.FundamentalsSnapshots
            .AsNoTracking()
            .Include(x => x.EarningsEvents)
            .SingleAsync(x => x.StockId == 1);

        Assert.Equal(FundamentalsState.Stale, first.State);
        Assert.Equal(fiveHoursAgoUtc, afterPartial.FetchedAtUtc);
        var addedEvent = Assert.Single(afterPartial.EarningsEvents, x => x.FiscalPeriod == "2026-12-31");
        Assert.Equal(DateTime.UnixEpoch, addedEvent.FetchedAtUtc);
        Assert.True(afterPartial.EarningsEvents.Max(x => x.FetchedAtUtc) < fiveHoursAgoUtc);

        var second = await service.GetFundamentalsAsync(1);

        Assert.Equal(2, callCount);
        Assert.Equal(FundamentalsState.Fresh, second.State);
        Assert.Equal(333m, second.Snapshot!.MarketCap);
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

    private static YahooFundamentalsModuleReport CreateModuleReport(
        bool hasValuationMetrics = true,
        bool hasFinancialData = true,
        bool hasIncomeStatementData = true,
        bool hasBalanceSheetData = true,
        bool hasCashFlowData = false,
        bool hasEarningsData = false) =>
        new(
            new Dictionary<string, YahooFundamentalsModuleStatus>(),
            hasValuationMetrics,
            hasFinancialData,
            hasIncomeStatementData,
            hasBalanceSheetData,
            hasCashFlowData,
            hasEarningsData);

    private static YahooFundamentalsResult SuccessSnapshot(string symbol, DateTime fetchedAtUtc, decimal marketCap, int stockId = 0)
    {
        var snapshot = CreateSnapshotEntity(symbol, fetchedAtUtc, marketCap, stockId);
        return YahooFundamentalsResult.Success(snapshot);
    }

    private static CompanyFundamentalsSnapshot CreateSnapshotEntity(string symbol, DateTime fetchedAtUtc, decimal marketCap, int stockId = 0)
    {
        return new CompanyFundamentalsSnapshot
        {
            StockId = stockId,
            SourceSymbol = symbol,
            MarketCap = marketCap,
            EnterpriseValue = marketCap - 10m,
            TotalDebt = 10m,
            CashAndEquivalents = 5m,
            RevenueTtm = 10m,
            NetIncomeTtm = 2m,
            EbitdaTtm = 3m,
            OperatingIncomeTtm = 2.5m,
            FreeCashFlowTtm = 5m,
            TotalAssets = 100m,
            TotalLiabilities = 60m,
            PeRatio = 15m,
            ForwardPeRatio = 14m,
            PbRatio = 2m,
            DividendYield = 0.01m,
            Currency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = fetchedAtUtc.Date,
            FetchedAtUtc = fetchedAtUtc,
            Periods =
            [
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = fetchedAtUtc.Date.AddMonths(-3),
                    ReportedCurrency = "USD",
                    Revenue = 10m,
                    NetIncome = 2m,
                    Ebitda = 3m,
                    TotalAssets = 100m,
                    FreeCashFlow = 5m,
                    Source = "Yahoo Finance",
                    AsOfDate = fetchedAtUtc.Date.AddMonths(-3),
                    FetchedAtUtc = fetchedAtUtc
                }
            ],
            EarningsEvents =
            [
                new EarningsEvent
                {
                    ReportDate = fetchedAtUtc.Date.AddDays(10),
                    DateStatus = EarningsDateStatus.Estimated,
                    Source = "Yahoo Finance",
                    FetchedAtUtc = fetchedAtUtc
                }
            ]
        };
    }

    private static Stock CreateStock(int id) =>
        new()
        {
            Id = id,
            Ticker = "AAPL",
            Exchange = StockExchanges.Nyse,
            Name = "Apple",
            CommonName = "Apple"
        };

    private static CompanyFundamentalsSnapshot CreateRichSnapshotEntity(string symbol, DateTime fetchedAtUtc, int stockId)
    {
        return new CompanyFundamentalsSnapshot
        {
            StockId = stockId,
            SourceSymbol = symbol,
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
            Source = "Yahoo Finance",
            AsOfDate = fetchedAtUtc.Date.AddDays(-1),
            FetchedAtUtc = fetchedAtUtc,
            Periods =
            [
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 6, 30),
                    FiscalYear = 2026,
                    FiscalQuarter = 2,
                    ReportedCurrency = "USD",
                    Revenue = 80m,
                    OperatingIncome = 25m,
                    NetIncome = 10m,
                    EpsReported = 1.2m,
                    EpsEstimate = 1.1m,
                    Ebitda = 30m,
                    TotalDebt = 50m,
                    TotalAssets = 200m,
                    TotalLiabilities = 120m,
                    FreeCashFlow = 15m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 6, 30),
                    FetchedAtUtc = fetchedAtUtc
                },
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Annual,
                    PeriodEndDate = new DateTime(2025, 12, 31),
                    FiscalYear = 2025,
                    FiscalQuarter = 4,
                    ReportedCurrency = "USD",
                    Revenue = 300m,
                    OperatingIncome = 95m,
                    NetIncome = 38m,
                    EpsReported = 3.8m,
                    EpsEstimate = 3.7m,
                    Ebitda = 110m,
                    TotalDebt = 50m,
                    TotalAssets = 500m,
                    TotalLiabilities = 300m,
                    FreeCashFlow = 55m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2025, 12, 31),
                    FetchedAtUtc = fetchedAtUtc
                }
            ],
            EarningsEvents =
            [
                new EarningsEvent
                {
                    ReportDate = new DateTime(2026, 7, 15),
                    ReportDateEnd = new DateTime(2026, 7, 15),
                    FiscalPeriodEnd = new DateTime(2026, 6, 30),
                    DateStatus = EarningsDateStatus.Confirmed,
                    EpsEstimate = 1.1m,
                    EpsReported = 1.2m,
                    RevenueEstimate = 70m,
                    RevenueReported = 80m,
                    FiscalPeriod = "2026-06-30",
                    Source = "Yahoo Finance",
                    FetchedAtUtc = fetchedAtUtc
                },
                new EarningsEvent
                {
                    ReportDate = new DateTime(2026, 10, 20),
                    FiscalPeriodEnd = new DateTime(2026, 9, 30),
                    DateStatus = EarningsDateStatus.Estimated,
                    EpsEstimate = 1.3m,
                    RevenueEstimate = 85m,
                    FiscalPeriod = "2026-09-30",
                    Source = "Yahoo Finance",
                    FetchedAtUtc = fetchedAtUtc
                }
            ]
        };
    }

    private sealed class StubYahooFundamentalsService : IYahooFundamentalsService
    {
        private readonly Func<string, YahooFundamentalsResult> _resultFactory;

        public StubYahooFundamentalsService(Func<string, YahooFundamentalsResult> resultFactory)
        {
            _resultFactory = resultFactory;
        }

        public List<string> RequestedSymbols { get; } = new();

        public Task<YahooFundamentalsResult> GetFundamentalsAsync(string symbol, CancellationToken cancellationToken = default)
        {
            RequestedSymbols.Add(symbol);
            return Task.FromResult(_resultFactory(symbol));
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;

        public FixedTimeProvider(DateTimeOffset utcNow)
        {
            _utcNow = utcNow;
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;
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
