using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FinanceApp.Data.Data;
using FinanceApp.Core.Models;
using FinanceApp.API.Extensions;
using FinanceApp.API.Services;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FinanceApp.API.Controllers;

[ApiController]
[Route("api/Portfolios/{portfolioId}/orders")]
[Authorize]
public class OrdersController : ControllerBase
{
    private readonly AppDbContext _context;
    private readonly IOrderExecutionService _executionService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OrdersController>? _logger;

    public OrdersController(
        AppDbContext context,
        IOrderExecutionService executionService,
        TimeProvider timeProvider,
        ILogger<OrdersController>? logger = null)
    {
        _context = context;
        _executionService = executionService;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private int GetUserId() => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private async Task<bool> PortfolioBelongsToUser(int portfolioId) =>
        await _context.Portfolios.AnyAsync(p => p.Id == portfolioId && p.UserId == GetUserId());

    /// <summary>
    /// One trading row per ISIN: the same instrument can exist several times in the
    /// catalog (different exchanges), so its transactions must not be split between copies.
    /// Transactions without an ISIN fall back to the linked stock id.
    /// </summary>
    private static string GetTransactionTradingKey(Transaction transaction)
    {
        if (transaction.Stock is not null && !string.IsNullOrWhiteSpace(transaction.Stock.Isin))
        {
            return NormalizeIsin(transaction.Stock.Isin);
        }

        if (transaction.InstrumentCodeType == InstrumentCodeType.ISIN &&
            !string.IsNullOrWhiteSpace(transaction.InstrumentCode))
        {
            return NormalizeIsin(transaction.InstrumentCode);
        }

        return transaction.StockId is int stockId ? $"stock:{stockId}" : $"tx:{transaction.Id}";
    }

    /// <summary>
    /// Trading key for a portfolio position. Positions use the same ISIN-first key as
    /// transactions, so a holding is not listed twice when both sources describe it.
    /// </summary>
    private static string GetPositionTradingKey(PortfolioItem item)
    {
        if (item.Stock is not null && !string.IsNullOrWhiteSpace(item.Stock.Isin))
        {
            return NormalizeIsin(item.Stock.Isin);
        }

        return $"stock:{item.StockId}";
    }

    private static string NormalizeIsin(string? isin)
        => isin?.Trim().ToUpperInvariant() ?? string.Empty;

    private static bool IsIsinKey(string key)
        => !key.StartsWith("stock:", StringComparison.Ordinal)
            && !key.StartsWith("tx:", StringComparison.Ordinal);

    private static decimal ResolveCurrentPrice(
        IReadOnlyDictionary<int, WatcherQuoteSnapshot> resolvedQuotes,
        IEnumerable<Stock?> groupStocks,
        Stock? displayStock)
    {
        var stocks = groupStocks
            .Where(s => s is not null)
            .Select(s => s!)
            .ToList();

        if (displayStock is not null
            && resolvedQuotes.TryGetValue(displayStock.Id, out var displayQuote)
            && displayQuote.Price > 0m)
        {
            return displayQuote.Price;
        }

        foreach (var stock in stocks)
        {
            if (resolvedQuotes.TryGetValue(stock.Id, out var quote) && quote.Price > 0m)
            {
                return quote.Price;
            }
        }

        return displayStock?.CurrentPrice
            ?? stocks.FirstOrDefault(s => s.CurrentPrice > 0m)?.CurrentPrice
            ?? 0m;
    }

    /// <summary>
    /// Cumulative factor of all splits that happened after the given date. Used to
    /// express historical prices and quantities in today's (post-split) share units:
    /// price / factor and quantity * factor keep profit/loss unchanged.
    /// </summary>
    private static decimal SplitFactorAfter(IReadOnlyList<StockSplit> splits, DateTime date)
    {
        var factor = 1m;
        foreach (var split in splits)
        {
            if (split.SplitDate.Date > date.Date && split.Factor > 0m)
            {
                factor *= split.Factor;
            }
        }
        return factor;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<OrderDto>>> GetAll(int portfolioId)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var orders = await _context.Orders
            .AsNoTracking()
            .Where(o => o.PortfolioId == portfolioId)
            .Include(o => o.Stock)
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .ToListAsync();

        return Ok(orders.Select(OrderDto.FromEntity).ToList());
    }

    [HttpGet("trading")]
    public async Task<ActionResult<IReadOnlyList<TradingStockDto>>> GetTrading(int portfolioId)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        // Trading rows are built from booked buy/sell transactions. Current portfolio
        // positions are included as well, so holdings that were added manually or
        // transferred (without a transaction) stay visible. Orders are still ignored.
        var trades = await _context.Transactions
            .AsNoTracking()
            .Where(t => t.PortfolioId == portfolioId
                && (t.Type == TransactionType.Buy || t.Type == TransactionType.Sell)
                && t.Quantity != null
                && t.Quantity > 0m)
            .Include(t => t.Stock)
            .OrderBy(t => t.CreatedAt)
            .ThenBy(t => t.Id)
            .ToListAsync();

        var positions = await _context.PortfolioItems
            .AsNoTracking()
            .Where(p => p.PortfolioId == portfolioId && p.Quantity > 0m)
            .Include(p => p.Stock)
            .ToListAsync();

        if (trades.Count == 0 && positions.Count == 0)
        {
            return Ok(Array.Empty<TradingStockDto>());
        }

        var groups = trades
            .GroupBy(GetTransactionTradingKey)
            .ToList();

        var tradingStockIds = trades
            .Where(t => t.StockId.HasValue)
            .Select(t => t.StockId!.Value)
            .Distinct()
            .ToList();
        var tradingIsins = groups
            .Where(g => IsIsinKey(g.Key))
            .Select(g => g.Key)
            .Concat(trades
                .Where(t => !string.IsNullOrWhiteSpace(t.Stock?.Isin))
                .Select(t => NormalizeIsin(t.Stock!.Isin)))
            .Where(isin => isin.Length > 0)
            .Distinct()
            .ToList();

        List<StockSplit> splits;
        try
        {
            splits = await _context.StockSplits
                .AsNoTracking()
                .Include(x => x.Stock)
                .Where(x => tradingStockIds.Contains(x.StockId)
                    || (x.Stock!.Isin != null
                        && tradingIsins.Contains(x.Stock.Isin.Trim().ToUpper())))
                .ToListAsync();
        }
        catch (Exception ex)
        {
            // Splits are optional enrichment. If the migration was not applied yet,
            // trading must still work — just without split adjustments.
            _logger?.LogWarning(ex, "Could not load stock splits; trading will ignore splits.");
            splits = [];
        }
        var splitsByTradingKey = splits
            .GroupBy(x => !string.IsNullOrWhiteSpace(x.Stock?.Isin)
                ? NormalizeIsin(x.Stock!.Isin)
                : $"stock:{x.StockId}")
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(x => (x.SplitDate.Date, x.Factor))
                    .Select(x => x.First())
                    .OrderBy(x => x.SplitDate)
                    .ToList());

        var result = new List<TradingStockDto>();

        // Use the same cross-listing quote resolution as «Позиции» so the Trading page
        // shows the freshest quote for an ISIN instead of the listing that happens to
        // have the latest row update or the transaction itself.
        var tradingStocks = trades
            .Select(t => t.Stock)
            .Concat(positions.Select(p => p.Stock))
            .Where(s => s is not null)
            .Select(s => s!)
            .GroupBy(s => s.Id)
            .Select(g => g.First())
            .ToList();
        var resolvedQuotes = await WatcherQuoteResolver.ResolveAsync(
            _context,
            tradingStocks,
            HttpContext?.RequestAborted ?? CancellationToken.None);

        foreach (var group in groups)
        {
            var groupTrades = group.ToList();
            var groupKey = group.Key;
            var displayStock = groupTrades.LastOrDefault(t => t.Stock is not null)?.Stock;
            var currentPrice = ResolveCurrentPrice(
                resolvedQuotes,
                groupTrades.Select(t => t.Stock),
                displayStock);
            var groupSplits = splitsByTradingKey.GetValueOrDefault(groupKey, []);

            // FIFO: the earliest purchased shares are sold first. Prices and quantities
            // are restated into today's (post-split) share units.
            var lots = new Queue<TradingLot>();
            decimal averageBuyPrice = 0m;
            decimal totalBuyQuantity = 0m;
            decimal totalBuyCost = 0m;
            decimal remainingQuantity = 0m;
            DateTime? lastBuyAt = null;
            var sales = new List<TradingSaleDto>();
            var purchases = new List<TradingPurchaseDto>();

            foreach (var trade in groupTrades)
            {
                var quantity = trade.Quantity!.Value;
                var factorAfter = SplitFactorAfter(groupSplits, trade.CreatedAt);
                var adjustedQuantity = quantity * factorAfter;

                if (trade.Type == TransactionType.Buy)
                {
                    // A buy stores its fee as a negative commission, so the effective
                    // price already includes the cost adjustment.
                    var effectiveBuyPrice = trade.GetEffectiveBuyUnitPrice();
                    var adjustedBuyPrice = factorAfter > 0m ? effectiveBuyPrice / factorAfter : effectiveBuyPrice;

                    lots.Enqueue(new TradingLot(adjustedQuantity, adjustedBuyPrice, trade.CreatedAt));
                    totalBuyQuantity += adjustedQuantity;
                    totalBuyCost += adjustedQuantity * adjustedBuyPrice;
                    averageBuyPrice = totalBuyQuantity > 0m ? totalBuyCost / totalBuyQuantity : 0m;
                    remainingQuantity += adjustedQuantity;
                    lastBuyAt = trade.CreatedAt;
                    purchases.Add(new TradingPurchaseDto
                    {
                        Date = trade.CreatedAt,
                        Quantity = adjustedQuantity,
                        UnitPrice = adjustedBuyPrice,
                    });
                    continue;
                }

                var bookedAmount = decimal.Abs(trade.Amount);
                var transactionUnitPrice = trade.UnitPrice is decimal unitPrice && unitPrice > 0m
                    ? unitPrice
                    : bookedAmount > 0m
                        ? bookedAmount / quantity
                        : 0m;
                if (transactionUnitPrice <= 0m)
                {
                    continue;
                }

                var adjustedUnitPrice = factorAfter > 0m ? transactionUnitPrice / factorAfter : transactionUnitPrice;

                var remainingToSell = adjustedQuantity;
                var costTotal = 0m;
                DateTime? earliestConsumedBuyAt = null;
                while (remainingToSell > 0m && lots.Count > 0)
                {
                    var lot = lots.Peek();
                    var taken = Math.Min(lot.Quantity, remainingToSell);
                    if (taken > 0m && lot.Date is DateTime lotDate
                        && (earliestConsumedBuyAt is null || lotDate < earliestConsumedBuyAt.Value))
                    {
                        earliestConsumedBuyAt = lotDate;
                    }
                    costTotal += taken * lot.Price;
                    lot.Quantity -= taken;
                    remainingToSell -= taken;
                    if (lot.Quantity <= 0m)
                    {
                        lots.Dequeue();
                    }
                }

                // Inconsistent data can produce a sale larger than all known purchases.
                // Value the uncovered remainder at the average buy price known so far.
                if (remainingToSell > 0m)
                {
                    costTotal += remainingToSell * averageBuyPrice;
                }

                var costBasis = adjustedQuantity > 0m ? costTotal / adjustedQuantity : 0m;
                var totalPrice = bookedAmount > 0m ? bookedAmount : adjustedUnitPrice * adjustedQuantity;
                remainingQuantity = Math.Max(0m, remainingQuantity - adjustedQuantity);

                sales.Add(new TradingSaleDto
                {
                    Date = trade.CreatedAt,
                    LastBuyAt = earliestConsumedBuyAt ?? lastBuyAt,
                    UnitPrice = adjustedUnitPrice,
                    TotalPrice = totalPrice,
                    Quantity = adjustedQuantity,
                    RemainingQuantity = remainingQuantity,
                    AverageBuyPrice = costBasis,
                    DifferencePerUnit = adjustedUnitPrice - costBasis,
                    ProfitLoss = totalPrice - costBasis * adjustedQuantity,
                });
            }

            var remainingQuantityHeld = lots.Sum(lot => lot.Quantity);
            var remainingCostHeld = lots.Sum(lot => lot.Quantity * lot.Price);

            result.Add(new TradingStockDto
            {
                StockId = displayStock?.Id ?? groupTrades.First().StockId ?? 0,
                Isin = IsIsinKey(groupKey)
                    ? groupKey
                    : !string.IsNullOrWhiteSpace(displayStock?.Isin)
                        ? NormalizeIsin(displayStock!.Isin)
                        : string.Empty,
                Ticker = displayStock?.Ticker ?? groupTrades.First().Stock?.Ticker ?? groupKey,
                Name = displayStock?.Name ?? groupTrades.First().Stock?.Name ?? string.Empty,
                CurrentPrice = currentPrice,
                SalesCount = sales.Count,
                TotalProfitLoss = sales.Sum(x => x.ProfitLoss),
                RemainingQuantity = remainingQuantityHeld,
                // Average price of the shares still held (the lots left after FIFO sales),
                // not the average across every historical purchase.
                AverageBuyPrice = remainingQuantityHeld > 0m
                    ? remainingCostHeld / remainingQuantityHeld
                    : 0m,
                Sales = sales.OrderByDescending(x => x.Date).ToList(),
                Purchases = purchases.OrderByDescending(x => x.Date).ToList(),
            });
        }

        // Add positions that have no matching buy/sell transaction at all. Positions that
        // already appear in the transaction history are skipped to avoid duplicates.
        var transactionKeys = groups
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);
        var transactionStockIds = trades
            .Where(t => t.StockId.HasValue)
            .Select(t => t.StockId!.Value)
            .ToHashSet();
        var positionGroups = positions
            .GroupBy(GetPositionTradingKey)
            .Where(group => !transactionKeys.Contains(group.Key)
                && !group.Any(item => transactionStockIds.Contains(item.StockId)));

        foreach (var group in positionGroups)
        {
            var items = group.ToList();
            var displayStock = items.LastOrDefault(item => item.Stock is not null)?.Stock;
            var currentPrice = ResolveCurrentPrice(
                resolvedQuotes,
                items.Select(item => item.Stock),
                displayStock);
            var quantity = items.Sum(item => item.Quantity);
            var cost = items.Sum(item => item.Quantity * item.BuyPrice);

            result.Add(new TradingStockDto
            {
                StockId = displayStock?.Id ?? items.First().StockId,
                Isin = IsIsinKey(group.Key)
                    ? group.Key
                    : !string.IsNullOrWhiteSpace(displayStock?.Isin)
                        ? NormalizeIsin(displayStock!.Isin)
                        : string.Empty,
                Ticker = displayStock?.Ticker ?? group.Key,
                Name = displayStock?.Name ?? string.Empty,
                CurrentPrice = currentPrice,
                SalesCount = 0,
                TotalProfitLoss = 0m,
                RemainingQuantity = quantity,
                AverageBuyPrice = quantity > 0m ? cost / quantity : 0m,
                Sales = [],
                Purchases = items
                    .OrderByDescending(item => item.BoughtAt)
                    .Select(item => new TradingPurchaseDto
                    {
                        Date = item.BoughtAt,
                        Quantity = item.Quantity,
                        UnitPrice = item.BuyPrice,
                    })
                    .ToList(),
            });
        }

        // Every current holding is listed, even when it has no sale yet.
        return Ok(result
            .OrderBy(x => x.Ticker)
            .ToList());
    }

    [HttpPost]
    public async Task<ActionResult<OrderDto>> Create(int portfolioId, CreateOrderDto dto)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var stock = await _context.Stocks.FirstOrDefaultAsync(s => s.Id == dto.StockId);
        if (stock is null) return BadRequest("Stock not found");

        var side = dto.Side ?? dto.Type;
        if (side is null) return BadRequest("side (or legacy type) is required.");

        var kind = dto.Kind ?? OrderKind.Limit;
        var validationError = Validate(side.Value, kind, dto.Quantity, dto.Price, dto.StopPrice ?? dto.StopMarket,
            dto.TakeProfitPrice, dto.TrailAmount, dto.TrailPercent, dto.Price);
        if (validationError is not null) return BadRequest(validationError);

        if (kind == OrderKind.Market && stock.CurrentPrice <= 0m)
        {
            return BadRequest("Для рыночного ордера нет актуальной цены инструмента.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var order = new Order
        {
            PortfolioId = portfolioId,
            StockId = dto.StockId,
            Side = side.Value,
            Kind = kind,
            TimeInForce = dto.TimeInForce ?? TimeInForce.Gtc,
            Status = OrderStatus.Pending,
            Quantity = dto.Quantity,
            Price = dto.Price,
            StopPrice = dto.StopPrice ?? dto.StopMarket,
            TakeProfitPrice = dto.TakeProfitPrice,
            TrailAmount = dto.TrailAmount,
            TrailPercent = dto.TrailPercent,
            TrailingReferencePrice = kind == OrderKind.TrailingStop && stock.CurrentPrice > 0m
                ? stock.CurrentPrice
                : null,
            StopLoss = dto.StopLoss,
            StopMarket = dto.StopMarket,
            ExpiresAt = NormalizeClientDateTime(dto.ExpiresAt),
            CreatedAt = now,
        };

        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        order.Stock = stock;

        if (kind == OrderKind.Market)
        {
            var result = await _executionService.ExecuteAsync(
                order,
                stock.CurrentPrice,
                OrderExecutionSource.Manual,
                "Market order executed on creation.");
            if (!result.IsSuccess)
            {
                return BadRequest(result.Error);
            }
        }
        else
        {
            await TryCreateWatcherForOrderAsync(order, now);
        }

        return Ok(OrderDto.FromEntity(order));
    }

    [HttpPut("{orderId}")]
    public async Task<ActionResult<OrderDto>> Update(int portfolioId, int orderId, UpdateOrderDto dto)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var order = await _context.Orders
            .Include(o => o.Stock)
            .FirstOrDefaultAsync(o => o.Id == orderId && o.PortfolioId == portfolioId);
        if (order is null) return NotFound();

        // A bare update (no status transition) is allowed for historical orders too:
        // the orders view lets users correct quantity and fill price after execution.
        var editOnly = dto.Status is null && order.Status is not (OrderStatus.Pending or OrderStatus.Triggered);
        if (!editOnly && order.Status is not (OrderStatus.Pending or OrderStatus.Triggered))
        {
            return Conflict($"Order is already {order.Status}.");
        }

        if (dto.Status == OrderStatus.Executed)
        {
            var fillPrice = order.Kind == OrderKind.Market
                ? order.Stock?.CurrentPrice ?? 0m
                : dto.Price > 0m ? dto.Price : order.Price;
            var result = await _executionService.ExecuteAsync(
                order,
                fillPrice,
                OrderExecutionSource.Manual,
                "Manual execution.");
            if (!result.IsSuccess)
            {
                return BadRequest(result.Error);
            }

            return Ok(OrderDto.FromEntity(order));
        }

        var side = dto.Side ?? dto.Type ?? order.Side;
        var kind = dto.Kind ?? order.Kind;
        var price = dto.Price > 0m ? dto.Price : order.Price;
        var stopPrice = dto.StopPrice ?? dto.StopMarket ?? order.StopPrice;
        var takeProfitPrice = dto.TakeProfitPrice ?? order.TakeProfitPrice;
        var trailAmount = dto.TrailAmount ?? order.TrailAmount;
        var trailPercent = dto.TrailPercent ?? order.TrailPercent;
        var quantity = dto.Quantity > 0m ? dto.Quantity : order.Quantity;

        var validationError = Validate(side, kind, quantity, price, stopPrice,
            takeProfitPrice, trailAmount, trailPercent, price);
        if (validationError is not null) return BadRequest(validationError);

        var isExecutedEdit = editOnly && order.Status == OrderStatus.Executed;
        var oldQuantity = order.Quantity;
        var oldFillPrice = order.AverageFillPrice ?? order.Price;
        if (isExecutedEdit)
        {
            // Side and kind are fixed for an executed trade; only the numbers may be corrected.
            side = order.Side;
            kind = order.Kind;
        }

        order.Side = side;
        order.Kind = kind;
        order.TimeInForce = dto.TimeInForce ?? order.TimeInForce;
        order.Quantity = quantity;
        order.Price = price;
        order.StopPrice = stopPrice;
        order.TakeProfitPrice = takeProfitPrice;
        order.TrailAmount = trailAmount;
        order.TrailPercent = trailPercent;
        order.StopLoss = dto.StopLoss ?? order.StopLoss;
        order.StopMarket = dto.StopMarket ?? order.StopMarket;
        order.ExpiresAt = dto.ClearExpiresAt
            ? null
            : NormalizeClientDateTime(dto.ExpiresAt) ?? order.ExpiresAt;
        order.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;

        if (dto.Status == OrderStatus.Cancelled)
        {
            order.Status = OrderStatus.Cancelled;
            order.CancelledAt = order.UpdatedAt;
        }
        else if (dto.Status is not null)
        {
            order.Status = dto.Status.Value;
        }

        if (isExecutedEdit)
        {
            order.FilledQuantity = order.Quantity;
            order.AverageFillPrice = price;
            await SyncExecutedOrderEditAsync(order, oldQuantity, oldFillPrice);
        }

        await _context.SaveChangesAsync();
        return Ok(OrderDto.FromEntity(order));
    }

    /// <summary>
    /// Applies a correction of an executed order's quantity/price to the linked transaction
    /// and the portfolio position so that all three views stay consistent.
    /// </summary>
    private async Task SyncExecutedOrderEditAsync(Order order, decimal oldQuantity, decimal oldFillPrice)
    {
        var transaction = await _context.Transactions
            .FirstOrDefaultAsync(t => t.OrderId == order.Id);
        if (transaction is null) return;

        var newQuantity = order.Quantity;
        var newFillPrice = order.AverageFillPrice ?? order.Price;

        transaction.Quantity = newQuantity;
        transaction.UnitPrice = newFillPrice;
        transaction.Amount = newQuantity * newFillPrice;
        transaction.SignedAmount = TransactionDirection.DeriveSignedAmount(transaction.Type, transaction.Amount);
        transaction.RecalculateCommission();

        var item = await _context.PortfolioItems
            .FirstOrDefaultAsync(i => i.PortfolioId == order.PortfolioId && i.StockId == order.StockId);
        if (item is null) return;

        var previousBuyPrice = item.BuyPrice;
        var quantityDelta = newQuantity - oldQuantity;
        var costDelta = newQuantity * newFillPrice - oldQuantity * oldFillPrice;
        var newPositionQuantity = transaction.Type == TransactionType.Buy
            ? item.Quantity + quantityDelta
            : item.Quantity - quantityDelta;

        if (newPositionQuantity <= 0m)
        {
            _context.PortfolioItems.Remove(item);
            return;
        }

        if (transaction.Type == TransactionType.Buy)
        {
            var newCostBasis = item.BuyPrice * item.Quantity + costDelta;
            item.BuyPrice = newCostBasis > 0m ? newCostBasis / newPositionQuantity : 0m;
        }
        else
        {
            // FIFO: an edited sale changes which lots remain, so the average price of the
            // position has to be rebuilt as well. The edited transaction is already tracked
            // and therefore included in the history with its new quantity.
            item.Quantity = newPositionQuantity;
            PortfolioFifoCostBasis.RecalculateAfterSale(
                _context,
                order.PortfolioId,
                order.StockId,
                item,
                pendingTransaction: null,
                fallbackBuyPrice: previousBuyPrice);
            return;
        }

        item.Quantity = newPositionQuantity;
    }

    [HttpPost("{orderId}/cancel")]
    public async Task<ActionResult<OrderDto>> Cancel(int portfolioId, int orderId)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var order = await _context.Orders
            .Include(o => o.Stock)
            .FirstOrDefaultAsync(o => o.Id == orderId && o.PortfolioId == portfolioId);
        if (order is null) return NotFound();

        if (order.Status is not (OrderStatus.Pending or OrderStatus.Triggered))
        {
            return Conflict($"Order is already {order.Status}.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        order.Status = OrderStatus.Cancelled;
        order.CancelledAt = now;
        order.UpdatedAt = now;
        await _context.SaveChangesAsync();

        return Ok(OrderDto.FromEntity(order));
    }

    [HttpDelete("{orderId}")]
    public async Task<IActionResult> Delete(int portfolioId, int orderId)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();
        var order = await _context.Orders
            .FirstOrDefaultAsync(o => o.Id == orderId && o.PortfolioId == portfolioId);
        if (order == null) return NotFound();
        _context.Orders.Remove(order);
        await _context.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>
    /// Creates a matching price observation for a pending order so the user is notified
    /// when the configured trigger level is reached. Market orders execute immediately and
    /// trailing stops have no fixed level, so neither gets an observation.
    /// </summary>
    private async Task TryCreateWatcherForOrderAsync(Order order, DateTime now)
    {
        var (targetPrice, direction) = ResolveWatcherCondition(order);
        if (targetPrice is not > 0m || string.IsNullOrEmpty(direction))
        {
            return;
        }

        try
        {
            var parametersJson = JsonSerializer.Serialize(new
            {
                side = order.Side.ToString(),
                targetPrice = targetPrice.Value,
                direction,
            });

            _context.PriceWatchers.Add(new PriceWatcher
            {
                PortfolioId = order.PortfolioId,
                StockId = order.StockId,
                Type = PriceTargetWatcherEvaluator.TypeName,
                ParametersJson = parametersJson,
                Status = WatcherStatus.Active,
                ReferenceValue = targetPrice.Value,
                Note = $"Создано автоматически по ордеру #{order.Id}.",
                CreatedAt = now,
                UpdatedAt = now,
            });

            await _context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to create a watcher for order {OrderId}.", order.Id);
        }
    }

    private static (decimal? TargetPrice, string Direction) ResolveWatcherCondition(Order order) =>
        order.Kind switch
        {
            OrderKind.Limit => (
                order.Price,
                order.Side == OrderSide.Buy
                    ? PriceTargetWatcherEvaluator.DirectionBelow
                    : PriceTargetWatcherEvaluator.DirectionAbove),
            OrderKind.StopMarket => (
                order.StopPrice ?? order.StopMarket,
                order.Side == OrderSide.Buy
                    ? PriceTargetWatcherEvaluator.DirectionAbove
                    : PriceTargetWatcherEvaluator.DirectionBelow),
            OrderKind.StopLimit => (
                order.StopPrice,
                order.Side == OrderSide.Buy
                    ? PriceTargetWatcherEvaluator.DirectionAbove
                    : PriceTargetWatcherEvaluator.DirectionBelow),
            OrderKind.TakeProfit => (
                order.TakeProfitPrice ?? order.Price,
                order.Side == OrderSide.Sell
                    ? PriceTargetWatcherEvaluator.DirectionAbove
                    : PriceTargetWatcherEvaluator.DirectionBelow),
            _ => (null, string.Empty),
        };

    private static DateTime? NormalizeClientDateTime(DateTime? value)
    {
        if (value is not DateTime dateTime)
            return null;

        return dateTime.Kind switch
        {
            DateTimeKind.Utc => dateTime,
            DateTimeKind.Local => dateTime.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dateTime, DateTimeKind.Local).ToUniversalTime(),
        };
    }

    private static string? Validate(
        OrderSide side,
        OrderKind kind,
        decimal quantity,
        decimal price,
        decimal? stopPrice,
        decimal? takeProfitPrice,
        decimal? trailAmount,
        decimal? trailPercent,
        decimal limitPrice)
    {
        _ = side;
        if (quantity <= 0m) return "Количество должно быть больше нуля.";

        return kind switch
        {
            OrderKind.Market => null,
            OrderKind.Limit => limitPrice > 0m ? null : "Для лимитного ордера укажите цену больше нуля.",
            OrderKind.StopMarket => stopPrice is > 0m ? null : "Для стоп-маркет ордера укажите стоп-цену больше нуля.",
            OrderKind.StopLimit => stopPrice is > 0m && limitPrice > 0m
                ? null
                : "Для стоп-лимит ордера укажите стоп-цену и лимит больше нуля.",
            OrderKind.TakeProfit => takeProfitPrice is > 0m || price > 0m
                ? null
                : "Для тейк-профит ордера укажите целевую цену больше нуля.",
            OrderKind.TrailingStop => (trailAmount is > 0m) ^ (trailPercent is > 0m)
                ? null
                : "Для трейлинг-стоп укажите либо абсолютный размер, либо процент (ровно один).",
            _ => "Неизвестный тип ордера.",
        };
    }

    private sealed class TradingLot
    {
        public TradingLot(decimal quantity, decimal price, DateTime? date)
        {
            Quantity = quantity;
            Price = price;
            Date = date;
        }

        public decimal Quantity { get; set; }
        public decimal Price { get; }
        public DateTime? Date { get; }
    }
}

public sealed class OrderDto
{
    public int Id { get; init; }
    public int PortfolioId { get; init; }
    public int StockId { get; init; }
    public string? StockTicker { get; init; }
    public string? StockName { get; init; }
    /// <summary>Legacy alias for <see cref="Side"/> (React API compatibility).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderSide Type { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderSide Side { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderKind Kind { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TimeInForce TimeInForce { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderStatus Status { get; init; }
    public decimal Quantity { get; init; }
    public decimal FilledQuantity { get; init; }
    public decimal Price { get; init; }
    public decimal? AverageFillPrice { get; init; }
    public decimal? StopPrice { get; init; }
    public decimal? TakeProfitPrice { get; init; }
    public decimal? TrailAmount { get; init; }
    public decimal? TrailPercent { get; init; }
    public decimal? TrailingReferencePrice { get; init; }
    public decimal? StopLoss { get; init; }
    public decimal? StopMarket { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderExecutionSource? ExecutionSource { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public DateTime? TriggeredAt { get; init; }
    public DateTime? ExecutedAt { get; init; }
    public DateTime? CancelledAt { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public string? RejectReason { get; init; }

    public static OrderDto FromEntity(Order order) => new()
    {
        Id = order.Id,
        PortfolioId = order.PortfolioId,
        StockId = order.StockId,
        StockTicker = order.Stock?.Ticker,
        StockName = order.Stock?.Name,
        Type = order.Side,
        Side = order.Side,
        Kind = order.Kind,
        TimeInForce = order.TimeInForce,
        Status = order.Status,
        Quantity = order.Quantity,
        FilledQuantity = order.FilledQuantity,
        Price = order.Price,
        AverageFillPrice = order.AverageFillPrice,
        StopPrice = order.StopPrice,
        TakeProfitPrice = order.TakeProfitPrice,
        TrailAmount = order.TrailAmount,
        TrailPercent = order.TrailPercent,
        TrailingReferencePrice = order.TrailingReferencePrice,
        StopLoss = order.StopLoss,
        StopMarket = order.StopMarket,
        ExecutionSource = order.ExecutionSource,
        CreatedAt = order.CreatedAt,
        UpdatedAt = order.UpdatedAt,
        TriggeredAt = order.TriggeredAt,
        ExecutedAt = order.ExecutedAt,
        CancelledAt = order.CancelledAt,
        ExpiresAt = order.ExpiresAt,
        RejectReason = order.RejectReason,
    };
}

public class CreateOrderDto
{
    public int StockId { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderSide? Side { get; set; }
    /// <summary>Legacy React API field carrying the order side.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderSide? Type { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderKind? Kind { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TimeInForce? TimeInForce { get; set; }
    public decimal Quantity { get; set; }
    public decimal Price { get; set; }
    public decimal? StopPrice { get; set; }
    public decimal? TakeProfitPrice { get; set; }
    public decimal? TrailAmount { get; set; }
    public decimal? TrailPercent { get; set; }
    public decimal? StopLoss { get; set; }
    public decimal? StopMarket { get; set; }
    public DateTime? ExpiresAt { get; set; }
}

public class UpdateOrderDto
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderSide? Side { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderSide? Type { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderKind? Kind { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TimeInForce? TimeInForce { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OrderStatus? Status { get; set; }
    public decimal Quantity { get; set; }
    public decimal Price { get; set; }
    public decimal? StopPrice { get; set; }
    public decimal? TakeProfitPrice { get; set; }
    public decimal? TrailAmount { get; set; }
    public decimal? TrailPercent { get; set; }
    public decimal? StopLoss { get; set; }
    public decimal? StopMarket { get; set; }
    public DateTime? ExpiresAt { get; set; }
    /// <summary>Explicitly removes the expiration date when true.</summary>
    public bool ClearExpiresAt { get; set; }
}

public sealed class TradingSaleDto
{
    public DateTime? Date { get; init; }
    public DateTime? LastBuyAt { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal? TotalPrice { get; init; }
    public decimal Quantity { get; init; }
    public decimal RemainingQuantity { get; init; }
    public decimal AverageBuyPrice { get; init; }
    public decimal DifferencePerUnit { get; init; }
    public decimal ProfitLoss { get; init; }
}

public sealed class TradingPurchaseDto
{
    public DateTime? Date { get; init; }
    public decimal Quantity { get; init; }
    public decimal UnitPrice { get; init; }
}

public sealed class TradingStockDto
{
    public int StockId { get; init; }
    public string Isin { get; init; } = string.Empty;
    public string Ticker { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public decimal CurrentPrice { get; init; }
    public int SalesCount { get; init; }
    public decimal TotalProfitLoss { get; init; }
    public decimal RemainingQuantity { get; init; }
    public decimal AverageBuyPrice { get; init; }
    public IReadOnlyList<TradingSaleDto> Sales { get; init; } = [];
    public IReadOnlyList<TradingPurchaseDto> Purchases { get; init; } = [];
}
