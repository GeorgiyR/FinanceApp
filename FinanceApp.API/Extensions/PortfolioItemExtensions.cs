using Microsoft.EntityFrameworkCore;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;

namespace FinanceApp.API.Extensions;

public static class PortfolioItemExtensions
{
    /// <summary>
    /// Update portfolio items based on a transaction. Handles Buy, Sell and Dividend types.
    /// This is a best-effort implementation similar to OrdersController logic used when orders execute.
    /// </summary>
    public static void UpdatePortfolioItemsForTransaction(
    this AppDbContext context,
    int portfolioId,
    Transaction transaction)
    {
        if (transaction == null)
            return;

        if (!transaction.StockId.HasValue)
            return;

        if (transaction.Quantity.GetValueOrDefault() <= 0)
            return;

        var portfolioItem = context.PortfolioItems
            .FirstOrDefault(pi =>
                pi.PortfolioId == portfolioId &&
                pi.StockId == transaction.StockId.Value);

        switch (transaction.Type)
        {
            case TransactionType.Buy:
                {
                    if (portfolioItem != null)
                    {
                        var oldQuantity = portfolioItem.Quantity;
                        var newQuantity = oldQuantity + transaction.Quantity!.Value;

                        portfolioItem.BuyPrice =
                            ((portfolioItem.BuyPrice * oldQuantity) +
                             (transaction.GetEffectiveBuyUnitPrice() * transaction.Quantity.Value))
                            / newQuantity;

                        portfolioItem.Quantity = newQuantity;
                    }
                    else
                    {
                        context.PortfolioItems.Add(new PortfolioItem
                        {
                            PortfolioId = portfolioId,
                            StockId = transaction.StockId.Value,
                            Quantity = transaction.Quantity!.Value,
                            BuyPrice = transaction.GetEffectiveBuyUnitPrice(),
                            BoughtAt = transaction.CreatedAt
                        });
                    }

                    break;
                }

            case TransactionType.Sell:
                {
                    if (portfolioItem == null)
                        return;

                    portfolioItem.Quantity -= transaction.Quantity!.Value;

                    if (portfolioItem.Quantity <= 0)
                    {
                        context.PortfolioItems.Remove(portfolioItem);
                        break;
                    }

                    // FIFO: the shares sold first are the ones bought first, so the average
                    // price of the remaining position must be rebuilt from the later lots.
                    PortfolioFifoCostBasis.RecalculateAfterSale(
                        context,
                        portfolioId,
                        transaction.StockId.Value,
                        portfolioItem,
                        transaction,
                        portfolioItem.BuyPrice);

                    break;
                }

            case TransactionType.Dividend:
            case TransactionType.Deposit:
            case TransactionType.Withdrawal:
                break;
        }
    }
}
