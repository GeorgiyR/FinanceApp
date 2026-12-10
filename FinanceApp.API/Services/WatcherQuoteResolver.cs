using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceApp.API.Services;

/// <summary>
/// Resolved quote for one stock, possibly taken from another exchange listing that
/// shares the same ISIN. Watchers always evaluate against this snapshot so a single
/// security is observed with its freshest available price regardless of listing.
/// </summary>
public sealed record WatcherQuoteSnapshot(
    int StockId,
    string Ticker,
    string? Exchange,
    string? Isin,
    decimal Price,
    decimal? Change,
    decimal? ChangePercent,
    DateTime QuoteAt,
    bool IsDelayed,
    bool IsCrossListing)
{
    public bool HasQuote => Price > 0m && QuoteAt != default;
}

/// <summary>
/// Groups stock listings by normalized ISIN and picks the best quote for every
/// watcher stock. The latest quote timestamp wins, even when that quote is
/// delayed: a delayed price from an open exchange is still closer to the true
/// current price than yesterday's close from another listing. Non-delayed data,
/// the stock's own listing and the freshest row only break timestamp ties. When
/// a stock has no ISIN (or no other listings) its own persisted quote is used.
/// </summary>
public static class WatcherQuoteResolver
{
    public static string? NormalizeIsin(string? isin) =>
        string.IsNullOrWhiteSpace(isin) ? null : isin.Trim().ToUpperInvariant();

    public static Dictionary<int, WatcherQuoteSnapshot> Resolve(
        IEnumerable<Stock> targetStocks,
        IEnumerable<Stock> candidateListings)
    {
        var targets = (targetStocks ?? [])
            .Where(s => s is not null)
            .GroupBy(s => s.Id)
            .Select(g => g.First())
            .ToList();

        if (targets.Count == 0)
        {
            return [];
        }

        var listingById = (candidateListings ?? [])
            .Where(s => s is not null)
            .GroupBy(s => s.Id)
            .Select(g => g.First())
            .ToDictionary(s => s.Id);

        // The watcher's own stock is always a valid fallback candidate.
        foreach (var target in targets)
        {
            listingById[target.Id] = target;
        }

        var byIsin = listingById.Values
            .Select(stock => (Stock: stock, Isin: NormalizeIsin(stock.Isin)))
            .Where(x => x.Isin is not null)
            .GroupBy(x => x.Isin!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.Stock).ToList(),
                StringComparer.OrdinalIgnoreCase);

        var result = new Dictionary<int, WatcherQuoteSnapshot>(targets.Count);

        foreach (var target in targets)
        {
            var isin = NormalizeIsin(target.Isin);
            var candidates = isin is not null && byIsin.TryGetValue(isin, out var matched)
                ? matched
                : new List<Stock> { target };

            var best = candidates
                .Where(s => s.CurrentPrice > 0m)
                .OrderByDescending(QuoteTimestamp)
                .ThenBy(s => s.CurrentPriceIsDelayed ? 1 : 0)
                .ThenBy(s => s.Id == target.Id ? 0 : 1)
                .ThenByDescending(s => s.UpdatedAt)
                .ThenBy(s => s.Id)
                .FirstOrDefault() ?? target;

            result[target.Id] = new WatcherQuoteSnapshot(
                best.Id,
                best.Ticker,
                best.Exchange,
                isin,
                best.CurrentPrice,
                best.CurrentPriceChange,
                best.CurrentPriceChangePercent,
                QuoteTimestamp(best),
                best.CurrentPriceIsDelayed,
                best.Id != target.Id);
        }

        return result;
    }

    /// <summary>
    /// Loads every listing that shares an ISIN with one of <paramref name="stockRows"/> and
    /// resolves the freshest quote for each target stock. Used by endpoints that need the
    /// same cross-listing price as the watcher evaluation.
    /// </summary>
    public static async Task<Dictionary<int, WatcherQuoteSnapshot>> ResolveAsync(
        AppDbContext context,
        IEnumerable<Stock?> stockRows,
        CancellationToken cancellationToken = default)
    {
        var targets = (stockRows ?? [])
            .Where(s => s is not null)
            .Select(s => s!)
            .GroupBy(s => s.Id)
            .Select(g => g.First())
            .ToList();

        if (targets.Count == 0)
        {
            return [];
        }

        var isins = targets
            .Select(s => NormalizeIsin(s.Isin))
            .Where(x => x is not null)
            .Select(x => x!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var listings = new List<Stock>(targets);
        if (isins.Count > 0)
        {
            var stored = await context.Stocks
                .AsNoTracking()
                .Where(s => s.Isin != null && isins.Contains(s.Isin))
                .ToListAsync(cancellationToken);
            listings.AddRange(stored);
        }

        return Resolve(targets, listings);
    }

    private static DateTime QuoteTimestamp(Stock stock) =>
        stock.CurrentPriceAt ?? stock.UpdatedAt;
}
