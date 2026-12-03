using Microsoft.Extensions.Options;

namespace FinanceApp.API.Services;

/// <summary>
/// Runs watcher evaluation on a fixed interval. Actual evaluation lives in
/// <see cref="WatcherEvaluationService"/> so it can be tested without a host.
/// </summary>
public sealed class WatcherEvaluationHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WatcherEvaluationHostedService> _logger;
    private readonly WatcherEvaluationOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;

    public WatcherEvaluationHostedService(
        IServiceScopeFactory scopeFactory,
        IOptions<WatcherEvaluationOptions> options,
        ILogger<WatcherEvaluationHostedService> logger,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
        _delayAsync = delayAsync ?? ((delay, token) => Task.Delay(delay, token));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Watcher evaluation is disabled by configuration.");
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
                using var scope = _scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<IWatcherEvaluationService>();
                await service.RunCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Watcher evaluation cycle failed unexpectedly.");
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
}
