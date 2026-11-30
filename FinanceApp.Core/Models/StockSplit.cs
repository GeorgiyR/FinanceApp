using System.ComponentModel.DataAnnotations.Schema;

namespace FinanceApp.Core.Models;

/// <summary>
/// A stock split for a catalog instrument. The factor describes how many shares
/// replace one old share (e.g. 4 for a 4:1 split, 0.1 for a 1:10 reverse split).
/// </summary>
public class StockSplit
{
    public int Id { get; set; }
    public int StockId { get; set; }
    public Stock Stock { get; set; } = null!;
    public DateTime SplitDate { get; set; }
    [Column(TypeName = "decimal(18,6)")]
    public decimal Factor { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
