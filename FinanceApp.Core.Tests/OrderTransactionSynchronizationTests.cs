using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceApp.Core.Tests;

public class OrderTransactionSynchronizationTests
{
    [Fact]
    public async Task Sync_MatchesPendingOrderByIsinQuantityAndCondition_ExecutesIt()
    {
        await using var context = CreateContext();
        await SeedPortfolioAsync(context, 1);
        await SeedStockAsync(context, 10, isin: " de0007164600 ");
        context.Orders.Add(new Order
        {
            Id = 100,
            PortfolioId = 1,
            StockId = 10,
            Side = OrderSide.Buy,
            Kind = OrderKind.Limit,
            Status = OrderStatus.Pending,
            Quantity = 2m,
            Price = 95m,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var transaction = new Transaction
        {
            Id = 200,
            PortfolioId = 1,
            Type = TransactionType.Buy,
            Amount = 180m,
            SignedAmount = -180m,
            StockId = 10,
            Quantity = 2m,
            UnitPrice = 90m,
            InstrumentCode = "DE0007164600",
            InstrumentCodeType = InstrumentCodeType.ISIN,
            CreatedAt = new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc),
        };
        context.Transactions.Add(transaction);
        await context.SaveChangesAsync();

        var service = new OrderExecutionService(context, TimeProvider.System);
        var synced = await service.SyncFromTransactionAsync(transaction);

        Assert.NotNull(synced);
        Assert.Equal(100, synced!.Id);
        Assert.Equal(OrderStatus.Executed, synced.Status);
        Assert.Equal(90m, synced.AverageFillPrice);
        Assert.Equal(synced.Id, transaction.OrderId);
        Assert.Single(await context.OrderEventsOutbox.ToListAsync());
    }

    [Fact]
    public async Task Sync_WithoutMatchingOrder_CreatesExecutedOrderAndLinksTransaction()
    {
        await using var context = CreateContext();
        await SeedPortfolioAsync(context, 1);
        await SeedStockAsync(context, 11, isin: "US0378331005");

        var transaction = new Transaction
        {
            Id = 201,
            PortfolioId = 1,
            Type = TransactionType.Sell,
            Amount = 1000m,
            SignedAmount = 1000m,
            StockId = 11,
            Quantity = 5m,
            UnitPrice = 200m,
            InstrumentCode = "US0378331005",
            InstrumentCodeType = InstrumentCodeType.ISIN,
            CreatedAt = new DateTime(2026, 11, 20, 11, 0, 0, DateTimeKind.Utc),
        };
        context.Transactions.Add(transaction);
        await context.SaveChangesAsync();

        var service = new OrderExecutionService(context, TimeProvider.System);
        var synced = await service.SyncFromTransactionAsync(transaction);

        Assert.NotNull(synced);
        Assert.NotEqual(0, synced!.Id);
        Assert.Equal(OrderSide.Sell, synced.Side);
        Assert.Equal(OrderKind.Limit, synced.Kind);
        Assert.Equal(OrderStatus.Executed, synced.Status);
        Assert.Equal(5m, synced.FilledQuantity);
        Assert.Equal(200m, synced.AverageFillPrice);
        Assert.Equal(synced.Id, transaction.OrderId);
        Assert.Single(await context.OrderEventsOutbox.ToListAsync());
    }

    [Fact]
    public async Task Sync_QuantityMismatch_CreatesSeparateOrderInsteadOfExecuting()
    {
        await using var context = CreateContext();
        await SeedPortfolioAsync(context, 1);
        await SeedStockAsync(context, 12, isin: "DE0007164600");
        context.Orders.Add(new Order
        {
            Id = 101,
            PortfolioId = 1,
            StockId = 12,
            Side = OrderSide.Buy,
            Kind = OrderKind.Limit,
            Status = OrderStatus.Pending,
            Quantity = 3m,
            Price = 95m,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var transaction = new Transaction
        {
            Id = 202,
            PortfolioId = 1,
            Type = TransactionType.Buy,
            Amount = 200m,
            SignedAmount = -200m,
            StockId = 12,
            Quantity = 2m,
            UnitPrice = 99m,
            InstrumentCode = "DE0007164600",
            InstrumentCodeType = InstrumentCodeType.ISIN,
            CreatedAt = DateTime.UtcNow,
        };
        context.Transactions.Add(transaction);
        await context.SaveChangesAsync();

        var service = new OrderExecutionService(context, TimeProvider.System);
        var synced = await service.SyncFromTransactionAsync(transaction);

        Assert.NotNull(synced);
        Assert.NotEqual(101, synced!.Id);
        var pending = await context.Orders.SingleAsync(o => o.Id == 101);
        Assert.Equal(OrderStatus.Pending, pending.Status);
    }

    [Fact]
    public async Task Sync_LinkedTransaction_IsIgnored()
    {
        await using var context = CreateContext();
        await SeedPortfolioAsync(context, 1);
        await SeedStockAsync(context, 13, isin: "US0378331005");
        context.Orders.Add(new Order
        {
            Id = 102,
            PortfolioId = 1,
            StockId = 13,
            Side = OrderSide.Buy,
            Kind = OrderKind.Market,
            Status = OrderStatus.Executed,
            Quantity = 1m,
            FilledQuantity = 1m,
            Price = 100m,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        var transaction = new Transaction
        {
            Id = 203,
            PortfolioId = 1,
            Type = TransactionType.Buy,
            Amount = 100m,
            SignedAmount = -100m,
            StockId = 13,
            Quantity = 1m,
            UnitPrice = 100m,
            OrderId = 102,
            CreatedAt = DateTime.UtcNow,
        };
        context.Transactions.Add(transaction);
        await context.SaveChangesAsync();

        var service = new OrderExecutionService(context, TimeProvider.System);
        var synced = await service.SyncFromTransactionAsync(transaction);

        Assert.Null(synced);
        Assert.Equal(1, await context.Orders.CountAsync());
        Assert.Empty(await context.OrderEventsOutbox.ToListAsync());
    }

    [Fact]
    public async Task Sync_MatchesUnlinkedExecutedOrderAndLinksItWithoutDuplicate()
    {
        await using var context = CreateContext();
        await SeedPortfolioAsync(context, 1);
        await SeedStockAsync(context, 16, isin: "US0000000016");
        var executedAt = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        context.Orders.Add(new Order
        {
            Id = 503,
            PortfolioId = 1,
            StockId = 16,
            Side = OrderSide.Sell,
            Kind = OrderKind.Limit,
            Status = OrderStatus.Executed,
            Quantity = 3m,
            FilledQuantity = 3m,
            Price = 100m,
            AverageFillPrice = 100m,
            CreatedAt = executedAt,
            ExecutedAt = executedAt,
            ExecutionSource = OrderExecutionSource.Automatic,
        });
        await context.SaveChangesAsync();

        var transaction = new Transaction
        {
            Id = 204,
            PortfolioId = 1,
            Type = TransactionType.Sell,
            Amount = 315m,
            SignedAmount = 315m,
            StockId = 16,
            Quantity = 3m,
            UnitPrice = 105m,
            InstrumentCode = "US0000000016",
            InstrumentCodeType = InstrumentCodeType.ISIN,
            CreatedAt = executedAt.AddHours(4),
        };
        context.Transactions.Add(transaction);
        await context.SaveChangesAsync();

        var service = new OrderExecutionService(context, TimeProvider.System);
        var synced = await service.SyncFromTransactionAsync(transaction);

        Assert.NotNull(synced);
        Assert.Equal(503, synced!.Id);
        Assert.Equal(105m, synced.AverageFillPrice);
        Assert.Equal(executedAt.AddHours(4), synced.ExecutedAt);
        Assert.Equal(synced.Id, transaction.OrderId);
        Assert.Equal(1, await context.Orders.CountAsync());
        Assert.Empty(await context.OrderEventsOutbox.ToListAsync());
    }

    [Fact]
    public async Task Execute_BuyDoesNotCreateTransactionOrChangePosition()
    {
        await using var context = CreateContext();
        await SeedPortfolioAsync(context, 1);
        await SeedStockAsync(context, 15, isin: "US0000000015");
        context.PortfolioItems.Add(new PortfolioItem
        {
            Id = 1,
            PortfolioId = 1,
            StockId = 15,
            Quantity = 5m,
            BuyPrice = 100m,
            BoughtAt = new DateTime(2025, 1, 1),
        });

        var order = new Order
        {
            Id = 402,
            PortfolioId = 1,
            StockId = 15,
            Side = OrderSide.Buy,
            Kind = OrderKind.Market,
            Status = OrderStatus.Pending,
            Quantity = 10m,
            Price = 150m,
            CreatedAt = new DateTime(2026, 2, 1),
        };
        context.Orders.Add(order);
        await context.SaveChangesAsync();

        var service = new OrderExecutionService(context, TimeProvider.System);
        var result = await service.ExecuteAsync(order, 150m, OrderExecutionSource.Manual, triggerReason: null);

        Assert.True(result.IsSuccess);
        Assert.Equal(OrderStatus.Executed, order.Status);
        Assert.Equal(150m, order.AverageFillPrice);

        // Executing an order only advances the order. Positions and bookings are
        // maintained from transactions, never from an order execution.
        var item = await context.PortfolioItems.SingleAsync(i => i.PortfolioId == 1 && i.StockId == 15);
        Assert.Equal(5m, item.Quantity);
        Assert.Equal(100m, item.BuyPrice);
        Assert.Empty(await context.Transactions.ToListAsync());
    }

    [Fact]
    public async Task Execute_SellDoesNotCreateTransactionOrChangePosition()
    {
        await using var context = CreateContext();
        await SeedPortfolioAsync(context, 1);
        await SeedStockAsync(context, 14, isin: "US0000000014");
        context.PortfolioItems.Add(new PortfolioItem
        {
            Id = 1,
            PortfolioId = 1,
            StockId = 14,
            Quantity = 8m,
            BuyPrice = 150m,
            BoughtAt = new DateTime(2025, 1, 1),
        });
        context.Transactions.AddRange(
            new Transaction
            {
                Id = 301,
                PortfolioId = 1,
                Type = TransactionType.Buy,
                Amount = 400m,
                SignedAmount = -400m,
                StockId = 14,
                Quantity = 4m,
                UnitPrice = 100m,
                CreatedAt = new DateTime(2025, 1, 1),
            },
            new Transaction
            {
                Id = 302,
                PortfolioId = 1,
                Type = TransactionType.Buy,
                Amount = 800m,
                SignedAmount = -800m,
                StockId = 14,
                Quantity = 4m,
                UnitPrice = 200m,
                CreatedAt = new DateTime(2026, 2, 1),
            });

        var order = new Order
        {
            Id = 401,
            PortfolioId = 1,
            StockId = 14,
            Side = OrderSide.Sell,
            Kind = OrderKind.Market,
            Status = OrderStatus.Pending,
            Quantity = 6m,
            Price = 300m,
            CreatedAt = new DateTime(2026, 3, 1),
        };
        context.Orders.Add(order);
        await context.SaveChangesAsync();

        var service = new OrderExecutionService(context, TimeProvider.System);
        var result = await service.ExecuteAsync(order, 300m, OrderExecutionSource.Manual, triggerReason: null);

        Assert.True(result.IsSuccess);
        var item = await context.PortfolioItems.SingleAsync(i => i.PortfolioId == 1 && i.StockId == 14);
        Assert.Equal(8m, item.Quantity);
        Assert.Equal(150m, item.BuyPrice);
        Assert.Empty(await context.Transactions
            .Where(t => t.Type == TransactionType.Sell)
            .ToListAsync());
    }

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;

        return new AppDbContext(options);
    }

    private static async Task SeedPortfolioAsync(AppDbContext context, int id)
    {
        context.Portfolios.Add(new Portfolio { Id = id, Name = "Main", UserId = 1, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
    }

    private static async Task SeedStockAsync(AppDbContext context, int id, string isin)
    {
        context.Stocks.Add(new Stock
        {
            Id = id,
            Ticker = $"T{id}",
            Name = $"Stock {id}",
            CommonName = $"Stock {id}",
            Exchange = StockExchanges.Frankfurt,
            Isin = isin,
            CurrentPrice = 100m,
            UpdatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();
    }
}
