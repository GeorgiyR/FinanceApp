using System.Text.Json;
using FinanceApp.Core.Models;
using FinanceApp.Core.Models.RabbitMQ.Events;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceApp.API.Services;

public sealed record NotificationMetadata(
    string? WatcherType,
    string? Side,
    decimal? TargetPrice,
    decimal? ReferenceValue,
    decimal? CurrentPrice,
    decimal? TriggeredValue,
    string[]? Channels);

public sealed record NotificationDraft(
    int UserId,
    int? PortfolioId,
    int? StockId,
    int? WatcherId,
    int? OrderId,
    string Type,
    string DedupKey,
    string Title,
    string Message,
    NotificationMetadata? Metadata = null);

public interface INotificationService
{
    /// <summary>
    /// Creates an in-app notification and its outbox row. Returns <c>null</c> when a
    /// notification with the same dedup key already exists.
    /// </summary>
    Task<Notification?> CreateAsync(NotificationDraft draft, CancellationToken cancellationToken = default);

    Task<Notification?> CreateOrderEventNotificationAsync(
        OrderExecutedEvent orderEvent,
        string eventType,
        CancellationToken cancellationToken = default);
}

public sealed class NotificationService : INotificationService
{
    private const string DefaultEventType = "notification.created.v1";

    private static readonly JsonSerializerOptions MetadataJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly AppDbContext _context;
    private readonly TimeProvider _timeProvider;

    public NotificationService(AppDbContext context, TimeProvider timeProvider)
    {
        _context = context;
        _timeProvider = timeProvider;
    }

    public async Task<Notification?> CreateAsync(
        NotificationDraft draft,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(draft.DedupKey))
        {
            throw new ArgumentException("Notification dedup key is required.", nameof(draft));
        }

        var exists = await _context.Notifications
            .AsNoTracking()
            .AnyAsync(n => n.DedupKey == draft.DedupKey, cancellationToken);
        if (exists)
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var notification = new Notification
        {
            UserId = draft.UserId,
            PortfolioId = draft.PortfolioId,
            StockId = draft.StockId,
            WatcherId = draft.WatcherId,
            OrderId = draft.OrderId,
            Type = draft.Type,
            DedupKey = draft.DedupKey,
            Title = draft.Title,
            Message = draft.Message,
            MetadataJson = JsonSerializer.Serialize(
                draft.Metadata ?? new NotificationMetadata(null, null, null, null, null, null, null),
                MetadataJsonOptions),
            CreatedAt = now,
        };

        _context.Notifications.Add(notification);
        _context.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = DefaultEventType,
            Notification = notification,
            OccurredAt = now,
        });

        await _context.SaveChangesAsync(cancellationToken);
        return notification;
    }

    public async Task<Notification?> CreateOrderEventNotificationAsync(
        OrderExecutedEvent orderEvent,
        string eventType,
        CancellationToken cancellationToken = default)
    {
        var portfolio = await _context.Portfolios
            .AsNoTracking()
            .Where(p => p.Id == orderEvent.PortfolioId)
            .Select(p => new { p.UserId, p.Name })
            .FirstOrDefaultAsync(cancellationToken);

        var userId = portfolio?.UserId ?? orderEvent.UserId;
        if (userId <= 0)
        {
            return null;
        }

        var ticker = string.IsNullOrWhiteSpace(orderEvent.Ticker)
            ? await _context.Stocks
                .AsNoTracking()
                .Where(s => s.Id == orderEvent.StockId)
                .Select(s => s.Ticker)
                .FirstOrDefaultAsync(cancellationToken) ?? string.Empty
            : orderEvent.Ticker;

        var stockName = string.IsNullOrWhiteSpace(orderEvent.StockName)
            ? await _context.Stocks
                .AsNoTracking()
                .Where(s => s.Id == orderEvent.StockId)
                .Select(s => s.Name)
                .FirstOrDefaultAsync(cancellationToken) ?? string.Empty
            : orderEvent.StockName;

        var sideRu = orderEvent.Side == OrderSide.Buy ? "Покупка" : "Продажа";
        var quantity = orderEvent.Quantity.ToString("0.####");
        var price = orderEvent.FillPrice.ToString("0.##");
        var priceText = orderEvent.FillPrice > 0m ? $" по {price}" : string.Empty;

        var (type, title, message) = eventType switch
        {
            OrderExecutionService.OrderTriggeredEventType => (
                "order_triggered",
                $"Условие ордера выполнено: {ticker}",
                $"{sideRu} {quantity} {ticker}{priceText}. Ордер ожидает исполнения."),
            OrderExecutionService.OrderRejectedEventType => (
                "order_rejected",
                $"Ордер отклонён: {ticker}",
                $"{sideRu} {quantity} {ticker}{priceText} отклонён. {orderEvent.TriggerReason}".Trim()),
            _ => (
                "order_executed",
                $"Ордер исполнен: {ticker}",
                $"{sideRu} {quantity} {ticker} по {price}. Сумма {orderEvent.Total:0.##}."),
        };

        return await CreateAsync(
            new NotificationDraft(
                UserId: userId,
                PortfolioId: orderEvent.PortfolioId,
                StockId: orderEvent.StockId,
                WatcherId: null,
                OrderId: orderEvent.OrderId,
                Type: type,
                DedupKey: $"order:{orderEvent.OrderId}:{eventType}",
                Title: title,
                Message: message,
                Metadata: new NotificationMetadata(
                    WatcherType: null,
                    Side: orderEvent.Side.ToString(),
                    TargetPrice: null,
                    ReferenceValue: null,
                    CurrentPrice: orderEvent.FillPrice,
                    TriggeredValue: null,
                    Channels: new[] { "telegram", "email" })),
            cancellationToken);
    }
}
