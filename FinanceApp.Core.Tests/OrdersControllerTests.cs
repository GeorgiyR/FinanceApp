using System.Security.Claims;
using System.Text.Json;
using FinanceApp.API.Controllers;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceApp.Core.Tests;

public class OrdersControllerTests
{
    [Fact]
    public async Task Update_ExecutedBuyOrder_MarksExecutedWithoutCreatingTransaction()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 10,
            Ticker = "AAPL",
            Isin = " us0378331005 ",
            Name = "Apple",
            CommonName = "Apple",
            Exchange = StockExchanges.Nyse,
            CurrentPrice = 100m,
            UpdatedAt = DateTime.UtcNow,
        });
        context.Orders.Add(new Order
        {
            Id = 100,
            PortfolioId = 1,
            StockId = 10,
            Side = OrderSide.Buy,
            Kind = OrderKind.Limit,
            Status = OrderStatus.Pending,
            Quantity = 2.5m,
            Price = 123.45m,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var dto = new UpdateOrderDto
        {
            Type = OrderSide.Buy,
            Status = OrderStatus.Executed,
            Quantity = 2.5m,
            Price = 123.45m,
        };

        var result = await controller.Update(1, 100, dto);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.IsType<OrderDto>(ok.Value);

        // Transactions are entered by the user and drive the orders; executing an
        // order must not create a booking or change positions on its own.
        Assert.Empty(await context.Transactions.ToListAsync());
        Assert.Empty(await context.PortfolioItems.ToListAsync());

        var order = await context.Orders.SingleAsync();
        Assert.Equal(OrderStatus.Executed, order.Status);
        Assert.Equal(OrderExecutionSource.Manual, order.ExecutionSource);
    }

    [Fact]
    public async Task Update_ExecutedOrder_IsNotExecutedTwice()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 10,
            Ticker = "AAPL",
            Name = "Apple",
            CommonName = "Apple",
            Exchange = StockExchanges.Nyse,
            CurrentPrice = 100m,
            UpdatedAt = DateTime.UtcNow,
        });
        context.Orders.Add(new Order
        {
            Id = 100,
            PortfolioId = 1,
            StockId = 10,
            Side = OrderSide.Buy,
            Kind = OrderKind.Limit,
            Status = OrderStatus.Pending,
            Quantity = 2.5m,
            Price = 123.45m,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var dto = new UpdateOrderDto
        {
            Status = OrderStatus.Executed,
            Quantity = 2.5m,
            Price = 123.45m,
        };

        await controller.Update(1, 100, dto);
        var second = await controller.Update(1, 100, dto);

        Assert.IsType<ConflictObjectResult>(second.Result);
        Assert.Empty(await context.Transactions.ToListAsync());
    }

    [Fact]
    public async Task Update_ExecutedSellOrder_MarksExecutedWithoutChangingPosition()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 2, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 11,
            Ticker = " NVDA ",
            Isin = "   ",
            Name = "NVIDIA",
            CommonName = "NVIDIA",
            Exchange = StockExchanges.Nyse,
            CurrentPrice = 100m,
            UpdatedAt = DateTime.UtcNow,
        });
        context.PortfolioItems.Add(new PortfolioItem
        {
            Id = 1,
            PortfolioId = 2,
            StockId = 11,
            Quantity = 4m,
            BuyPrice = 100m,
            BoughtAt = DateTime.UtcNow,
        });
        context.Orders.Add(new Order
        {
            Id = 101,
            PortfolioId = 2,
            StockId = 11,
            Side = OrderSide.Sell,
            Kind = OrderKind.Limit,
            Status = OrderStatus.Pending,
            Quantity = 1.25m,
            Price = 210.10m,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);

        var result = await controller.Update(2, 101, new UpdateOrderDto
        {
            Type = OrderSide.Sell,
            Status = OrderStatus.Executed,
            Quantity = 1.25m,
            Price = 210.10m,
        });

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.IsType<OrderDto>(ok.Value);

        Assert.Empty(await context.Transactions.ToListAsync());
        var item = await context.PortfolioItems.SingleAsync();
        Assert.Equal(4m, item.Quantity);
        Assert.Equal(100m, item.BuyPrice);
    }

    [Fact]
    public async Task Update_ExecutedBuyOrder_DoesNotCreatePositionButResetsPurchaseCandidate()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 3, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 12,
            Ticker = "MSFT",
            Name = "Microsoft",
            CommonName = "Microsoft",
            Exchange = StockExchanges.Nyse,
            CurrentPrice = 100m,
            TrackingStatus = StockTrackingStatus.Tracked,
            PurchaseCandidatePriority = StockPurchaseCandidatePriority.Candidate,
            UpdatedAt = DateTime.UtcNow,
        });
        context.Orders.Add(new Order
        {
            Id = 102,
            PortfolioId = 3,
            StockId = 12,
            Side = OrderSide.Buy,
            Kind = OrderKind.Limit,
            Status = OrderStatus.Pending,
            Quantity = 1.1m,
            Price = 222.22m,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.Update(3, 102, new UpdateOrderDto
        {
            Type = OrderSide.Buy,
            Status = OrderStatus.Executed,
            Quantity = 1.1m,
            Price = 222.22m,
        });

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.IsType<OrderDto>(ok.Value);

        Assert.Equal(0, await context.PortfolioItems.CountAsync(x => x.PortfolioId == 3 && x.StockId == 12));
        var stock = await context.Stocks.AsNoTracking().SingleAsync(x => x.Id == 12);
        Assert.Equal(StockPurchaseCandidatePriority.None, stock.PurchaseCandidatePriority);
    }

    [Fact]
    public async Task Create_LegacyTypeOnly_CreatesLimitOrder()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 4, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 13,
            Ticker = "SAP",
            Name = "SAP",
            CommonName = "SAP",
            Exchange = StockExchanges.Frankfurt,
            CurrentPrice = 100m,
            UpdatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.Create(4, new CreateOrderDto
        {
            StockId = 13,
            Type = OrderSide.Buy,
            Quantity = 3m,
            Price = 95m,
        });

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<OrderDto>(ok.Value);
        Assert.Equal(OrderSide.Buy, dto.Side);
        Assert.Equal(OrderKind.Limit, dto.Kind);
        Assert.Equal(OrderStatus.Pending, dto.Status);
        Assert.Equal(3m, dto.Quantity);
    }

    [Fact]
    public async Task Create_MarketOrder_ExecutesImmediately()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 5, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 14,
            Ticker = "SAP",
            Name = "SAP",
            CommonName = "SAP",
            Exchange = StockExchanges.Frankfurt,
            CurrentPrice = 101.5m,
            UpdatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.Create(5, new CreateOrderDto
        {
            StockId = 14,
            Side = OrderSide.Buy,
            Kind = OrderKind.Market,
            Quantity = 2m,
        });

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<OrderDto>(ok.Value);
        Assert.Equal(OrderStatus.Executed, dto.Status);
        Assert.Equal(101.5m, dto.AverageFillPrice);

        var order = await context.Orders.SingleAsync(o => o.Id == dto.Id);
        Assert.Equal(OrderStatus.Executed, order.Status);
        Assert.Equal(101.5m, order.AverageFillPrice);
        Assert.Empty(await context.Transactions.ToListAsync());
        Assert.Single(await context.OrderEventsOutbox.ToListAsync());
    }

    [Fact]
    public async Task Create_StopLimitWithoutStopPrice_IsRejected()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 6, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 15,
            Ticker = "SAP",
            Name = "SAP",
            CommonName = "SAP",
            Exchange = StockExchanges.Frankfurt,
            CurrentPrice = 100m,
            UpdatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.Create(6, new CreateOrderDto
        {
            StockId = 15,
            Side = OrderSide.Buy,
            Kind = OrderKind.StopLimit,
            Quantity = 1m,
            Price = 100m,
        });

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    [Fact]
    public async Task CreateAndUpdate_Order_PersistsAndClearsExpiresAt()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 20, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 30,
            Ticker = "EXPIRE",
            Isin = "US0000000030",
            Name = "Expire Corp",
            CommonName = "Expire Corp",
            Exchange = StockExchanges.Nyse,
            CurrentPrice = 100m,
            UpdatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var expiresAt = new DateTime(2026, 12, 31, 18, 0, 0, DateTimeKind.Utc);

        var created = await controller.Create(20, new CreateOrderDto
        {
            StockId = 30,
            Side = OrderSide.Buy,
            Kind = OrderKind.Limit,
            Quantity = 1m,
            Price = 90m,
            ExpiresAt = expiresAt,
        });

        var ok = Assert.IsType<OkObjectResult>(created.Result);
        var dto = Assert.IsType<OrderDto>(ok.Value);
        Assert.Equal(expiresAt, dto.ExpiresAt);

        var order = await context.Orders.SingleAsync();
        Assert.Equal(expiresAt, order.ExpiresAt);

        var cleared = await controller.Update(20, order.Id, new UpdateOrderDto
        {
            Quantity = 1m,
            Price = 90m,
            ClearExpiresAt = true,
        });

        Assert.IsType<OkObjectResult>(cleared.Result);
        order = await context.Orders.SingleAsync();
        Assert.Null(order.ExpiresAt);
    }

    [Fact]
    public async Task Create_LimitBuyOrder_CreatesMatchingPriceWatcher()
    {
        await using var context = CreateContext();
        SeedWatcherScenario(context, portfolioId: 21, stockId: 31);

        var controller = CreateController(context, 1);
        var result = await controller.Create(21, new CreateOrderDto
        {
            StockId = 31,
            Side = OrderSide.Buy,
            Kind = OrderKind.Limit,
            Quantity = 2m,
            Price = 90m,
        });

        var order = Assert.IsType<OrderDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var watcher = await context.PriceWatchers.SingleAsync();
        Assert.Equal(PriceTargetWatcherEvaluator.TypeName, watcher.Type);
        Assert.Equal(WatcherStatus.Active, watcher.Status);
        Assert.Equal(90m, watcher.ReferenceValue);
        Assert.Contains($"#{order.Id}", watcher.Note);

        using var parameters = JsonDocument.Parse(watcher.ParametersJson);
        var root = parameters.RootElement;
        Assert.Equal("Buy", root.GetProperty("side").GetString());
        Assert.Equal(90m, root.GetProperty("targetPrice").GetDecimal());
        Assert.Equal(PriceTargetWatcherEvaluator.DirectionBelow, root.GetProperty("direction").GetString());
    }

    [Fact]
    public async Task Create_StopMarketBuyOrder_CreatesWatcherAboveStop()
    {
        await using var context = CreateContext();
        SeedWatcherScenario(context, portfolioId: 22, stockId: 32);

        var controller = CreateController(context, 1);
        var result = await controller.Create(22, new CreateOrderDto
        {
            StockId = 32,
            Side = OrderSide.Buy,
            Kind = OrderKind.StopMarket,
            Quantity = 1m,
            StopPrice = 110m,
        });

        Assert.IsType<OkObjectResult>(result.Result);
        var watcher = await context.PriceWatchers.SingleAsync();
        Assert.Equal(110m, watcher.ReferenceValue);

        using var parameters = JsonDocument.Parse(watcher.ParametersJson);
        Assert.Equal(
            PriceTargetWatcherEvaluator.DirectionAbove,
            parameters.RootElement.GetProperty("direction").GetString());
    }

    [Fact]
    public async Task Create_TakeProfitSellOrder_CreatesWatcherAboveTarget()
    {
        await using var context = CreateContext();
        SeedWatcherScenario(context, portfolioId: 23, stockId: 33);

        var controller = CreateController(context, 1);
        var result = await controller.Create(23, new CreateOrderDto
        {
            StockId = 33,
            Side = OrderSide.Sell,
            Kind = OrderKind.TakeProfit,
            Quantity = 1m,
            TakeProfitPrice = 120m,
            Price = 120m,
        });

        Assert.IsType<OkObjectResult>(result.Result);
        var watcher = await context.PriceWatchers.SingleAsync();
        Assert.Equal(120m, watcher.ReferenceValue);

        using var parameters = JsonDocument.Parse(watcher.ParametersJson);
        Assert.Equal(
            PriceTargetWatcherEvaluator.DirectionAbove,
            parameters.RootElement.GetProperty("direction").GetString());
    }

    [Fact]
    public async Task Create_MarketOrder_DoesNotCreateWatcher()
    {
        await using var context = CreateContext();
        SeedWatcherScenario(context, portfolioId: 24, stockId: 34);

        var controller = CreateController(context, 1);
        var result = await controller.Create(24, new CreateOrderDto
        {
            StockId = 34,
            Side = OrderSide.Buy,
            Kind = OrderKind.Market,
            Quantity = 1m,
        });

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Empty(await context.PriceWatchers.ToListAsync());
    }

    [Fact]
    public async Task Create_TrailingStopOrder_DoesNotCreateWatcher()
    {
        await using var context = CreateContext();
        SeedWatcherScenario(context, portfolioId: 25, stockId: 35);

        var controller = CreateController(context, 1);
        var result = await controller.Create(25, new CreateOrderDto
        {
            StockId = 35,
            Side = OrderSide.Sell,
            Kind = OrderKind.TrailingStop,
            Quantity = 1m,
            TrailPercent = 5m,
        });

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Empty(await context.PriceWatchers.ToListAsync());
    }

    private static void SeedWatcherScenario(AppDbContext context, int portfolioId, int stockId)
    {
        context.Portfolios.Add(new Portfolio
        {
            Id = portfolioId,
            Name = "Main",
            UserId = 1,
            CreatedAt = DateTime.UtcNow,
        });
        context.Stocks.Add(new Stock
        {
            Id = stockId,
            Ticker = $"W{stockId}",
            Isin = $"US{stockId:D10}",
            Name = $"Watcher {stockId}",
            CommonName = $"Watcher {stockId}",
            Exchange = StockExchanges.Nyse,
            CurrentPrice = 100m,
            UpdatedAt = DateTime.UtcNow,
        });
        context.SaveChanges();
    }

    [Fact]
    public async Task Cancel_PendingOrder_MarksCancelled()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 7, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 16,
            Ticker = "SAP",
            Name = "SAP",
            CommonName = "SAP",
            Exchange = StockExchanges.Frankfurt,
            CurrentPrice = 100m,
            UpdatedAt = DateTime.UtcNow,
        });
        context.Orders.Add(new Order
        {
            Id = 200,
            PortfolioId = 7,
            StockId = 16,
            Side = OrderSide.Buy,
            Kind = OrderKind.Limit,
            Status = OrderStatus.Pending,
            Quantity = 1m,
            Price = 90m,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.Cancel(7, 200);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<OrderDto>(ok.Value);
        Assert.Equal(OrderStatus.Cancelled, dto.Status);
        Assert.NotNull(dto.CancelledAt);
    }

    [Fact]
    public async Task Update_ExecutedSellOrder_RecalculatesRemainingAverageBuyPriceWithFifo()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 9, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 19,
            Ticker = "FIFO2",
            Isin = "US0000000019",
            Name = "Fifo Two",
            CommonName = "Fifo Two",
            Exchange = StockExchanges.Nyse,
            CurrentPrice = 300m,
            UpdatedAt = DateTime.UtcNow,
        });
        context.Transactions.AddRange(
            new Transaction
            {
                Id = 401,
                PortfolioId = 9,
                StockId = 19,
                Type = TransactionType.Buy,
                Amount = 400m,
                SignedAmount = TransactionDirection.DeriveSignedAmount(TransactionType.Buy, 400m),
                Quantity = 4m,
                UnitPrice = 100m,
                CreatedAt = new DateTime(2025, 1, 1),
            },
            new Transaction
            {
                Id = 402,
                PortfolioId = 9,
                StockId = 19,
                Type = TransactionType.Buy,
                Amount = 800m,
                SignedAmount = TransactionDirection.DeriveSignedAmount(TransactionType.Buy, 800m),
                Quantity = 4m,
                UnitPrice = 200m,
                CreatedAt = new DateTime(2026, 2, 1),
            },
            new Transaction
            {
                Id = 403,
                PortfolioId = 9,
                StockId = 19,
                OrderId = 301,
                Type = TransactionType.Sell,
                Amount = 1800m,
                SignedAmount = TransactionDirection.DeriveSignedAmount(TransactionType.Sell, 1800m),
                Quantity = 6m,
                UnitPrice = 300m,
                CreatedAt = new DateTime(2026, 3, 1),
            });
        context.Orders.Add(new Order
        {
            Id = 301,
            PortfolioId = 9,
            StockId = 19,
            Side = OrderSide.Sell,
            Kind = OrderKind.Market,
            Status = OrderStatus.Executed,
            Quantity = 6m,
            FilledQuantity = 6m,
            Price = 300m,
            AverageFillPrice = 300m,
            CreatedAt = new DateTime(2026, 3, 1),
            ExecutedAt = new DateTime(2026, 3, 1),
        });
        context.PortfolioItems.Add(new PortfolioItem
        {
            Id = 501,
            PortfolioId = 9,
            StockId = 19,
            Quantity = 2m,
            BuyPrice = 200m,
            BoughtAt = new DateTime(2026, 2, 1),
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.Update(9, 301, new UpdateOrderDto
        {
            Quantity = 2m,
            Price = 300m,
        });

        Assert.IsType<OkObjectResult>(result.Result);

        var item = await context.PortfolioItems.SingleAsync();
        Assert.Equal(6m, item.Quantity);
        // Selling only two shares consumes the first lot (4 x 100): 2 x 100 + 4 x 200 = 1000 / 6.
        Assert.Equal(1000m / 6m, item.BuyPrice);
    }

    [Fact]
    public async Task Update_ExecutedOrder_CorrectsQuantityPriceAndLinkedTransaction()
    {
        await using var context = CreateContext();
        context.Portfolios.Add(new Portfolio { Id = 8, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock
        {
            Id = 18,
            Ticker = "HPQ",
            Name = "HP",
            CommonName = "HP",
            Exchange = StockExchanges.Nyse,
            CurrentPrice = 110m,
            UpdatedAt = DateTime.UtcNow,
        });
        context.Orders.Add(new Order
        {
            Id = 300,
            PortfolioId = 8,
            StockId = 18,
            Side = OrderSide.Buy,
            Kind = OrderKind.Limit,
            Status = OrderStatus.Executed,
            Quantity = 2m,
            FilledQuantity = 2m,
            Price = 100m,
            AverageFillPrice = 100m,
            CreatedAt = DateTime.UtcNow,
        });
        context.Transactions.Add(new Transaction
        {
            Id = 400,
            PortfolioId = 8,
            StockId = 18,
            OrderId = 300,
            Type = TransactionType.Buy,
            Amount = 200m,
            SignedAmount = TransactionDirection.DeriveSignedAmount(TransactionType.Buy, 200m),
            Quantity = 2m,
            UnitPrice = 100m,
            CreatedAt = DateTime.UtcNow,
        });
        context.PortfolioItems.Add(new PortfolioItem
        {
            Id = 500,
            PortfolioId = 8,
            StockId = 18,
            Quantity = 2m,
            BuyPrice = 100m,
            BoughtAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.Update(8, 300, new UpdateOrderDto
        {
            Quantity = 3m,
            Price = 110m,
        });

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<OrderDto>(ok.Value);
        Assert.Equal(OrderStatus.Executed, dto.Status);
        Assert.Equal(3m, dto.Quantity);
        Assert.Equal(110m, dto.AverageFillPrice);

        var order = await context.Orders.SingleAsync();
        Assert.Equal(OrderStatus.Executed, order.Status);
        Assert.Equal(3m, order.FilledQuantity);

        var transaction = await context.Transactions.SingleAsync();
        Assert.Equal(3m, transaction.Quantity);
        Assert.Equal(110m, transaction.UnitPrice);
        Assert.Equal(330m, transaction.Amount);
        Assert.Equal(TransactionDirection.DeriveSignedAmount(TransactionType.Buy, 330m), transaction.SignedAmount);

        var item = await context.PortfolioItems.SingleAsync();
        Assert.Equal(3m, item.Quantity);
        Assert.Equal(110m, item.BuyPrice);
    }

    [Fact]
    public async Task GetTrading_ComputesAverageBuyPriceAndSalesFromTransactions()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 1, Ticker = "AAPL", Isin = "US0378331005", Name = "Apple", CommonName = "Apple", Exchange = StockExchanges.Nasdaq, CurrentPrice = 140m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.AddRange(
            new Transaction { Id = 1, PortfolioId = 1, Type = TransactionType.Buy, Amount = 1000m, SignedAmount = -1000m, StockId = 1, Quantity = 10m, UnitPrice = 100m, CreatedAt = new DateTime(2025, 1, 1) },
            new Transaction { Id = 2, PortfolioId = 1, Type = TransactionType.Buy, Amount = 1200m, SignedAmount = -1200m, StockId = 1, Quantity = 10m, UnitPrice = 120m, CreatedAt = new DateTime(2025, 2, 1) },
            new Transaction { Id = 3, PortfolioId = 1, Type = TransactionType.Sell, Amount = 750m, SignedAmount = 750m, StockId = 1, Quantity = 5m, UnitPrice = 150m, CreatedAt = new DateTime(2025, 3, 2) },
            new Transaction { Id = 4, PortfolioId = 1, Type = TransactionType.Sell, Amount = 2100m, SignedAmount = 2100m, InstrumentCodeType = InstrumentCodeType.ISIN, InstrumentCode = "US0378331005", Quantity = 15m, UnitPrice = 140m, CreatedAt = new DateTime(2025, 4, 2) });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsAssignableFrom<IReadOnlyList<TradingStockDto>>(ok.Value).ToList();
        var item = Assert.Single(items);
        Assert.Equal("AAPL", item.Ticker);
        Assert.Equal(140m, item.CurrentPrice);
        Assert.Equal(2, item.SalesCount);
        // All shares were sold, so there is no remaining average buy price.
        Assert.Equal(0m, item.AverageBuyPrice);
        Assert.Equal(650m, item.TotalProfitLoss);
        Assert.Equal(0m, item.RemainingQuantity);
        var firstSale = Assert.Single(item.Sales, x => x.Date == new DateTime(2025, 3, 2));
        // FIFO: the first five shares come from the lot bought at 100.
        Assert.Equal(100m, firstSale.AverageBuyPrice);
        Assert.Equal(50m, firstSale.DifferencePerUnit);
        Assert.Equal(250m, firstSale.ProfitLoss);
        // The sale consumed the lot bought on 2025-01-01, so its purchase date is the earliest one.
        Assert.Equal(new DateTime(2025, 1, 1), firstSale.LastBuyAt);
        Assert.Equal(750m, firstSale.TotalPrice);
        var secondSale = Assert.Single(item.Sales, x => x.Date == new DateTime(2025, 4, 2));
        Assert.Equal(1700m / 15m, secondSale.AverageBuyPrice);
        Assert.Equal(400m, secondSale.ProfitLoss);
        Assert.Equal(new DateTime(2025, 1, 1), secondSale.LastBuyAt);
        Assert.Equal(2100m, secondSale.TotalPrice);

        Assert.Equal(2, item.Purchases.Count);
        var newestPurchase = item.Purchases[0];
        Assert.Equal(new DateTime(2025, 2, 1), newestPurchase.Date);
        Assert.Equal(10m, newestPurchase.Quantity);
        Assert.Equal(120m, newestPurchase.UnitPrice);
        // Remaining after the first sale: 20 bought minus 5 sold.
        Assert.Equal(15m, firstSale.RemainingQuantity);
        Assert.Equal(0m, secondSale.RemainingQuantity);
    }

    [Fact]
    public async Task GetTrading_IncludesPurchasesAndRunningRemainingQuantity()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 3, Ticker = "LEDGER", Isin = "US0000000003", Name = "Ledger Corp", CommonName = "Ledger Corp", Exchange = StockExchanges.Nyse, CurrentPrice = 160m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.AddRange(
            new Transaction { Id = 1, PortfolioId = 1, Type = TransactionType.Buy, Amount = 1000m, SignedAmount = -1000m, StockId = 3, Quantity = 10m, UnitPrice = 100m, CreatedAt = new DateTime(2025, 1, 1) },
            new Transaction { Id = 2, PortfolioId = 1, Type = TransactionType.Sell, Amount = 600m, SignedAmount = 600m, StockId = 3, Quantity = 4m, UnitPrice = 150m, CreatedAt = new DateTime(2025, 2, 1) },
            new Transaction { Id = 3, PortfolioId = 1, Type = TransactionType.Buy, Amount = 1200m, SignedAmount = -1200m, StockId = 3, Quantity = 10m, UnitPrice = 120m, CreatedAt = new DateTime(2025, 3, 1) },
            new Transaction { Id = 4, PortfolioId = 1, Type = TransactionType.Sell, Amount = 960m, SignedAmount = 960m, StockId = 3, Quantity = 6m, UnitPrice = 160m, CreatedAt = new DateTime(2025, 4, 1) });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var stock = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        Assert.Equal(2, stock.SalesCount);
        Assert.Equal(10m, stock.RemainingQuantity);
        // FIFO has consumed the 100 lot; only the 120 lot remains.
        Assert.Equal(120m, stock.AverageBuyPrice);
        Assert.Equal(560m, stock.TotalProfitLoss);

        // Purchases are returned newest first with their split-adjusted values.
        Assert.Equal(2, stock.Purchases.Count);
        Assert.Equal(new DateTime(2025, 3, 1), stock.Purchases[0].Date);
        Assert.Equal(10m, stock.Purchases[0].Quantity);
        Assert.Equal(120m, stock.Purchases[0].UnitPrice);
        Assert.Equal(new DateTime(2025, 1, 1), stock.Purchases[1].Date);
        Assert.Equal(10m, stock.Purchases[1].Quantity);
        Assert.Equal(100m, stock.Purchases[1].UnitPrice);

        // Each sale reports how many shares remain after it.
        var aprilSale = Assert.Single(stock.Sales, x => x.Date == new DateTime(2025, 4, 1));
        Assert.Equal(10m, aprilSale.RemainingQuantity);
        Assert.Equal(100m, aprilSale.AverageBuyPrice);
        Assert.Equal(360m, aprilSale.ProfitLoss);
        var februarySale = Assert.Single(stock.Sales, x => x.Date == new DateTime(2025, 2, 1));
        Assert.Equal(6m, februarySale.RemainingQuantity);
        Assert.Equal(200m, februarySale.ProfitLoss);
    }

    [Fact]
    public async Task GetTrading_IncludesBuyAdjustmentInAverageBuyPriceAndProfitLoss()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 1, Ticker = "AAPL", Isin = "US0378331005", Name = "Apple", CommonName = "Apple", Exchange = StockExchanges.Nasdaq, CurrentPrice = 140m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.AddRange(
            // 10 shares at 100 plus a 7.90 expense: the effective cost is 100.79 per share.
            new Transaction { Id = 1, PortfolioId = 1, Type = TransactionType.Buy, Amount = 1007.90m, SignedAmount = -1007.90m, StockId = 1, Quantity = 10m, UnitPrice = 100m, Commission = -7.90m, CreatedAt = new DateTime(2025, 1, 1) },
            new Transaction { Id = 2, PortfolioId = 1, Type = TransactionType.Sell, Amount = 1200m, SignedAmount = 1200m, StockId = 1, Quantity = 10m, UnitPrice = 120m, CreatedAt = new DateTime(2025, 2, 1) });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var item = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<TradingStockDto>>(ok.Value));
        // The whole position was sold, so no remaining average buy price is reported.
        Assert.Equal(0m, item.AverageBuyPrice);
        var sale = Assert.Single(item.Sales);
        Assert.Equal(100.79m, sale.AverageBuyPrice);
        Assert.Equal(19.21m, sale.DifferencePerUnit);
        // 1200 proceeds minus the adjusted cost of 1007.90.
        Assert.Equal(192.10m, sale.ProfitLoss);
        Assert.Equal(192.10m, item.TotalProfitLoss);
    }

    [Fact]
    public async Task GetTrading_UsesFifoCostBasisAcrossBuyLots()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 2, Ticker = "FIFO", Isin = "US0000000002", Name = "Fifo Corp", CommonName = "Fifo Corp", Exchange = StockExchanges.Nyse, CurrentPrice = 300m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.AddRange(
            new Transaction { Id = 1, PortfolioId = 1, Type = TransactionType.Buy, Amount = 400m, SignedAmount = -400m, StockId = 2, Quantity = 4m, UnitPrice = 100m, CreatedAt = new DateTime(2025, 1, 1) },
            new Transaction { Id = 2, PortfolioId = 1, Type = TransactionType.Buy, Amount = 800m, SignedAmount = -800m, StockId = 2, Quantity = 4m, UnitPrice = 200m, CreatedAt = new DateTime(2026, 2, 1) },
            new Transaction { Id = 3, PortfolioId = 1, Type = TransactionType.Sell, Amount = 1800m, SignedAmount = 1800m, StockId = 2, Quantity = 6m, UnitPrice = 300m, CreatedAt = new DateTime(2026, 3, 1) },
            new Transaction { Id = 4, PortfolioId = 1, Type = TransactionType.Sell, Amount = 600m, SignedAmount = 600m, StockId = 2, Quantity = 2m, UnitPrice = 300m, CreatedAt = new DateTime(2026, 4, 1) });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var stock = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        var firstSale = Assert.Single(stock.Sales, x => x.Date == new DateTime(2026, 3, 1));
        // 4 shares at 100 plus 2 shares at 200 => 800 / 6.
        Assert.Equal(800m / 6m, firstSale.AverageBuyPrice);
        Assert.Equal(1000m / 6m, firstSale.DifferencePerUnit);
        Assert.Equal(1000m, firstSale.ProfitLoss);
        // The package mixes two purchase dates; the earliest one is shown.
        Assert.Equal(new DateTime(2025, 1, 1), firstSale.LastBuyAt);

        var secondSale = Assert.Single(stock.Sales, x => x.Date == new DateTime(2026, 4, 1));
        // Only the two remaining shares bought at 200 are left.
        Assert.Equal(200m, secondSale.AverageBuyPrice);
        Assert.Equal(100m, secondSale.DifferencePerUnit);
        Assert.Equal(200m, secondSale.ProfitLoss);
        Assert.Equal(new DateTime(2026, 2, 1), secondSale.LastBuyAt);
        Assert.Equal(1200m, stock.TotalProfitLoss);
        Assert.Equal(0m, stock.RemainingQuantity);
    }

    [Fact]
    public async Task GetTrading_MergesTransactionsByIsin()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.AddRange(
            new Stock { Id = 20, Ticker = "NVDA", Isin = "US67066G1040", Name = "NVIDIA", CommonName = "NVIDIA", Exchange = StockExchanges.Nyse, CurrentPrice = 140m, UpdatedAt = DateTime.UtcNow },
            new Stock { Id = 21, Ticker = "NVD", Isin = "US67066G1040", Name = "NVIDIA", CommonName = "NVIDIA", Exchange = StockExchanges.Frankfurt, CurrentPrice = 140m, UpdatedAt = DateTime.UtcNow },
            new Stock { Id = 22, Ticker = "MSF", Isin = "US5949181045", Name = "Microsoft", CommonName = "Microsoft", Exchange = StockExchanges.Frankfurt, CurrentPrice = 200m, UpdatedAt = DateTime.UtcNow },
            new Stock { Id = 23, Ticker = "MSFT", Isin = "US5949181045", Name = "Microsoft", CommonName = "Microsoft", Exchange = StockExchanges.Nasdaq, CurrentPrice = 200m, UpdatedAt = DateTime.UtcNow },
            // No ISIN: transactions must still be grouped by StockId.
            new Stock { Id = 24, Ticker = "XYZ", Isin = "", Name = "Xyz Corp", CommonName = "Xyz Corp", Exchange = StockExchanges.Nyse, CurrentPrice = 60m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.AddRange(
            new Transaction { Id = 1, PortfolioId = 1, Type = TransactionType.Buy, Amount = 1000m, SignedAmount = -1000m, StockId = 20, Quantity = 10m, UnitPrice = 100m, CreatedAt = new DateTime(2025, 1, 1) },
            new Transaction { Id = 2, PortfolioId = 1, Type = TransactionType.Sell, Amount = 750m, SignedAmount = 750m, StockId = 21, Quantity = 5m, UnitPrice = 150m, CreatedAt = new DateTime(2025, 2, 1) },
            new Transaction { Id = 3, PortfolioId = 1, Type = TransactionType.Buy, Amount = 900m, SignedAmount = -900m, StockId = 22, Quantity = 5m, UnitPrice = 180m, CreatedAt = new DateTime(2024, 12, 1) },
            new Transaction { Id = 4, PortfolioId = 1, Type = TransactionType.Sell, Amount = 600m, SignedAmount = 600m, StockId = 23, Quantity = 3m, UnitPrice = 200m, CreatedAt = new DateTime(2025, 3, 1) },
            new Transaction { Id = 5, PortfolioId = 1, Type = TransactionType.Buy, Amount = 200m, SignedAmount = -200m, StockId = 24, Quantity = 4m, UnitPrice = 50m, CreatedAt = new DateTime(2025, 1, 1) },
            new Transaction { Id = 6, PortfolioId = 1, Type = TransactionType.Sell, Amount = 120m, SignedAmount = 120m, StockId = 24, Quantity = 2m, UnitPrice = 60m, CreatedAt = new DateTime(2025, 2, 1) });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsAssignableFrom<IReadOnlyList<TradingStockDto>>(ok.Value).ToList();
        Assert.Equal(3, items.Count);

        var nvidia = Assert.Single(items, x => x.Isin == "US67066G1040");
        Assert.Equal("NVD", nvidia.Ticker);
        Assert.Equal(1, nvidia.SalesCount);
        Assert.Equal(5m, nvidia.RemainingQuantity);
        Assert.Equal(100m, nvidia.AverageBuyPrice);
        Assert.Equal(250m, nvidia.TotalProfitLoss);
        Assert.Equal(100m, Assert.Single(nvidia.Sales).AverageBuyPrice);

        var microsoft = Assert.Single(items, x => x.Isin == "US5949181045");
        Assert.Equal(1, microsoft.SalesCount);
        Assert.Equal(2m, microsoft.RemainingQuantity);
        Assert.Equal(180m, microsoft.AverageBuyPrice);
        Assert.Equal(60m, microsoft.TotalProfitLoss);
        Assert.Equal(new DateTime(2024, 12, 1), Assert.Single(microsoft.Sales).LastBuyAt);

        var xyz = Assert.Single(items, x => x.StockId == 24);
        Assert.Equal(1, xyz.SalesCount);
        Assert.Equal(2m, xyz.RemainingQuantity);
        Assert.Equal(50m, xyz.AverageBuyPrice);
        Assert.Equal(20m, xyz.TotalProfitLoss);
    }

    [Fact]
    public async Task GetTrading_AppliesStockSplitsToAverageBuyPrice()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.AddRange(
            new Stock { Id = 30, Ticker = "SPL", Isin = "US0000000030", Name = "Split Corp", CommonName = "Split Corp", Exchange = StockExchanges.Nyse, CurrentPrice = 150m, UpdatedAt = DateTime.UtcNow },
            new Stock { Id = 31, Ticker = "TRF", Isin = "US0000000031", Name = "Transfer Corp", CommonName = "Transfer Corp", Exchange = StockExchanges.Nyse, CurrentPrice = 150m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.AddRange(
            new Transaction { Id = 1, PortfolioId = 1, Type = TransactionType.Buy, Amount = 4000m, SignedAmount = -4000m, StockId = 30, Quantity = 10m, UnitPrice = 400m, CreatedAt = new DateTime(2025, 1, 1) },
            new Transaction { Id = 2, PortfolioId = 1, Type = TransactionType.Sell, Amount = 1500m, SignedAmount = 1500m, StockId = 30, Quantity = 10m, UnitPrice = 150m, CreatedAt = new DateTime(2025, 4, 1) },
            new Transaction { Id = 3, PortfolioId = 1, Type = TransactionType.Buy, Amount = 2400m, SignedAmount = -2400m, StockId = 31, Quantity = 20m, UnitPrice = 120m, CreatedAt = new DateTime(2024, 12, 1) },
            new Transaction { Id = 4, PortfolioId = 1, Type = TransactionType.Sell, Amount = 750m, SignedAmount = 750m, StockId = 31, Quantity = 5m, UnitPrice = 150m, CreatedAt = new DateTime(2025, 4, 1) });
        context.StockSplits.AddRange(
            new StockSplit { Id = 1, StockId = 30, SplitDate = new DateTime(2025, 3, 1), Factor = 4m },
            // Split after the sale: the sale itself is converted into current units.
            new StockSplit { Id = 2, StockId = 31, SplitDate = new DateTime(2025, 6, 1), Factor = 2m });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsAssignableFrom<IReadOnlyList<TradingStockDto>>(ok.Value).ToList();

        var splitSale = Assert.Single(Assert.Single(items, x => x.StockId == 30).Sales);
        Assert.Equal(100m, splitSale.AverageBuyPrice);
        Assert.Equal(50m, splitSale.DifferencePerUnit);
        Assert.Equal(500m, splitSale.ProfitLoss);

        var transferSale = Assert.Single(Assert.Single(items, x => x.StockId == 31).Sales);
        Assert.Equal(75m, transferSale.UnitPrice);
        Assert.Equal(10m, transferSale.Quantity);
        // The pre-split buy at 120 becomes 60 per share after the 2:1 split.
        Assert.Equal(60m, transferSale.AverageBuyPrice);
        Assert.Equal(15m, transferSale.DifferencePerUnit);
        Assert.Equal(150m, transferSale.ProfitLoss);
    }

    [Fact]
    public async Task GetTrading_AppliesSeveralSplitsOfTheSameStock()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 40, Ticker = "MULTI", Isin = "US0000000040", Name = "Multi Split", CommonName = "Multi Split", Exchange = StockExchanges.Nyse, CurrentPrice = 75m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.AddRange(
            new Transaction { Id = 1, PortfolioId = 1, Type = TransactionType.Buy, Amount = 4000m, SignedAmount = -4000m, StockId = 40, Quantity = 10m, UnitPrice = 400m, CreatedAt = new DateTime(2025, 1, 1) },
            new Transaction { Id = 2, PortfolioId = 1, Type = TransactionType.Sell, Amount = 750m, SignedAmount = 750m, StockId = 40, Quantity = 10m, UnitPrice = 75m, CreatedAt = new DateTime(2025, 6, 1) });
        context.StockSplits.AddRange(
            new StockSplit { Id = 1, StockId = 40, SplitDate = new DateTime(2025, 3, 1), Factor = 4m },
            new StockSplit { Id = 2, StockId = 40, SplitDate = new DateTime(2025, 5, 1), Factor = 2m });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var item = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        var sale = Assert.Single(item.Sales);
        Assert.Equal(50m, sale.AverageBuyPrice);
        Assert.Equal(25m, sale.DifferencePerUnit);
        Assert.Equal(250m, sale.ProfitLoss);
    }

    [Fact]
    public async Task GetTrading_RestatesPreSplitPricesAndQuantityInCurrentUnits()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 50, Ticker = "OLD", Isin = "US0000000050", Name = "Old Split", CommonName = "Old Split", Exchange = StockExchanges.Nyse, CurrentPrice = 37.5m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.AddRange(
            new Transaction { Id = 1, PortfolioId = 1, Type = TransactionType.Buy, Amount = 4000m, SignedAmount = -4000m, StockId = 50, Quantity = 10m, UnitPrice = 400m, CreatedAt = new DateTime(2025, 1, 1) },
            new Transaction { Id = 2, PortfolioId = 1, Type = TransactionType.Sell, Amount = 1500m, SignedAmount = 1500m, StockId = 50, Quantity = 10m, UnitPrice = 150m, CreatedAt = new DateTime(2025, 2, 1) });
        context.StockSplits.Add(new StockSplit { Id = 1, StockId = 50, SplitDate = new DateTime(2025, 3, 1), Factor = 4m });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var stock = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        var sale = Assert.Single(stock.Sales);
        // The position is fully sold after the pre-split sale.
        Assert.Equal(0m, stock.AverageBuyPrice);
        Assert.Equal(100m, sale.AverageBuyPrice);
        Assert.Equal(37.5m, sale.UnitPrice);
        Assert.Equal(40m, sale.Quantity);
        Assert.Equal(-62.5m, sale.DifferencePerUnit);
        // Same economic result as (150 - 400) * 10 before the split.
        Assert.Equal(-2500m, sale.ProfitLoss);
    }

    [Fact]
    public async Task GetTrading_UsesTransactionTotalForProfitLoss()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 70, Ticker = "TOTAL", Isin = "US0000000070", Name = "Total Corp", CommonName = "Total Corp", Exchange = StockExchanges.Nyse, CurrentPrice = 150m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.AddRange(
            new Transaction
            {
                Id = 1,
                PortfolioId = 1,
                Type = TransactionType.Buy,
                Amount = 1000m,
                SignedAmount = -1000m,
                StockId = 70,
                Quantity = 10m,
                UnitPrice = 100m,
                CreatedAt = new DateTime(2025, 1, 1),
            },
            new Transaction
            {
                Id = 2,
                PortfolioId = 1,
                Type = TransactionType.Sell,
                Amount = 900m,
                SignedAmount = 900m,
                StockId = 70,
                Quantity = 5m,
                UnitPrice = 150m,
                CreatedAt = new DateTime(2025, 2, 2),
            });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var stock = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        var sale = Assert.Single(stock.Sales);
        Assert.Equal(900m, sale.TotalPrice);
        Assert.Equal(400m, sale.ProfitLoss);
        Assert.Equal(400m, stock.TotalProfitLoss);
    }

    [Fact]
    public async Task GetTrading_IgnoresOrdersAndNonTradeTransactions()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 80, Ticker = "MSFT", Isin = "US5949181045", Name = "Microsoft", CommonName = "Microsoft", Exchange = StockExchanges.Nasdaq, CurrentPrice = 500m, UpdatedAt = DateTime.UtcNow });
        context.Orders.Add(new Order
        {
            Id = 1,
            PortfolioId = 1,
            StockId = 80,
            Side = OrderSide.Buy,
            Kind = OrderKind.Limit,
            Status = OrderStatus.Executed,
            Quantity = 5m,
            FilledQuantity = 5m,
            Price = 400m,
            AverageFillPrice = 400m,
            CreatedAt = new DateTime(2026, 12, 5),
            ExecutedAt = new DateTime(2026, 12, 5),
            ExecutionSource = OrderExecutionSource.Automatic,
        });
        context.Transactions.AddRange(
            new Transaction { Id = 1, PortfolioId = 1, Type = TransactionType.Deposit, Amount = 1000m, SignedAmount = 1000m, CreatedAt = new DateTime(2026, 12, 1) },
            new Transaction { Id = 2, PortfolioId = 1, Type = TransactionType.Dividend, Amount = 10m, SignedAmount = 10m, StockId = 80, CreatedAt = new DateTime(2026, 12, 4) });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        // Only buy/sell transactions form trading. An executed order without a booking,
        // a deposit and a dividend must all be ignored.
        Assert.Empty(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
    }

    [Fact]
    public async Task GetTrading_ShowsBuySellTransactionsWithoutOrders()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 81, Ticker = "MSFT2", Isin = "US0000000081", Name = "Microsoft Linked", CommonName = "Microsoft Linked", Exchange = StockExchanges.Nasdaq, CurrentPrice = 500m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.AddRange(
            new Transaction { Id = 1, PortfolioId = 1, Type = TransactionType.Buy, Amount = 2000m, SignedAmount = -2000m, StockId = 81, Quantity = 5m, UnitPrice = 400m, CreatedAt = new DateTime(2026, 12, 5) },
            new Transaction { Id = 2, PortfolioId = 1, Type = TransactionType.Sell, Amount = 1000m, SignedAmount = 1000m, StockId = 81, Quantity = 2m, UnitPrice = 500m, CreatedAt = new DateTime(2026, 12, 6) });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var stock = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        Assert.Equal("MSFT2", stock.Ticker);
        Assert.Equal(400m, stock.AverageBuyPrice);
        Assert.Equal(3m, stock.RemainingQuantity);
        var sale = Assert.Single(stock.Sales);
        Assert.Equal(2m, sale.Quantity);
        Assert.Equal(400m, sale.AverageBuyPrice);
        Assert.Equal(200m, sale.ProfitLoss);
    }

    [Fact]
    public async Task GetTrading_IncludesBuyWithoutSale()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 90, Ticker = "HOLD", Isin = "US0000000090", Name = "Hold Corp", CommonName = "Hold Corp", Exchange = StockExchanges.Nyse, CurrentPrice = 120m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.Add(new Transaction
        {
            Id = 1,
            PortfolioId = 1,
            Type = TransactionType.Buy,
            Amount = 1000m,
            SignedAmount = -1000m,
            StockId = 90,
            Quantity = 10m,
            UnitPrice = 100m,
            CreatedAt = new DateTime(2025, 1, 1),
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var stock = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        Assert.Equal("HOLD", stock.Ticker);
        Assert.Equal(0, stock.SalesCount);
        Assert.Equal(10m, stock.RemainingQuantity);
        Assert.Equal(100m, stock.AverageBuyPrice);
        Assert.Equal(0m, stock.TotalProfitLoss);
        Assert.Empty(stock.Sales);

        var purchase = Assert.Single(stock.Purchases);
        Assert.Equal(new DateTime(2025, 1, 1), purchase.Date);
        Assert.Equal(10m, purchase.Quantity);
        Assert.Equal(100m, purchase.UnitPrice);
    }

    [Fact]
    public async Task GetTrading_IncludesPortfolioPositionWithoutTransactions()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 91, Ticker = "MANUAL", Isin = "US0000000091", Name = "Manual Corp", CommonName = "Manual Corp", Exchange = StockExchanges.Nyse, CurrentPrice = 75m, UpdatedAt = DateTime.UtcNow });
        context.PortfolioItems.Add(new PortfolioItem
        {
            PortfolioId = 1,
            StockId = 91,
            Quantity = 7m,
            BuyPrice = 50m,
            BoughtAt = new DateTime(2024, 5, 1),
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var stock = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        Assert.Equal("MANUAL", stock.Ticker);
        Assert.Equal(75m, stock.CurrentPrice);
        Assert.Equal(0, stock.SalesCount);
        Assert.Equal(7m, stock.RemainingQuantity);
        Assert.Equal(50m, stock.AverageBuyPrice);
        Assert.Equal(0m, stock.TotalProfitLoss);
        Assert.Empty(stock.Sales);

        var purchase = Assert.Single(stock.Purchases);
        Assert.Equal(new DateTime(2024, 5, 1), purchase.Date);
        Assert.Equal(7m, purchase.Quantity);
        Assert.Equal(50m, purchase.UnitPrice);
    }

    [Fact]
    public async Task GetTrading_DoesNotDuplicatePositionWithTransactions()
    {
        await using var context = CreateContext();
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = DateTime.UtcNow });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        context.Stocks.Add(new Stock { Id = 92, Ticker = "DUP", Isin = "US0000000092", Name = "Dup Corp", CommonName = "Dup Corp", Exchange = StockExchanges.Nyse, CurrentPrice = 120m, UpdatedAt = DateTime.UtcNow });
        context.Transactions.Add(new Transaction
        {
            Id = 1,
            PortfolioId = 1,
            Type = TransactionType.Buy,
            Amount = 1000m,
            SignedAmount = -1000m,
            StockId = 92,
            Quantity = 10m,
            UnitPrice = 100m,
            CreatedAt = new DateTime(2025, 1, 1),
        });
        context.PortfolioItems.Add(new PortfolioItem
        {
            PortfolioId = 1,
            StockId = 92,
            Quantity = 10m,
            BuyPrice = 100m,
            BoughtAt = new DateTime(2025, 1, 1),
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var stock = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        Assert.Equal(10m, stock.RemainingQuantity);
        Assert.Equal(100m, stock.AverageBuyPrice);
        Assert.Single(stock.Purchases);
    }

    [Fact]
    public async Task GetTrading_UsesFreshestQuoteFromAnotherListingWithSameIsin()
    {
        await using var context = CreateContext();
        var now = DateTime.UtcNow;
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = now });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = now });
        context.Stocks.AddRange(
            new Stock
            {
                Id = 44,
                Ticker = "12DA",
                Name = "Dell",
                CommonName = "Dell",
                Exchange = StockExchanges.Frankfurt,
                Isin = "US24703L2025",
                CurrentPrice = 317.80m,
                CurrentPriceAt = now.AddHours(-10),
                // Newer row update and the transaction listing: the old Trading
                // ordering picked this stale quote.
                UpdatedAt = now,
            },
            new Stock
            {
                Id = 22,
                Ticker = "DELL",
                Name = "Dell Technologies",
                CommonName = "Dell",
                Exchange = StockExchanges.Nyse,
                Isin = "US24703L2025",
                CurrentPrice = 337.86m,
                CurrentPriceAt = now,
                UpdatedAt = now.AddHours(-10),
            });
        context.Transactions.Add(new Transaction
        {
            Id = 1,
            PortfolioId = 1,
            Type = TransactionType.Buy,
            Amount = 3000m,
            SignedAmount = -3000m,
            StockId = 44,
            Quantity = 10m,
            UnitPrice = 300m,
            CreatedAt = new DateTime(2025, 1, 1),
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var stock = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        Assert.Equal("12DA", stock.Ticker);
        Assert.Equal(337.86m, stock.CurrentPrice);
        Assert.Equal(300m, stock.AverageBuyPrice);
        Assert.Equal(10m, stock.RemainingQuantity);
        Assert.Equal(0, stock.SalesCount);
    }

    [Fact]
    public async Task GetTrading_PositionWithoutTransactions_UsesFreshestQuoteFromAnotherListingWithSameIsin()
    {
        await using var context = CreateContext();
        var now = DateTime.UtcNow;
        context.Users.Add(new User { Id = 1, Username = "user", NormalizedUsername = "USER", Email = "user@example.com", NormalizedEmail = "USER@EXAMPLE.COM", CreatedAt = now });
        context.Portfolios.Add(new Portfolio { Id = 1, Name = "Main", UserId = 1, CreatedAt = now });
        context.Stocks.AddRange(
            new Stock
            {
                Id = 44,
                Ticker = "12DA",
                Name = "Dell",
                CommonName = "Dell",
                Exchange = StockExchanges.Frankfurt,
                Isin = "US24703L2025",
                CurrentPrice = 317.80m,
                CurrentPriceAt = now.AddHours(-10),
                UpdatedAt = now,
            },
            new Stock
            {
                Id = 22,
                Ticker = "DELL",
                Name = "Dell Technologies",
                CommonName = "Dell",
                Exchange = StockExchanges.Nyse,
                Isin = "US24703L2025",
                CurrentPrice = 337.86m,
                CurrentPriceAt = now,
                UpdatedAt = now.AddHours(-10),
            });
        context.PortfolioItems.Add(new PortfolioItem
        {
            PortfolioId = 1,
            StockId = 44,
            Quantity = 5m,
            BuyPrice = 300m,
            BoughtAt = now.AddDays(-30),
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context, 1);
        var result = await controller.GetTrading(1);

        var stock = Assert.Single(Assert.IsType<OkObjectResult>(result.Result).Value as IReadOnlyList<TradingStockDto> ?? []);
        Assert.Equal("12DA", stock.Ticker);
        Assert.Equal(337.86m, stock.CurrentPrice);
        Assert.Equal(5m, stock.RemainingQuantity);
        Assert.Equal(300m, stock.AverageBuyPrice);
    }

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;

        return new AppDbContext(options);
    }

    private static OrdersController CreateController(AppDbContext context, int userId)
    {
        var executionService = new OrderExecutionService(context, TimeProvider.System);
        return new OrdersController(context, executionService, TimeProvider.System)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                    ], "TestAuth"))
                }
            }
        };
    }
}
