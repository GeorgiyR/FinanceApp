using FinanceApp.API.Models;
using FinanceApp.API.Services;
using FinanceApp.Core.Classification;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceApp.Core.Tests;

public class StockMetadataEnrichmentServiceTests
{
    [Fact]
    public async Task EnrichIndustry_CanonicalFallback_MaterializesCanonicalRowsAndAssignsRealCandidateId()
    {
        await using var harness = await EnrichmentHarness.CreateAsync(
            async db =>
            {
                db.Stocks.Add(CreateStock(1, "AAPL"));
                await db.SaveChangesAsync();
            },
            new FakeYahooAssetProfileService().With(
                "AAPL",
                CreateProfile("Technology", "Technology", "Software and Computer Services", "Software and Computer Services")));

        var (job, results) = await harness.ProcessSelectedAsync(1);
        Assert.True(job.Status is StockMetadataEnrichmentJobStatus.Completed or StockMetadataEnrichmentJobStatus.CompletedWithWarnings);
        var result = Assert.Single(results.Items);
        Assert.Equal("Technology", result.RawProviderSector);
        Assert.Equal("Software and Computer Services", result.RawProviderIndustry);
        Assert.Equal(StockMetadataEnrichmentDecision.WouldApply, result.IndustryDecision);
        Assert.NotNull(result.CandidateIndustryId);

        var materialized = await harness.QueryAsync(async db =>
        {
            var sectors = await db.Sectors.AsNoTracking().ToListAsync();
            var industries = await db.Industries.AsNoTracking().Include(x => x.Sector).ToListAsync();
            var stock = await db.Stocks.AsNoTracking().SingleAsync(x => x.Id == 1);
            var applied = await harness.Service.ApplyAsync(
                job.JobId,
                new ApplyStockMetadataEnrichmentJobRequest { OnlyManuallyApproved = false });
            Assert.True(applied.Success);
            var updatedStock = await db.Stocks.AsNoTracking().SingleAsync(x => x.Id == 1);
            return (sectors, industries, stock, applied, updatedStock);
        });

        var sector = Assert.Single(materialized.sectors);
        Assert.Equal("Information Technology", sector.Name);
        Assert.Equal("INFORMATION TECHNOLOGY", sector.NormalizedName);

        var industry = Assert.Single(materialized.industries);
        Assert.Equal("Software and Computer Services", industry.Name);
        Assert.Equal("SOFTWARE AND COMPUTER SERVICES", industry.NormalizedName);
        Assert.Equal(sector.Id, industry.SectorId);
        Assert.Equal("Information Technology", industry.Sector.Name);
        Assert.Equal(industry.Id, result.CandidateIndustryId);
        Assert.Null(materialized.stock.IndustryId);

        Assert.Equal(industry.Id, materialized.updatedStock.IndustryId);
        var appliedResult = Assert.Single((await harness.Service.GetResultsAsync(job.JobId, 1, 10, null))!.Items);
        Assert.Equal(StockMetadataEnrichmentDecision.Applied, appliedResult.IndustryDecision);

        var appliedIndustry = await harness.QueryAsync(db => db.Industries
            .AsNoTracking()
            .Include(x => x.Sector)
            .SingleAsync(x => x.Id == materialized.updatedStock.IndustryId));
        Assert.Equal("Software and Computer Services", appliedIndustry.Name);
        Assert.Equal("Information Technology", appliedIndustry.Sector.Name);
    }

    [Fact]
    public async Task EnrichIndustry_ExplicitCanonicalMapping_TakesPrecedenceOverTaxonomyFallback()
    {
        await using var harness = await EnrichmentHarness.CreateAsync(
            async db =>
            {
                var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
                var financials = CreateSector("Financials", now);
                var banks = CreateIndustry(financials, "Banks", now);
                db.Sectors.Add(financials);
                db.Industries.Add(banks);
                db.Stocks.Add(CreateStock(1, "AAPL"));
                await db.SaveChangesAsync();

                db.StockMetadataIndustryMappings.Add(new StockMetadataIndustryMapping
                {
                    Provider = "Yahoo Finance",
                    NormalizedSector = "TECHNOLOGY",
                    NormalizedIndustry = "SOFTWARE AND COMPUTER SERVICES",
                    IndustryId = banks.Id,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                });
                await db.SaveChangesAsync();
            },
            new FakeYahooAssetProfileService().With(
                "AAPL",
                CreateProfile("Technology", "Technology", "Software and Computer Services", "Software and Computer Services")));

        var (job, results) = await harness.ProcessSelectedAsync(1);
        var result = Assert.Single(results.Items);
        var mapping = await harness.QueryAsync(async db =>
        {
            var banks = await db.Industries.AsNoTracking().SingleAsync(x => x.Name == "Banks");
            return banks;
        });

        Assert.Equal(mapping.Id, result.CandidateIndustryId);
        Assert.Equal(StockMetadataEnrichmentDecision.WouldApply, result.IndustryDecision);

        var taxonomyRows = await harness.QueryAsync(async db => (
            Sectors: await db.Sectors.AsNoTracking().Select(x => x.Name).ToListAsync(),
            Industries: await db.Industries.AsNoTracking().Select(x => x.Name).ToListAsync()));
        Assert.Equal(["Financials"], taxonomyRows.Sectors);
        Assert.Equal(["Banks"], taxonomyRows.Industries);

        var applied = await harness.Service.ApplyAsync(job.JobId, new ApplyStockMetadataEnrichmentJobRequest());
        Assert.True(applied.Success);
        var stockIndustryId = await harness.QueryAsync(db => db.Stocks.Where(x => x.Id == 1).Select(x => x.IndustryId).SingleAsync());
        Assert.Equal(mapping.Id, stockIndustryId);
    }

    [Fact]
    public async Task EnrichIndustry_NonCanonicalMapping_FallsBackToCanonicalTaxonomyResolution()
    {
        int legacyIndustryId = 0;
        await using var harness = await EnrichmentHarness.CreateAsync(
            async db =>
            {
                var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
                var legacySector = new Sector
                {
                    Name = "Technology",
                    NormalizedName = "TECHNOLOGY",
                    SortOrder = 1,
                    IsArchived = false,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                };
                var legacyIndustry = new Industry
                {
                    Sector = legacySector,
                    Name = "Software and Computer Services",
                    NormalizedName = "SOFTWARE AND COMPUTER SERVICES",
                    SortOrder = 1,
                    IsArchived = false,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                };
                db.Sectors.Add(legacySector);
                db.Industries.Add(legacyIndustry);
                db.Stocks.Add(CreateStock(1, "AAPL"));
                await db.SaveChangesAsync();
                legacyIndustryId = legacyIndustry.Id;

                db.StockMetadataIndustryMappings.Add(new StockMetadataIndustryMapping
                {
                    Provider = "Yahoo Finance",
                    NormalizedSector = "TECHNOLOGY",
                    NormalizedIndustry = "SOFTWARE AND COMPUTER SERVICES",
                    IndustryId = legacyIndustry.Id,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                });
                await db.SaveChangesAsync();
            },
            new FakeYahooAssetProfileService().With(
                "AAPL",
                CreateProfile("Technology", "Technology", "Software and Computer Services", "Software and Computer Services")));

        var (job, results) = await harness.ProcessSelectedAsync(1);
        var result = Assert.Single(results.Items);
        Assert.Equal(StockMetadataEnrichmentDecision.WouldApply, result.IndustryDecision);
        Assert.NotNull(result.CandidateIndustryId);
        Assert.NotEqual(legacyIndustryId, result.CandidateIndustryId);

        var candidate = await harness.QueryAsync(db => db.Industries
            .AsNoTracking()
            .Include(x => x.Sector)
            .SingleAsync(x => x.Id == result.CandidateIndustryId!.Value));
        Assert.Equal("Information Technology", candidate.Sector.Name);
        Assert.Equal("Software and Computer Services", candidate.Name);
        Assert.True(FinancialTaxonomy.IsCanonicalIndustry(candidate.Sector.Name, candidate.Name));
        Assert.DoesNotContain("TECHNOLOGY", new[] { FinancialTaxonomy.NormalizeKey(candidate.Sector.Name) });

        var applied = await harness.Service.ApplyAsync(job.JobId, new ApplyStockMetadataEnrichmentJobRequest());
        Assert.True(applied.Success);
        var stockIndustryId = await harness.QueryAsync(db => db.Stocks.Where(x => x.Id == 1).Select(x => x.IndustryId).SingleAsync());
        Assert.Equal(candidate.Id, stockIndustryId);
    }

    [Fact]
    public async Task EnrichIndustry_UnresolvedNonEmptyRawIndustry_MarksNeedsReviewWithoutCreatingTaxonomy()
    {
        await using var harness = await EnrichmentHarness.CreateAsync(
            async db =>
            {
                db.Stocks.Add(CreateStock(1, "UNK"));
                await db.SaveChangesAsync();
            },
            new FakeYahooAssetProfileService().With(
                "UNK",
                CreateProfile("Technology", "Technology", "Made Up Industry", "Made Up Industry")));

        var (job, results) = await harness.ProcessSelectedAsync(1);
        var result = Assert.Single(results.Items);
        Assert.Equal(StockMetadataEnrichmentDecision.NeedsReview, result.IndustryDecision);
        Assert.Null(result.CandidateIndustryId);
        Assert.Equal(1, job.ReviewStocks);

        var counts = await harness.QueryAsync(async db => (
            Sectors: await db.Sectors.AsNoTracking().CountAsync(),
            Industries: await db.Industries.AsNoTracking().CountAsync()));
        Assert.Equal(0, counts.Sectors);
        Assert.Equal(0, counts.Industries);

        var before = await harness.QueryAsync(db => db.Stocks.Where(x => x.Id == 1).Select(x => x.IndustryId).SingleAsync());
        var applied = await harness.Service.ApplyAsync(job.JobId, new ApplyStockMetadataEnrichmentJobRequest());
        Assert.True(applied.Success);
        var after = await harness.QueryAsync(db => db.Stocks.Where(x => x.Id == 1).Select(x => x.IndustryId).SingleAsync());
        Assert.Null(before);
        Assert.Null(after);
    }

    [Fact]
    public async Task EnrichIndustry_ExistingCanonicalIndustry_IsPreservedAsConflictOnDifferentCandidate()
    {
        int banksIndustryId = 0;
        await using var harness = await EnrichmentHarness.CreateAsync(
            async db =>
            {
                var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
                var financials = CreateSector("Financials", now);
                var banks = CreateIndustry(financials, "Banks", now);
                db.Sectors.Add(financials);
                db.Industries.Add(banks);
                var stock = CreateStock(1, "BANK");
                stock.Sector = financials;
                stock.Industry = banks;
                db.Stocks.Add(stock);
                await db.SaveChangesAsync();
                banksIndustryId = banks.Id;
            },
            new FakeYahooAssetProfileService().With(
                "BANK",
                CreateProfile("Technology", "Technology", "Software and Computer Services", "Software and Computer Services")));

        var (job, results) = await harness.ProcessSelectedAsync(1);
        var result = Assert.Single(results.Items);
        Assert.Equal(banksIndustryId, result.OldIndustryId);
        Assert.NotNull(result.CandidateIndustryId);
        Assert.NotEqual(banksIndustryId, result.CandidateIndustryId);
        Assert.Equal(StockMetadataEnrichmentDecision.Conflict, result.IndustryDecision);
        Assert.Equal(1, job.ConflictStocks);

        var applied = await harness.Service.ApplyAsync(job.JobId, new ApplyStockMetadataEnrichmentJobRequest());
        Assert.True(applied.Success);

        var stock = await harness.QueryAsync(db => db.Stocks.AsNoTracking().SingleAsync(x => x.Id == 1));
        Assert.Equal(banksIndustryId, stock.IndustryId);
        var preserved = await harness.QueryAsync(db => db.Industries.AsNoTracking().Include(x => x.Sector).SingleAsync(x => x.Id == banksIndustryId));
        Assert.Equal("Financials", preserved.Sector.Name);
        Assert.Equal("Banks", preserved.Name);
    }

    private static Stock CreateStock(int id, string symbol) => new()
    {
        Id = id,
        Ticker = symbol,
        Name = $"{symbol} Inc.",
        CommonName = $"{symbol} Inc.",
        Exchange = StockExchanges.Nasdaq,
        ProviderSymbol = symbol,
        TrackingStatus = StockTrackingStatus.CatalogOnly,
        UpdatedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    private static Sector CreateSector(string name, DateTime now) => new()
    {
        Name = name,
        NormalizedName = name.ToUpperInvariant(),
        SortOrder = 1,
        IsArchived = false,
        CreatedAtUtc = now,
        UpdatedAtUtc = now,
    };

    private static Industry CreateIndustry(Sector sector, string name, DateTime now) => new()
    {
        Sector = sector,
        Name = name,
        NormalizedName = name.ToUpperInvariant(),
        SortOrder = 1,
        IsArchived = false,
        CreatedAtUtc = now,
        UpdatedAtUtc = now,
    };

    private static YahooAssetProfileLookupResult CreateProfile(
        string sector,
        string sectorKey,
        string industry,
        string industryKey)
        => new(
            sector,
            sectorKey,
            industry,
            industryKey,
            RateLimited: false,
            Failed: false,
            Diagnostics: null,
            Source: "Yahoo Finance",
            Confidence: StockMetadataEnrichmentConfidence.Medium);

    private sealed class FakeYahooAssetProfileService : IYahooAssetProfileService
    {
        private readonly Dictionary<string, YahooAssetProfileLookupResult> _results = new(StringComparer.Ordinal);

        public FakeYahooAssetProfileService With(string symbol, YahooAssetProfileLookupResult result)
        {
            _results[symbol] = result;
            return this;
        }

        public Task<YahooAssetProfileLookupResult> GetAssetProfileAsync(string symbol, CancellationToken cancellationToken = default)
            => Task.FromResult(_results.TryGetValue(symbol, out var result)
                ? result
                : new YahooAssetProfileLookupResult(
                    null, null, null, null,
                    RateLimited: false,
                    Failed: true,
                    Diagnostics: "Symbol not configured in test fake.",
                    Source: "Yahoo Finance",
                    Confidence: StockMetadataEnrichmentConfidence.None));
    }

    private sealed class NullCuratedSnapshotService : IStockMetadataCuratedSnapshotService
    {
        public CuratedIdentifierCandidate? FindByListingIdentity(string providerSymbol, string exchange) => null;
    }

    private sealed class EnrichmentHarness : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;

        private EnrichmentHarness(ServiceProvider provider, StockMetadataEnrichmentService service)
        {
            _provider = provider;
            Service = service;
        }

        public StockMetadataEnrichmentService Service { get; }

        public static async Task<EnrichmentHarness> CreateAsync(
            Func<AppDbContext, Task> seed,
            IYahooAssetProfileService yahooService)
        {
            var dbName = $"FinanceAppEnrichmentTests-{Guid.NewGuid():N}";
            var services = new ServiceCollection();
            services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(dbName));
            var provider = services.BuildServiceProvider();

            using (var seedScope = provider.CreateAsyncScope())
            {
                var db = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
                await seed(db);
            }

            var service = new StockMetadataEnrichmentService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                new NullCuratedSnapshotService(),
                yahooService,
                Options.Create(new StockMetadataEnrichmentOptions
                {
                    AutomaticSweepEnabled = false,
                    BatchSize = 50,
                    MaxConcurrency = 1,
                }),
                TimeProvider.System,
                NullLogger<StockMetadataEnrichmentService>.Instance);

            return new EnrichmentHarness(provider, service);
        }

        public async Task<(StockMetadataEnrichmentJobResponse Job, StockMetadataEnrichmentResultPageResponse Results)> ProcessSelectedAsync(params int[] stockIds)
        {
            var jobId = await Service.CreateJobAsync(new CreateStockMetadataEnrichmentJobRequest
            {
                Scope = StockMetadataEnrichmentScope.Selected,
                SelectedStockIds = stockIds.ToList(),
                DryRun = true,
            }, "test-user");

            await Service.StartAsync(CancellationToken.None);
            try
            {
                var job = await Service.GetJobAsync(jobId);
                Assert.NotNull(job);
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (job!.Status is StockMetadataEnrichmentJobStatus.Queued or StockMetadataEnrichmentJobStatus.Running
                       && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(20);
                    job = await Service.GetJobAsync(jobId);
                    Assert.NotNull(job);
                }

                Assert.True(
                    job!.Status is StockMetadataEnrichmentJobStatus.Completed or StockMetadataEnrichmentJobStatus.CompletedWithWarnings,
                    $"Unexpected job status {job.Status}.");
                var results = await Service.GetResultsAsync(jobId, 1, 50, null);
                Assert.NotNull(results);
                return (job, results!);
            }
            finally
            {
                await Service.StopAsync(CancellationToken.None);
            }
        }

        public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
        {
            using var scope = _provider.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await query(db);
        }

        public async ValueTask DisposeAsync()
        {
            await Service.StopAsync(CancellationToken.None);
            Service.Dispose();
            await _provider.DisposeAsync();
        }
    }
}
