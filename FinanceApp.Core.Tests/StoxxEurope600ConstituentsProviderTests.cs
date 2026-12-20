using System.Text.Json;
using System.Text.Json.Nodes;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FinanceApp.Core.Tests;

public class StoxxEurope600ConstituentsProviderTests
{
    [Fact]
    public async Task CuratedSnapshot_HasExpectedShape_MetadataAndVerifiedSymbols()
    {
        var provider = CreateProvider();
        var result = await provider.GetConstituentsAsync(new MarketIndex { Code = "SXXP", NormalizedCode = "SXXP" });

        Assert.Equal(IndexConstituentsStatus.Success, result.Status);
        Assert.Equal(StoxxEurope600ConstituentsProvider.CuratedProviderName, result.ProviderName);
        Assert.True(result.IsCuratedSnapshot);
        Assert.False(result.IsStale);
        Assert.True(result.RequiresCompleteResult);
        Assert.Equal(StoxxEurope600ConstituentsProvider.ExpectedConstituentCount, result.ExpectedConstituentCount);
        Assert.Equal(new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc), result.AsOfDate);
        Assert.Equal("https://stoxx.com/index/sxxp/?components=true", result.SourceUrl);
        Assert.Equal(600, result.Constituents.Count);

        var snapshotPath = Path.Combine(
            FindRepositoryRoot(), "FinanceApp.API", "Data", "index-constituents", "stoxx-europe-600.curated.snapshot.json");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(snapshotPath));
        var root = document.RootElement;
        Assert.Contains("STOXX Europe 600", root.GetProperty("sourceName").GetString());
        Assert.Equal("https://stoxx.com/index/sxxp/?components=true", root.GetProperty("sourceUrl").GetString());
        Assert.Equal("https://stoxx.com/index/sxxp/factsheet/", root.GetProperty("factsheetUrl").GetString());
        Assert.Contains("wikipedia.org/wiki/STOXX_Europe_600", root.GetProperty("derivedFromUrl").GetString());
        Assert.Contains("CC BY-SA", root.GetProperty("attributionNote").GetString());
        Assert.Equal("2026-12-19", root.GetProperty("lastSuccessfulUpdateDate").GetString());
        Assert.Equal(1, root.GetProperty("fileVersion").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("weightAsOfDate").ValueKind);

        Assert.All(result.Constituents, constituent =>
        {
            Assert.False(string.IsNullOrWhiteSpace(constituent.Ticker));
            Assert.False(string.IsNullOrWhiteSpace(constituent.CompanyName));
            Assert.False(string.IsNullOrWhiteSpace(constituent.ProviderSymbol));
            Assert.True(StockExchanges.TryNormalize(constituent.ProviderExchange, out var exchange));
            Assert.NotNull(StockExchanges.GetYahooSuffix(exchange));
            Assert.True(StockIdentifiers.IsValidIsin(constituent.Isin!));
            Assert.True(StockIdentifiers.IsValidCountryCode(constituent.CountryCode));
            Assert.False(string.IsNullOrWhiteSpace(constituent.ProviderSupersector));
            Assert.True(constituent.Wkn is null || StockIdentifiers.IsValidWkn(constituent.Wkn));
            Assert.True(constituent.WeightPercent is null or >= 0m and <= 100m);

            var expectedSuffix = StockExchanges.GetYahooSuffix(exchange)!;
            if (exchange == StockExchanges.Frankfurt)
            {
                Assert.True(
                    constituent.ProviderSymbol.EndsWith(".DE", StringComparison.OrdinalIgnoreCase)
                    || constituent.ProviderSymbol.EndsWith(".F", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                Assert.EndsWith(expectedSuffix, constituent.ProviderSymbol, StringComparison.OrdinalIgnoreCase);
            }
        });

        Assert.Equal(600, result.Constituents.Select(c => $"{c.Ticker}|{c.ProviderExchange}").Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(600, result.Constituents.Select(c => c.ProviderSymbol).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(600, result.Constituents.Select(c => c.Isin).Distinct(StringComparer.Ordinal).Count());

        var mt = Assert.Single(result.Constituents, c => c.Ticker == "MT");
        Assert.Equal("MT.AS", mt.ProviderSymbol);
        Assert.Equal("ArcelorMittal", mt.CompanyName);
        Assert.Equal(StockExchanges.Amsterdam, mt.ProviderExchange);
        Assert.Equal("FR", mt.CountryCode);
        Assert.Equal("LU1598757687", mt.Isin);
        Assert.Equal("Basic Resources", mt.ProviderSupersector);

        Assert.Contains(result.Constituents, c => c.Ticker == "SAP" && c.ProviderSymbol == "SAP.DE" && c.ProviderExchange == StockExchanges.Frankfurt);
        Assert.Contains(result.Constituents, c => c.Ticker == "ASML" && c.ProviderSymbol == "ASML.AS" && c.ProviderExchange == StockExchanges.Amsterdam);

        // Same ticker can exist on different European exchanges, while listing identity stays unique.
        Assert.Equal(2, result.Constituents.Count(c => c.Ticker == "SAN"));
        Assert.Contains(result.Constituents, c => c.Ticker == "SAN" && c.ProviderSymbol == "SAN.MC" && c.ProviderExchange == StockExchanges.Madrid);
        Assert.Contains(result.Constituents, c => c.Ticker == "SAN" && c.ProviderSymbol == "SAN.PA" && c.ProviderExchange == StockExchanges.Paris);
        Assert.Equal(2, result.Constituents.Count(c => c.Ticker == "BOL"));
        Assert.Equal(2, result.Constituents.Count(c => c.Ticker == "UNI"));
    }

    [Fact]
    public async Task Provider_MissingSnapshot_ReturnsProviderFailure()
    {
        var root = Path.Combine(Path.GetTempPath(), $"financeapp-stoxx600-missing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var provider = new StoxxEurope600ConstituentsProvider(
                new StubWebHostEnvironment { ContentRootPath = root },
                NullLogger<StoxxEurope600ConstituentsProvider>.Instance,
                root);

            var result = await provider.GetConstituentsAsync(new MarketIndex { Code = "SXXP", NormalizedCode = "SXXP" });

            Assert.Equal(IndexConstituentsStatus.ProviderFailure, result.Status);
            Assert.Empty(result.Constituents);
            Assert.True(result.RequiresCompleteResult);
            Assert.Equal(600, result.ExpectedConstituentCount);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Provider_MalformedJsonSnapshot_ReturnsProviderFailure()
    {
        var root = Path.Combine(Path.GetTempPath(), $"financeapp-stoxx600-badjson-{Guid.NewGuid():N}");
        var snapshotDirectory = Path.Combine(root, "Data", "index-constituents");
        Directory.CreateDirectory(snapshotDirectory);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(snapshotDirectory, "stoxx-europe-600.curated.snapshot.json"),
                "{ not valid json");
            var provider = new StoxxEurope600ConstituentsProvider(
                new StubWebHostEnvironment { ContentRootPath = root },
                NullLogger<StoxxEurope600ConstituentsProvider>.Instance,
                root);

            var result = await provider.GetConstituentsAsync(new MarketIndex { Code = "SXXP", NormalizedCode = "SXXP" });

            Assert.Equal(IndexConstituentsStatus.ProviderFailure, result.Status);
            Assert.Empty(result.Constituents);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Provider_IncompleteSnapshot_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            snapshot["constituents"]!.AsArray().RemoveAt(599);
        }, "600");
    }

    [Fact]
    public async Task Provider_TooManyConstituents_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            var constituents = snapshot["constituents"]!.AsArray();
            constituents.Add(constituents[0]!.DeepClone());
        }, "600");
    }

    [Fact]
    public async Task Provider_EmptyConstituents_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            snapshot["constituents"] = new JsonArray();
        });
    }

    [Fact]
    public async Task Provider_MissingSourceUrl_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            snapshot["sourceUrl"] = " ";
        }, "sourceUrl");
    }

    [Fact]
    public async Task Provider_MissingAsOfDate_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            snapshot.Remove("asOfDate");
        }, "asOfDate");
    }

    [Fact]
    public async Task Provider_InvalidTicker_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            Constituents(snapshot)[0]!.AsObject()["ticker"] = "BAD!";
        }, "ticker");
    }

    [Fact]
    public async Task Provider_EmptyCompanyName_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            Constituents(snapshot)[0]!.AsObject()["companyName"] = " ";
        });
    }

    [Fact]
    public async Task Provider_DuplicateTickerOnSameExchange_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            var constituents = Constituents(snapshot);
            var london = constituents
                .Select(x => x!.AsObject())
                .Where(x => string.Equals(x["exchange"]!.GetValue<string>(), StockExchanges.London, StringComparison.Ordinal))
                .Take(2)
                .ToList();
            london[1]["ticker"] = london[0]["ticker"]!.GetValue<string>();
        }, "дубликат тикера");
    }

    [Fact]
    public async Task Provider_DuplicateIsin_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            var constituents = Constituents(snapshot);
            var first = constituents[0]!.AsObject();
            var second = constituents[1]!.AsObject();
            second["isin"] = first["isin"]!.GetValue<string>();
        }, "дубликат ISIN");
    }

    [Fact]
    public async Task Provider_DuplicateProviderSymbol_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            var constituents = Constituents(snapshot)
                .Select(x => x!.AsObject())
                .GroupBy(x => x["exchange"]!.GetValue<string>(), StringComparer.Ordinal)
                .First(g => g.Count() >= 2)
                .ToList();
            constituents[1]["providerSymbol"] = constituents[0]["providerSymbol"]!.GetValue<string>();
        }, "дубликат providerSymbol");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("INVALID-ISIN")]
    [InlineData("US037833100")]
    public async Task Provider_EmptyOrInvalidIsin_ReturnsProviderFailure(string? isin)
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            Constituents(snapshot)[0]!.AsObject()["isin"] = isin;
        }, "ISIN");
    }

    [Fact]
    public async Task Provider_InvalidWkn_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            Constituents(snapshot)[0]!.AsObject()["wkn"] = "ABC";
        }, "WKN");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ZZ")]
    [InlineData("D1")]
    public async Task Provider_EmptyOrInvalidCountryCode_ReturnsProviderFailure(string? countryCode)
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            Constituents(snapshot)[0]!.AsObject()["countryCode"] = countryCode;
        }, "countryCode");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Provider_MissingProviderSupersector_ReturnsProviderFailure(string? supersector)
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            Constituents(snapshot)[0]!.AsObject()["providerSupersector"] = supersector;
        }, "providerSupersector");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Provider_MissingProviderSymbol_ReturnsProviderFailure(string? providerSymbol)
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            Constituents(snapshot)[0]!.AsObject()["providerSymbol"] = providerSymbol;
        }, "providerSymbol");
    }

    [Fact]
    public async Task Provider_ProviderSymbolWithWhitespace_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            Constituents(snapshot)[0]!.AsObject()["providerSymbol"] = "BAD SYMBOL.L";
        }, "providerSymbol");
    }

    [Fact]
    public async Task Provider_ProviderSymbolWithWrongExchangeSuffix_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            var paris = Constituents(snapshot)
                .Select(x => x!.AsObject())
                .First(x => string.Equals(x["exchange"]!.GetValue<string>(), StockExchanges.Paris, StringComparison.Ordinal));
            paris["providerSymbol"] = "TSTNONE.L";
        }, "суффикс");
    }

    [Fact]
    public async Task Provider_UnsupportedExchange_ReturnsProviderFailure()
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            Constituents(snapshot)[0]!.AsObject()["exchange"] = StockExchanges.Nyse;
        }, "биржу");
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(100.01)]
    public async Task Provider_InvalidWeightPercent_ReturnsProviderFailure(double weightPercent)
    {
        await AssertProviderFailureAsync(snapshot =>
        {
            Constituents(snapshot)[0]!.AsObject()["weightPercent"] = weightPercent;
        }, "weightPercent");
    }

    [Fact]
    public async Task Provider_FrankfurtDotFSymbol_IsAccepted()
    {
        var (provider, root) = await CreateProviderWithMutatedSnapshotAsync(snapshot =>
        {
            var frankfurt = Constituents(snapshot)
                .Select(x => x!.AsObject())
                .First(x => string.Equals(x["exchange"]!.GetValue<string>(), StockExchanges.Frankfurt, StringComparison.Ordinal));
            frankfurt["providerSymbol"] = $"{frankfurt["ticker"]!.GetValue<string>()}.F";
        });

        try
        {
            var result = await provider.GetConstituentsAsync(new MarketIndex { Code = "SXXP", NormalizedCode = "SXXP" });

            Assert.Equal(IndexConstituentsStatus.Success, result.Status);
            Assert.Equal(600, result.Constituents.Count);
            Assert.Contains(result.Constituents, c => c.ProviderExchange == StockExchanges.Frankfurt && c.ProviderSymbol.EndsWith(".F", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Provider_OptionalWknAndWeight_AreAcceptedAndMapped()
    {
        const string expectedWkn = "716460";
        const decimal expectedWeight = 4.25m;
        var (provider, root) = await CreateProviderWithMutatedSnapshotAsync(snapshot =>
        {
            var first = Constituents(snapshot)[0]!.AsObject();
            first["wkn"] = expectedWkn;
            first["weightPercent"] = expectedWeight;
        });

        try
        {
            var result = await provider.GetConstituentsAsync(new MarketIndex { Code = "SXXP", NormalizedCode = "SXXP" });

            Assert.Equal(IndexConstituentsStatus.Success, result.Status);
            var first = Assert.Single(result.Constituents, c => c.Ticker == "III");
            Assert.Equal(expectedWkn, first.Wkn);
            Assert.Equal(expectedWeight, first.WeightPercent);
            Assert.Equal("GB", first.CountryCode);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static StoxxEurope600ConstituentsProvider CreateProvider()
        => CreateProvider(Path.Combine(FindRepositoryRoot(), "FinanceApp.API"));

    private static StoxxEurope600ConstituentsProvider CreateProvider(string root)
        => new(
            new StubWebHostEnvironment { ContentRootPath = root },
            NullLogger<StoxxEurope600ConstituentsProvider>.Instance,
            root);

    private static async Task AssertProviderFailureAsync(
        Action<JsonObject> mutate,
        string? expectedMessageFragment = null)
    {
        var (provider, root) = await CreateProviderWithMutatedSnapshotAsync(mutate);
        try
        {
            var result = await provider.GetConstituentsAsync(new MarketIndex { Code = "SXXP", NormalizedCode = "SXXP" });

            Assert.Equal(IndexConstituentsStatus.ProviderFailure, result.Status);
            Assert.Empty(result.Constituents);
            Assert.True(result.RequiresCompleteResult);
            Assert.Equal(StoxxEurope600ConstituentsProvider.ExpectedConstituentCount, result.ExpectedConstituentCount);
            if (expectedMessageFragment is not null)
            {
                Assert.Contains(expectedMessageFragment, result.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static async Task<(StoxxEurope600ConstituentsProvider Provider, string Root)> CreateProviderWithMutatedSnapshotAsync(
        Action<JsonObject> mutate)
    {
        var root = Path.Combine(Path.GetTempPath(), $"financeapp-stoxx600-{Guid.NewGuid():N}");
        var snapshotDirectory = Path.Combine(root, "Data", "index-constituents");
        Directory.CreateDirectory(snapshotDirectory);

        var sourcePath = Path.Combine(
            FindRepositoryRoot(), "FinanceApp.API", "Data", "index-constituents", "stoxx-europe-600.curated.snapshot.json");
        var snapshot = JsonNode.Parse(await File.ReadAllTextAsync(sourcePath))!.AsObject();
        mutate(snapshot);
        await File.WriteAllTextAsync(
            Path.Combine(snapshotDirectory, "stoxx-europe-600.curated.snapshot.json"),
            snapshot.ToJsonString());

        return (CreateProvider(root), root);
    }

    private static JsonArray Constituents(JsonObject snapshot) => snapshot["constituents"]!.AsArray();

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FinanceApp.sln")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
            throw new InvalidOperationException("Repository root with FinanceApp.sln not found.");

        return dir.FullName;
    }

    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = null!;
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = string.Empty;
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
