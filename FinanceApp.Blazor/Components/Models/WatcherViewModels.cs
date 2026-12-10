using System.Text.Json;

namespace FinanceApp.Blazor.Components.Models;

public sealed class WatcherListItem
{
    public int Id { get; set; }
    public int PortfolioId { get; set; }
    public int StockId { get; set; }
    public string? StockTicker { get; set; }
    public string? StockName { get; set; }
    public string? StockIsin { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool IsEnabled { get; set; }
    public JsonElement Parameters { get; set; }
    public decimal? ReferenceValue { get; set; }
    public decimal? CurrentPrice { get; set; }
    public decimal? CurrentPriceChangePercent { get; set; }
    public decimal? PositionQuantity { get; set; }
    public decimal? AverageBuyPrice { get; set; }
    public decimal? TriggeredPrice { get; set; }
    public decimal? TriggeredValue { get; set; }
    public DateTime? TriggeredAt { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? LastEvaluatedAt { get; set; }
    public string? QuoteTicker { get; set; }
    public string? QuoteExchange { get; set; }
    public DateTime? QuoteAt { get; set; }
    public bool QuoteIsDelayed { get; set; }
    public bool QuoteIsCrossListing { get; set; }
}

/// <summary>
/// One stock/position rendered as a single block. All observation conditions that
/// belong to the stock live inside <see cref="Conditions"/>.
/// </summary>
public sealed class WatcherStockGroup
{
    public int StockId { get; set; }
    public string? Ticker { get; set; }
    public string? Name { get; set; }
    public string? Isin { get; set; }
    public decimal? CurrentPrice { get; set; }
    public decimal? CurrentPriceChangePercent { get; set; }
    public decimal? PositionQuantity { get; set; }
    public decimal? AverageBuyPrice { get; set; }
    public string? QuoteTicker { get; set; }
    public string? QuoteExchange { get; set; }
    public DateTime? QuoteAt { get; set; }
    public bool QuoteIsDelayed { get; set; }
    public bool QuoteIsCrossListing { get; set; }
    public List<WatcherListItem> Conditions { get; set; } = [];
    public string AggregateStatus { get; set; } = "Active";
}

public sealed class WatcherTypeOption
{
    public string Type { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool RequiresPosition { get; set; }
    public List<WatcherParameterOption> Parameters { get; set; } = [];
}

public sealed class WatcherParameterOption
{
    public string Name { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string ValueType { get; set; } = string.Empty;
    public bool Required { get; set; }
    public string? DefaultValue { get; set; }
    public string? Description { get; set; }
}

public sealed class WatcherStockOption
{
    public int Id { get; set; }
    public string Ticker { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Exchange { get; set; }
    public decimal CurrentPrice { get; set; }
}

public sealed class NotificationListItem
{
    public int Id { get; set; }
    public int? PortfolioId { get; set; }
    public string? PortfolioName { get; set; }
    public int? StockId { get; set; }
    public string? StockTicker { get; set; }
    public string? StockName { get; set; }
    public int? WatcherId { get; set; }
    public int? OrderId { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public JsonElement? Metadata { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
}
