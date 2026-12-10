using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FinanceApp.API.Services;

public sealed class WatcherEvaluationOptions
{
    public bool Enabled { get; init; } = true;
    public int IntervalSeconds { get; init; } = 30;
    public int InitialDelaySeconds { get; init; } = 20;
    public int MaxWatchersPerRun { get; init; } = 200;
    public int MaxQuoteAgeMinutes { get; init; } = 15;
    public bool RequireTradingSession { get; init; } = true;
}

public sealed record WatcherEvaluationCycleResult
{
    public bool Disabled { get; init; }
    public bool OverlapSkipped { get; init; }
    public int Selected { get; init; }
    public int Triggered { get; init; }
    public int Paused { get; init; }
    public int SkippedStaleQuote { get; init; }
    public int SkippedDelayedQuote { get; init; }
    public int SkippedOutsideSession { get; init; }
    public int SkippedNoQuote { get; init; }
    public int Failed { get; init; }
}

public interface IWatcherEvaluationService
{
    Task<WatcherEvaluationCycleResult> RunCycleAsync(CancellationToken cancellationToken = default);
}

public sealed class WatcherEvaluationService : IWatcherEvaluationService
{
    private readonly AppDbContext _context;
    private readonly IEnumerable<IWatcherEvaluator> _evaluators;
    private readonly INotificationService _notificationService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WatcherEvaluationService> _logger;
    private readonly WatcherEvaluationOptions _options;
    private readonly SemaphoreSlim _runGate = new(1, 1);

    public WatcherEvaluationService(
        AppDbContext context,
        IEnumerable<IWatcherEvaluator> evaluators,
        INotificationService notificationService,
        TimeProvider timeProvider,
        IOptions<WatcherEvaluationOptions> options,
        ILogger<WatcherEvaluationService> logger)
    {
        _context = context;
        _evaluators = evaluators;
        _notificationService = notificationService;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<WatcherEvaluationCycleResult> RunCycleAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
        {
            return new WatcherEvaluationCycleResult { Disabled = true };
        }

        if (!await _runGate.WaitAsync(0, cancellationToken))
        {
            return new WatcherEvaluationCycleResult { OverlapSkipped = true };
        }

        try
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;

            var watchers = await _context.PriceWatchers
                .Include(w => w.Stock)
                .Include(w => w.Portfolio)
                .Where(w => w.Status == WatcherStatus.Active && w.IsEnabled)
                .OrderBy(w => w.Id)
                .Take(Math.Max(1, _options.MaxWatchersPerRun))
                .ToListAsync(cancellationToken);

            if (watchers.Count == 0)
            {
                return new WatcherEvaluationCycleResult { Selected = 0 };
            }

            var portfolioIds = watchers.Select(w => w.PortfolioId).Distinct().ToList();
            var stockIds = watchers.Select(w => w.StockId).Distinct().ToList();
            var positions = await _context.PortfolioItems
                .Where(i => portfolioIds.Contains(i.PortfolioId) && stockIds.Contains(i.StockId))
                .ToListAsync(cancellationToken);

            var positionByKey = positions
                .GroupBy(i => (i.PortfolioId, i.StockId))
                .ToDictionary(
                    g => g.Key,
                    g =>
                    {
                        var quantity = g.Sum(i => i.Quantity);
                        var totalCost = g.Sum(i => i.Quantity * i.BuyPrice);
                        return new PortfolioItem
                        {
                            PortfolioId = g.Key.PortfolioId,
                            StockId = g.Key.StockId,
                            Quantity = quantity,
                            BuyPrice = quantity > 0m ? totalCost / quantity : 0m,
                            BoughtAt = g.Min(i => i.BoughtAt),
                        };
                    });

            var watcherStocks = watchers
                .Select(w => w.Stock)
                .Where(s => s is not null)
                .Select(s => s!)
                .GroupBy(s => s.Id)
                .Select(g => g.First())
                .ToList();

            var watchedIsins = watcherStocks
                .Select(s => WatcherQuoteResolver.NormalizeIsin(s.Isin))
                .Where(x => x is not null)
                .Select(x => x!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var quoteListings = new List<Stock>(watcherStocks);
            if (watchedIsins.Count > 0)
            {
                var sameIsinListings = await _context.Stocks
                    .AsNoTracking()
                    .Where(s => s.Isin != null && watchedIsins.Contains(s.Isin))
                    .ToListAsync(cancellationToken);
                quoteListings.AddRange(sameIsinListings);
            }

            var quoteByStockId = WatcherQuoteResolver.Resolve(watcherStocks, quoteListings);

            var evaluatorByType = _evaluators
                .GroupBy(e => e.Descriptor.Type, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var triggered = 0;
            var paused = 0;
            var skippedStale = 0;
            var skippedDelayed = 0;
            var skippedSession = 0;
            var skippedNoQuote = 0;
            var failed = 0;

            foreach (var watcher in watchers)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if (watcher.Stock is null
                        || !quoteByStockId.TryGetValue(watcher.StockId, out var quote)
                        || quote.Price <= 0m)
                    {
                        skippedNoQuote++;
                        continue;
                    }

                    if (quote.QuoteAt == default
                        || now - quote.QuoteAt > TimeSpan.FromMinutes(_options.MaxQuoteAgeMinutes))
                    {
                        skippedStale++;
                        continue;
                    }

                    // Evaluate against the freshest same-ISIN quote while keeping the
                    // watcher's own ticker/exchange for messages and notifications.
                    var stock = new Stock
                    {
                        Id = watcher.StockId,
                        Ticker = watcher.Stock.Ticker,
                        Exchange = watcher.Stock.Exchange,
                        CurrentPrice = quote.Price,
                        CurrentPriceChange = quote.Change,
                        CurrentPriceChangePercent = quote.ChangePercent,
                        CurrentPriceAt = quote.QuoteAt,
                        CurrentPriceIsDelayed = quote.IsDelayed,
                    };

                    if (!evaluatorByType.TryGetValue(watcher.Type, out var evaluator))
                    {
                        failed++;
                        _logger.LogWarning(
                            "No watcher evaluator registered for type {WatcherType} (watcher {WatcherId}).",
                            watcher.Type,
                            watcher.Id);
                        continue;
                    }

                    positionByKey.TryGetValue((watcher.PortfolioId, watcher.StockId), out var position);
                    var evaluation = evaluator.Evaluate(
                        new WatcherEvaluationContext(watcher, stock, position, now));

                    watcher.LastEvaluatedAt = now;

                    if (evaluation.UpdateReference && evaluation.ReferenceValue is { } newReference)
                    {
                        watcher.ReferenceValue = newReference;
                    }
                    else if (evaluation.ReferenceValue is { } reference)
                    {
                        watcher.ReferenceValue = reference;
                    }

                    if (evaluation.ShouldPause)
                    {
                        watcher.Status = WatcherStatus.Paused;
                        watcher.UpdatedAt = now;
                        paused++;
                        continue;
                    }

                    if (!evaluation.Triggered)
                    {
                        continue;
                    }

                    watcher.Status = WatcherStatus.Triggered;
                    watcher.TriggeredAt = now;
                    watcher.TriggeredPrice = stock.CurrentPrice;
                    watcher.TriggeredValue = evaluation.TriggeredValue;
                    watcher.TriggerCount++;
                    watcher.UpdatedAt = now;
                    triggered++;

                    var message = evaluation.Message ?? "Условие наблюдения выполнено.";
                    var title = $"{evaluator.Descriptor.Name}: {stock.Ticker}";
                    var (side, targetPrice) = ReadSideAndTarget(watcher);

                    await _notificationService.CreateAsync(
                        new NotificationDraft(
                            UserId: watcher.Portfolio?.UserId ?? 0,
                            PortfolioId: watcher.PortfolioId,
                            StockId: watcher.StockId,
                            WatcherId: watcher.Id,
                            OrderId: null,
                            Type: ToNotificationType(watcher.Type),
                            DedupKey: $"watcher:{watcher.Id}:{watcher.TriggerCount}",
                            Title: title,
                            Message: message,
                            Metadata: new NotificationMetadata(
                                WatcherType: watcher.Type,
                                Side: side,
                                TargetPrice: targetPrice,
                                ReferenceValue: watcher.ReferenceValue,
                                CurrentPrice: stock.CurrentPrice,
                                TriggeredValue: evaluation.TriggeredValue,
                                Channels: new[] { "telegram", "email" })),
                        cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failed++;
                    _logger.LogError(ex, "Watcher evaluation failed for watcher {WatcherId}.", watcher.Id);
                }
            }

            await _context.SaveChangesAsync(cancellationToken);

            var result = new WatcherEvaluationCycleResult
            {
                Selected = watchers.Count,
                Triggered = triggered,
                Paused = paused,
                SkippedStaleQuote = skippedStale,
                SkippedDelayedQuote = skippedDelayed,
                SkippedOutsideSession = skippedSession,
                SkippedNoQuote = skippedNoQuote,
                Failed = failed,
            };

            if (triggered > 0 || paused > 0 || failed > 0)
            {
                _logger.LogInformation(
                    "Watcher evaluation cycle completed: selected={Selected} triggered={Triggered} paused={Paused} stale={Stale} delayed={Delayed} outsideSession={OutsideSession} failed={Failed}",
                    result.Selected,
                    result.Triggered,
                    result.Paused,
                    result.SkippedStaleQuote,
                    result.SkippedDelayedQuote,
                    result.SkippedOutsideSession,
                    result.Failed);
            }

            return result;
        }
        finally
        {
            _runGate.Release();
        }
    }

    private static (string? Side, decimal? TargetPrice) ReadSideAndTarget(PriceWatcher watcher)
    {
        if (!WatcherParameters.TryParse(watcher.ParametersJson, out var root, out _))
        {
            return (null, null);
        }

        var side = WatcherParameters.Normalize(WatcherParameters.GetString(root, "side"));
        if (string.IsNullOrWhiteSpace(side))
        {
            return (null, WatcherParameters.GetDecimal(root, "targetPrice"));
        }

        return (side, WatcherParameters.GetDecimal(root, "targetPrice"));
    }

    private static string ToNotificationType(string watcherType) => watcherType switch
    {
        PriceTargetWatcherEvaluator.TypeName => "watcher_price_target",
        DrawdownPercentWatcherEvaluator.TypeName => "watcher_drawdown",
        DailyChangePercentWatcherEvaluator.TypeName => "watcher_daily_change",
        _ => "watcher",
    };
}
