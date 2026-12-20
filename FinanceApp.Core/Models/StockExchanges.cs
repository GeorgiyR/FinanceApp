namespace FinanceApp.Core.Models;

public static class StockExchanges
{
    public const string Nyse = "NYSE";
    public const string Nasdaq = "NASDAQ";
    public const string Frankfurt = "Frankfurt";
    public const string London = "LSE";
    public const string Paris = "Paris";
    public const string Amsterdam = "Amsterdam";
    public const string Brussels = "Brussels";
    public const string Lisbon = "Lisbon";
    public const string Milan = "Milan";
    public const string Madrid = "Madrid";
    public const string Zurich = "Zurich";
    public const string Stockholm = "Stockholm";
    public const string Copenhagen = "Copenhagen";
    public const string Oslo = "Oslo";
    public const string Helsinki = "Helsinki";
    public const string Vienna = "Vienna";
    public const string Warsaw = "Warsaw";
    public const string Athens = "Athens";
    public const string Dublin = "Dublin";

    public static IReadOnlyList<string> Supported { get; } = new[]
    {
        Nyse,
        Nasdaq,
        Frankfurt,
        London,
        Paris,
        Amsterdam,
        Brussels,
        Lisbon,
        Milan,
        Madrid,
        Zurich,
        Stockholm,
        Copenhagen,
        Oslo,
        Helsinki,
        Vienna,
        Warsaw,
        Athens,
        Dublin,
    };

    private static readonly Dictionary<string, string> ExchangeAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["London"] = London,
        ["London Stock Exchange"] = London,
        ["FRA"] = Frankfurt,
        ["Xetra"] = Frankfurt,
        ["Frankfurt Stock Exchange"] = Frankfurt,
        ["EPA"] = Paris,
        ["PAR"] = Paris,
        ["Euronext Paris"] = Paris,
        ["Paris Stock Exchange"] = Paris,
        ["AMS"] = Amsterdam,
        ["Euronext Amsterdam"] = Amsterdam,
        ["BRU"] = Brussels,
        ["EBS"] = Brussels,
        ["Euronext Brussels"] = Brussels,
        ["Lisbon Stock Exchange"] = Lisbon,
        ["LIS"] = Lisbon,
        ["Euronext Lisbon"] = Lisbon,
        ["BIT"] = Milan,
        ["MIL"] = Milan,
        ["Borsa Italiana"] = Milan,
        ["Milan Stock Exchange"] = Milan,
        ["BME"] = Madrid,
        ["MAD"] = Madrid,
        ["Bolsa de Madrid"] = Madrid,
        ["Madrid Stock Exchange"] = Madrid,
        ["SIX"] = Zurich,
        ["SIX Swiss Exchange"] = Zurich,
        ["SWX"] = Zurich,
        ["ZRH"] = Zurich,
        ["STO"] = Stockholm,
        ["Nasdaq Stockholm"] = Stockholm,
        ["Stockholmsbörsen"] = Stockholm,
        ["Stockholmsborsen"] = Stockholm,
        ["CPH"] = Copenhagen,
        ["Nasdaq Copenhagen"] = Copenhagen,
        ["OMX Copenhagen"] = Copenhagen,
        ["OL"] = Oslo,
        ["OSL"] = Oslo,
        ["Oslo Børs"] = Oslo,
        ["Oslo Bors"] = Oslo,
        ["Euronext Oslo"] = Oslo,
        ["HEL"] = Helsinki,
        ["HEX"] = Helsinki,
        ["Nasdaq Helsinki"] = Helsinki,
        ["VIE"] = Vienna,
        ["WBAG"] = Vienna,
        ["Wiener Börse"] = Vienna,
        ["Wiener Boerse"] = Vienna,
        ["Vienna Stock Exchange"] = Vienna,
        ["WSE"] = Warsaw,
        ["WAR"] = Warsaw,
        ["GPW"] = Warsaw,
        ["Warsaw Stock Exchange"] = Warsaw,
        ["ATH"] = Athens,
        ["ATHEX"] = Athens,
        ["Athens Exchange"] = Athens,
        ["Euronext Athens"] = Athens,
        ["ISE"] = Dublin,
        ["DUB"] = Dublin,
        ["Euronext Dublin"] = Dublin,
        ["Irish Stock Exchange"] = Dublin,
    };

    private static readonly Dictionary<string, string> YahooSuffixes = new(StringComparer.Ordinal)
    {
        [Frankfurt] = ".F",
        [London] = ".L",
        [Paris] = ".PA",
        [Amsterdam] = ".AS",
        [Brussels] = ".BR",
        [Lisbon] = ".LS",
        [Milan] = ".MI",
        [Madrid] = ".MC",
        [Zurich] = ".SW",
        [Stockholm] = ".ST",
        [Copenhagen] = ".CO",
        [Oslo] = ".OL",
        [Helsinki] = ".HE",
        [Vienna] = ".VI",
        [Warsaw] = ".WA",
        [Athens] = ".AT",
        [Dublin] = ".IR",
    };

    public static bool TryNormalize(string? value, out string normalized)
    {
        var trimmedValue = value?.Trim();

        if (string.IsNullOrWhiteSpace(trimmedValue))
        {
            normalized = Nyse;
            return true;
        }

        foreach (var supported in Supported)
        {
            if (string.Equals(trimmedValue, supported, StringComparison.OrdinalIgnoreCase))
            {
                normalized = supported;
                return true;
            }
        }

        if (ExchangeAliases.TryGetValue(trimmedValue, out var alias))
        {
            normalized = alias;
            return true;
        }

        normalized = string.Empty;
        return false;
    }

    public static string? GetYahooSuffix(string? exchange)
    {
        if (!TryNormalize(exchange, out var normalizedExchange))
        {
            return null;
        }

        return YahooSuffixes.TryGetValue(normalizedExchange, out var suffix) ? suffix : null;
    }

    public static bool UsesYahooQuotes(string? exchange)
        => TryNormalize(exchange, out var normalizedExchange)
           && GetYahooSuffix(normalizedExchange) is not null;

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

            return lseBaseTicker.Replace('.', '-').Replace(' ', '-') + ".L";
        }

        if (YahooSuffixes.TryGetValue(normalizedExchange, out var suffix))
        {
            if (t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || t.Contains('.'))
            {
                return t;
            }

            var baseTicker = t.TrimEnd('.').Replace(' ', '-');
            return baseTicker.Length == 0 ? t : baseTicker + suffix;
        }

        return t;
    }
}
