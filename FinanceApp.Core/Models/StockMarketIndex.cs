using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace FinanceApp.Core.Models;

/// <summary>
/// Represents a current or historical membership of a <see cref="Stock"/> in a <see cref="MarketIndex"/>.
/// </summary>
public class StockMarketIndex
{
    /// <summary>Surrogate primary key to allow membership history rows.</summary>
    public int Id { get; set; }

    public int StockId { get; set; }
    public int MarketIndexId { get; set; }

    /// <summary>Source/provider that created this membership record (e.g. "Yahoo", "Manual").</summary>
    [MaxLength(100)]
    public string? Source { get; set; }

    /// <summary>Provider-specific key identifying this constituent (e.g. the symbol used by the source).</summary>
    [MaxLength(100)]
    public string? ProviderConstituentKey { get; set; }

    /// <summary>When this membership became effective. Null means the start is unknown.</summary>
    public DateTime? EffectiveFrom { get; set; }

    /// <summary>When this membership ended. Null means the membership is still current.</summary>
    public DateTime? EffectiveTo { get; set; }

    /// <summary>Last time this membership was verified by a provider snapshot.</summary>
    public DateTime? LastVerifiedAt { get; set; }

    /// <summary>ISO 3166-1 alpha-2 country code reported by the constituent provider (e.g. "DE").</summary>
    [MaxLength(2)]
    public string? CountryCode { get; set; }

    /// <summary>Provider-specific supersector label (e.g. STOXX ICB "Banks").</summary>
    [MaxLength(100)]
    public string? ProviderSupersector { get; set; }

    /// <summary>Index weight in percent when supplied by a licensed source; otherwise null.</summary>
    [Column(TypeName = "decimal(10,4)")]
    public decimal? WeightPercent { get; set; }

    /// <summary>When this row was first imported/created.</summary>
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;

    public Stock Stock { get; set; } = null!;
    public MarketIndex MarketIndex { get; set; } = null!;
}
