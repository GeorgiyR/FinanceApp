using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FinanceApp.Core.Models;

namespace FinanceApp.API.Services;

/// <summary>
/// Provides FTSE 100 constituents from a versioned curated snapshot bundled with the repository.
/// Used because FTSE Russell / London Stock Exchange do not expose a free, stable structured
/// runtime endpoint for index composition (the official LSE constituents page renders its table
/// client-side).
/// </summary>
public sealed class Ftse100ConstituentsProvider : IFtse100IndexConstituentsProvider
{
    public const string CuratedProviderName = "FTSE Russell / London Stock Exchange (curated snapshot)";
    public const int ExpectedConstituentCount = 100;

    private const string SnapshotRelativePath = "Data/index-constituents/ftse100.curated.snapshot.json";
    private static readonly Regex TickerPattern = new(@"^[A-Z0-9]+(?:\.[A-Z0-9]+)?$", RegexOptions.Compiled);

    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<Ftse100ConstituentsProvider> _logger;
    private readonly string _baseDirectory;

    public Ftse100ConstituentsProvider(
        IWebHostEnvironment environment,
        ILogger<Ftse100ConstituentsProvider> logger,
        string? baseDirectoryOverride = null)
    {
        _environment = environment;
        _logger = logger;
        _baseDirectory = string.IsNullOrWhiteSpace(baseDirectoryOverride)
            ? AppContext.BaseDirectory
            : baseDirectoryOverride;
    }

    public string ProviderName => CuratedProviderName;

    public async Task<IndexConstituentsResult> GetConstituentsAsync(
        MarketIndex index,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var snapshotPath = ResolveSnapshotPath();
            if (!File.Exists(snapshotPath))
            {
                return IndexConstituentsResult.Failure(
                    ProviderName,
                    "Curated snapshot FTSE 100 не найден в приложении.");
            }

            var json = await File.ReadAllTextAsync(snapshotPath, cancellationToken);
            var snapshot = JsonSerializer.Deserialize<Ftse100CuratedSnapshot>(json);
            if (snapshot is null)
            {
                return IndexConstituentsResult.Failure(
                    ProviderName,
                    "Curated snapshot FTSE 100 повреждён или пуст.");
            }

            var validationError = Validate(snapshot, out var entries);
            if (validationError is not null)
            {
                return IndexConstituentsResult.Failure(ProviderName, validationError);
            }

            return new IndexConstituentsResult(
                Status: IndexConstituentsStatus.Success,
                ProviderName: ProviderName,
                FetchedAt: DateTime.UtcNow,
                Constituents: entries,
                Message: null,
                AsOfDate: snapshot.AsOfDate,
                SourceUrl: snapshot.SourceUrl,
                IsCuratedSnapshot: true,
                IsStale: false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load curated FTSE 100 snapshot");
            return IndexConstituentsResult.Failure(
                ProviderName,
                "Не удалось загрузить curated snapshot FTSE 100.");
        }
    }

    private string ResolveSnapshotPath()
    {
        var appBaseSnapshotPath = Path.GetFullPath(Path.Combine(_baseDirectory, SnapshotRelativePath));
        if (File.Exists(appBaseSnapshotPath))
        {
            return appBaseSnapshotPath;
        }

        return Path.GetFullPath(Path.Combine(_environment.ContentRootPath, SnapshotRelativePath));
    }

    private static string? Validate(
        Ftse100CuratedSnapshot snapshot,
        out IReadOnlyList<IndexConstituentEntry> entries)
    {
        entries = Array.Empty<IndexConstituentEntry>();

        if (string.IsNullOrWhiteSpace(snapshot.SourceUrl))
            return "Curated snapshot FTSE 100 не содержит sourceUrl.";

        if (snapshot.AsOfDate == default)
            return "Curated snapshot FTSE 100 не содержит корректную asOfDate.";

        if (snapshot.Constituents is null || snapshot.Constituents.Count == 0)
            return "Curated snapshot FTSE 100 не содержит constituents.";

        if (snapshot.Constituents.Count != ExpectedConstituentCount)
            return $"Curated snapshot FTSE 100 должен содержать {ExpectedConstituentCount} компаний, найдено {snapshot.Constituents.Count}.";

        var normalizedEntries = new List<IndexConstituentEntry>(snapshot.Constituents.Count);
        var uniqueTickers = new HashSet<string>(StringComparer.Ordinal);
        var uniqueIdentityKeys = new HashSet<string>(StringComparer.Ordinal);
        var uniqueIsins = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in snapshot.Constituents)
        {
            var ticker = item.Ticker?.Trim().ToUpperInvariant();
            var companyName = item.CompanyName?.Trim();
            var providerExchange = item.Exchange?.Trim();
            var providerSymbol = item.ProviderSymbol?.Trim();
            var isin = StockIdentifiers.Normalize(item.Isin);
            var wkn = StockIdentifiers.Normalize(item.Wkn);
            var sector = item.Sector?.Trim();
            var industry = item.Industry?.Trim();

            if (string.IsNullOrWhiteSpace(ticker) || string.IsNullOrWhiteSpace(companyName))
                return "Curated snapshot FTSE 100 содержит пустой ticker или companyName.";

            if (!TickerPattern.IsMatch(ticker))
                return $"Curated snapshot FTSE 100 содержит некорректный ticker '{ticker}'.";

            if (!uniqueTickers.Add(ticker))
                return $"Curated snapshot FTSE 100 содержит дубликат ticker: {ticker}.";

            if (string.IsNullOrWhiteSpace(providerExchange))
                return $"Curated snapshot FTSE 100 содержит пустую биржу для тикера {ticker}.";

            if (!StockExchanges.TryNormalize(providerExchange, out var normalizedExchange))
                return $"Curated snapshot FTSE 100 содержит неподдерживаемую биржу '{providerExchange}' для тикера {ticker}.";

            if (normalizedExchange != StockExchanges.London)
                return $"Curated snapshot FTSE 100 содержит некорректную биржу '{normalizedExchange}' для тикера {ticker}; ожидается {StockExchanges.London}.";

            if (isin is not null)
            {
                if (!StockIdentifiers.IsValidIsin(isin))
                    return $"Curated snapshot FTSE 100 содержит некорректный ISIN для тикера {ticker}.";

                if (!uniqueIsins.Add(isin))
                    return $"Curated snapshot FTSE 100 содержит дубликат ISIN: {isin}.";
            }

            if (wkn is not null && !StockIdentifiers.IsValidWkn(wkn))
                return $"Curated snapshot FTSE 100 содержит некорректный WKN для тикера {ticker}.";

            var expectedProviderSymbol = StockExchanges.ResolveProviderSymbol(ticker, normalizedExchange);
            providerSymbol ??= expectedProviderSymbol;
            if (providerSymbol.Length == 0)
                return $"Curated snapshot FTSE 100 содержит пустой providerSymbol для тикера {ticker}.";

            if (!providerSymbol.EndsWith(".L", StringComparison.OrdinalIgnoreCase))
                return $"Curated snapshot FTSE 100 содержит некорректный Yahoo Finance symbol '{providerSymbol}' для тикера {ticker}; ожидается символ с суффиксом .L.";

            if (!string.Equals(providerSymbol, expectedProviderSymbol, StringComparison.Ordinal))
                return $"Curated snapshot FTSE 100 содержит несовпадающий providerSymbol '{providerSymbol}' для тикера {ticker}; ожидается '{expectedProviderSymbol}'.";

            var uniqueKey = $"{providerSymbol}|{normalizedExchange}";
            if (!uniqueIdentityKeys.Add(uniqueKey))
                return $"Curated snapshot FTSE 100 содержит дубликат identity: {uniqueKey}.";

            normalizedEntries.Add(new IndexConstituentEntry(
                ProviderSymbol: providerSymbol,
                Ticker: ticker,
                CompanyName: companyName,
                ProviderExchange: normalizedExchange,
                Isin: isin,
                Wkn: wkn,
                Sector: string.IsNullOrWhiteSpace(sector) ? null : sector,
                Industry: string.IsNullOrWhiteSpace(industry) ? null : industry));
        }

        entries = normalizedEntries;
        return null;
    }

    private sealed class Ftse100CuratedSnapshot
    {
        [JsonPropertyName("sourceName")]
        public string SourceName { get; init; } = string.Empty;

        [JsonPropertyName("sourceUrl")]
        public string SourceUrl { get; init; } = string.Empty;

        [JsonPropertyName("asOfDate")]
        public DateTime AsOfDate { get; init; }

        [JsonPropertyName("constituents")]
        public List<Ftse100ConstituentItem> Constituents { get; init; } = [];
    }

    private sealed class Ftse100ConstituentItem
    {
        [JsonPropertyName("ticker")]
        public string Ticker { get; init; } = string.Empty;

        [JsonPropertyName("providerSymbol")]
        public string? ProviderSymbol { get; init; }

        [JsonPropertyName("companyName")]
        public string CompanyName { get; init; } = string.Empty;

        [JsonPropertyName("exchange")]
        public string Exchange { get; init; } = string.Empty;

        [JsonPropertyName("isin")]
        public string? Isin { get; init; }

        [JsonPropertyName("wkn")]
        public string? Wkn { get; init; }

        [JsonPropertyName("sector")]
        public string? Sector { get; init; }

        [JsonPropertyName("industry")]
        public string? Industry { get; init; }
    }
}
