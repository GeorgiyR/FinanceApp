using System.Collections.Concurrent;
using FinanceApp.Core.Models;
using FinanceApp.Core.Services;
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
                ct,
                providerResult.UpdateMetadata);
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
        CancellationToken ct,
        FundamentalsSnapshotUpdateMetadata? updateMetadata = null)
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

        var existingQuoteCurrency = CurrencyCodeNormalizer.Normalize(existing.QuoteCurrency);
        var existingFinancialCurrency = CurrencyCodeNormalizer.Normalize(existing.FinancialCurrency);
        var existingLegacyCurrency = CurrencyCodeNormalizer.Normalize(existing.Currency);
        var existingHasAnySplitCurrency = existingQuoteCurrency is not null || existingFinancialCurrency is not null;
        if (!existingHasAnySplitCurrency && existingLegacyCurrency is not null)
        {
            // Legacy snapshots stored one currency that applied to both quote and financial
            // data. Materialize the split columns so a later partial update that touches
            // only one currency does not erase the other known attribution.
            existingQuoteCurrency = existingLegacyCurrency;
            existingFinancialCurrency = existingLegacyCurrency;
            existing.QuoteCurrency = existingQuoteCurrency;
            existing.FinancialCurrency = existingFinancialCurrency;
        }
        else
        {
            if (existing.QuoteCurrency is not null)
            {
                existing.QuoteCurrency = existingQuoteCurrency;
            }

            if (existing.FinancialCurrency is not null)
            {
                existing.FinancialCurrency = existingFinancialCurrency;
            }
        }

        var oldEffectiveQuoteCurrency = existingQuoteCurrency;
        var oldEffectiveFinancialCurrency = existingFinancialCurrency;

        var providerQuoteExplicit = CurrencyCodeNormalizer.Normalize(providerSnapshot.QuoteCurrency);
        var providerFinancialExplicit = CurrencyCodeNormalizer.Normalize(providerSnapshot.FinancialCurrency);
        var providerLegacyCurrency = CurrencyCodeNormalizer.Normalize(providerSnapshot.Currency);
        var providerHasAnySplitCurrency = providerQuoteExplicit is not null || providerFinancialExplicit is not null;
        var providerQuoteCurrency = providerQuoteExplicit ??
            (providerHasAnySplitCurrency ? null : providerLegacyCurrency);
        var providerFinancialCurrency = providerFinancialExplicit ??
            (providerHasAnySplitCurrency ? null : providerLegacyCurrency);

        var resolvedQuoteCurrency = providerQuoteCurrency ?? oldEffectiveQuoteCurrency;
        var resolvedFinancialCurrency = providerFinancialCurrency ?? oldEffectiveFinancialCurrency;

        if (providerQuoteCurrency is not null)
        {
            existing.QuoteCurrency = providerQuoteCurrency;
        }

        if (providerFinancialCurrency is not null)
        {
            existing.FinancialCurrency = providerFinancialCurrency;
        }

        // The deprecated single Currency column stays as a display fallback: prefer the
        // resolved quote currency when the provider supplies split fields, keep a legacy
        // provider currency, and never erase a known value when the response omits currency.
        if (providerQuoteExplicit is not null || providerFinancialExplicit is not null)
        {
            var legacyCurrency = resolvedQuoteCurrency ?? resolvedFinancialCurrency;
            if (legacyCurrency is not null)
            {
                existing.Currency = legacyCurrency;
            }
        }
        else if (providerLegacyCurrency is not null)
        {
            existing.Currency = providerLegacyCurrency;
        }
        else if (existingLegacyCurrency is not null)
        {
            existing.Currency = existingLegacyCurrency;
        }

        var existingHasFinancialValues = HasAnyFinancialMetric(existing);
        var existingHasQuoteValues = existing.MarketCap.HasValue || existing.EnterpriseValue.HasValue;
        var financialContextChanged = providerFinancialCurrency is not null &&
            (oldEffectiveFinancialCurrency is null
                ? existingHasFinancialValues
                : !string.Equals(providerFinancialCurrency, oldEffectiveFinancialCurrency, StringComparison.Ordinal));
        var quoteContextChanged = providerQuoteCurrency is not null &&
            (oldEffectiveQuoteCurrency is null
                ? existingHasQuoteValues
                : !string.Equals(providerQuoteCurrency, oldEffectiveQuoteCurrency, StringComparison.Ordinal));

        decimal? ResolveMergedValue(
            FundamentalsSnapshotField field,
            decimal? providerValue,
            decimal? existingValue,
            bool requiresFinancialCurrencyTrust)
        {
            var state = ResolveFieldUpdateState(
                updateMetadata,
                field,
                providerValue,
                requiresFinancialCurrencyTrust && providerFinancialCurrency is null);
            if (state == FundamentalsFieldUpdateState.RejectedCurrencyConflict)
            {
                return null;
            }

            if (state == FundamentalsFieldUpdateState.Present &&
                providerValue.HasValue &&
                (!requiresFinancialCurrencyTrust || providerFinancialCurrency is not null))
            {
                return providerValue.Value;
            }

            var contextChanged = field switch
            {
                FundamentalsSnapshotField.MarketCap or FundamentalsSnapshotField.EnterpriseValue => quoteContextChanged,
                FundamentalsSnapshotField.PeRatio or FundamentalsSnapshotField.ForwardPeRatio or
                    FundamentalsSnapshotField.PbRatio or FundamentalsSnapshotField.DividendYield => false,
                _ => financialContextChanged
            };

            return contextChanged ? null : existingValue;
        }

        existing.MarketCap = ResolveMergedValue(
            FundamentalsSnapshotField.MarketCap,
            providerSnapshot.MarketCap,
            existing.MarketCap,
            requiresFinancialCurrencyTrust: false);
        existing.EnterpriseValue = ResolveMergedValue(
            FundamentalsSnapshotField.EnterpriseValue,
            providerSnapshot.EnterpriseValue,
            existing.EnterpriseValue,
            requiresFinancialCurrencyTrust: false);
        existing.TotalDebt = ResolveMergedValue(
            FundamentalsSnapshotField.TotalDebt,
            providerSnapshot.TotalDebt,
            existing.TotalDebt,
            requiresFinancialCurrencyTrust: true);
        existing.CashAndEquivalents = ResolveMergedValue(
            FundamentalsSnapshotField.CashAndEquivalents,
            providerSnapshot.CashAndEquivalents,
            existing.CashAndEquivalents,
            requiresFinancialCurrencyTrust: true);
        existing.RevenueTtm = ResolveMergedValue(
            FundamentalsSnapshotField.RevenueTtm,
            providerSnapshot.RevenueTtm,
            existing.RevenueTtm,
            requiresFinancialCurrencyTrust: true);
        existing.NetIncomeTtm = ResolveMergedValue(
            FundamentalsSnapshotField.NetIncomeTtm,
            providerSnapshot.NetIncomeTtm,
            existing.NetIncomeTtm,
            requiresFinancialCurrencyTrust: true);
        existing.EbitdaTtm = ResolveMergedValue(
            FundamentalsSnapshotField.EbitdaTtm,
            providerSnapshot.EbitdaTtm,
            existing.EbitdaTtm,
            requiresFinancialCurrencyTrust: true);
        existing.OperatingIncomeTtm = ResolveMergedValue(
            FundamentalsSnapshotField.OperatingIncomeTtm,
            providerSnapshot.OperatingIncomeTtm,
            existing.OperatingIncomeTtm,
            requiresFinancialCurrencyTrust: true);

        // When the provider response carries authoritative Cash Flow periods, its FCF TTM
        // result (including null when TTM cannot be calculated) replaces the stored value.
        // A response without any Cash Flow data is treated as partial and preserves the
        // previously stored FCF TTM unless currency changed or the field was rejected.
        var freeCashFlowState = ResolveFieldUpdateState(
            updateMetadata,
            FundamentalsSnapshotField.FreeCashFlowTtm,
            providerSnapshot.FreeCashFlowTtm,
            providerFinancialCurrency is null);
        var providerHasCashFlowData = providerSnapshot.Periods.Any(HasCashFlowIndicator);
        if (freeCashFlowState == FundamentalsFieldUpdateState.RejectedCurrencyConflict)
        {
            existing.FreeCashFlowTtm = null;
        }
        else if (providerHasCashFlowData && providerFinancialCurrency is not null)
        {
            existing.FreeCashFlowTtm = providerSnapshot.FreeCashFlowTtm;
        }
        else if (freeCashFlowState == FundamentalsFieldUpdateState.Present &&
                 providerSnapshot.FreeCashFlowTtm.HasValue &&
                 providerFinancialCurrency is not null)
        {
            existing.FreeCashFlowTtm = providerSnapshot.FreeCashFlowTtm.Value;
        }
        else if (financialContextChanged)
        {
            existing.FreeCashFlowTtm = null;
        }

        existing.TotalAssets = ResolveMergedValue(
            FundamentalsSnapshotField.TotalAssets,
            providerSnapshot.TotalAssets,
            existing.TotalAssets,
            requiresFinancialCurrencyTrust: true);
        existing.TotalLiabilities = ResolveMergedValue(
            FundamentalsSnapshotField.TotalLiabilities,
            providerSnapshot.TotalLiabilities,
            existing.TotalLiabilities,
            requiresFinancialCurrencyTrust: true);
        existing.PeRatio = ResolveMergedValue(
            FundamentalsSnapshotField.PeRatio,
            providerSnapshot.PeRatio,
            existing.PeRatio,
            requiresFinancialCurrencyTrust: false);
        existing.ForwardPeRatio = ResolveMergedValue(
            FundamentalsSnapshotField.ForwardPeRatio,
            providerSnapshot.ForwardPeRatio,
            existing.ForwardPeRatio,
            requiresFinancialCurrencyTrust: false);
        existing.PbRatio = ResolveMergedValue(
            FundamentalsSnapshotField.PbRatio,
            providerSnapshot.PbRatio,
            existing.PbRatio,
            requiresFinancialCurrencyTrust: false);
        existing.DividendYield = ResolveMergedValue(
            FundamentalsSnapshotField.DividendYield,
            providerSnapshot.DividendYield,
            existing.DividendYield,
            requiresFinancialCurrencyTrust: false);

        if (!string.IsNullOrWhiteSpace(providerSnapshot.Source))
        {
            existing.Source = providerSnapshot.Source;
        }

        existing.AsOfDate = providerSnapshot.AsOfDate ?? existing.AsOfDate;
        if (advanceFetchedAt)
        {
            existing.FetchedAtUtc = providerSnapshot.FetchedAtUtc;
        }

        MergePeriods(existing, providerSnapshot.Periods, oldEffectiveFinancialCurrency, advanceFetchedAt);
        MergeEarningsEvents(existing, providerSnapshot.EarningsEvents, advanceFetchedAt);

        await _dbContext.SaveChangesAsync(ct);
        return existing;
    }

    private void MergePeriods(
        CompanyFundamentalsSnapshot existing,
        IEnumerable<FinancialPeriod> providerPeriods,
        string? trustedFinancialCurrency,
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

            providerPeriod.ReportedCurrency = CurrencyCodeNormalizer.Normalize(providerPeriod.ReportedCurrency);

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
                    MergePeriod(
                        existing,
                        existingPeriod,
                        providerPeriod,
                        key.PeriodType,
                        key.PeriodEndDate,
                        trustedFinancialCurrency,
                        advanceFetchedAt);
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
        string? trustedFinancialCurrency,
        bool advanceFetchedAt)
    {
        var existingCurrency = CurrencyCodeNormalizer.Normalize(existing.ReportedCurrency);
        var providerCurrency = CurrencyCodeNormalizer.Normalize(provider.ReportedCurrency);
        var snapshotFinancialCurrency = CurrencyCodeNormalizer.Normalize(trustedFinancialCurrency);
        existing.ReportedCurrency = existingCurrency;

        // A merge is allowed when both sides carry the same known normalized currency.
        // When the stored period predates currency attribution (null/blank), the known
        // provider currency may fill that gap only when it does not contradict the
        // snapshot's financial currency. Unknown provider currencies never prove
        // compatibility, GBp/GBX/GBP remain distinct, and a known value is never
        // relabeled or replaced by an unknown or conflicting currency.
        var currenciesMatch =
            existingCurrency is not null &&
            providerCurrency is not null &&
            string.Equals(existingCurrency, providerCurrency, StringComparison.Ordinal);
        var canAdoptProviderCurrency =
            existingCurrency is null &&
            providerCurrency is not null &&
            (snapshotFinancialCurrency is null ||
             string.Equals(snapshotFinancialCurrency, providerCurrency, StringComparison.Ordinal));
        if (!currenciesMatch && !canAdoptProviderCurrency)
        {
            _logger.LogWarning(
                "Skipping currency-conflicting financial period merge for snapshot {SnapshotId} {SourceSymbol} key {PeriodType}:{PeriodEndDate:yyyy-MM-dd}; existingCurrency={ExistingCurrency} providerCurrency={ProviderCurrency} financialCurrency={FinancialCurrency}; existing values preserved.",
                snapshot.Id,
                snapshot.SourceSymbol,
                periodType,
                periodEndDate,
                existingCurrency ?? "none",
                providerCurrency ?? "none",
                snapshotFinancialCurrency ?? "none");
            return;
        }

        existing.PeriodEndDate = provider.PeriodEndDate ?? existing.PeriodEndDate;
        existing.FiscalYear = provider.FiscalYear ?? existing.FiscalYear;
        existing.FiscalQuarter = provider.FiscalQuarter ?? existing.FiscalQuarter;
        existing.ReportedCurrency = providerCurrency;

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

    private static FundamentalsFieldUpdateState ResolveFieldUpdateState(
        FundamentalsSnapshotUpdateMetadata? updateMetadata,
        FundamentalsSnapshotField field,
        decimal? providerValue,
        bool suppressUnverifiedFinancialValue)
    {
        if (updateMetadata is not null)
        {
            return updateMetadata.GetState(field);
        }

        if (!providerValue.HasValue)
        {
            return FundamentalsFieldUpdateState.Absent;
        }

        if (suppressUnverifiedFinancialValue)
        {
            // Metadata-less providers (legacy stubs) do not prove which currency a
            // financial value belongs to; never place it under the stored currency.
            return FundamentalsFieldUpdateState.UnavailableInsufficientPeriods;
        }

        return FundamentalsFieldUpdateState.Present;
    }

    private static bool HasAnyFinancialMetric(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.TotalDebt.HasValue ||
        snapshot.CashAndEquivalents.HasValue ||
        snapshot.RevenueTtm.HasValue ||
        snapshot.NetIncomeTtm.HasValue ||
        snapshot.EbitdaTtm.HasValue ||
        snapshot.OperatingIncomeTtm.HasValue ||
        snapshot.FreeCashFlowTtm.HasValue ||
        snapshot.TotalAssets.HasValue ||
        snapshot.TotalLiabilities.HasValue;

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
