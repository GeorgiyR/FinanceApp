using FinanceApp.Core.Classification;

namespace FinanceApp.Blazor.Components.Models;

/// <summary>
/// Shared canonical filtering helpers for Blazor stock filter drawers.
/// Keeps filter options limited to the single canonical Sector/Industry taxonomy.
/// </summary>
public static class StockClassificationFilters
{
    public static IReadOnlyList<TrackedSectorDirectoryViewModel> GetCanonicalSectors(
        IEnumerable<TrackedSectorDirectoryViewModel> sectors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<TrackedSectorDirectoryViewModel>();
        foreach (var sector in sectors)
        {
            if (sector.IsArchived
                || !FinancialTaxonomy.TryGetCanonicalSector(sector.Name, out var canonicalSector))
            {
                continue;
            }

            var key = FinancialTaxonomy.NormalizeKey(canonicalSector);
            if (seen.Add(key))
            {
                result.Add(sector);
            }
        }

        return result
            .OrderBy(sector => sector.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<TrackedIndustryDirectoryViewModel> GetCanonicalIndustries(
        IEnumerable<TrackedSectorDirectoryViewModel> sectors,
        IReadOnlyCollection<int> selectedSectorIds)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<TrackedIndustryDirectoryViewModel>();
        foreach (var sector in GetCanonicalSectors(sectors))
        {
            if (selectedSectorIds.Count > 0 && !selectedSectorIds.Contains(sector.Id))
            {
                continue;
            }

            foreach (var industry in sector.Industries)
            {
                if (industry.IsArchived
                    || !FinancialTaxonomy.TryGetCanonicalIndustry(sector.Name, industry.Name, out var canonicalIndustry))
                {
                    continue;
                }

                var key = FinancialTaxonomy.NormalizeKey(canonicalIndustry);
                if (seen.Add(key))
                {
                    result.Add(industry);
                }
            }
        }

        return result
            .OrderBy(industry => industry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}
