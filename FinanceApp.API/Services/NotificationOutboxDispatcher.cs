using System.Text.Json;
using System.Text.Json.Serialization;
using FinanceApp.Core.Models;
using FinanceApp.Core.Models.RabbitMQ.Events;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FinanceApp.API.Services;

public sealed class NotificationOutboxOptions
{
    public bool Enabled { get; init; } = true;
    public int IntervalSeconds { get; init; } = 5;
    public int InitialDelaySeconds { get; init; } = 10;
    public int BatchSize { get; init; } = 50;
    public int MaxAttempts { get; init; } = 10;
    public string QueueName { get; init; } = "financeapp.notifications";
    public string RoutingKey { get; init; } = "notifications.created";
}

/// <summary>
/// Publishes <c>notification.created.v1</c> events for Hermes. The public payload is
/// rebuilt from the notification row, so an outbox entry can always be retried.
/// </summary>
public sealed class NotificationOutboxDispatcher : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly string[] DefaultChannels = { "telegram", "email" };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NotificationOutboxDispatcher> _logger;
    private readonly NotificationOutboxOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly SemaphoreSlim _runGate = new(1, 1);

    public NotificationOutboxDispatcher(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IOptions<NotificationOutboxOptions> options,
        ILogger<NotificationOutboxDispatcher> logger,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
        _delayAsync = delayAsync ?? ((delay, token) => Task.Delay(delay, token));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Notification outbox dispatcher is disabled by configuration.");
            return;
        }

        var initialDelay = TimeSpan.FromSeconds(Math.Max(0, _options.InitialDelaySeconds));
        if (initialDelay > TimeSpan.Zero)
        {
            try
            {
                await _delayAsync(initialDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.IntervalSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Notification outbox dispatch cycle failed unexpectedly.");
            }

            try
            {
                await _delayAsync(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal async Task<int> RunCycleAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            return 0;
        }

        if (!await _runGate.WaitAsync(0, cancellationToken))
        {
            return 0;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rabbitMq = scope.ServiceProvider.GetRequiredService<IRabbitMqService>();

            var pending = await context.NotificationOutbox
                .Include(e => e.Notification)
                    .ThenInclude(n => n.User)
                .Include(e => e.Notification)
                    .ThenInclude(n => n.Portfolio)
                .Include(e => e.Notification)
                    .ThenInclude(n => n.Stock)
                .Where(e => e.ProcessedAt == null && e.Attempts < _options.MaxAttempts)
                .OrderBy(e => e.Id)
                .Take(Math.Max(1, _options.BatchSize))
                .ToListAsync(cancellationToken);

            var published = 0;

            foreach (var entry in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var payload = BuildPayload(entry);
                    await rabbitMq.PublishOrderEventAsync(
                        _options.RoutingKey,
                        _options.QueueName,
                        payload,
                        cancellationToken);

                    entry.ProcessedAt = _timeProvider.GetUtcNow().UtcDateTime;
                    entry.LastError = null;
                    published++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    entry.Attempts++;
                    entry.LastError = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
                    _logger.LogWarning(
                        ex,
                        "Failed to publish notification event {EventId} for notification {NotificationId}; attempt {Attempts}.",
                        entry.EventId,
                        entry.NotificationId,
                        entry.Attempts);
                }
            }

            if (pending.Count > 0)
            {
                await context.SaveChangesAsync(cancellationToken);
            }

            return published;
        }
        finally
        {
            _runGate.Release();
        }
    }

    private static string BuildPayload(NotificationOutbox entry)
    {
        var notification = entry.Notification;
        NotificationMetadata? metadata = null;

        if (!string.IsNullOrWhiteSpace(notification.MetadataJson))
        {
            try
            {
                metadata = JsonSerializer.Deserialize<NotificationMetadata>(
                    notification.MetadataJson,
                    JsonOptions);
            }
            catch (JsonException)
            {
                // A broken metadata blob must not block delivery of the notification itself.
            }
        }

        var notificationEvent = new NotificationCreatedEvent(
            EventId: entry.EventId,
            NotificationId: notification.Id,
            UserId: notification.UserId,
            Email: notification.User?.Email,
            PortfolioId: notification.PortfolioId,
            PortfolioName: notification.Portfolio?.Name,
            Type: notification.Type,
            WatcherType: metadata?.WatcherType,
            WatcherId: notification.WatcherId,
            OrderId: notification.OrderId,
            StockId: notification.StockId,
            Ticker: notification.Stock?.Ticker,
            StockName: notification.Stock?.Name,
            Side: metadata?.Side,
            TargetPrice: metadata?.TargetPrice,
            ReferenceValue: metadata?.ReferenceValue,
            CurrentPrice: metadata?.CurrentPrice,
            TriggeredValue: metadata?.TriggeredValue,
            Title: notification.Title,
            Message: notification.Message,
            CreatedAt: notification.CreatedAt,
            Channels: metadata?.Channels is { Length: > 0 } channels ? channels : DefaultChannels);

        return JsonSerializer.Serialize(notificationEvent, JsonOptions);
    }
}
