using System.Security.Claims;
using System.Text.Json;
using FinanceApp.API.Controllers;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Core.Models.RabbitMQ.Events;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceApp.Core.Tests;

public class WatcherTests
{
    private static readonly IWatcherEvaluator[] Evaluators =
    [
        new PriceTargetWatcherEvaluator(),
        new DrawdownPercentWatcherEvaluator(),
        new DailyChangePercentWatcherEvaluator(),
    ];

    [Fact]
    public void PriceTarget_Buy_TriggersWhenPriceIsAtOrBelowTarget()
    {
        var evaluator = new PriceTargetWatcherEvaluator();
        var watcher = new PriceWatcher
        {
            Type = PriceTargetWatcherEvaluator.TypeName,
            ParametersJson = """{"side":"Buy","targetPrice":150}""",
        };
        var stock = new Stock { Ticker = "AAPL", CurrentPrice = 149m };

        var result = evaluator.Evaluate(
            new WatcherEvaluationContext(watcher, stock, null, DateTime.UtcNow));

        Assert.True(result.Triggered);
        Assert.Equal(150m, result.ReferenceValue);
        Assert.Contains("≤", result.Message);
    }

    [Fact]
    public void PriceTarget_Buy_DoesNotTriggerAboveTarget()
    {
        var evaluator = new PriceTargetWatcherEvaluator();
        var watcher = new PriceWatcher
        {
            Type = PriceTargetWatcherEvaluator.TypeName,
            ParametersJson = """{"side":"Buy","targetPrice":150}""",
        };
        var stock = new Stock { Ticker = "AAPL", CurrentPrice = 150.01m };

        var result = evaluator.Evaluate(
            new WatcherEvaluationContext(watcher, stock, null, DateTime.UtcNow));

        Assert.False(result.Triggered);
    }

    [Fact]
    public void PriceTarget_BuyAbove_TriggersWhenPriceIsAtOrAboveTarget()
    {
        var evaluator = new PriceTargetWatcherEvaluator();
        var watcher = new PriceWatcher
        {
            Type = PriceTargetWatcherEvaluator.TypeName,
            ParametersJson = """{"side":"Buy","targetPrice":150,"direction":"Above"}""",
        };
        var stock = new Stock { Ticker = "AAPL", CurrentPrice = 150m };

        var result = evaluator.Evaluate(
            new WatcherEvaluationContext(watcher, stock, null, DateTime.UtcNow));

        Assert.True(result.Triggered);
        Assert.Contains("≥", result.Message);
    }

    [Fact]
    public void PriceTarget_BuyAbove_DoesNotTriggerBelowTarget()
    {
        var evaluator = new PriceTargetWatcherEvaluator();
        var watcher = new PriceWatcher
        {
            Type = PriceTargetWatcherEvaluator.TypeName,
            ParametersJson = """{"side":"Buy","targetPrice":150,"direction":"Above"}""",
        };
        var stock = new Stock { Ticker = "AAPL", CurrentPrice = 149.99m };

        var result = evaluator.Evaluate(
            new WatcherEvaluationContext(watcher, stock, null, DateTime.UtcNow));

        Assert.False(result.Triggered);
    }

    [Fact]
    public void PriceTarget_RejectsUnknownDirection()
    {
        var evaluator = new PriceTargetWatcherEvaluator();
        var watcher = new PriceWatcher
        {
            Type = PriceTargetWatcherEvaluator.TypeName,
            ParametersJson = """{"side":"Buy","targetPrice":150,"direction":"Sideways"}""",
        };

        var validation = evaluator.Validate(watcher, null);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public void DrawdownPercent_TriggersAtTenPercentBelowAverageBuyPrice()
    {
        var evaluator = new DrawdownPercentWatcherEvaluator();
        var watcher = new PriceWatcher
        {
            Type = DrawdownPercentWatcherEvaluator.TypeName,
            ParametersJson = """{"thresholdPercent":10,"referenceType":"AverageBuyPrice"}""",
        };
        var position = new PortfolioItem { StockId = 1, Quantity = 10m, BuyPrice = 100m };

        var atThreshold = evaluator.Evaluate(
            new WatcherEvaluationContext(
                watcher,
                new Stock { Ticker = "AAPL", CurrentPrice = 90m },
                position,
                DateTime.UtcNow));

        Assert.True(atThreshold.Triggered);
        Assert.Equal(100m, atThreshold.ReferenceValue);
        Assert.Equal(10m, atThreshold.TriggeredValue);

        var aboveThreshold = evaluator.Evaluate(
            new WatcherEvaluationContext(
                watcher,
                new Stock { Ticker = "AAPL", CurrentPrice = 90.01m },
                position,
                DateTime.UtcNow));

        Assert.False(aboveThreshold.Triggered);
    }

    [Fact]
    public void DrawdownPercent_RequiresPositionForAverageBuyPrice()
    {
        var evaluator = new DrawdownPercentWatcherEvaluator();
        var watcher = new PriceWatcher
        {
            Type = DrawdownPercentWatcherEvaluator.TypeName,
            ParametersJson = """{"thresholdPercent":10,"referenceType":"AverageBuyPrice"}""",
        };

        var validation = evaluator.Validate(watcher, null);

        Assert.False(validation.IsValid);
    }

    [Fact]
    public async Task EvaluationService_TriggersOnce_AndCreatesNotificationAndOutbox()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 10m);
        context.PriceWatchers.Add(new PriceWatcher
        {
            Id = 1,
            PortfolioId = 1,
            StockId = 1,
            Type = DrawdownPercentWatcherEvaluator.TypeName,
            ParametersJson = """{"thresholdPercent":10,"referenceType":"AverageBuyPrice"}""",
            Status = WatcherStatus.Active,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var service = CreateService(context);
        var first = await service.RunCycleAsync();

        Assert.Equal(1, first.Triggered);
        var watcher = await context.PriceWatchers.SingleAsync();
        Assert.Equal(WatcherStatus.Triggered, watcher.Status);
        Assert.Equal(1, watcher.TriggerCount);
        Assert.Equal(90m, watcher.TriggeredPrice);

        var notification = await context.Notifications.SingleAsync();
        Assert.Equal("watcher_drawdown", notification.Type);
        Assert.Equal(1, notification.WatcherId);
        Assert.Contains("10", notification.Message);

        var outbox = await context.NotificationOutbox.SingleAsync();
        Assert.Equal(notification.Id, outbox.NotificationId);
        Assert.Equal("notification.created.v1", outbox.EventType);

        var second = await service.RunCycleAsync();
        Assert.Equal(0, second.Triggered);
        Assert.Equal(1, await context.Notifications.CountAsync());
    }

    [Fact]
    public async Task EvaluationService_AfterManualReset_CanTriggerAgain()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 10m);
        context.PriceWatchers.Add(new PriceWatcher
        {
            Id = 1,
            PortfolioId = 1,
            StockId = 1,
            Type = DrawdownPercentWatcherEvaluator.TypeName,
            ParametersJson = """{"thresholdPercent":10,"referenceType":"AverageBuyPrice"}""",
            Status = WatcherStatus.Active,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var service = CreateService(context);
        await service.RunCycleAsync();

        var watcher = await context.PriceWatchers.SingleAsync();
        watcher.Status = WatcherStatus.Active;
        watcher.TriggeredAt = null;
        watcher.TriggeredPrice = null;
        watcher.TriggeredValue = null;
        await context.SaveChangesAsync();

        var second = await service.RunCycleAsync();

        Assert.Equal(1, second.Triggered);
        Assert.Equal(2, await context.Notifications.CountAsync());
        Assert.Equal(2, (await context.PriceWatchers.SingleAsync()).TriggerCount);
    }

    [Fact]
    public async Task EvaluationService_PausesSellWatcherWhenPositionDisappears()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 0m);
        context.PriceWatchers.Add(new PriceWatcher
        {
            Id = 1,
            PortfolioId = 1,
            StockId = 1,
            Type = PriceTargetWatcherEvaluator.TypeName,
            ParametersJson = """{"side":"Sell","targetPrice":120}""",
            Status = WatcherStatus.Active,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var service = CreateService(context);
        var result = await service.RunCycleAsync();

        Assert.Equal(1, result.Paused);
        Assert.Equal(WatcherStatus.Paused, (await context.PriceWatchers.SingleAsync()).Status);
        Assert.Empty(await context.Notifications.ToListAsync());
    }

    [Fact]
    public async Task NotificationService_DeduplicatesByDedupKey()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 10m);
        await context.SaveChangesAsync();

        var service = new NotificationService(context, TimeProvider.System);
        var draft = new NotificationDraft(
            1, 1, 1, null, null, "test", "test:1", "Title", "Message");

        var first = await service.CreateAsync(draft);
        var second = await service.CreateAsync(draft);

        Assert.NotNull(first);
        Assert.Null(second);
        Assert.Equal(1, await context.Notifications.CountAsync());
        Assert.Equal(1, await context.NotificationOutbox.CountAsync());
    }

    [Fact]
    public async Task WatchersController_DoesNotExposeAnotherUsersPortfolio()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 10m);
        context.PriceWatchers.Add(new PriceWatcher
        {
            Id = 1,
            PortfolioId = 1,
            StockId = 1,
            Type = PriceTargetWatcherEvaluator.TypeName,
            ParametersJson = """{"side":"Buy","targetPrice":100}""",
            Status = WatcherStatus.Active,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId: 2);
        var result = await controller.GetAll(portfolioId: 1);

        Assert.IsType<NotFoundResult>(result.Result);
    }

    [Fact]
    public async Task WatchersController_RejectsSellWatcherWithoutPosition()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 0m);
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId: 1);
        var result = await controller.Create(
            portfolioId: 1,
            new CreateWatcherDto
            {
                StockId = 1,
                Type = PriceTargetWatcherEvaluator.TypeName,
                Parameters = System.Text.Json.JsonDocument
                    .Parse("""{"side":"Sell","targetPrice":120}""")
                    .RootElement.Clone(),
            });

        var badRequest = Assert.IsType<BadRequestObjectResult>(result.Result);
        Assert.Contains("позиции", badRequest.Value?.ToString());
    }

    [Fact]
    public async Task EvaluationService_SkipsDisabledWatcher()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 10m);
        context.PriceWatchers.Add(new PriceWatcher
        {
            Id = 1,
            PortfolioId = 1,
            StockId = 1,
            Type = DrawdownPercentWatcherEvaluator.TypeName,
            ParametersJson = """{"thresholdPercent":10,"referenceType":"AverageBuyPrice"}""",
            Status = WatcherStatus.Active,
            IsEnabled = false,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var result = await CreateService(context).RunCycleAsync();

        Assert.Equal(0, result.Selected);
        Assert.Equal(0, result.Triggered);
        Assert.Empty(await context.Notifications.ToListAsync());
        Assert.Equal(WatcherStatus.Active, (await context.PriceWatchers.SingleAsync()).Status);
    }

    [Fact]
    public async Task EvaluationService_UsesFreshestSameIsinQuote()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 0m);
        await context.SaveChangesAsync();

        var own = await context.Stocks.SingleAsync(s => s.Id == 1);
        own.CurrentPrice = 90m;
        own.CurrentPriceIsDelayed = false;
        own.CurrentPriceAt = DateTime.UtcNow.AddMinutes(-10);

        context.Stocks.Add(new Stock
        {
            Id = 2,
            Ticker = "AAPL.DE",
            Isin = "US0378331005",
            Name = "Apple Frankfurt",
            CommonName = "Apple",
            Exchange = StockExchanges.Frankfurt,
            CurrentPrice = 80m,
            CurrentPriceAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            CurrentPriceIsDelayed = true,
        });

        context.PriceWatchers.Add(new PriceWatcher
        {
            Id = 1,
            PortfolioId = 1,
            StockId = 1,
            Type = PriceTargetWatcherEvaluator.TypeName,
            ParametersJson = """{"side":"Buy","targetPrice":85}""",
            Status = WatcherStatus.Active,
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var result = await CreateService(context).RunCycleAsync();

        Assert.Equal(1, result.Triggered);
        var watcher = await context.PriceWatchers.SingleAsync();
        Assert.Equal(WatcherStatus.Triggered, watcher.Status);
        Assert.Equal(80m, watcher.TriggeredPrice);
    }

    [Fact]
    public void QuoteResolver_PrefersFresherDelayedQuoteOverOlderNonDelayedOne()
    {
        // Actual SanDisk case: the NASDAQ close is non-delayed but one day old,
        // while the Frankfurt quote is delayed but from the current session.
        var now = DateTime.UtcNow;
        var nyse = new Stock
        {
            Id = 641,
            Ticker = "SNDK",
            Isin = " us80004c2008 ",
            CurrentPrice = 85.86m,
            CurrentPriceIsDelayed = false,
            CurrentPriceAt = now.AddHours(-13),
            UpdatedAt = now.AddHours(-13),
        };
        var frankfurt = new Stock
        {
            Id = 64,
            Ticker = "BW9.F",
            Isin = "US80004C2008",
            CurrentPrice = 83.50m,
            CurrentPriceIsDelayed = true,
            CurrentPriceAt = now,
            UpdatedAt = now,
        };

        var quotes = WatcherQuoteResolver.Resolve([nyse], [nyse, frankfurt]);

        var quote = quotes[641];
        Assert.Equal(83.50m, quote.Price);
        Assert.Equal("BW9.F", quote.Ticker);
        Assert.True(quote.IsCrossListing);
        Assert.True(quote.IsDelayed);
    }

    [Fact]
    public void QuoteResolver_PrefersNonDelayedListingWhenTimestampsMatch()
    {
        var now = DateTime.UtcNow;
        var own = new Stock
        {
            Id = 1,
            Ticker = "AAPL",
            Isin = "US0378331005",
            CurrentPrice = 90m,
            CurrentPriceIsDelayed = true,
            CurrentPriceAt = now,
            UpdatedAt = now,
        };
        var sibling = new Stock
        {
            Id = 2,
            Ticker = "AAPL.DE",
            Isin = "US0378331005",
            CurrentPrice = 80m,
            CurrentPriceIsDelayed = false,
            CurrentPriceAt = now,
            UpdatedAt = now,
        };

        var quotes = WatcherQuoteResolver.Resolve([own], [own, sibling]);

        var quote = quotes[1];
        Assert.Equal(80m, quote.Price);
        Assert.Equal("AAPL.DE", quote.Ticker);
        Assert.True(quote.IsCrossListing);
        Assert.False(quote.IsDelayed);
    }

    [Fact]
    public async Task WatchersController_SaveBlock_CreatesEnabledAndSkipsDisabledNewSlots()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 10m);
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId: 1);
        var result = await controller.SaveBlock(portfolioId: 1, new SaveWatcherBlockDto
        {
            StockId = 1,
            Conditions =
            [
                new SaveWatcherConditionDto
                {
                    Type = PriceTargetWatcherEvaluator.TypeName,
                    IsEnabled = true,
                    Parameters = Json("""{"side":"Buy","targetPrice":120}"""),
                },
                new SaveWatcherConditionDto
                {
                    Type = DrawdownPercentWatcherEvaluator.TypeName,
                    IsEnabled = false,
                    Parameters = Json("""{"thresholdPercent":10,"referenceType":"FixedPrice","referencePrice":100}"""),
                },
            ],
        });

        Assert.IsType<OkObjectResult>(result.Result);
        var watcher = Assert.Single(await context.PriceWatchers.ToListAsync());
        Assert.Equal(PriceTargetWatcherEvaluator.TypeName, watcher.Type);
        Assert.True(watcher.IsEnabled);
    }

    [Fact]
    public async Task WatchersController_SaveBlock_DisablesExistingConditionWithoutDeletingIt()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 10m);
        context.PriceWatchers.Add(new PriceWatcher
        {
            Id = 5,
            PortfolioId = 1,
            StockId = 1,
            Type = PriceTargetWatcherEvaluator.TypeName,
            ParametersJson = """{"side":"Buy","targetPrice":120}""",
            Status = WatcherStatus.Active,
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId: 1);
        var result = await controller.SaveBlock(portfolioId: 1, new SaveWatcherBlockDto
        {
            StockId = 1,
            Conditions =
            [
                new SaveWatcherConditionDto
                {
                    Id = 5,
                    Type = PriceTargetWatcherEvaluator.TypeName,
                    IsEnabled = false,
                    Parameters = Json("""{"side":"Buy","targetPrice":120}"""),
                },
            ],
        });

        Assert.IsType<OkObjectResult>(result.Result);
        var watcher = await context.PriceWatchers.SingleAsync();
        Assert.False(watcher.IsEnabled);
        Assert.Equal(PriceTargetWatcherEvaluator.TypeName, watcher.Type);
    }

    [Fact]
    public async Task OrderEventNotification_IsCreatedOncePerOrderAndEventType()
    {
        await using var context = CreateContext();
        SeedPortfolio(context, currentPrice: 90m, buyPrice: 100m, quantity: 10m);
        await context.SaveChangesAsync();

        var service = new NotificationService(context, TimeProvider.System);
        var orderEvent = new OrderExecutedEvent(
            Guid.NewGuid(),
            OrderId: 7,
            PortfolioId: 1,
            UserId: 1,
            StockId: 1,
            Ticker: "AAPL",
            StockName: "Apple",
            Side: OrderSide.Buy,
            Kind: OrderKind.Limit,
            Quantity: 2m,
            FillPrice: 95m,
            Total: 190m,
            ExecutedAt: DateTime.UtcNow,
            Source: OrderExecutionSource.Automatic,
            TriggerReason: "Limit reached.");

        var first = await service.CreateOrderEventNotificationAsync(
            orderEvent, OrderExecutionService.OrderExecutedEventType);
        var second = await service.CreateOrderEventNotificationAsync(
            orderEvent, OrderExecutionService.OrderExecutedEventType);

        Assert.NotNull(first);
        Assert.Null(second);
        Assert.Equal("order_executed", first.Type);
        Assert.Equal(7, first.OrderId);
        Assert.Contains("исполнен", first.Title);
        Assert.Equal(1, await context.Notifications.CountAsync());
        Assert.Equal(1, await context.NotificationOutbox.CountAsync());
    }

    private static JsonElement Json(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;

        return new AppDbContext(options);
    }

    private static void SeedPortfolio(
        AppDbContext context,
        decimal currentPrice,
        decimal buyPrice,
        decimal quantity)
    {
        context.Users.Add(new User
        {
            Id = 1,
            Username = "user",
            NormalizedUsername = "USER",
            Email = "user@example.com",
            NormalizedEmail = "USER@EXAMPLE.COM",
            CreatedAt = DateTime.UtcNow,
        });
        context.Portfolios.Add(new Portfolio
        {
            Id = 1,
            Name = "Main",
            UserId = 1,
            CreatedAt = DateTime.UtcNow,
        });
        context.Stocks.Add(new Stock
        {
            Id = 1,
            Ticker = "AAPL",
            Isin = "US0378331005",
            Name = "Apple",
            CommonName = "Apple",
            Exchange = StockExchanges.Nasdaq,
            CurrentPrice = currentPrice,
            CurrentPriceAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        if (quantity > 0m)
        {
            context.PortfolioItems.Add(new PortfolioItem
            {
                Id = 1,
                PortfolioId = 1,
                StockId = 1,
                Quantity = quantity,
                BuyPrice = buyPrice,
                BoughtAt = DateTime.UtcNow.AddDays(-30),
            });
        }
    }

    private static WatcherEvaluationService CreateService(AppDbContext context) =>
        new(
            context,
            Evaluators,
            new NotificationService(context, TimeProvider.System),
            TimeProvider.System,
            Options.Create(new WatcherEvaluationOptions { RequireTradingSession = false }),
            NullLogger<WatcherEvaluationService>.Instance);

    private static WatchersController CreateController(AppDbContext context, int userId) =>
        new(context, Evaluators, TimeProvider.System)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                    ], "TestAuth")),
                },
            },
        };
}
