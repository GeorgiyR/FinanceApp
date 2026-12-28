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
    private const string IncompleteFundamentalsWarning =
        "Получены неполные фундаментальные данные. Показаны доступные и сохранённые значения; снимок не считается актуальным.";

    // DateTime.MinValue cannot be stored in MySQL DATETIME columns (minimum is 1000-01-01).
    // A Unix epoch timestamp is valid in every supported provider and is always stale.
    private static readonly DateTime IncompleteMetadataTimestamp = DateTime.UnixEpoch;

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

            var responseIsComplete = providerResult.IsComplete;
            var persisted = await UpsertSnapshotAsync(
                stockId,
                providerResult.Snapshot,
                trackedSnapshot,
                advanceFetchedAt: responseIsComplete,
                ct);
            if (!responseIsComplete)
            {
                _logger.LogWarning(
                    "Yahoo fundamentals refresh for stock {StockId} via symbol {SourceSymbol} returned incomplete data; snapshot remains stale.",
                    stockId,
                    sourceSymbol);
                return FundamentalsResult.FromSnapshot(
                    persisted,
                    FundamentalsState.Stale,
                    IncompleteFundamentalsWarning);
            }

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
        if (!FundamentalsCompleteness.IsComplete(snapshot))
        {
            return false;
        }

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
        bool advanceFetchedAt,
        CancellationToken ct)
    {
        providerSnapshot.StockId = stockId;
        foreach (var period in providerSnapshot.Periods)
        {
            if (!period.FreeCashFlow.HasValue)
            {
                period.FreeCashFlow = ResolveProviderFreeCashFlow(period);
            }
        }

        if (existing is null)
        {
            if (!advanceFetchedAt)
            {
                // An incomplete response must not make a newly stored snapshot look
                // like a successful full refresh.
                providerSnapshot.FetchedAtUtc = IncompleteMetadataTimestamp;
                foreach (var period in providerSnapshot.Periods)
                {
                    period.FetchedAtUtc = IncompleteMetadataTimestamp;
                }

                foreach (var earningsEvent in providerSnapshot.EarningsEvents)
                {
                    earningsEvent.FetchedAtUtc = IncompleteMetadataTimestamp;
                }
            }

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

        // When the provider response carries authoritative Cash Flow periods, its FCF TTM
        // result (including null when TTM cannot be calculated) replaces the stored value.
        // A response without any Cash Flow data is treated as partial and preserves the
        // previously stored FCF TTM.
        var providerHasCashFlowData = providerSnapshot.Periods.Any(HasCashFlowIndicator);
        existing.FreeCashFlowTtm = providerHasCashFlowData
            ? providerSnapshot.FreeCashFlowTtm
            : providerSnapshot.FreeCashFlowTtm ?? existing.FreeCashFlowTtm;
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
        if (advanceFetchedAt)
        {
            existing.FetchedAtUtc = providerSnapshot.FetchedAtUtc;
        }

        MergePeriods(existing, providerSnapshot.Periods, advanceFetchedAt);
        MergeEarningsEvents(existing, providerSnapshot.EarningsEvents, advanceFetchedAt);

        await _dbContext.SaveChangesAsync(ct);
        return existing;
    }

    private void MergePeriods(
        CompanyFundamentalsSnapshot existing,
        IEnumerable<FinancialPeriod> providerPeriods,
        bool advanceFetchedAt)
    {
        var periodsByKey = existing.Periods
            .Where(x => x.PeriodEndDate.HasValue)
            .GroupBy(x => (PeriodType: x.PeriodType, PeriodEndDate: x.PeriodEndDate!.Value.Date))
            .ToDictionary(x => x.Key, x => x.ToList());

        foreach (var providerPeriod in providerPeriods)
        {
            if (!providerPeriod.PeriodEndDate.HasValue)
            {
                continue;
            }

            if (!providerPeriod.FreeCashFlow.HasValue)
            {
                providerPeriod.FreeCashFlow = ResolveProviderFreeCashFlow(providerPeriod);
            }

            var key = (PeriodType: providerPeriod.PeriodType, PeriodEndDate: providerPeriod.PeriodEndDate.Value.Date);
            if (periodsByKey.TryGetValue(key, out var existingPeriods) && existingPeriods.Count > 0)
            {
                if (existingPeriods.Count > 1)
                {
                    _logger.LogWarning(
                        "Found {DuplicateCount} duplicate financial periods for snapshot {StockId} key {PeriodType}:{PeriodEndDate:yyyy-MM-dd}; merging provider values into all rows without deleting data.",
                        existingPeriods.Count,
                        existing.Id,
                        key.PeriodType,
                        key.PeriodEndDate);
                }

                foreach (var existingPeriod in existingPeriods)
                {
                    MergePeriod(existing, existingPeriod, providerPeriod, key.PeriodType, key.PeriodEndDate, advanceFetchedAt);
                }

                continue;
            }

            if (!advanceFetchedAt)
            {
                // Partial responses may add useful rows, but their metadata must not
                // imply that an overall successful refresh happened.
                providerPeriod.FetchedAtUtc = IncompleteMetadataTimestamp;
            }

            existing.Periods.Add(providerPeriod);
            periodsByKey[key] = [providerPeriod];
        }
    }

    private void MergePeriod(
        CompanyFundamentalsSnapshot snapshot,
        FinancialPeriod existing,
        FinancialPeriod provider,
        PeriodType periodType,
        DateTime periodEndDate,
        bool advanceFetchedAt)
    {
        if (!string.IsNullOrWhiteSpace(existing.ReportedCurrency) &&
            !string.IsNullOrWhiteSpace(provider.ReportedCurrency) &&
            !existing.ReportedCurrency.Equals(provider.ReportedCurrency, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "Skipping currency-conflicting financial period merge for snapshot {SnapshotId} {SourceSymbol} key {PeriodType}:{PeriodEndDate:yyyy-MM-dd}; existingCurrency={ExistingCurrency} providerCurrency={ProviderCurrency}; existing values preserved.",
                snapshot.Id,
                snapshot.SourceSymbol,
                periodType,
                periodEndDate,
                existing.ReportedCurrency,
                provider.ReportedCurrency);
            return;
        }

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

        if (provider.TotalDebt.HasValue && existing.TotalDebt.HasValue && existing.TotalDebt != provider.TotalDebt)
        {
            LogBalanceValueConflict(snapshot, periodType, periodEndDate, "TotalDebt");
        }

        if (provider.TotalAssets.HasValue && existing.TotalAssets.HasValue && existing.TotalAssets != provider.TotalAssets)
        {
            LogBalanceValueConflict(snapshot, periodType, periodEndDate, "TotalAssets");
        }

        if (provider.TotalLiabilities.HasValue && existing.TotalLiabilities.HasValue && existing.TotalLiabilities != provider.TotalLiabilities)
        {
            LogBalanceValueConflict(snapshot, periodType, periodEndDate, "TotalLiabilities");
        }

        existing.TotalDebt = provider.TotalDebt ?? existing.TotalDebt;
        existing.TotalAssets = provider.TotalAssets ?? existing.TotalAssets;
        existing.TotalLiabilities = provider.TotalLiabilities ?? existing.TotalLiabilities;

        existing.OperatingCashFlow = provider.OperatingCashFlow ?? existing.OperatingCashFlow;
        existing.CapitalExpenditures = provider.CapitalExpenditures ?? existing.CapitalExpenditures;
        if (HasCashFlowIndicator(provider))
        {
            // Any authoritative Cash Flow data for the period replaces the period FCF:
            // direct FCF or OCF + CapEx when both are present, otherwise null. A stale
            // stored FCF must not survive as if confirmed by an incomplete new response.
            existing.FreeCashFlow = ResolveProviderFreeCashFlow(provider);
        }

        if (!string.IsNullOrWhiteSpace(provider.Source))
        {
            existing.Source = provider.Source;
        }

        existing.AsOfDate = provider.AsOfDate ?? existing.AsOfDate;
        if (advanceFetchedAt && provider.FetchedAtUtc != default)
        {
            existing.FetchedAtUtc = provider.FetchedAtUtc;
        }
    }

    private static bool HasCashFlowIndicator(FinancialPeriod period) =>
        period.OperatingCashFlow.HasValue ||
        period.CapitalExpenditures.HasValue ||
        period.FreeCashFlow.HasValue;

    private static decimal? ResolveProviderFreeCashFlow(FinancialPeriod period)
    {
        if (period.FreeCashFlow.HasValue)
        {
            return period.FreeCashFlow;
        }

        if (period.OperatingCashFlow.HasValue && period.CapitalExpenditures.HasValue)
        {
            return period.OperatingCashFlow.Value + period.CapitalExpenditures.Value;
        }

        return null;
    }

    private void LogBalanceValueConflict(
        CompanyFundamentalsSnapshot snapshot,
        PeriodType periodType,
        DateTime periodEndDate,
        string fieldName)
    {
        _logger.LogWarning(
            "Balance sheet value conflict for snapshot {SnapshotId} {SourceSymbol} key {PeriodType}:{PeriodEndDate:yyyy-MM-dd} field {Field}; the provider value replaces the stored value.",
            snapshot.Id,
            snapshot.SourceSymbol,
            periodType,
            periodEndDate,
            fieldName);
    }

    private void MergeEarningsEvents(
        CompanyFundamentalsSnapshot existing,
        IEnumerable<EarningsEvent> providerEvents,
        bool advanceFetchedAt)
    {
        var existingEvents = existing.EarningsEvents.ToList();

        foreach (var providerEvent in providerEvents)
        {
            var target = FindMatchingEarningsEvent(existingEvents, providerEvent, out var ambiguous);
            if (ambiguous)
            {
                _logger.LogWarning(
                    "Skipping ambiguous earnings event for snapshot {StockId} periodEnd={FiscalPeriodEnd} fiscalPeriod={FiscalPeriod} reportDate={ReportDate}; existing data preserved.",
                    existing.Id,
                    providerEvent.FiscalPeriodEnd?.ToString("yyyy-MM-dd") ?? "none",
                    providerEvent.FiscalPeriod ?? "none",
                    providerEvent.ReportDate?.ToString("yyyy-MM-dd") ?? "none");
                continue;
            }

            if (target is null)
            {
                if (!advanceFetchedAt)
                {
                    providerEvent.FetchedAtUtc = IncompleteMetadataTimestamp;
                }

                existing.EarningsEvents.Add(providerEvent);
                existingEvents.Add(providerEvent);
                continue;
            }

            MergeEarningsEvent(target, providerEvent, advanceFetchedAt);
        }
    }

    private static EarningsEvent? FindMatchingEarningsEvent(
        IReadOnlyList<EarningsEvent> existingEvents,
        EarningsEvent providerEvent,
        out bool ambiguous)
    {
        ambiguous = false;
        var providerPeriodEnd = providerEvent.FiscalPeriodEnd?.Date;
        var providerFiscalPeriod = NormalizeFiscalPeriod(providerEvent.FiscalPeriod);
        var providerReportDate = providerEvent.ReportDate?.Date;
        var providerHasFiscalIdentity = providerPeriodEnd.HasValue || !string.IsNullOrEmpty(providerFiscalPeriod);

        if (providerHasFiscalIdentity)
        {
            var fiscalCandidates = existingEvents
                .Where(x => HasCompatibleFiscalIdentity(x, providerPeriodEnd, providerFiscalPeriod) &&
                            SharesFiscalIdentity(x, providerPeriodEnd, providerFiscalPeriod))
                .ToList();
            if (fiscalCandidates.Count == 1)
            {
                return fiscalCandidates[0];
            }

            if (fiscalCandidates.Count > 1)
            {
                ambiguous = true;
                return null;
            }

            if (providerReportDate.HasValue)
            {
                var dateOnlyCandidates = existingEvents
                    .Where(x => x.ReportDate?.Date == providerReportDate && !HasFiscalIdentity(x))
                    .ToList();
                if (dateOnlyCandidates.Count == 1)
                {
                    return dateOnlyCandidates[0];
                }

                if (dateOnlyCandidates.Count > 1)
                {
                    ambiguous = true;
                    return null;
                }
            }

            return null;
        }

        if (!providerReportDate.HasValue)
        {
            return null;
        }

        var providerDateMatches = existingEvents
            .Where(x => x.ReportDate?.Date == providerReportDate)
            .ToList();
        if (providerDateMatches.Count == 0)
        {
            return null;
        }

        if (providerDateMatches.Count == 1 && !HasFiscalIdentity(providerDateMatches[0]))
        {
            return providerDateMatches[0];
        }

        // A report date alone is not enough to merge into a fiscally identified event
        // or to pick one of several events sharing the same date.
        ambiguous = true;
        return null;
    }

    private static string? NormalizeFiscalPeriod(string? fiscalPeriod) =>
        string.IsNullOrWhiteSpace(fiscalPeriod) ? null : fiscalPeriod.Trim();

    private static bool HasFiscalIdentity(EarningsEvent earningsEvent) =>
        earningsEvent.FiscalPeriodEnd.HasValue ||
        !string.IsNullOrEmpty(NormalizeFiscalPeriod(earningsEvent.FiscalPeriod));

    private static bool HasCompatibleFiscalIdentity(
        EarningsEvent existing,
        DateTime? providerPeriodEnd,
        string? providerFiscalPeriod)
    {
        var existingPeriodEnd = existing.FiscalPeriodEnd?.Date;
        if (existingPeriodEnd.HasValue &&
            providerPeriodEnd.HasValue &&
            existingPeriodEnd.Value != providerPeriodEnd.Value)
        {
            return false;
        }

        var existingFiscalPeriod = NormalizeFiscalPeriod(existing.FiscalPeriod);
        return string.IsNullOrEmpty(existingFiscalPeriod) ||
               string.IsNullOrEmpty(providerFiscalPeriod) ||
               string.Equals(existingFiscalPeriod, providerFiscalPeriod, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SharesFiscalIdentity(
        EarningsEvent existing,
        DateTime? providerPeriodEnd,
        string? providerFiscalPeriod)
    {
        var existingPeriodEnd = existing.FiscalPeriodEnd?.Date;
        var samePeriodEnd = existingPeriodEnd.HasValue &&
                            providerPeriodEnd.HasValue &&
                            existingPeriodEnd.Value == providerPeriodEnd.Value;
        var existingFiscalPeriod = NormalizeFiscalPeriod(existing.FiscalPeriod);
        var sameFiscalPeriod = !string.IsNullOrEmpty(existingFiscalPeriod) &&
                               !string.IsNullOrEmpty(providerFiscalPeriod) &&
                               string.Equals(existingFiscalPeriod, providerFiscalPeriod, StringComparison.OrdinalIgnoreCase);

        return samePeriodEnd || sameFiscalPeriod;
    }

    private static void MergeEarningsEvent(EarningsEvent existing, EarningsEvent provider, bool advanceFetchedAt)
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

        if (advanceFetchedAt && provider.FetchedAtUtc != default)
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
