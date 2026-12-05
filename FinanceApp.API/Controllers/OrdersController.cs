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
    /// catalog (different exchanges) and orders must not be split between those copies.
    /// </summary>
    private static string GetTradingKey(Order order) =>
        !string.IsNullOrWhiteSpace(order.Stock?.Isin)
            ? order.Stock!.Isin
            : $"stock:{order.StockId}";

    private static string GetTransactionTradingKey(Transaction transaction, IReadOnlyDictionary<int, string> stockKeyById)
    {
        if (transaction.StockId is int stockId && stockKeyById.TryGetValue(stockId, out var key))
        {
            return key;
        }
        if (transaction.InstrumentCodeType == InstrumentCodeType.ISIN
            && !string.IsNullOrWhiteSpace(transaction.InstrumentCode))
        {
            return transaction.InstrumentCode.Trim();
        }
        if (transaction.Stock is not null)
        {
            return GetTradingKey(new Order { StockId = transaction.StockId ?? 0, Stock = transaction.Stock });
        }
        return string.Empty;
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

        var orders = await _context.Orders
            .AsNoTracking()
            .Where(o => o.PortfolioId == portfolioId && o.Status == OrderStatus.Executed)
            .Include(o => o.Stock)
            .OrderBy(o => o.ExecutedAt ?? o.CreatedAt)
            .ThenBy(o => o.Id)
            .ToListAsync();

        // Legacy imports can contain the very same execution several times, sometimes
        // attached to different catalog copies of the same ISIN. Collapse those exact
        // duplicates so one real sale produces one trading row.
        orders = orders
            .GroupBy(o => (
                Key: GetTradingKey(o),
                o.Side,
                Date: (o.ExecutedAt ?? o.CreatedAt).Date,
                Price: o.AverageFillPrice ?? o.Price,
                o.Quantity))
            .Select(g => g.OrderBy(o => o.Id).First())
            .OrderBy(o => o.ExecutedAt ?? o.CreatedAt)
            .ThenBy(o => o.Id)
            .ToList();

        // Current holdings are authoritative for the remaining quantity: shares can
        // arrive through a depot transfer, which has no buy order.
        var positionItems = await _context.PortfolioItems
            .AsNoTracking()
            .Where(i => i.PortfolioId == portfolioId)
            .Include(i => i.Stock)
            .ToListAsync();
        var positionQuantityByIsin = positionItems
            .Where(i => !string.IsNullOrWhiteSpace(i.Stock?.Isin))
            .GroupBy(i => i.Stock!.Isin!)
            .ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
        var positionQuantityByStockId = positionItems
            .GroupBy(i => i.StockId)
            .ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
        var positionAverageBuyByIsin = positionItems
            .Where(i => !string.IsNullOrWhiteSpace(i.Stock?.Isin) && i.BuyPrice > 0m)
            .GroupBy(i => i.Stock!.Isin!)
            .ToDictionary(g => g.Key, g =>
            {
                var totalQuantity = g.Sum(i => i.Quantity);
                return totalQuantity > 0m
                    ? g.Sum(i => i.Quantity * i.BuyPrice) / totalQuantity
                    : 0m;
            });
        var positionAverageBuyByStockId = positionItems
            .Where(i => i.BuyPrice > 0m)
            .GroupBy(i => i.StockId)
            .ToDictionary(g => g.Key, g =>
            {
                var totalQuantity = g.Sum(i => i.Quantity);
                return totalQuantity > 0m
                    ? g.Sum(i => i.Quantity * i.BuyPrice) / totalQuantity
                    : 0m;
            });
        var positionStockByIsin = positionItems
            .Where(i => !string.IsNullOrWhiteSpace(i.Stock?.Isin))
            .GroupBy(i => i.Stock!.Isin!)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(i => i.Quantity).First().Stock!);
        var positionStockByStockId = positionItems
            .GroupBy(i => i.StockId)
            .ToDictionary(g => g.Key, g => g.First().Stock!);

        // The booking amount of a trade lives in Transactions, not in Orders. Buys
        // carry the signed adjustment that belongs to the cost basis; sells carry
        // the booked proceeds. Prefer the explicit order link; legacy imports
        // without it are matched by ISIN, quantity and unit price.
        var tradeTransactions = await _context.Transactions
            .AsNoTracking()
            .Where(t => t.PortfolioId == portfolioId
                && (t.Type == TransactionType.Buy || t.Type == TransactionType.Sell))
            .Include(t => t.Stock)
            .OrderBy(t => t.CreatedAt)
            .ThenBy(t => t.Id)
            .ToListAsync();
        var sellTransactions = tradeTransactions
            .Where(t => t.Type == TransactionType.Sell)
            .ToList();
        var transactionsByOrderId = tradeTransactions
            .Where(t => t.OrderId.HasValue)
            .GroupBy(t => t.OrderId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        // Transactions are the single source of truth for trades. An automatically
        // triggered order without a linked booking is a leftover from the old two-way
        // synchronization and must not appear in trading on its own.
        orders = orders
            .Where(o => o.ExecutionSource != OrderExecutionSource.Automatic
                || transactionsByOrderId.ContainsKey(o.Id))
            .ToList();

        var stockKeyById = new Dictionary<int, string>();
        foreach (var order in orders.Where(o => o.Stock is not null))
        {
            stockKeyById.TryAdd(order.StockId, GetTradingKey(order));
        }
        foreach (var item in positionItems.Where(i => i.Stock is not null))
        {
            stockKeyById.TryAdd(item.StockId, GetTradingKey(new Order { StockId = item.StockId, Stock = item.Stock }));
        }
        var usedTransactionIds = new HashSet<int>();

        var tradingStockIds = orders.Select(o => o.StockId)
            .Concat(positionItems.Select(i => i.StockId))
            .Distinct()
            .ToList();
        var tradingIsins = orders.Select(o => o.Stock?.Isin)
            .Concat(positionItems.Select(i => i.Stock?.Isin))
            .Where(isin => !string.IsNullOrWhiteSpace(isin))
            .Select(isin => isin!)
            .Distinct()
            .ToList();
        List<StockSplit> splits;
        try
        {
            splits = await _context.StockSplits
                .AsNoTracking()
                .Include(x => x.Stock)
                .Where(x => tradingStockIds.Contains(x.StockId)
                    || (x.Stock!.Isin != null && tradingIsins.Contains(x.Stock.Isin)))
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
                ? x.Stock!.Isin!
                : $"stock:{x.StockId}")
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(x => (x.SplitDate.Date, x.Factor))
                    .Select(x => x.First())
                    .OrderBy(x => x.SplitDate)
                    .ToList());

        var result = new List<TradingStockDto>();
        foreach (var group in orders.GroupBy(GetTradingKey))
        {
            var groupOrders = group.ToList();

            var positionStockIds = groupOrders
                .Select(o => o.StockId)
                .Distinct()
                .Where(positionQuantityByStockId.ContainsKey)
                .ToList();

            var positionQuantity = positionQuantityByIsin.TryGetValue(group.Key, out var knownPosition)
                ? knownPosition
                : positionStockIds.Count > 0
                    ? positionStockIds.Sum(stockId => positionQuantityByStockId[stockId])
                    : (decimal?)null;

            var positionAverageBuy = positionAverageBuyByIsin.TryGetValue(group.Key, out var knownAverage)
                ? knownAverage
                : 0m;
            if (positionAverageBuy <= 0m && positionStockIds.Count > 0)
            {
                var totalQuantity = positionStockIds.Sum(stockId => positionQuantityByStockId[stockId]);
                if (totalQuantity > 0m)
                {
                    positionAverageBuy = positionStockIds
                        .Sum(stockId => positionQuantityByStockId[stockId] * positionAverageBuyByStockId.GetValueOrDefault(stockId))
                        / totalQuantity;
                }
            }

            var groupSplits = splitsByTradingKey.TryGetValue(group.Key, out var knownSplits)
                ? knownSplits
                : [];

            // Shares can arrive through a depot transfer: they have no buy order but
            // are part of the current position. Their cost comes from the position's
            // average price; shares with real buy orders still use those orders.
            var boughtQuantity = groupOrders
                .Where(o => o.Side == OrderSide.Buy)
                .Sum(o => o.Quantity * SplitFactorAfter(groupSplits, o.ExecutedAt ?? o.CreatedAt));
            var soldQuantity = groupOrders
                .Where(o => o.Side != OrderSide.Buy && (o.AverageFillPrice ?? o.Price) > 0m)
                .Sum(o => o.Quantity * SplitFactorAfter(groupSplits, o.ExecutedAt ?? o.CreatedAt));
            var transferredQuantity = positionQuantity is decimal quantityInPosition
                ? Math.Max(0m, quantityInPosition - (boughtQuantity - soldQuantity))
                : 0m;
            var usePositionCost = transferredQuantity > 0m && positionAverageBuy > 0m;

            if (!groupOrders.Any(o => o.Side == OrderSide.Buy) && transferredQuantity <= 0m) continue;

            // FIFO: the earliest purchased shares are sold first. Transferred shares
            // (no buy order) are treated as the oldest lot at the position's average price.
            var lots = new Queue<TradingLot>();
            if (usePositionCost)
            {
                lots.Enqueue(new TradingLot(transferredQuantity, positionAverageBuy, date: null));
            }

            decimal averageBuyPrice = usePositionCost ? positionAverageBuy : 0m;
            decimal totalBuyQuantity = 0m;
            decimal totalBuyCost = 0m;
            DateTime? lastBuyAt = null;
            var sales = new List<TradingSaleDto>();

            foreach (var order in groupOrders)
            {
                var rawPrice = order.AverageFillPrice ?? order.Price;
                var executedAt = order.ExecutedAt ?? order.CreatedAt;
                var factorAfter = SplitFactorAfter(groupSplits, executedAt);

                // Recalculate pre-split orders into current share units. P&L stays the
                // same because price is divided by the same factor quantity is multiplied by.
                var price = factorAfter > 0m ? rawPrice / factorAfter : rawPrice;
                var orderQuantity = factorAfter * order.Quantity;

                if (order.Side == OrderSide.Buy)
                {
                    // Include the signed adjustment from the linked booking in the cost
                    // basis. A buy stores its fee as a negative commission, so the
                    // effective unit price is higher than the fill price.
                    var effectiveBuyPrice = price;
                    if (transactionsByOrderId.TryGetValue(order.Id, out var buyBooking)
                        && buyBooking.Type == TransactionType.Buy)
                    {
                        var bookedUnitPrice = buyBooking.GetEffectiveBuyUnitPrice();
                        if (bookedUnitPrice > 0m)
                        {
                            effectiveBuyPrice = factorAfter > 0m ? bookedUnitPrice / factorAfter : bookedUnitPrice;
                        }
                    }

                    lots.Enqueue(new TradingLot(orderQuantity, effectiveBuyPrice, executedAt));
                    totalBuyQuantity += orderQuantity;
                    totalBuyCost += orderQuantity * effectiveBuyPrice;
                    if (!usePositionCost)
                    {
                        averageBuyPrice = totalBuyQuantity > 0m ? totalBuyCost / totalBuyQuantity : 0m;
                    }
                    lastBuyAt = executedAt;
                    continue;
                }

                // Sell orders without a known sale price (legacy imports) are ignored
                // completely: no sale row, no P&L and no quantity change.
                if (rawPrice <= 0m) continue;

                var remainingToSell = orderQuantity;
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
                // Value the uncovered remainder at the last known average purchase price.
                if (remainingToSell > 0m)
                {
                    costTotal += remainingToSell * (averageBuyPrice > 0m ? averageBuyPrice : positionAverageBuy);
                }

                var costBasis = orderQuantity > 0m ? costTotal / orderQuantity : 0m;
                var difference = price - costBasis;

                Transaction? booking = null;
                if (transactionsByOrderId.TryGetValue(order.Id, out var linkedBooking)
                    && !usedTransactionIds.Contains(linkedBooking.Id))
                {
                    booking = linkedBooking;
                }
                else
                {
                    var candidates = sellTransactions
                        .Where(t => !usedTransactionIds.Contains(t.Id)
                            && string.Equals(GetTransactionTradingKey(t, stockKeyById), group.Key, StringComparison.OrdinalIgnoreCase)
                            && (t.Quantity is null || Math.Abs(t.Quantity.Value - order.Quantity) <= 0.0000001m))
                        .ToList();
                    booking = candidates
                        .Where(t => t.UnitPrice is null || Math.Abs(t.UnitPrice.Value - rawPrice) <= 0.02m)
                        .OrderBy(t => Math.Abs((t.CreatedAt - executedAt).TotalDays))
                        .FirstOrDefault()
                        ?? candidates
                            .OrderBy(t => Math.Abs((t.CreatedAt - executedAt).TotalDays))
                            .FirstOrDefault();
                }
                if (booking is not null)
                {
                    usedTransactionIds.Add(booking.Id);
                }

                var totalPrice = booking?.Amount;
                sales.Add(new TradingSaleDto
                {
                    Date = executedAt,
                    LastBuyAt = earliestConsumedBuyAt ?? lastBuyAt,
                    UnitPrice = price,
                    TotalPrice = totalPrice,
                    Quantity = orderQuantity,
                    AverageBuyPrice = costBasis,
                    DifferencePerUnit = difference,
                    // Booked total proceeds minus the cost of the sold quantity.
                    // Without a transaction, fall back to the unit-price calculation.
                    ProfitLoss = (totalPrice ?? price * orderQuantity) - costBasis * orderQuantity,
                });
            }

            positionStockByIsin.TryGetValue(group.Key, out var positionStock);
            if (positionStock is null && positionStockIds.Count > 0)
            {
                positionStock = positionStockByStockId[positionStockIds[0]];
            }

            result.Add(new TradingStockDto
            {
                StockId = groupOrders[0].StockId,
                Isin = groupOrders[0].Stock?.Isin ?? string.Empty,
                Ticker = positionStock?.Ticker ?? groupOrders[0].Stock?.Ticker ?? string.Empty,
                Name = positionStock?.Name ?? groupOrders[0].Stock?.Name ?? string.Empty,
                SalesCount = sales.Count,
                TotalProfitLoss = sales.Sum(x => x.ProfitLoss),
                RemainingQuantity = positionQuantity ?? 0m,
                AverageBuyPrice = averageBuyPrice,
                Sales = sales.OrderByDescending(x => x.Date).ToList(),
            });
        }

        return Ok(result.OrderBy(x => x.Ticker).ToList());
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
    public decimal AverageBuyPrice { get; init; }
    public decimal DifferencePerUnit { get; init; }
    public decimal ProfitLoss { get; init; }
}

public sealed class TradingStockDto
{
    public int StockId { get; init; }
    public string Isin { get; init; } = string.Empty;
    public string Ticker { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int SalesCount { get; init; }
    public decimal TotalProfitLoss { get; init; }
    public decimal RemainingQuantity { get; init; }
    public decimal AverageBuyPrice { get; init; }
    public IReadOnlyList<TradingSaleDto> Sales { get; init; } = [];
}
