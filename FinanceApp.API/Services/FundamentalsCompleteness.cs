using FinanceApp.Core.Models;

namespace FinanceApp.API.Services;

/// <summary>
/// Structural completeness check for a fundamentals snapshot.
/// A snapshot is treated as complete only when every core section has usable data:
/// valuation metrics, financial data, income statement, balance sheet, cash flow and earnings.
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
               HasBalanceSheetData(snapshot) &&
               HasCashFlowData(snapshot) &&
               HasEarningsData(snapshot);
    }

    public static bool HasValuationMetrics(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.MarketCap.HasValue ||
        snapshot.EnterpriseValue.HasValue ||
        snapshot.PeRatio.HasValue ||
        snapshot.ForwardPeRatio.HasValue ||
        snapshot.PbRatio.HasValue ||
        snapshot.DividendYield.HasValue;

    public static bool HasFinancialData(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.TotalDebt.HasValue &&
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
        snapshot.Periods.Any(period => period.FreeCashFlow.HasValue);

    public static bool HasEarningsData(CompanyFundamentalsSnapshot snapshot) =>
        snapshot.EarningsEvents.Any(earningsEvent =>
            earningsEvent.ReportDate.HasValue ||
            earningsEvent.EpsEstimate.HasValue ||
            earningsEvent.EpsReported.HasValue ||
            earningsEvent.RevenueEstimate.HasValue ||
            earningsEvent.RevenueReported.HasValue);
}
