using System.ComponentModel.DataAnnotations.Schema;

namespace FinanceApp.Core.Models;

public enum WatcherStatus
{
    Active = 0,
    Triggered = 1,
    Paused = 2,
    Archived = 3,
}

/// <summary>
/// A per-portfolio observation rule. Watchers never create or modify real orders;
/// they only raise notifications when their configured condition is met.
/// </summary>
public class PriceWatcher
{
    public int Id { get; set; }
    public int PortfolioId { get; set; }
    public Portfolio Portfolio { get; set; } = null!;
    public int StockId { get; set; }
    public Stock Stock { get; set; } = null!;

    /// <summary>Evaluator type, for example <c>PriceTarget</c> or <c>DrawdownPercent</c>.</summary>
    public string Type { get; set; } = string.Empty;

    public WatcherStatus Status { get; set; } = WatcherStatus.Active;

    /// <summary>
    /// False when the user temporarily disabled this condition inside a watch block.
    /// Disabled conditions keep their parameters but are never evaluated.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Type-specific parameters serialized as JSON.</summary>
    public string ParametersJson { get; set; } = "{}";
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Reference price/value used by the current type (average buy price, peak, etc.).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? ReferenceValue { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? TriggeredPrice { get; set; }

    [Column(TypeName = "decimal(18,4)")]
    public decimal? TriggeredValue { get; set; }

    public string? Note { get; set; }
    public int TriggerCount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public DateTime? TriggeredAt { get; set; }
    public DateTime? LastEvaluatedAt { get; set; }
}
