using FinanceApp.Core.Models;

namespace FinanceApp.API.Services;

/// <summary>
/// Describes how a single Yahoo Finance quoteSummary module was received.
/// </summary>
public enum YahooFundamentalsModuleStatus
{
    /// <summary>The module was absent from the response.</summary>
    Missing = 0,
    /// <summary>The module was present but contained no useful values.</summary>
    Empty = 1,
    /// <summary>The module was present but could not be processed (wrong shape or provider error).</summary>
    Failed = 2,
    /// <summary>The module was received with useful values, but some indicators were absent.</summary>
    PartialData = 3,
    /// <summary>The module was received with useful values and the expected indicators were present.</summary>
    Available = 4
}

/// <summary>
/// Module-level completeness report built from the current Yahoo Finance response.
/// It is intentionally based on what Yahoo returned now, not on values merged with the database.
/// </summary>
public sealed record YahooFundamentalsModuleReport(
    IReadOnlyDictionary<string, YahooFundamentalsModuleStatus> Modules,
    bool HasValuationMetrics,
    bool HasFinancialData,
    bool HasIncomeStatementData,
    bool HasBalanceSheetData,
    bool HasCashFlowData,
    bool HasEarningsData)
{
    /// <summary>
    /// A response is complete when every core fundamentals category was actually received
    /// with useful data. Earnings, cash flow/FCF and optional indicators are not required.
    /// </summary>
    public bool IsComplete =>
        HasValuationMetrics &&
        HasFinancialData &&
        HasIncomeStatementData &&
        HasBalanceSheetData;

    public YahooFundamentalsModuleStatus GetStatus(string moduleName) =>
        Modules.TryGetValue(moduleName, out var status)
            ? status
            : YahooFundamentalsModuleStatus.Missing;

    public static bool IsUsableStatus(YahooFundamentalsModuleStatus status) =>
        status is YahooFundamentalsModuleStatus.PartialData or YahooFundamentalsModuleStatus.Available;
}

/// <summary>
/// Structural completeness check used for persisted snapshots and as a fallback
/// when no module-level Yahoo report is available.
/// </summary>
public static class FundamentalsCompleteness
{
    public static bool IsComplete(CompanyFundamentalsSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return false;
        }

        return HasValuationMetrics(snapshot) &&
               HasFinancialData(snapshot) &&
               HasIncomeStatementData(snapshot) &&
               HasBalanceSheetData(snapshot);
    }

    public static bool HasValuationMetrics(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.MarketCap.HasValue ||
        snapshot.EnterpriseValue.HasValue ||
        snapshot.PeRatio.HasValue ||
        snapshot.ForwardPeRatio.HasValue ||
        snapshot.PbRatio.HasValue ||
        snapshot.DividendYield.HasValue;

    public static bool HasFinancialData(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.TotalDebt.HasValue ||
        snapshot.CashAndEquivalents.HasValue;

    public static bool HasIncomeStatementData(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.Periods.Any(period =>
            period.Revenue.HasValue ||
            period.OperatingIncome.HasValue ||
            period.NetIncome.HasValue ||
            period.Ebitda.HasValue);

    public static bool HasBalanceSheetData(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.Periods.Any(period =>
            period.TotalAssets.HasValue ||
            period.TotalLiabilities.HasValue ||
            period.TotalDebt.HasValue);

    public static bool HasCashFlowData(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.Periods.Any(period =>
            period.OperatingCashFlow.HasValue ||
            period.CapitalExpenditures.HasValue ||
            period.FreeCashFlow.HasValue);

    public static bool HasEarningsData(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.EarningsEvents.Any(earningsEvent =>
            earningsEvent.ReportDate.HasValue ||
            earningsEvent.EpsEstimate.HasValue ||
            earningsEvent.EpsReported.HasValue ||
            earningsEvent.RevenueEstimate.HasValue ||
            earningsEvent.RevenueReported.HasValue);
}
