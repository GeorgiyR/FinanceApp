using System.ComponentModel.DataAnnotations.Schema;

namespace FinanceApp.Core.Models;

/// <summary>
/// In-app notification. Every notification also gets a row in
/// <see cref="NotificationOutbox"/> so it can be delivered to Hermes via RabbitMQ.
/// </summary>
public class Notification
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public int? PortfolioId { get; set; }
    public Portfolio? Portfolio { get; set; }
    public int? StockId { get; set; }
    public Stock? Stock { get; set; }
    public int? WatcherId { get; set; }
    public PriceWatcher? Watcher { get; set; }
    public int? OrderId { get; set; }
    public Order? Order { get; set; }

    /// <summary>Notification kind, for example <c>price_target</c> or <c>order_executed</c>.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Unique key that prevents the same event from being notified twice.</summary>
    public string DedupKey { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;

    /// <summary>Extra metadata for external delivery (watcher type, prices, channels).</summary>
    public string MetadataJson { get; set; } = "{}";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReadAt { get; set; }
}

/// <summary>
/// Transactional outbox for notification delivery. The dispatcher builds the
/// public event from the linked <see cref="Notification"/> row.
/// </summary>
public class NotificationOutbox
{
    public int Id { get; set; }
    public Guid EventId { get; set; } = Guid.NewGuid();
    public string EventType { get; set; } = "notification.created.v1";
    public int NotificationId { get; set; }
    public Notification Notification { get; set; } = null!;
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
}
