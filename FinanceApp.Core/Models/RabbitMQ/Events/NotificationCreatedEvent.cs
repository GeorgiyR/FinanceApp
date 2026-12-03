namespace FinanceApp.Core.Models.RabbitMQ.Events;

/// <summary>
/// Public notification contract consumed by Hermes. Hermes decides which channels
/// (Telegram, email, ...) to use and must deduplicate by <see cref="EventId"/> or
/// <see cref="NotificationId"/>.
/// </summary>
public sealed record NotificationCreatedEvent(
    Guid EventId,
    int NotificationId,
    int UserId,
    string? Email,
    int? PortfolioId,
    string? PortfolioName,
    string Type,
    string? WatcherType,
    int? WatcherId,
    int? OrderId,
    int? StockId,
    string? Ticker,
    string? StockName,
    string? Side,
    decimal? TargetPrice,
    decimal? ReferenceValue,
    decimal? CurrentPrice,
    decimal? TriggeredValue,
    string Title,
    string Message,
    DateTime CreatedAt,
    IReadOnlyList<string> Channels);
