using System.Collections.Concurrent;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FinanceApp.API.Services;

public interface IFundamentalsService
{
    Task<FundamentalsResult> GetFundamentalsAsync(int stockId, CancellationToken ct = default);
    Task<FundamentalsResult> RefreshFundamentalsAsync(int stockId, CancellationToken ct = default);
}

public enum FundamentalsRefreshFailureCategory
{
    None = 0,
    ProviderRateLimited,
    ProviderFailure
}

public sealed record FundamentalsResult(
    CompanyFundamentalsSnapshot? Snapshot,
    FundamentalsState State,
    string? WarningMessage,
    FundamentalsRefreshFailureCategory FailureCategory = FundamentalsRefreshFailureCategory.None)
{
    public static FundamentalsResult FromSnapshot(
        CompanyFundamentalsSnapshot snapshot,
        FundamentalsState state,
        string? warningMessage = null) =>
        new(snapshot, state, warningMessage, FundamentalsRefreshFailureCategory.None);

    public static FundamentalsResult Unavailable(string? warningMessage) =>
        new(null, FundamentalsState.Unavailable, warningMessage, FundamentalsRefreshFailureCategory.ProviderFailure);
}

public sealed class FundamentalsService : IFundamentalsService
{
    private static readonly ConcurrentDictionary<int, RefreshLockEntry> StockRefreshLocks = new();

    private readonly AppDbContext _dbContext;
    private readonly IYahooFundamentalsService _yahooFundamentalsService;
    private readonly YahooFinanceOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FundamentalsService> _logger;

    public FundamentalsService(
        AppDbContext dbContext,
        IYahooFundamentalsService yahooFundamentalsService,
        IOptions<YahooFinanceOptions> options,
        TimeProvider timeProvider,
        ILogger<FundamentalsService> logger)
    {
        _dbContext = dbContext;
        _yahooFundamentalsService = yahooFundamentalsService;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<FundamentalsResult> GetFundamentalsAsync(int stockId, CancellationToken ct = default)
    {
        _ = await GetStockOrThrowAsync(stockId, ct);
        var existing = await LoadSnapshotAsync(stockId, track: false, ct);
        if (existing is not null && IsFresh(existing))
        {
            return FundamentalsResult.FromSnapshot(existing, FundamentalsState.Fresh);
        }

        return await RefreshFundamentalsAsync(stockId, ct);
    }

    public async Task<FundamentalsResult> RefreshFundamentalsAsync(int stockId, CancellationToken ct = default)
    {
        var stock = await GetStockOrThrowAsync(stockId, ct);
        var lockEntry = RentRefreshLock(stockId);
        await lockEntry.Semaphore.WaitAsync(ct);
        try
        {
            var trackedSnapshot = await LoadSnapshotAsync(stockId, track: true, ct);
            var canonicalStock = await ResolveCanonicalStockAsync(stock, ct);
            var sourceSymbol = StockExchanges.ResolveProviderSymbol(canonicalStock.Ticker, canonicalStock.Exchange);
            var providerResult = await _yahooFundamentalsService.GetFundamentalsAsync(sourceSymbol, ct);

            if (!providerResult.IsSuccess || providerResult.Snapshot is null)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals refresh failed for stock {StockId} via symbol {SourceSymbol}: status={StatusCode}",
                    stockId,
                    sourceSymbol,
                    providerResult.StatusCode);

                if (trackedSnapshot is not null)
                {
                    return FundamentalsResult.FromSnapshot(
                        trackedSnapshot,
                        FundamentalsState.Stale,
                        "Не удалось обновить фундаментальные данные. Показан сохранённый снимок.")
                    with
                    {
                        FailureCategory = providerResult.FailureCategory == YahooFundamentalsFailureCategory.ProviderRateLimited
                            ? FundamentalsRefreshFailureCategory.ProviderRateLimited
                            : FundamentalsRefreshFailureCategory.ProviderFailure
                    };
                }

                return FundamentalsResult.Unavailable("Не удалось загрузить фундаментальные данные.")
                    with
                    {
                        FailureCategory = providerResult.FailureCategory == YahooFundamentalsFailureCategory.ProviderRateLimited
                            ? FundamentalsRefreshFailureCategory.ProviderRateLimited
                            : FundamentalsRefreshFailureCategory.ProviderFailure
                    };
            }

            var persisted = await UpsertSnapshotAsync(stockId, providerResult.Snapshot, trackedSnapshot, ct);
            return FundamentalsResult.FromSnapshot(persisted, FundamentalsState.Fresh);
        }
        finally
        {
            lockEntry.Semaphore.Release();
            ReturnRefreshLock(stockId, lockEntry);
        }
    }

    private static RefreshLockEntry RentRefreshLock(int stockId)
    {
        while (true)
        {
            var entry = StockRefreshLocks.GetOrAdd(stockId, static _ => new RefreshLockEntry());
            entry.AddRef();

            if (StockRefreshLocks.TryGetValue(stockId, out var current) && ReferenceEquals(current, entry))
            {
                return entry;
            }

            ReturnRefreshLock(stockId, entry);
        }
    }

    private static void ReturnRefreshLock(int stockId, RefreshLockEntry entry)
    {
        if (entry.ReleaseRef() == 0)
        {
            StockRefreshLocks.TryRemove(new KeyValuePair<int, RefreshLockEntry>(stockId, entry));
        }
    }

    private async Task<Stock> GetStockOrThrowAsync(int stockId, CancellationToken ct)
    {
        var stock = await _dbContext.Stocks.FirstOrDefaultAsync(x => x.Id == stockId, ct);
        return stock ?? throw new KeyNotFoundException($"Stock {stockId} was not found.");
    }

    private async Task<CompanyFundamentalsSnapshot?> LoadSnapshotAsync(int stockId, bool track, CancellationToken ct)
    {
        var query = _dbContext.FundamentalsSnapshots
            .Include(x => x.Periods)
            .Include(x => x.EarningsEvents)
            .Where(x => x.StockId == stockId);

        if (!track)
        {
            query = query.AsNoTracking();
        }

        return await query.FirstOrDefaultAsync(ct);
    }

    private bool IsFresh(CompanyFundamentalsSnapshot snapshot)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var fundamentalsFresh = now - snapshot.FetchedAtUtc <= _options.FundamentalsCacheDuration;
        if (!fundamentalsFresh)
        {
            return false;
        }

        var earningsFetchedAt = snapshot.EarningsEvents.Count == 0
            ? snapshot.FetchedAtUtc
            : snapshot.EarningsEvents.Max(x => x.FetchedAtUtc);

        return now - earningsFetchedAt <= _options.EarningsCacheDuration;
    }

    private async Task<Stock> ResolveCanonicalStockAsync(Stock stock, CancellationToken ct)
    {
        List<Stock> candidates;
        if (!string.IsNullOrWhiteSpace(stock.Isin))
        {
            var isin = stock.Isin.Trim();
            candidates = await _dbContext.Stocks
                .Where(x => x.Isin == isin)
                .AsNoTracking()
                .ToListAsync(ct);
        }
        else
        {
            var commonName = stock.CommonName.Trim();
            var name = stock.Name.Trim();
            candidates = await _dbContext.Stocks
                .Where(x => x.CommonName == commonName || x.Name == name)
                .AsNoTracking()
                .ToListAsync(ct);
        }

        return candidates
            .DefaultIfEmpty(stock)
            .OrderByDescending(x => string.Equals(x.Exchange, StockExchanges.Nyse, StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.Id)
            .First();
    }

    private async Task<CompanyFundamentalsSnapshot> UpsertSnapshotAsync(
        int stockId,
        CompanyFundamentalsSnapshot providerSnapshot,
        CompanyFundamentalsSnapshot? existing,
        CancellationToken ct)
    {
        providerSnapshot.StockId = stockId;

        if (existing is null)
        {
            _dbContext.FundamentalsSnapshots.Add(providerSnapshot);
            await _dbContext.SaveChangesAsync(ct);
            return providerSnapshot;
        }

        if (!string.IsNullOrWhiteSpace(providerSnapshot.SourceSymbol))
        {
            existing.SourceSymbol = providerSnapshot.SourceSymbol;
        }

        existing.MarketCap = providerSnapshot.MarketCap ?? existing.MarketCap;
        existing.EnterpriseValue = providerSnapshot.EnterpriseValue ?? existing.EnterpriseValue;
        existing.TotalDebt = providerSnapshot.TotalDebt ?? existing.TotalDebt;
        existing.CashAndEquivalents = providerSnapshot.CashAndEquivalents ?? existing.CashAndEquivalents;
        existing.RevenueTtm = providerSnapshot.RevenueTtm ?? existing.RevenueTtm;
        existing.NetIncomeTtm = providerSnapshot.NetIncomeTtm ?? existing.NetIncomeTtm;
        existing.EbitdaTtm = providerSnapshot.EbitdaTtm ?? existing.EbitdaTtm;
        existing.OperatingIncomeTtm = providerSnapshot.OperatingIncomeTtm ?? existing.OperatingIncomeTtm;
        existing.FreeCashFlowTtm = providerSnapshot.FreeCashFlowTtm ?? existing.FreeCashFlowTtm;
        existing.TotalAssets = providerSnapshot.TotalAssets ?? existing.TotalAssets;
        existing.TotalLiabilities = providerSnapshot.TotalLiabilities ?? existing.TotalLiabilities;
        existing.PeRatio = providerSnapshot.PeRatio ?? existing.PeRatio;
        existing.ForwardPeRatio = providerSnapshot.ForwardPeRatio ?? existing.ForwardPeRatio;
        existing.PbRatio = providerSnapshot.PbRatio ?? existing.PbRatio;
        existing.DividendYield = providerSnapshot.DividendYield ?? existing.DividendYield;
        if (!string.IsNullOrWhiteSpace(providerSnapshot.Currency))
        {
            existing.Currency = providerSnapshot.Currency;
        }

        if (!string.IsNullOrWhiteSpace(providerSnapshot.Source))
        {
            existing.Source = providerSnapshot.Source;
        }

        existing.AsOfDate = providerSnapshot.AsOfDate ?? existing.AsOfDate;
        existing.FetchedAtUtc = providerSnapshot.FetchedAtUtc;

        MergePeriods(existing, providerSnapshot.Periods);
        MergeEarningsEvents(existing, providerSnapshot.EarningsEvents);

        await _dbContext.SaveChangesAsync(ct);
        return existing;
    }

    private static void MergePeriods(
        CompanyFundamentalsSnapshot existing,
        IEnumerable<FinancialPeriod> providerPeriods)
    {
        var periodsByKey = existing.Periods
            .Where(x => x.PeriodEndDate.HasValue)
            .GroupBy(x => (x.PeriodType, x.PeriodEndDate!.Value.Date))
            .ToDictionary(x => x.Key, x => x.First());

        foreach (var providerPeriod in providerPeriods)
        {
            if (!providerPeriod.PeriodEndDate.HasValue)
            {
                continue;
            }

            var key = (providerPeriod.PeriodType, providerPeriod.PeriodEndDate.Value.Date);
            if (periodsByKey.TryGetValue(key, out var existingPeriod))
            {
                MergePeriod(existingPeriod, providerPeriod);
                continue;
            }

            existing.Periods.Add(providerPeriod);
            periodsByKey[key] = providerPeriod;
        }
    }

    private static void MergePeriod(FinancialPeriod existing, FinancialPeriod provider)
    {
        existing.PeriodEndDate = provider.PeriodEndDate ?? existing.PeriodEndDate;
        existing.FiscalYear = provider.FiscalYear ?? existing.FiscalYear;
        existing.FiscalQuarter = provider.FiscalQuarter ?? existing.FiscalQuarter;
        if (!string.IsNullOrWhiteSpace(provider.ReportedCurrency))
        {
            existing.ReportedCurrency = provider.ReportedCurrency;
        }

        existing.Revenue = provider.Revenue ?? existing.Revenue;
        existing.OperatingIncome = provider.OperatingIncome ?? existing.OperatingIncome;
        existing.NetIncome = provider.NetIncome ?? existing.NetIncome;
        existing.EpsReported = provider.EpsReported ?? existing.EpsReported;
        existing.EpsEstimate = provider.EpsEstimate ?? existing.EpsEstimate;
        existing.Ebitda = provider.Ebitda ?? existing.Ebitda;
        existing.TotalDebt = provider.TotalDebt ?? existing.TotalDebt;
        existing.TotalAssets = provider.TotalAssets ?? existing.TotalAssets;
        existing.TotalLiabilities = provider.TotalLiabilities ?? existing.TotalLiabilities;
        existing.FreeCashFlow = provider.FreeCashFlow ?? existing.FreeCashFlow;
        if (!string.IsNullOrWhiteSpace(provider.Source))
        {
            existing.Source = provider.Source;
        }

        existing.AsOfDate = provider.AsOfDate ?? existing.AsOfDate;
        if (provider.FetchedAtUtc != default)
        {
            existing.FetchedAtUtc = provider.FetchedAtUtc;
        }
    }

    private static void MergeEarningsEvents(
        CompanyFundamentalsSnapshot existing,
        IEnumerable<EarningsEvent> providerEvents)
    {
        var existingEvents = existing.EarningsEvents.ToList();
        var matchedEvents = new HashSet<EarningsEvent>();

        foreach (var providerEvent in providerEvents)
        {
            var target = FindMatchingEarningsEvent(existingEvents, matchedEvents, providerEvent);
            if (target is null)
            {
                existing.EarningsEvents.Add(providerEvent);
                existingEvents.Add(providerEvent);
                continue;
            }

            matchedEvents.Add(target);
            MergeEarningsEvent(target, providerEvent);
        }
    }

    private static EarningsEvent? FindMatchingEarningsEvent(
        IReadOnlyList<EarningsEvent> existingEvents,
        HashSet<EarningsEvent> matchedEvents,
        EarningsEvent providerEvent)
    {
        var candidates = existingEvents
            .OrderBy(x => matchedEvents.Contains(x) ? 1 : 0)
            .ToList();

        var providerPeriodEnd = providerEvent.FiscalPeriodEnd?.Date;
        var providerReportDate = providerEvent.ReportDate?.Date;
        var providerFiscalPeriod = NormalizeFiscalPeriod(providerEvent.FiscalPeriod);

        if (providerPeriodEnd.HasValue)
        {
            var byExactPeriod = candidates.FirstOrDefault(x =>
                x.FiscalPeriodEnd?.Date == providerPeriodEnd &&
                string.Equals(NormalizeFiscalPeriod(x.FiscalPeriod), providerFiscalPeriod, StringComparison.OrdinalIgnoreCase));
            if (byExactPeriod is not null)
            {
                return byExactPeriod;
            }
        }

        if (providerReportDate.HasValue)
        {
            var byReportDate = candidates.FirstOrDefault(x =>
                x.ReportDate?.Date == providerReportDate &&
                AreFiscalPeriodsCompatible(providerFiscalPeriod, NormalizeFiscalPeriod(x.FiscalPeriod)));
            if (byReportDate is not null)
            {
                return byReportDate;
            }
        }

        if (providerPeriodEnd.HasValue)
        {
            var byPeriodEnd = candidates.FirstOrDefault(x =>
                x.FiscalPeriodEnd?.Date == providerPeriodEnd &&
                AreFiscalPeriodsCompatible(providerFiscalPeriod, NormalizeFiscalPeriod(x.FiscalPeriod)));
            if (byPeriodEnd is not null)
            {
                return byPeriodEnd;
            }
        }

        if (!providerReportDate.HasValue && !string.IsNullOrEmpty(providerFiscalPeriod))
        {
            var byFiscalPeriod = candidates.FirstOrDefault(x =>
                !x.ReportDate.HasValue &&
                string.Equals(NormalizeFiscalPeriod(x.FiscalPeriod), providerFiscalPeriod, StringComparison.OrdinalIgnoreCase) &&
                (!x.FiscalPeriodEnd.HasValue ||
                 !providerPeriodEnd.HasValue ||
                 x.FiscalPeriodEnd.Value.Date == providerPeriodEnd.Value));
            if (byFiscalPeriod is not null)
            {
                return byFiscalPeriod;
            }
        }

        return null;
    }

    private static string? NormalizeFiscalPeriod(string? fiscalPeriod) =>
        string.IsNullOrWhiteSpace(fiscalPeriod) ? null : fiscalPeriod.Trim();

    private static bool AreFiscalPeriodsCompatible(string? left, string? right) =>
        string.IsNullOrEmpty(left) ||
        string.IsNullOrEmpty(right) ||
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static void MergeEarningsEvent(EarningsEvent existing, EarningsEvent provider)
    {
        existing.ReportDate = provider.ReportDate ?? existing.ReportDate;
        existing.FiscalPeriodEnd = provider.FiscalPeriodEnd ?? existing.FiscalPeriodEnd;
        existing.ReportDateEnd = provider.ReportDateEnd ?? existing.ReportDateEnd;
        existing.DateStatus = GetStrongerEarningsDateStatus(existing.DateStatus, provider.DateStatus);
        existing.EpsEstimate = provider.EpsEstimate ?? existing.EpsEstimate;
        existing.EpsReported = provider.EpsReported ?? existing.EpsReported;
        existing.RevenueEstimate = provider.RevenueEstimate ?? existing.RevenueEstimate;
        existing.RevenueReported = provider.RevenueReported ?? existing.RevenueReported;
        if (!string.IsNullOrWhiteSpace(provider.FiscalPeriod))
        {
            existing.FiscalPeriod = provider.FiscalPeriod;
        }

        if (!string.IsNullOrWhiteSpace(provider.Source))
        {
            existing.Source = provider.Source;
        }

        if (provider.FetchedAtUtc != default)
        {
            existing.FetchedAtUtc = provider.FetchedAtUtc;
        }
    }

    private static EarningsDateStatus GetStrongerEarningsDateStatus(EarningsDateStatus left, EarningsDateStatus right) =>
        GetEarningsDateStatusRank(left) >= GetEarningsDateStatusRank(right) ? left : right;

    private static int GetEarningsDateStatusRank(EarningsDateStatus status) => status switch
    {
        EarningsDateStatus.Confirmed => 2,
        EarningsDateStatus.Estimated => 1,
        _ => 0
    };

    private sealed class RefreshLockEntry
    {
        private int _refCount;

        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public void AddRef() => Interlocked.Increment(ref _refCount);

        public int ReleaseRef() => Interlocked.Decrement(ref _refCount);
    }
}
