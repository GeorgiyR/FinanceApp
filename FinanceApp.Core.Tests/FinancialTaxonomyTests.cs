using System.Text.Json;
using FinanceApp.Core.Classification;
using Xunit;

namespace FinanceApp.Core.Tests;

public class FinancialTaxonomyTests
{
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../"));

    [Fact]
    public void CanonicalSectors_AreExactlyTheElevenApprovedSectors()
    {
        Assert.Equal(11, FinancialTaxonomy.CanonicalSectors.Count);
        Assert.Equal(
            [
                "Communication Services",
                "Consumer Discretionary",
                "Consumer Staples",
                "Energy",
                "Financials",
                "Health Care",
                "Industrials",
                "Information Technology",
                "Materials",
                "Real Estate",
                "Utilities",
            ],
            FinancialTaxonomy.CanonicalSectors);
        Assert.Equal(11, FinancialTaxonomy.CanonicalSectors.Select(FinancialTaxonomy.NormalizeKey).Distinct().Count());
    }

    [Fact]
    public void CanonicalIndustries_AreNonEmptyUniqueAndBelongToKnownSectors()
    {
        var allIndustries = new List<string>();
        foreach (var sector in FinancialTaxonomy.CanonicalSectors)
        {
            Assert.True(FinancialTaxonomy.TryGetCanonicalSector(sector, out var canonical));
            Assert.Equal(sector, canonical);

            var industries = FinancialTaxonomy.GetCanonicalIndustries(sector);
            Assert.NotEmpty(industries);
            Assert.Equal(industries.Count, industries.Select(FinancialTaxonomy.NormalizeKey).Distinct().Count());
            Assert.All(industries, industry =>
            {
                Assert.True(FinancialTaxonomy.IsCanonicalIndustry(sector, industry));
                Assert.False(FinancialTaxonomy.IsCanonicalIndustry("Energy", industry) && sector != "Energy");
            });
            allIndustries.AddRange(industries);
        }

        Assert.Equal(allIndustries.Count, allIndustries.Select(FinancialTaxonomy.NormalizeKey).Distinct().Count());
    }

    [Fact]
    public void CanonicalSectorsAndIndustries_ResolveToThemselves()
    {
        foreach (var sector in FinancialTaxonomy.CanonicalSectors)
        {
            var sectorResolution = FinancialTaxonomy.ResolveSector(sector);
            Assert.Equal(sector, sectorResolution.Sector);

            foreach (var industry in FinancialTaxonomy.GetCanonicalIndustries(sector))
            {
                var industryResolution = FinancialTaxonomy.ResolveIndustry(industry);
                Assert.Equal(sector, industryResolution.Sector);
                Assert.Equal(industry, industryResolution.Industry);

                var combined = FinancialTaxonomy.Resolve(sector, industry);
                Assert.Equal(new ClassificationResolution(sector, industry), combined);
            }
        }
    }

    [Fact]
    public void LegacyAliases_ResolveToCanonicalTaxonomy_AndMedRemainsUnresolved()
    {
        Assert.Equal(new ClassificationResolution("Energy", "Oil & Gas"), FinancialTaxonomy.Resolve("Oil"));
        Assert.Equal(new ClassificationResolution("Financials", "Banks"), FinancialTaxonomy.Resolve("Banken"));
        foreach (var alias in new[] { "Gold", "Wolfram", "Silber", "Uran" })
        {
            Assert.Equal(
                new ClassificationResolution("Materials", "Mining and Metals"),
                FinancialTaxonomy.Resolve(alias));
        }

        // Ambiguous legacy labels must not be mapped globally.
        Assert.Equal(ClassificationResolution.Unresolved, FinancialTaxonomy.Resolve("Med"));
        Assert.Equal(ClassificationResolution.Unresolved, FinancialTaxonomy.ResolveIndustry("Med"));
        Assert.Equal(ClassificationResolution.Unresolved, FinancialTaxonomy.Resolve("Onkologie, Genomforschung und Diagnostik"));
        Assert.Equal(ClassificationResolution.Unresolved, FinancialTaxonomy.ResolveIndustry("Onkologie, Genomforschung und Diagnostik"));
        Assert.Equal(ClassificationResolution.Unresolved, FinancialTaxonomy.Resolve("Internet & Digital Platforms"));
        Assert.Equal(ClassificationResolution.Unresolved, FinancialTaxonomy.ResolveIndustry("Internet & Digital Platforms"));
    }

    [Fact]
    public void LegacyProductionLabels_ResolveToCanonicalSectorAndIndustry()
    {
        var expected = new Dictionary<string, ClassificationResolution>(StringComparer.Ordinal)
        {
            ["Bank"] = new("Financials", "Banks"),
            ["Versicherung"] = new("Financials", "Insurance"),
            ["Informationssicherheit"] = new("Information Technology", "Software and Computer Services"),
            ["data-center networking"] = new("Information Technology", "Technology Hardware and Equipment"),
            ["Software Development"] = new("Information Technology", "Software and Computer Services"),
            ["IT Services & Consulting"] = new("Information Technology", "Software and Computer Services"),
            ["Cloud Computing"] = new("Information Technology", "Software and Computer Services"),
            ["Data Management & Analytics"] = new("Information Technology", "Software and Computer Services"),
            ["Artificial Intelligence & Machine Learning"] = new("Information Technology", "Software and Computer Services"),
            ["Enterprise Software / ERP"] = new("Information Technology", "Software and Computer Services"),
            ["IT Outsourcing"] = new("Information Technology", "Software and Computer Services"),
            ["Hardware & Computer Systems"] = new("Information Technology", "Technology Hardware and Equipment"),
        };

        foreach (var (label, resolution) in expected)
        {
            Assert.Equal(resolution, FinancialTaxonomy.Resolve(label));
            Assert.Equal(resolution, FinancialTaxonomy.ResolveIndustry(label));
            Assert.True(FinancialTaxonomy.IsCanonicalSector(resolution.Sector));
            Assert.True(FinancialTaxonomy.IsCanonicalIndustry(resolution.Sector, resolution.Industry));
        }
    }

    [Theory]
    [InlineData("Made Up Sector", "Made Up Industry")]
    [InlineData("", "")]
    [InlineData(null, null)]
    [InlineData("   ", "   ")]
    public void UnknownLabels_RemainUnresolved_AndAreNeverEchoedBack(string? sector, string? industry)
    {
        var resolution = FinancialTaxonomy.Resolve(sector, industry);
        Assert.Equal(ClassificationResolution.Unresolved, resolution);
        Assert.Null(resolution.Sector);
        Assert.Null(resolution.Industry);
    }

    [Fact]
    public void ConflictingIndustryLabel_DoesNotCrossSector_AndDoesNotInventIndustry()
    {
        var resolution = FinancialTaxonomy.Resolve("Information Technology", "Oil & Gas");
        Assert.Equal("Information Technology", resolution.Sector);
        Assert.Null(resolution.Industry);

        var sectorOnly = FinancialTaxonomy.Resolve("Technology");
        Assert.Equal("Information Technology", sectorOnly.Sector);
        Assert.Null(sectorOnly.Industry);
    }

    [Fact]
    public void Ftse100SnapshotSectorLabels_AllMapToCanonicalSectorsAndValidIndustries()
    {
        var labels = ReadConstituentLabels(
            Path.Combine(RepoRoot, "FinanceApp.API", "Data", "index-constituents", "ftse100.curated.snapshot.json"),
            "sector");

        Assert.Equal(34, labels.Count);
        foreach (var label in labels)
        {
            var resolution = FinancialTaxonomy.Resolve(label);
            AssertCanonicalResolution(label, resolution, requireIndustry: true);
        }

        Assert.Equal(
            new ClassificationResolution("Financials", "Banks"),
            FinancialTaxonomy.Resolve("Banks"));
        Assert.Equal(
            new ClassificationResolution("Materials", "Mining and Metals"),
            FinancialTaxonomy.Resolve("Industrial Metals and Mining"));
        Assert.Equal(
            new ClassificationResolution("Information Technology", "Software and Computer Services"),
            FinancialTaxonomy.Resolve("Software and Computer Services"));
        Assert.Equal(
            new ClassificationResolution("Communication Services", "Telecommunications"),
            FinancialTaxonomy.Resolve("Telecommunications Service Providers"));
        Assert.Equal(
            new ClassificationResolution("Consumer Staples", "Personal Care, Drug and Grocery Stores"),
            FinancialTaxonomy.Resolve("Personal Care, Drug and Grocery Stores"));
        Assert.Equal(
            new ClassificationResolution("Utilities", "Gas, Water and Multi-utilities"),
            FinancialTaxonomy.Resolve("Gas, Water and Multi-utilities"));
    }

    [Fact]
    public void StoxxEurope600SnapshotSupersectorLabels_AllMapToCanonicalSectors()
    {
        var labels = ReadConstituentLabels(
            Path.Combine(RepoRoot, "FinanceApp.API", "Data", "index-constituents", "stoxx-europe-600.curated.snapshot.json"),
            "providerSupersector");

        Assert.Equal(20, labels.Count);
        foreach (var label in labels)
        {
            var resolution = FinancialTaxonomy.Resolve(providerSupersector: label);
            AssertCanonicalResolution(label, resolution, requireIndustry: false);
        }

        Assert.Equal(
            new ClassificationResolution("Materials", "Mining and Metals"),
            FinancialTaxonomy.Resolve(providerSupersector: "Basic Resources"));
        Assert.Equal(
            new ClassificationResolution("Financials", "Banks"),
            FinancialTaxonomy.Resolve(providerSupersector: "Banks"));
        Assert.Equal(
            new ClassificationResolution("Information Technology", null),
            FinancialTaxonomy.Resolve(providerSupersector: "Technology"));
        Assert.Equal(
            new ClassificationResolution("Health Care", null),
            FinancialTaxonomy.Resolve(providerSupersector: "Healthcare"));
        Assert.Equal(
            new ClassificationResolution("Utilities", null),
            FinancialTaxonomy.Resolve(providerSupersector: "Utilities"));
    }

    private static void AssertCanonicalResolution(
        string label,
        ClassificationResolution resolution,
        bool requireIndustry)
    {
        Assert.True(resolution.IsResolved, $"Expected '{label}' to resolve to a canonical sector.");
        Assert.True(FinancialTaxonomy.IsCanonicalSector(resolution.Sector), $"'{label}' resolved to non-canonical sector '{resolution.Sector}'.");
        if (resolution.Industry is not null)
        {
            Assert.True(
                FinancialTaxonomy.IsCanonicalIndustry(resolution.Sector, resolution.Industry),
                $"'{label}' resolved to industry '{resolution.Industry}' not belonging to '{resolution.Sector}'.");
        }

        if (requireIndustry)
        {
            Assert.NotNull(resolution.Industry);
        }
    }

    private static List<string> ReadConstituentLabels(string path, string propertyName)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement
            .GetProperty("constituents")
            .EnumerateArray()
            .Select(item => item.TryGetProperty(propertyName, out var value) ? value.GetString() : null)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();
    }
}
