using System.Collections.ObjectModel;

namespace FinanceApp.Core.Classification;

/// <summary>
/// Result of resolving a provider/source classification label against the canonical taxonomy.
/// A null sector and null industry mean the label is unknown/ambiguous and must not be stored.
/// </summary>
public sealed record ClassificationResolution(string? Sector, string? Industry)
{
    public static readonly ClassificationResolution Unresolved = new(null, null);

    public bool IsResolved => Sector is not null;

    public bool HasIndustry => Sector is not null && Industry is not null;
}

/// <summary>
/// Single canonical Sector/Industry taxonomy used by all imports, enrichment flows and filters.
/// External provider labels are only accepted through the explicit mapping table below and are
/// never persisted verbatim as Sector or Industry names.
/// </summary>
public static class FinancialTaxonomy
{
    public static readonly IReadOnlyList<string> CanonicalSectors =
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
    ];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> CanonicalIndustriesBySector =
        new ReadOnlyDictionary<string, IReadOnlyList<string>>(
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["Communication Services"] = ["Media", "Telecommunications"],
                ["Consumer Discretionary"] =
                [
                    "Automobiles and Parts",
                    "Consumer Services",
                    "Household Goods and Home Construction",
                    "Leisure Goods",
                    "Personal Goods",
                    "Retail",
                    "Travel and Leisure",
                ],
                ["Consumer Staples"] =
                [
                    "Beverages",
                    "Food Producers",
                    "Personal Care, Drug and Grocery Stores",
                    "Tobacco",
                ],
                ["Energy"] = ["Oil & Gas"],
                ["Financials"] =
                [
                    "Banks",
                    "Closed End Investments",
                    "Financial Services",
                    "Insurance",
                    "Investment Banking and Brokerage Services",
                ],
                ["Health Care"] = ["Medical Equipment and Services", "Pharmaceuticals"],
                ["Industrials"] =
                [
                    "Aerospace and Defense",
                    "Construction and Materials",
                    "Electronic and Electrical Equipment",
                    "General Industrials",
                    "Industrial Engineering",
                    "Industrial Support Services",
                ],
                ["Information Technology"] =
                [
                    "Semiconductors",
                    "Software and Computer Services",
                    "Technology Hardware and Equipment",
                ],
                ["Materials"] = ["Chemicals", "Mining and Metals"],
                ["Real Estate"] = ["Real Estate", "Real Estate Investment Trusts"],
                ["Utilities"] = ["Electricity", "Gas, Water and Multi-utilities"],
            });

    private static readonly Dictionary<string, string> SectorByNormalizedName = CanonicalSectors
        .ToDictionary(NormalizeKey, static name => name, StringComparer.Ordinal);

    private static readonly Dictionary<string, Dictionary<string, string>> IndustriesBySectorAndNormalizedName =
        CanonicalIndustriesBySector.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.ToDictionary(NormalizeKey, static name => name, StringComparer.Ordinal),
            StringComparer.Ordinal);

    private static readonly Dictionary<string, string> IndustrySectorByNormalizedName = BuildIndustrySectorIndex();

    private static readonly IReadOnlyDictionary<string, ClassificationResolution> LabelMappings = BuildLabelMappings();

    /// <summary>
    /// Returns canonical industries for a canonical sector name.
    /// </summary>
    public static IReadOnlyList<string> GetCanonicalIndustries(string sectorName)
    {
        if (!TryGetCanonicalSector(sectorName, out var canonicalSector))
        {
            return Array.Empty<string>();
        }

        return CanonicalIndustriesBySector[canonicalSector];
    }

    public static bool TryGetCanonicalSector(string? value, out string canonicalSector)
    {
        canonicalSector = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (!SectorByNormalizedName.TryGetValue(NormalizeKey(value), out var resolved))
        {
            return false;
        }

        canonicalSector = resolved;
        return true;
    }

    public static bool IsCanonicalSector(string? value)
        => TryGetCanonicalSector(value, out _);

    public static bool TryGetCanonicalIndustry(string? sectorName, string? industryName, out string canonicalIndustry)
    {
        canonicalIndustry = string.Empty;
        if (!TryGetCanonicalSector(sectorName, out var canonicalSector)
            || string.IsNullOrWhiteSpace(industryName))
        {
            return false;
        }

        if (!IndustriesBySectorAndNormalizedName[canonicalSector].TryGetValue(NormalizeKey(industryName), out var resolved))
        {
            return false;
        }

        canonicalIndustry = resolved;
        return true;
    }

    public static bool IsCanonicalIndustry(string? sectorName, string? industryName)
        => TryGetCanonicalIndustry(sectorName, industryName, out _);

    /// <summary>
    /// Resolves a canonical sector for an already stored sector/industry pair.
    /// Industry labels from legacy rows are only trusted when the sector is known and consistent.
    /// </summary>
    public static bool IsCanonicalIndustry(string? industryName)
    {
        if (string.IsNullOrWhiteSpace(industryName))
        {
            return false;
        }

        return IndustrySectorByNormalizedName.ContainsKey(NormalizeKey(industryName));
    }

    /// <summary>
    /// Normalizes a raw classification label to a comparison key (case-insensitive,
    /// ampersand treated as "and", punctuation/whitespace collapsed).
    /// </summary>
    public static string NormalizeKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var replaced = value.Trim().Replace("&", " and ", StringComparison.Ordinal).ToLowerInvariant();
        var builder = new System.Text.StringBuilder(replaced.Length);
        var previousWasSpace = true;
        foreach (var ch in replaced)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(ch);
                previousWasSpace = false;
            }
            else if (!previousWasSpace)
            {
                builder.Append(' ');
                previousWasSpace = true;
            }
        }

        return builder.ToString().TrimEnd();
    }

    /// <summary>
    /// Resolves external source labels into a canonical Sector and (when justified) Industry.
    /// For Yoda-style providers pass the provider sector in <paramref name="sectorLabel"/>,
    /// the provider industry in <paramref name="industryLabel"/> and an optional provider
    /// supersector in <paramref name="providerSupersector"/>. Unknown or ambiguous labels
    /// resolve to null values; the caller must never persist the raw label instead.
    /// </summary>
    public static ClassificationResolution Resolve(
        string? sectorLabel = null,
        string? industryLabel = null,
        string? providerSupersector = null)
    {
        var sectorCandidate = Lookup(sectorLabel);
        var supersectorCandidate = Lookup(providerSupersector);
        var industryCandidate = Lookup(industryLabel);

        // The explicit sector/provider-supersector fields take precedence over the more
        // granular industry field when they identify a canonical sector.
        var primary = sectorCandidate ?? supersectorCandidate ?? industryCandidate;
        if (primary is null)
        {
            return ClassificationResolution.Unresolved;
        }

        var sector = primary.Sector;
        string? industry = null;

        if (industryCandidate is { } fromIndustry
            && string.Equals(fromIndustry.Sector, sector, StringComparison.Ordinal)
            && fromIndustry.Industry is not null)
        {
            industry = fromIndustry.Industry;
        }

        if (industry is null
            && sectorCandidate is { } fromSector
            && string.Equals(fromSector.Sector, sector, StringComparison.Ordinal)
            && fromSector.Industry is not null)
        {
            industry = fromSector.Industry;
        }

        if (industry is null
            && supersectorCandidate is { } fromSupersector
            && string.Equals(fromSupersector.Sector, sector, StringComparison.Ordinal)
            && fromSupersector.Industry is not null)
        {
            industry = fromSupersector.Industry;
        }

        if (industry is not null && !IsCanonicalIndustry(sector, industry))
        {
            industry = null;
        }

        return new ClassificationResolution(sector, industry);
    }

    public static ClassificationResolution ResolveSector(string? label)
    {
        var mapped = Lookup(label);
        return mapped is null
            ? ClassificationResolution.Unresolved
            : new ClassificationResolution(mapped.Sector, mapped.Industry);
    }

    public static ClassificationResolution ResolveIndustry(string? label)
    {
        var mapped = Lookup(label);
        if (mapped is null || mapped.Industry is null)
        {
            return ClassificationResolution.Unresolved;
        }

        return new ClassificationResolution(mapped.Sector, mapped.Industry);
    }

    private static ClassificationResolution? Lookup(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return null;
        }

        return LabelMappings.TryGetValue(NormalizeKey(label), out var resolution)
            ? resolution
            : null;
    }

    private static Dictionary<string, string> BuildIndustrySectorIndex()
    {
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (sector, industries) in CanonicalIndustriesBySector)
        {
            foreach (var industry in industries)
            {
                index[NormalizeKey(industry)] = sector;
            }
        }

        return index;
    }

    private static IReadOnlyDictionary<string, ClassificationResolution> BuildLabelMappings()
    {
        var mappings = new Dictionary<string, ClassificationResolution>(StringComparer.Ordinal);

        void Add(string label, string sector, string? industry = null)
        {
            var key = NormalizeKey(label);
            if (key.Length == 0)
            {
                throw new InvalidOperationException($"Empty taxonomy label for sector '{sector}'.");
            }

            if (!SectorByNormalizedName.ContainsKey(NormalizeKey(sector)))
            {
                throw new InvalidOperationException($"Unknown canonical sector '{sector}'.");
            }

            if (industry is not null && !IndustriesBySectorAndNormalizedName[sector].ContainsKey(NormalizeKey(industry)))
            {
                throw new InvalidOperationException($"Unknown canonical industry '{industry}' for sector '{sector}'.");
            }

            if (mappings.TryGetValue(key, out var existing))
            {
                if (string.Equals(existing.Sector, sector, StringComparison.Ordinal)
                    && (string.Equals(existing.Industry, industry, StringComparison.Ordinal)
                        || (existing.Industry is null && industry is not null)))
                {
                    // A canonical industry sharing its sector's name (Real Estate) is more
                    // specific than the sector-only identity and wins for the combined table.
                    mappings[key] = new ClassificationResolution(sector, industry);
                    return;
                }

                throw new InvalidOperationException(
                    $"Conflicting taxonomy mappings for label '{label}': " +
                    $"{existing.Sector}/{existing.Industry ?? "<null>"} vs {sector}/{industry ?? "<null>"}.");
            }

            mappings[key] = new ClassificationResolution(sector, industry);
        }

        // Canonical identities.
        foreach (var sector in CanonicalSectors)
        {
            Add(sector, sector);
        }

        foreach (var (sector, industries) in CanonicalIndustriesBySector)
        {
            foreach (var industry in industries)
            {
                Add(industry, sector, industry);
            }
        }

        // Safe sector-level aliases (provider sector names and common spelling variants).
        Add("Healthcare", "Health Care");
        Add("Technology", "Information Technology");
        Add("Basic Materials", "Materials");
        Add("Consumer Cyclical", "Consumer Discretionary");
        Add("Consumer Defensive", "Consumer Staples");

        // Legacy FinanceApp industry aliases. "Med" is intentionally not mapped globally:
        // it is ambiguous and needs per-company review in the data normalization workflow.
        Add("Oil", "Energy", "Oil & Gas");
        Add("Bank", "Financials", "Banks");
        Add("Banken", "Financials", "Banks");
        Add("Versicherung", "Financials", "Insurance");
        Add("Gold", "Materials", "Mining and Metals");
        Add("Wolfram", "Materials", "Mining and Metals");
        Add("Silber", "Materials", "Mining and Metals");
        Add("Uran", "Materials", "Mining and Metals");

        // Legacy FinanceApp technology industry labels (mixed German/English labels stored
        // by earlier imports). Ambiguous labels such as "Onkologie, Genomforschung und
        // Diagnostik" and "Internet & Digital Platforms" remain intentionally unmapped
        // and require per-company review instead of guessing a canonical industry.
        Add("Informationssicherheit", "Information Technology", "Software and Computer Services");
        Add("data-center networking", "Information Technology", "Technology Hardware and Equipment");
        Add("Software Development", "Information Technology", "Software and Computer Services");
        Add("IT Services & Consulting", "Information Technology", "Software and Computer Services");
        Add("Cloud Computing", "Information Technology", "Software and Computer Services");
        Add("Data Management & Analytics", "Information Technology", "Software and Computer Services");
        Add("Artificial Intelligence & Machine Learning", "Information Technology", "Software and Computer Services");
        Add("Enterprise Software / ERP", "Information Technology", "Software and Computer Services");
        Add("IT Outsourcing", "Information Technology", "Software and Computer Services");
        Add("Hardware & Computer Systems", "Information Technology", "Technology Hardware and Equipment");

        // FTSE 100 / ICB source labels (stored in the snapshot's "sector" field at industry level).
        Add("Aerospace and Defense", "Industrials", "Aerospace and Defense");
        Add("Banks", "Financials", "Banks");
        Add("Beverages", "Consumer Staples", "Beverages");
        Add("Chemicals", "Materials", "Chemicals");
        Add("Closed End Investments", "Financials", "Closed End Investments");
        Add("Construction and Materials", "Industrials", "Construction and Materials");
        Add("Consumer Services", "Consumer Discretionary", "Consumer Services");
        Add("Electricity", "Utilities", "Electricity");
        Add("Electronic and Electrical Equipment", "Industrials", "Electronic and Electrical Equipment");
        Add("Finance and Credit Services", "Financials", "Financial Services");
        Add("Food Producers", "Consumer Staples", "Food Producers");
        Add("Gas, Water and Multi-utilities", "Utilities", "Gas, Water and Multi-utilities");
        Add("General Industrials", "Industrials", "General Industrials");
        Add("Household Goods and Home Construction", "Consumer Discretionary", "Household Goods and Home Construction");
        Add("Industrial Engineering", "Industrials", "Industrial Engineering");
        Add("Industrial Metals and Mining", "Materials", "Mining and Metals");
        Add("Industrial Support Services", "Industrials", "Industrial Support Services");
        Add("Investment Banking and Brokerage Services", "Financials", "Investment Banking and Brokerage Services");
        Add("Leisure Goods", "Consumer Discretionary", "Leisure Goods");
        Add("Life Insurance", "Financials", "Insurance");
        Add("Media", "Communication Services", "Media");
        Add("Medical Equipment and Services", "Health Care", "Medical Equipment and Services");
        Add("Non-life Insurance", "Financials", "Insurance");
        Add("Non-Renewable Energy", "Energy", "Oil & Gas");
        Add("Personal Care, Drug and Grocery Stores", "Consumer Staples", "Personal Care, Drug and Grocery Stores");
        Add("Personal Goods", "Consumer Discretionary", "Personal Goods");
        Add("Pharmaceuticals, Biotechnology and Marijuana Producers", "Health Care", "Pharmaceuticals");
        Add("Precious Metals and Mining", "Materials", "Mining and Metals");
        Add("Real Estate Investment Trusts", "Real Estate", "Real Estate Investment Trusts");
        Add("Retailers", "Consumer Discretionary", "Retail");
        Add("Software and Computer Services", "Information Technology", "Software and Computer Services");
        Add("Telecommunications Service Providers", "Communication Services", "Telecommunications");
        Add("Tobacco", "Consumer Staples", "Tobacco");
        Add("Travel and Leisure", "Consumer Discretionary", "Travel and Leisure");

        // STOXX Europe 600 / ICB supersectors. Broad supersectors that mix several industries
        // map to the canonical sector only and leave Industry null rather than guessing.
        Add("Automobiles and Parts", "Consumer Discretionary", "Automobiles and Parts");
        Add("Basic Resources", "Materials", "Mining and Metals");
        Add("Consumer Products and Services", "Consumer Discretionary");
        Add("Food, Beverage and Tobacco", "Consumer Staples");
        Add("Healthcare", "Health Care");
        Add("Industrial Goods and Services", "Industrials");
        Add("Insurance", "Financials", "Insurance");
        Add("Real Estate", "Real Estate", "Real Estate");
        Add("Retail", "Consumer Discretionary", "Retail");
        Add("Technology", "Information Technology");
        Add("Telecommunications", "Communication Services", "Telecommunications");
        Add("Utilities", "Utilities");

        return new ReadOnlyDictionary<string, ClassificationResolution>(mappings);
    }
}
