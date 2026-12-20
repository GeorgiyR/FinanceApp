using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FinanceApp.Core.Models;

namespace FinanceApp.API.Services;

/// <summary>
/// Provides STOXX Europe 600 constituents from a versioned curated snapshot bundled with the repository.
/// STOXX Ltd. does not provide a free, stable structured runtime endpoint for index composition, and its
/// components export is subject to licensing restrictions, so the snapshot is maintained manually.
/// The provider is strict: any missing, partial, duplicated, or malformed composition is rejected so the
/// last valid imported membership set is preserved.
/// </summary>
public sealed class StoxxEurope600ConstituentsProvider : IStoxxEurope600IndexConstituentsProvider
{
    public const string CuratedProviderName = "STOXX Ltd. / STOXX Europe 600 (curated snapshot)";
    public const int ExpectedConstituentCount = 600;

    private const string SnapshotRelativePath = "Data/index-constituents/stoxx-europe-600.curated.snapshot.json";
    private static readonly Regex TickerPattern = new(@"^[A-Z0-9][A-Z0-9 .\-]{0,19}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<StoxxEurope600ConstituentsProvider> _logger;
    private readonly string _baseDirectory;

    public StoxxEurope600ConstituentsProvider(
        IWebHostEnvironment environment,
        ILogger<StoxxEurope600ConstituentsProvider> logger,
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
                return CreateFailure("Curated snapshot STOXX Europe 600 не найден в приложении.");
            }

            var json = await File.ReadAllTextAsync(snapshotPath, cancellationToken);
            var snapshot = JsonSerializer.Deserialize<StoxxEurope600CuratedSnapshot>(json, SerializerOptions);
            if (snapshot is null)
            {
                return CreateFailure("Curated snapshot STOXX Europe 600 повреждён или пуст.");
            }

            var validationError = Validate(snapshot, out var entries);
            if (validationError is not null)
            {
                return CreateFailure(validationError);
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
                IsStale: false,
                RequiresCompleteResult: true,
                ExpectedConstituentCount: ExpectedConstituentCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load curated STOXX Europe 600 snapshot");
            return CreateFailure("Не удалось загрузить curated snapshot STOXX Europe 600.");
        }
    }

    private IndexConstituentsResult CreateFailure(string message)
        => new(
            IndexConstituentsStatus.ProviderFailure,
            ProviderName,
            DateTime.UtcNow,
            [],
            Message: message,
            RequiresCompleteResult: true,
            ExpectedConstituentCount: ExpectedConstituentCount);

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
        StoxxEurope600CuratedSnapshot snapshot,
        out IReadOnlyList<IndexConstituentEntry> entries)
    {
        entries = Array.Empty<IndexConstituentEntry>();

        if (string.IsNullOrWhiteSpace(snapshot.SourceUrl))
            return "Curated snapshot STOXX Europe 600 не содержит sourceUrl.";

        if (snapshot.AsOfDate == default)
            return "Curated snapshot STOXX Europe 600 не содержит корректную asOfDate.";

        if (snapshot.Constituents is null || snapshot.Constituents.Count == 0)
            return "Curated snapshot STOXX Europe 600 не содержит constituents.";

        if (snapshot.Constituents.Count != ExpectedConstituentCount)
            return $"Curated snapshot STOXX Europe 600 должен содержать {ExpectedConstituentCount} компаний, найдено {snapshot.Constituents.Count}.";

        var normalizedEntries = new List<IndexConstituentEntry>(snapshot.Constituents.Count);
        var uniqueTickerExchangeKeys = new HashSet<string>(StringComparer.Ordinal);
        var uniqueProviderSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uniqueIsins = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in snapshot.Constituents)
        {
            var ticker = item.Ticker?.Trim().ToUpperInvariant();
            var companyName = item.CompanyName?.Trim();
            var providerExchange = item.Exchange?.Trim();
            var providerSymbol = item.ProviderSymbol?.Trim().ToUpperInvariant();
            var isin = StockIdentifiers.Normalize(item.Isin);
            var wkn = StockIdentifiers.Normalize(item.Wkn);
            var countryCode = StockIdentifiers.Normalize(item.CountryCode);
            var providerSupersector = item.ProviderSupersector?.Trim();
            var sector = item.Sector?.Trim();
            var industry = item.Industry?.Trim();
            var weightPercent = item.WeightPercent;

            if (string.IsNullOrWhiteSpace(ticker) || string.IsNullOrWhiteSpace(companyName))
                return "Curated snapshot STOXX Europe 600 содержит пустой ticker или companyName.";

            if (!TickerPattern.IsMatch(ticker))
                return $"Curated snapshot STOXX Europe 600 содержит некорректный ticker '{ticker}'.";

            if (string.IsNullOrWhiteSpace(providerExchange))
                return $"Curated snapshot STOXX Europe 600 содержит пустую биржу для тикера {ticker}.";

            if (!StockExchanges.TryNormalize(providerExchange, out var normalizedExchange)
                || StockExchanges.GetYahooSuffix(normalizedExchange) is null)
            {
                return $"Curated snapshot STOXX Europe 600 содержит неподдерживаемую биржу '{providerExchange}' для тикера {ticker}.";
            }

            var tickerExchangeKey = $"{ticker}|{normalizedExchange}";
            if (!uniqueTickerExchangeKeys.Add(tickerExchangeKey))
                return $"Curated snapshot STOXX Europe 600 содержит дубликат тикера на одной бирже: {tickerExchangeKey}.";

            if (isin is null || !StockIdentifiers.IsValidIsin(isin))
                return $"Curated snapshot STOXX Europe 600 содержит пустой или некорректный ISIN для тикера {ticker}.";

            if (!uniqueIsins.Add(isin))
                return $"Curated snapshot STOXX Europe 600 содержит дубликат ISIN: {isin}.";

            if (wkn is not null && !StockIdentifiers.IsValidWkn(wkn))
                return $"Curated snapshot STOXX Europe 600 содержит некорректный WKN для тикера {ticker}.";

            if (countryCode is null || !StockIdentifiers.IsValidCountryCode(countryCode))
                return $"Curated snapshot STOXX Europe 600 содержит пустой или некорректный countryCode для тикера {ticker}.";

            if (string.IsNullOrWhiteSpace(providerSupersector))
                return $"Curated snapshot STOXX Europe 600 содержит пустой providerSupersector для тикера {ticker}.";

            if (string.IsNullOrWhiteSpace(providerSymbol))
                return $"Curated snapshot STOXX Europe 600 содержит пустой providerSymbol для тикера {ticker}.";

            if (providerSymbol.Any(char.IsWhiteSpace))
                return $"Curated snapshot STOXX Europe 600 содержит некорректный providerSymbol '{providerSymbol}' для тикера {ticker}.";

            var expectedSuffix = StockExchanges.GetYahooSuffix(normalizedExchange)!;
            var hasExpectedSuffix = string.Equals(normalizedExchange, StockExchanges.Frankfurt, StringComparison.Ordinal)
                ? providerSymbol.EndsWith(".DE", StringComparison.OrdinalIgnoreCase)
                  || providerSymbol.EndsWith(".F", StringComparison.OrdinalIgnoreCase)
                : providerSymbol.EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase);

            if (!hasExpectedSuffix)
            {
                return $"Curated snapshot STOXX Europe 600 содержит некорректный Yahoo Finance symbol '{providerSymbol}' для тикера {ticker}; ожидается суффикс {expectedSuffix}.";
            }

            if (!uniqueProviderSymbols.Add(providerSymbol))
                return $"Curated snapshot STOXX Europe 600 содержит дубликат providerSymbol: {providerSymbol}.";

            if (weightPercent is < 0m or > 100m)
                return $"Curated snapshot STOXX Europe 600 содержит некорректный weightPercent для тикера {ticker}.";

            normalizedEntries.Add(new IndexConstituentEntry(
                ProviderSymbol: providerSymbol,
                Ticker: ticker,
                CompanyName: companyName,
                ProviderExchange: normalizedExchange,
                Isin: isin,
                Wkn: wkn,
                Sector: string.IsNullOrWhiteSpace(sector) ? null : sector,
                Industry: string.IsNullOrWhiteSpace(industry) ? null : industry,
                CountryCode: countryCode,
                ProviderSupersector: providerSupersector,
                WeightPercent: weightPercent));
        }

        entries = normalizedEntries;
        return null;
    }

    private sealed class StoxxEurope600CuratedSnapshot
    {
        [JsonPropertyName("sourceName")]
        public string SourceName { get; init; } = string.Empty;

        [JsonPropertyName("sourceUrl")]
        public string SourceUrl { get; init; } = string.Empty;

        [JsonPropertyName("attributionNote")]
        public string? AttributionNote { get; init; }

        [JsonPropertyName("asOfDate")]
        public DateTime AsOfDate { get; init; }

        [JsonPropertyName("fileVersion")]
        public int FileVersion { get; init; }

        [JsonPropertyName("lastSuccessfulUpdateDate")]
        public string? LastSuccessfulUpdateDate { get; init; }

        [JsonPropertyName("weightAsOfDate")]
        public DateTime? WeightAsOfDate { get; init; }

        [JsonPropertyName("constituents")]
        public List<StoxxEurope600ConstituentItem> Constituents { get; init; } = [];
    }

    private sealed class StoxxEurope600ConstituentItem
    {
        [JsonPropertyName("ticker")]
        public string Ticker { get; init; } = string.Empty;

        [JsonPropertyName("providerSymbol")]
        public string? ProviderSymbol { get; init; }

        [JsonPropertyName("companyName")]
        public string CompanyName { get; init; } = string.Empty;

        [JsonPropertyName("exchange")]
        public string Exchange { get; init; } = string.Empty;

        [JsonPropertyName("countryCode")]
        public string? CountryCode { get; init; }

        [JsonPropertyName("isin")]
        public string? Isin { get; init; }

        [JsonPropertyName("wkn")]
        public string? Wkn { get; init; }

        [JsonPropertyName("sector")]
        public string? Sector { get; init; }

        [JsonPropertyName("industry")]
        public string? Industry { get; init; }

        [JsonPropertyName("providerSupersector")]
        public string? ProviderSupersector { get; init; }

        [JsonPropertyName("weightPercent")]
        public decimal? WeightPercent { get; init; }
    }
}
