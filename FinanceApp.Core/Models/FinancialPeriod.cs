namespace FinanceApp.Core.Models;

public enum PeriodType
{
    Annual,
    Quarterly
}

public class FinancialPeriod
{
    public int Id { get; set; }
    public int SnapshotId { get; set; }
    public PeriodType PeriodType { get; set; }
    public int? FiscalYear { get; set; }
    public int? FiscalQuarter { get; set; }
    public DateTime? PeriodEndDate { get; set; }
    public string? ReportedCurrency { get; set; }
    public decimal? Revenue { get; set; }
    public decimal? OperatingIncome { get; set; }
    public decimal? NetIncome { get; set; }
    public decimal? EpsReported { get; set; }
    public decimal? EpsEstimate { get; set; }
    /// <summary>
    /// Normalized EBITDA for the period, in <see cref="ReportedCurrency"/>, stored as reported
    /// by Yahoo fundamentals-timeseries (<c>annualNormalizedEBITDA</c>/<c>quarterlyNormalizedEBITDA</c>).
    /// The provider value is preserved without recalculation (not <c>OperatingIncome + D&amp;A</c>).
    /// This is a period value only; TTM EBITDA is stored separately in
    /// <see cref="CompanyFundamentalsSnapshot.EbitdaTtm"/> and comes from <c>financialData.ebitda</c>.
    /// </summary>
    public decimal? Ebitda { get; set; }
    public decimal? TotalDebt { get; set; }
    public decimal? TotalAssets { get; set; }
    public decimal? TotalLiabilities { get; set; }
    /// <summary>
    /// Cash flow from operating activities for the period, in <see cref="ReportedCurrency"/>.
    /// </summary>
    public decimal? OperatingCashFlow { get; set; }
    /// <summary>
    /// Capital expenditures as reported by the source, in <see cref="ReportedCurrency"/>.
    /// The original Yahoo value is preserved: negative values represent cash outflow.
    /// Do not apply Math.Abs() or change the sign when storing this value.
    /// </summary>
    public decimal? CapitalExpenditures { get; set; }
    /// <summary>
    /// Free cash flow for the period, in <see cref="ReportedCurrency"/>.
    /// </summary>
    public decimal? FreeCashFlow { get; set; }
    public string Source { get; set; } = "Yahoo Finance";
    public DateTime? AsOfDate { get; set; }
    public DateTime FetchedAtUtc { get; set; }

    public CompanyFundamentalsSnapshot? Snapshot { get; set; }
}
