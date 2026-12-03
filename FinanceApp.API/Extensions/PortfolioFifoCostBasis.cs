using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceApp.API.Extensions;

/// <summary>
/// Rebuilds a position's average buy price from its buy lots using FIFO.
/// The earliest purchased shares are considered sold first, so after a sale the
/// remaining average price reflects only the lots that are still held.
/// </summary>
public static class PortfolioFifoCostBasis
{
    /// <summary>
    /// Recalculates <see cref="PortfolioItem.BuyPrice"/> after a sale.
    /// </summary>
    /// <param name="context">Database context used to read the trade history.</param>
    /// <param name="portfolioId">Portfolio that owns the position.</param>
    /// <param name="stockId">Stock of the position.</param>
    /// <param name="item">Position whose quantity has already been reduced by the sale.</param>
    /// <param name="pendingTransaction">
    /// A sale that has not been persisted yet (for example a newly created transaction).
    /// Pass <c>null</c> when the sale is already stored in the database.
    /// </param>
    /// <param name="fallbackBuyPrice">
    /// Average price used for shares that have no buy transaction (transferred or manually
    /// added positions). Pass the position's average price before the sale.
    /// </param>
    public static void RecalculateAfterSale(
        AppDbContext context,
        int portfolioId,
        int stockId,
        PortfolioItem item,
        Transaction? pendingTransaction,
        decimal fallbackBuyPrice)
    {
        if (item is null || item.Quantity <= 0m)
        {
            return;
        }

        var events = new List<TradeEvent>();
        decimal boughtQuantity = 0m;
        decimal soldQuantity = 0m;

        // Materialize tracked transactions so unsaved edits are respected. Added (not yet
        // saved) transactions are not returned by a query, so the pending sale is passed in.
        var transactions = context.Transactions
            .Where(t => t.PortfolioId == portfolioId
                && t.StockId == stockId
                && (t.Type == TransactionType.Buy || t.Type == TransactionType.Sell)
                && t.Quantity != null
                && t.Quantity > 0m)
            .ToList();

        foreach (var transaction in transactions)
        {
            AddTradeEvent(transaction, events, ref boughtQuantity, ref soldQuantity);
        }

        if (pendingTransaction is not null && pendingTransaction.Id == 0)
        {
            AddTradeEvent(pendingTransaction, events, ref boughtQuantity, ref soldQuantity);
        }

        // Shares that cannot be explained by buy transactions are treated as the oldest lot
        // (they were transferred or added manually before any recorded trade).
        var unexplainedQuantity = item.Quantity - (boughtQuantity - soldQuantity);
        if (unexplainedQuantity > 0m)
        {
            events.Add(new TradeEvent(
                DateTime.MinValue,
                int.MinValue,
                IsBuy: true,
                Quantity: unexplainedQuantity,
                Price: fallbackBuyPrice));
        }

        events.Sort(static (left, right) =>
        {
            var byDate = left.Date.CompareTo(right.Date);
            return byDate != 0 ? byDate : left.Order.CompareTo(right.Order);
        });

        var lots = new Queue<Lot>();
        decimal uncoveredSaleQuantity = 0m;

        foreach (var tradeEvent in events)
        {
            if (tradeEvent.IsBuy)
            {
                var quantity = tradeEvent.Quantity;

                // A backdated sale can temporarily exceed the known inventory. Later buys
                // cover that deficit first, exactly like a FIFO replay would.
                if (uncoveredSaleQuantity > 0m)
                {
                    var covered = Math.Min(uncoveredSaleQuantity, quantity);
                    uncoveredSaleQuantity -= covered;
                    quantity -= covered;
                }

                if (quantity > 0m)
                {
                    lots.Enqueue(new Lot(quantity, tradeEvent.Price, tradeEvent.Date));
                }

                continue;
            }

            var remainingToSell = tradeEvent.Quantity;
            while (remainingToSell > 0m && lots.Count > 0)
            {
                var lot = lots.Peek();
                var taken = Math.Min(lot.Quantity, remainingToSell);
                lot.Quantity -= taken;
                remainingToSell -= taken;

                if (lot.Quantity <= 0m)
                {
                    lots.Dequeue();
                }
            }

            if (remainingToSell > 0m)
            {
                uncoveredSaleQuantity += remainingToSell;
            }
        }

        ReconcileWithPositionQuantity(lots, item.Quantity, fallbackBuyPrice, item.BoughtAt);

        var remainingLotQuantity = lots.Sum(lot => lot.Quantity);
        if (remainingLotQuantity <= 0m)
        {
            return;
        }

        item.BuyPrice = lots.Sum(lot => lot.Quantity * lot.Price) / remainingLotQuantity;

        var earliestRemainingDate = lots.Min(lot => lot.Date);
        if (earliestRemainingDate > DateTime.MinValue)
        {
            item.BoughtAt = earliestRemainingDate;
        }
    }

    private static void AddTradeEvent(
        Transaction transaction,
        List<TradeEvent> events,
        ref decimal boughtQuantity,
        ref decimal soldQuantity)
    {
        var quantity = transaction.Quantity ?? 0m;
        if (quantity <= 0m)
        {
            return;
        }

        if (transaction.Type == TransactionType.Buy)
        {
            var price = transaction.UnitPrice ?? transaction.Amount / quantity;
            events.Add(new TradeEvent(transaction.CreatedAt, transaction.Id, IsBuy: true, quantity, price));
            boughtQuantity += quantity;
            return;
        }

        if (transaction.Type == TransactionType.Sell)
        {
            events.Add(new TradeEvent(transaction.CreatedAt, transaction.Id, IsBuy: false, quantity, Price: 0m));
            soldQuantity += quantity;
        }
    }

    /// <summary>
    /// Keeps the replayed lots aligned with the actual position quantity. This covers
    /// positions whose quantity was changed manually without a matching transaction.
    /// </summary>
    private static void ReconcileWithPositionQuantity(
        Queue<Lot> lots,
        decimal positionQuantity,
        decimal fallbackBuyPrice,
        DateTime fallbackDate)
    {
        var replayedQuantity = lots.Sum(lot => lot.Quantity);

        if (replayedQuantity > positionQuantity)
        {
            var quantityToRemove = replayedQuantity - positionQuantity;
            while (quantityToRemove > 0m && lots.Count > 0)
            {
                var lot = lots.Peek();
                var taken = Math.Min(lot.Quantity, quantityToRemove);
                lot.Quantity -= taken;
                quantityToRemove -= taken;

                if (lot.Quantity <= 0m)
                {
                    lots.Dequeue();
                }
            }

            return;
        }

        if (replayedQuantity < positionQuantity)
        {
            lots.Enqueue(new Lot(positionQuantity - replayedQuantity, fallbackBuyPrice, fallbackDate));
        }
    }

    private sealed class Lot
    {
        public Lot(decimal quantity, decimal price, DateTime date)
        {
            Quantity = quantity;
            Price = price;
            Date = date;
        }

        public decimal Quantity { get; set; }
        public decimal Price { get; }
        public DateTime Date { get; }
    }

    private readonly record struct TradeEvent(
        DateTime Date,
        int Order,
        bool IsBuy,
        decimal Quantity,
        decimal Price);
}
