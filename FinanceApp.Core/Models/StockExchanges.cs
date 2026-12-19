namespace FinanceApp.Core.Models;

public static class StockExchanges
{
    public const string Nyse = "NYSE";
    public const string Nasdaq = "NASDAQ";
    public const string Frankfurt = "Frankfurt";
    public const string London = "LSE";

    public static IReadOnlyList<string> Supported { get; } = new[] { Nyse, Nasdaq, Frankfurt, London };

    public static bool TryNormalize(string? value, out string normalized)
    {
        var trimmedValue = value?.Trim();

        if (string.IsNullOrWhiteSpace(trimmedValue))
        {
            normalized = Nyse;
            return true;
        }

        if (string.Equals(trimmedValue, Nyse, StringComparison.OrdinalIgnoreCase))
        {
            normalized = Nyse;
            return true;
        }

        if (string.Equals(trimmedValue, Nasdaq, StringComparison.OrdinalIgnoreCase))
        {
            normalized = Nasdaq;
            return true;
        }

        if (string.Equals(trimmedValue, Frankfurt, StringComparison.OrdinalIgnoreCase))
        {
            normalized = Frankfurt;
            return true;
        }

        if (string.Equals(trimmedValue, London, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmedValue, "London", StringComparison.OrdinalIgnoreCase))
        {
            normalized = London;
            return true;
        }

        normalized = string.Empty;
        return false;
    }

    public static string InferFromTicker(string? ticker)
        => ticker?.Trim().EndsWith(".F", StringComparison.OrdinalIgnoreCase) == true
            ? Frankfurt
            : Nyse;

    /// <summary>
    /// Resolves the Yahoo/provider symbol for a stored ticker and exchange.
    /// For Frankfurt stocks whose ticker contains no period (i.e. a bare US-style ticker
    /// such as <c>AMZN</c>), appends the <c>.F</c> suffix required by Yahoo Finance.
    /// For London Stock Exchange (LSE) stocks, appends the <c>.L</c> suffix required by
    /// Yahoo Finance and converts LSE class-share dots to Yahoo Finance hyphens
    /// (e.g. <c>AZN</c> → <c>AZN.L</c>, <c>BT.A</c> → <c>BT-A.L</c>, <c>RR.</c> → <c>RR.L</c>).
    /// Symbols that already carry the target provider suffix (e.g. <c>AMZN.F</c>,
    /// <c>RHM.DE</c>, <c>AZN.L</c>, <c>BT-A.L</c>) are returned unchanged, making the
    /// operation idempotent.
    /// Leading and trailing whitespace on <paramref name="ticker"/> is trimmed.
    /// Symbols for non-Frankfurt/non-LSE exchanges are returned unchanged.
    /// </summary>
    /// <param name="ticker">The stored/user-facing ticker symbol.</param>
    /// <param name="exchange">The exchange name; any casing accepted by <see cref="TryNormalize"/>.</param>
    /// <returns>The provider symbol to use when querying Yahoo Finance.</returns>
    public static string ResolveProviderSymbol(string? ticker, string? exchange)
    {
        var t = ticker?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(t)) return t;

        if (!TryNormalize(exchange, out var normalizedExchange)) return t;

        // Only bare tickers (no period) need the ".F" suffix for Frankfurt listings.
        // Tickers that already carry any suffix (AMZN.F, RHM.DE, …) are used as-is.
        if (normalizedExchange == Frankfurt && !t.Contains('.'))
        {
            return t + ".F";
        }

        if (normalizedExchange == London)
        {
            // Already a resolved Yahoo Finance London symbol (e.g. AZN.L, BT-A.L).
            if (t.EndsWith(".L", StringComparison.OrdinalIgnoreCase))
            {
                return t;
            }

            // LSE may expose trailing dots (RR.) and class-share dots (BT.A).
            // Yahoo Finance drops the trailing dot and maps class dots to hyphens.
            var lseBaseTicker = t.TrimEnd('.');
            if (lseBaseTicker.Length == 0)
            {
                return t;
            }

            return lseBaseTicker.Replace('.', '-') + ".L";
        }

        return t;
    }
}
