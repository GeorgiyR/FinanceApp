using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace FinanceApp.Core.Models;

public enum TransactionType { Deposit, Withdrawal, Buy, Sell, Dividend }
public enum InstrumentCodeType { ISIN, Ticker }

public class Transaction
{
    public int Id { get; set; }
    public int PortfolioId { get; set; }
    public Portfolio Portfolio { get; set; } = null!;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TransactionType Type { get; set; }
    [Column(TypeName = "decimal(18,2)")]
    public decimal Amount { get; set; }
    [Column(TypeName = "decimal(18,2)")]
    public decimal SignedAmount { get; set; }
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Optional stock link (required for Buy, Sell, Dividend)
    public int? StockId { get; set; }
    public Stock? Stock { get; set; }

    // Optional order link for idempotent order-execution transactions
    public int? OrderId { get; set; }

    public string? InstrumentCode { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public InstrumentCodeType? InstrumentCodeType { get; set; }
    [Column(TypeName = "decimal(18,8)")]
    public decimal? Quantity { get; set; }
    [Column(TypeName = "decimal(18,8)")]
    public decimal? UnitPrice { get; set; }

    /// <summary>
    /// Signed commission implied by the difference between the booked cash amount
    /// and quantity * unit price. Buys store the fee as a negative expense; sells
    /// keep the difference as-is (negative when proceeds are net of fees, positive
    /// when proceeds exceed the trade value). Null for non-trade transactions or
    /// when quantity/unit price is unknown.
    /// </summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? Commission { get; set; }

    public void RecalculateCommission()
    {
        Commission = TransactionCommission.Calculate(Type, Amount, Quantity, UnitPrice);
    }

    /// <summary>
    /// Effective per-share cost of a buy, including the signed commission.
    /// Buys store the fee as a negative expense, so it increases the cost basis.
    /// </summary>
    public decimal GetEffectiveBuyUnitPrice()
    {
        var quantity = Quantity ?? 0m;
        if (quantity <= 0m)
            return UnitPrice ?? 0m;

        var unitPrice = UnitPrice ?? Amount / quantity;
        return Commission is decimal commission
            ? unitPrice - (commission / quantity)
            : unitPrice;
    }

    public decimal GetEffectiveSignedAmount() => TransactionDirection.ResolveSignedAmount(Type, Amount, SignedAmount);

    public void ApplySignedAmount(decimal signedAmount, TransactionType fallbackType)
    {
        SignedAmount = signedAmount;
        Amount = TransactionDirection.GetDisplayAmount(signedAmount);
        Type = TransactionDirection.ResolveType(signedAmount, fallbackType);
    }
}

public static class TransactionCommission
{
    /// <summary>
    /// Signed commission for a trade. Buys treat the difference as an expense, so
    /// the sign is inverted; sells keep the difference as-is. Only defined for
    /// trades with a known quantity and unit price.
    /// </summary>
    public static decimal? Calculate(
        TransactionType type,
        decimal amount,
        decimal? quantity,
        decimal? unitPrice)
    {
        if (type is not (TransactionType.Buy or TransactionType.Sell))
            return null;

        if (quantity is not decimal q || unitPrice is not decimal p)
            return null;

        if (q < 0m || p < 0m)
            return null;

        var difference = amount - (q * p);
        var signed = type == TransactionType.Buy ? -difference : difference;
        return Math.Round(signed, 2, MidpointRounding.AwayFromZero);
    }
}

public static class TransactionDirection
{
    public static bool HasStoredSignedAmount(decimal amount, decimal? signedAmount) =>
        signedAmount.HasValue && (signedAmount.Value != 0m || amount == 0m);

    /// <summary>
    /// Derives the signed cash-flow from a transaction type and a positive user-entered amount.
    /// Sign semantics: Deposit/Sell/Dividend = positive; Withdrawal/Buy = negative.
    /// </summary>
    public static decimal DeriveSignedAmount(TransactionType type, decimal positiveAmount)
    {
        var abs = decimal.Abs(positiveAmount);
        return type switch
        {
            TransactionType.Withdrawal or TransactionType.Buy => -abs,
            _ => abs,
        };
    }

    public static decimal ResolveSignedAmount(TransactionType type, decimal amount, decimal? signedAmount = null)
    {
        if (HasStoredSignedAmount(amount, signedAmount))
        {
            return signedAmount!.Value;
        }

        var normalizedAmount = decimal.Abs(amount);
        return type == TransactionType.Withdrawal ? -normalizedAmount : normalizedAmount;
    }

    public static TransactionType ResolveType(decimal signedAmount, TransactionType fallbackType)
    {
        if (signedAmount < 0m)
        {
            return TransactionType.Withdrawal;
        }

        if (signedAmount > 0m)
        {
            return TransactionType.Deposit;
        }

        return fallbackType;
    }

    public static decimal GetDisplayAmount(decimal signedAmount) => decimal.Abs(signedAmount);
}
