using System.Globalization;
using System.Net;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FinanceApp.Core.Tests;

public class YahooFundamentalsServiceTests
{
    private const string ValidMinimalPayload =
        """{"quoteSummary":{"result":[{"summaryDetail":{"marketCap":{"raw":123456},"currency":"USD"}}]}}""";

    private const string CompleteCoreModulesPayload =
        """
        {
          "quoteSummary": {
            "result": [
              {
                "summaryDetail": { "marketCap": { "raw": 1000 }, "trailingPE": { "raw": 20 }, "currency": "USD" },
                "financialData": { "totalDebt": { "raw": 100 }, "totalCash": { "raw": 50 }, "financialCurrency": "USD" },
                "defaultKeyStatistics": { "enterpriseValue": { "raw": 900 } },
                "incomeStatementHistoryQuarterly": {
                  "incomeStatementHistory": [
                    { "endDate": { "raw": 1775001600 }, "totalRevenue": { "raw": 100 }, "netIncome": { "raw": 10 }, "currencyCode": "USD" }
                  ]
                },
                "balanceSheetHistoryQuarterly": {
                  "balanceSheetStatements": [
                    { "endDate": { "raw": 1775001600 }, "currencyCode": "USD", "totalAssets": { "raw": 500 }, "totalLiab": { "raw": 200 } }
                  ]
                },
                "cashflowStatementHistoryQuarterly": {
                  "cashflowStatements": [
                    { "endDate": { "raw": 1775001600 }, "currencyCode": "USD", "totalCashFromOperatingActivities": { "raw": 30 }, "capitalExpenditures": { "raw": -10 } }
                  ]
                },
                "earningsHistory": {
                  "history": [
                    {
                      "period": "-1q",
                      "quarter": { "raw": 1775001600, "fmt": "2026-04-01" },
                      "epsActual": { "raw": 1.0, "fmt": "1.00" },
                      "epsEstimate": { "raw": 0.9, "fmt": "0.90" },
                      "revenueEstimate": { "raw": 80 },
                      "revenueActual": { "raw": 90 },
                      "currency": "USD"
                    }
                  ]
                },
                "calendarEvents": {
                  "earnings": {
                    "earningsDate": [ { "raw": 1776001600 } ]
                  }
                }
              }
            ]
          }
        }
        """;

    private const string MissingBalanceAndCashFlowPayload =
        """
        {
          "quoteSummary": {
            "result": [
              {
                "summaryDetail": { "marketCap": { "raw": 1000 }, "trailingPE": { "raw": 20 }, "currency": "USD" },
                "financialData": { "totalDebt": { "raw": 100 }, "totalCash": { "raw": 50 }, "financialCurrency": "USD" },
                "incomeStatementHistoryQuarterly": {
                  "incomeStatementHistory": [
                    { "endDate": { "raw": 1775001600 }, "currencyCode": "USD", "totalRevenue": { "raw": 100 }, "netIncome": { "raw": 10 } }
                  ]
                },
                "earningsHistory": {
                  "history": [
                    {
                      "period": "-1q",
                      "quarter": { "raw": 1775001600, "fmt": "2026-04-01" },
                      "epsActual": { "raw": 1.0, "fmt": "1.00" },
                      "currency": "USD"
                    }
                  ]
                }
              }
            ]
          }
        }
        """;

    private const string DefaultSummaryDetailModule =
        """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"priceToBook":{"raw":3},"currency":"USD"}""";

    private const string DefaultFinancialDataModule =
        """{"totalDebt":{"raw":100},"totalCash":{"raw":50},"financialCurrency":"USD"}""";

    private const string DefaultDefaultKeyStatisticsModule =
        """{"enterpriseValue":{"raw":900},"priceToBook":{"raw":3}}""";

    private const string DefaultIncomeQuarterlyModule =
        """{"incomeStatementHistory":[{"endDate":{"raw":1775001600},"currencyCode":"USD","totalRevenue":{"raw":100},"operatingIncome":{"raw":20},"netIncome":{"raw":10}}]}""";

    private const string DefaultBalanceQuarterlyModule =
        """{"balanceSheetStatements":[{"endDate":{"raw":1775001600},"currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200}}]}""";

    private const string DefaultCashflowQuarterlyModule =
        """{"cashflowStatements":[{"endDate":{"raw":1775001600},"currencyCode":"USD","totalCashFromOperatingActivities":{"raw":30},"capitalExpenditures":{"raw":-10}}]}""";

    private const string DefaultEarningsHistoryModule =
        """{"history":[{"period":"-1q","quarter":{"raw":1775001600,"fmt":"2026-04-01"},"epsActual":{"raw":1.0,"fmt":"1.00"},"epsEstimate":{"raw":0.9,"fmt":"0.90"},"revenueEstimate":{"raw":80},"revenueActual":{"raw":90},"currency":"USD"}]}""";

    private const string DefaultCalendarEventsModule =
        """{"earnings":{"earningsDate":[{"raw":1776001600}]}}""";

    [Fact]
    public async Task GetFundamentalsAsync_CompletePayload_MarksCoreModulesAvailableAndIsComplete()
    {
        var result = await GetFundamentalsAsync(BuildCorePayload());

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport!.GetStatus("summaryDetail"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport.GetStatus("financialData"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport.GetStatus("defaultKeyStatistics"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport.GetStatus("incomeStatementHistoryQuarterly"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport.GetStatus("balanceSheetHistoryQuarterly"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport.GetStatus("cashflowStatementHistoryQuarterly"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport.GetStatus("earningsHistory"));
        Assert.True(result.ModuleReport.HasValuationMetrics);
        Assert.True(result.ModuleReport.HasFinancialData);
        Assert.True(result.ModuleReport.HasIncomeStatementData);
        Assert.True(result.ModuleReport.HasBalanceSheetData);
    }

    [Fact]
    public async Task GetFundamentalsAsync_WithoutEarnings_RemainsComplete()
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport!.GetStatus("earningsHistory"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("earningsTrend"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("calendarEvents"));
        Assert.False(result.ModuleReport.HasEarningsData);
        Assert.Empty(result.Snapshot!.EarningsEvents);
    }

    [Fact]
    public async Task GetFundamentalsAsync_WithoutCashFlow_RemainsComplete()
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(cashflowQuarterly: null));

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport!.GetStatus("cashflowStatementHistoryQuarterly"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("cashflowStatementHistory"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("cashflowStatement"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("cashflowStatementQuarterly"));
        Assert.False(result.ModuleReport.HasCashFlowData);
        Assert.All(result.Snapshot!.Periods, period => Assert.Null(period.FreeCashFlow));
    }

    [Fact]
    public async Task GetFundamentalsAsync_DebtWithoutCash_IsPartialModuleButComplete()
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(
            financialData: """{"totalDebt":{"raw":100},"financialCurrency":"USD"}"""));

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, result.ModuleReport!.GetStatus("financialData"));
        Assert.True(result.ModuleReport.HasFinancialData);
        Assert.Equal(100m, result.Snapshot!.TotalDebt);
        Assert.Null(result.Snapshot.CashAndEquivalents);
    }

    [Fact]
    public async Task GetFundamentalsAsync_CashWithoutDebt_IsPartialModuleButComplete()
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(
            financialData: """{"totalCash":{"raw":50},"financialCurrency":"USD"}"""));

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, result.ModuleReport!.GetStatus("financialData"));
        Assert.True(result.ModuleReport.HasFinancialData);
        Assert.Null(result.Snapshot!.TotalDebt);
        Assert.Equal(50m, result.Snapshot.CashAndEquivalents);
    }

    [Fact]
    public async Task GetFundamentalsAsync_MissingBalanceModule_IsIncomplete()
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(balanceQuarterly: null));

        Assert.True(result.IsSuccess);
        Assert.False(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport!.GetStatus("balanceSheetHistoryQuarterly"));
        Assert.False(result.ModuleReport.HasBalanceSheetData);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"balanceSheetStatements":[]}""")]
    [InlineData("""{"balanceSheetStatements":[{"endDate":{"raw":1775001600}}]}""")]
    public async Task GetFundamentalsAsync_PresentButEmptyModule_IsIncomplete(string balanceModule)
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(balanceQuarterly: balanceModule));

        Assert.True(result.IsSuccess);
        Assert.False(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.Empty, result.ModuleReport!.GetStatus("balanceSheetHistoryQuarterly"));
        Assert.False(result.ModuleReport.HasBalanceSheetData);
    }

    [Theory]
    [InlineData("""{"balanceSheetStatements":{"unexpected":"shape"}}""")]
    [InlineData("""{"error":{"code":"Failed"}}""")]
    [InlineData("""[]""")]
    public async Task GetFundamentalsAsync_FailedModule_IsIncomplete(string balanceModule)
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(balanceQuarterly: balanceModule));

        Assert.True(result.IsSuccess);
        Assert.False(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.Failed, result.ModuleReport!.GetStatus("balanceSheetHistoryQuarterly"));
        Assert.False(result.ModuleReport.HasBalanceSheetData);
    }

    [Fact]
    public async Task GetFundamentalsAsync_PartialModuleIndicators_ArePartialButUsable()
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(
            summaryDetail: """{"marketCap":{"raw":1000}}""",
            incomeQuarterly: """{"incomeStatementHistory":[{"endDate":{"raw":1775001600},"totalRevenue":{"raw":100}}]}"""));

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, result.ModuleReport!.GetStatus("summaryDetail"));
        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, result.ModuleReport.GetStatus("incomeStatementHistoryQuarterly"));
        Assert.True(result.ModuleReport.HasValuationMetrics);
        Assert.True(result.ModuleReport.HasIncomeStatementData);
    }

    [Fact]
    public async Task GetFundamentalsAsync_SingleUsefulModule_AcceptsPartialResponseButIsNotComplete()
    {
        var result = await GetFundamentalsAsync(
            """{"quoteSummary":{"result":[{"financialData":{"totalDebt":{"raw":987654},"financialCurrency":"USD"}}]}}""");

        Assert.True(result.IsSuccess);
        Assert.False(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, result.ModuleReport!.GetStatus("financialData"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("summaryDetail"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("incomeStatementHistory"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("balanceSheetHistory"));
        Assert.True(result.ModuleReport.HasFinancialData);
        Assert.False(result.ModuleReport.HasValuationMetrics);
        Assert.False(result.ModuleReport.HasIncomeStatementData);
        Assert.False(result.ModuleReport.HasBalanceSheetData);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FourConsecutiveQuarters_CalculatesAllTtmIndicators()
    {
        var income = BuildIncomeModule(
            ("2025-03-31", 10m, 1m, 3m, 2m),
            ("2025-06-30", 20m, 2m, 4m, 3m),
            ("2025-09-30", 30m, 3m, 5m, 4m),
            ("2025-12-31", 40m, 4m, 6m, 5m));
        var cashflow = BuildCashflowModule(
            ("2025-03-31", 4m),
            ("2025-06-30", 5m),
            ("2025-09-30", 6m),
            ("2025-12-31", 7m));

        var result = await GetFundamentalsAsync(BuildCorePayload(
            incomeQuarterly: income,
            balanceQuarterly: null,
            cashflowQuarterly: cashflow,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(100m, result.Snapshot!.RevenueTtm);
        Assert.Equal(10m, result.Snapshot.NetIncomeTtm);
        Assert.Equal(18m, result.Snapshot.EbitdaTtm);
        Assert.Equal(14m, result.Snapshot.OperatingIncomeTtm);
        Assert.Equal(22m, result.Snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_ThreeQuarters_DoesNotCalculateTtm()
    {
        var income = BuildIncomeModule(
            ("2025-06-30", 20m, 2m, 4m, 3m),
            ("2025-09-30", 30m, 3m, 5m, 4m),
            ("2025-12-31", 40m, 4m, 6m, 5m));

        var result = await GetFundamentalsAsync(BuildCorePayload(
            incomeQuarterly: income,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Null(result.Snapshot!.RevenueTtm);
        Assert.Null(result.Snapshot.NetIncomeTtm);
        Assert.Null(result.Snapshot.EbitdaTtm);
        Assert.Null(result.Snapshot.OperatingIncomeTtm);
        Assert.Null(result.Snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FourQuartersWithMissingQuarter_DoesNotCalculateTtm()
    {
        var income = BuildIncomeModule(
            ("2024-12-31", 5m, 1m, 1m, 1m),
            ("2025-03-31", 10m, 1m, 2m, 2m),
            ("2025-09-30", 30m, 3m, 5m, 4m),
            ("2025-12-31", 40m, 4m, 6m, 5m));

        var result = await GetFundamentalsAsync(BuildCorePayload(
            incomeQuarterly: income,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.Null(result.Snapshot!.RevenueTtm);
        Assert.Null(result.Snapshot.NetIncomeTtm);
        Assert.Null(result.Snapshot.EbitdaTtm);
        Assert.Null(result.Snapshot.OperatingIncomeTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_DuplicateQuarter_DoesNotInflateTtm()
    {
        var income = BuildIncomeModule(
            ("2025-03-31", 10m, 1m, 3m, 2m),
            ("2025-06-30", 20m, 2m, 4m, 3m),
            ("2025-06-30", 20m, 2m, 4m, 3m),
            ("2025-09-30", 30m, 3m, 5m, 4m),
            ("2025-12-31", 40m, 4m, 6m, 5m));

        var result = await GetFundamentalsAsync(BuildCorePayload(
            incomeQuarterly: income,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(100m, result.Snapshot!.RevenueTtm);
        Assert.Equal(4, result.Snapshot.Periods.Count);
    }

    [Fact]
    public async Task GetFundamentalsAsync_DifferentQuarterLengths_AcceptsValidSequence()
    {
        var income = BuildIncomeModule(
            ("2025-01-31", 10m, 1m, 3m, 2m),
            ("2025-04-25", 20m, 2m, 4m, 3m),
            ("2025-07-25", 30m, 3m, 5m, 4m),
            ("2025-11-01", 40m, 4m, 6m, 5m));

        var result = await GetFundamentalsAsync(BuildCorePayload(
            incomeQuarterly: income,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.Equal(100m, result.Snapshot!.RevenueTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_TtmIndicators_AreCalculatedIndependently()
    {
        var income = BuildIncomeModule(
            ("2025-03-31", 10m, 1m, null, 2m),
            ("2025-06-30", 20m, null, 4m, 3m),
            ("2025-09-30", 30m, 3m, 5m, 4m),
            ("2025-12-31", 40m, 4m, 6m, 5m));

        var result = await GetFundamentalsAsync(BuildCorePayload(
            incomeQuarterly: income,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(100m, result.Snapshot!.RevenueTtm);
        Assert.Null(result.Snapshot.NetIncomeTtm);
        Assert.Null(result.Snapshot.EbitdaTtm);
        Assert.Equal(14m, result.Snapshot.OperatingIncomeTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_AnnualFallback_UsesRecentAnnualPeriod()
    {
        var currentTime = new FixedTimeProvider(new DateTimeOffset(2026, 2, 15, 0, 0, 0, TimeSpan.Zero));
        var incomeQuarterly = BuildIncomeModule(
            ("2025-09-30", 30m, 3m, 5m, 4m),
            ("2025-12-31", 40m, 4m, 6m, 5m));
        var incomeAnnual = BuildIncomeModule(("2025-12-31", 100m, 15m, 20m, 18m));

        var result = await GetFundamentalsAsync(
            BuildCorePayload(
                incomeQuarterly: incomeQuarterly,
                incomeAnnual: incomeAnnual,
                balanceQuarterly: null,
                cashflowQuarterly: null,
                earningsHistory: null,
                calendarEvents: null),
            currentTime);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(100m, result.Snapshot!.RevenueTtm);
        Assert.Equal(15m, result.Snapshot.NetIncomeTtm);
        Assert.Equal(20m, result.Snapshot.EbitdaTtm);
        Assert.Equal(18m, result.Snapshot.OperatingIncomeTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_StaleAnnualFallback_IsNotUsed()
    {
        var currentTime = new FixedTimeProvider(new DateTimeOffset(2026, 2, 15, 0, 0, 0, TimeSpan.Zero));
        var incomeQuarterly = BuildIncomeModule(
            ("2025-09-30", 30m, 3m, 5m, 4m),
            ("2025-12-31", 40m, 4m, 6m, 5m));
        var incomeAnnual = BuildIncomeModule(("2023-12-31", 100m, 15m, 20m, 18m));

        var result = await GetFundamentalsAsync(
            BuildCorePayload(
                incomeQuarterly: incomeQuarterly,
                incomeAnnual: incomeAnnual,
                balanceQuarterly: null,
                cashflowQuarterly: null,
                earningsHistory: null,
                calendarEvents: null),
            currentTime);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Null(result.Snapshot!.RevenueTtm);
        Assert.Null(result.Snapshot.NetIncomeTtm);
        Assert.Null(result.Snapshot.EbitdaTtm);
        Assert.Null(result.Snapshot.OperatingIncomeTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_OldAnnualWithinFifteenMonths_IsNotUsed()
    {
        var currentTime = new FixedTimeProvider(new DateTimeOffset(2026, 2, 15, 0, 0, 0, TimeSpan.Zero));
        var incomeQuarterly = BuildIncomeModule(
            ("2025-09-30", 30m, 3m, 5m, 4m),
            ("2025-12-31", 40m, 4m, 6m, 5m));
        var incomeAnnual = BuildIncomeModule(("2024-12-31", 100m, 15m, 20m, 18m));

        var result = await GetFundamentalsAsync(
            BuildCorePayload(
                incomeQuarterly: incomeQuarterly,
                incomeAnnual: incomeAnnual,
                balanceQuarterly: null,
                cashflowQuarterly: null,
                earningsHistory: null,
                calendarEvents: null),
            currentTime);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Null(result.Snapshot!.RevenueTtm);
        Assert.Null(result.Snapshot.NetIncomeTtm);
        Assert.Null(result.Snapshot.EbitdaTtm);
        Assert.Null(result.Snapshot.OperatingIncomeTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_WithoutFiscalIdentity_DoesNotInventFiscalYearOrQuarter()
    {
        var income = BuildIncomeModule(
            ("2025-03-31", 10m, 1m, 3m, 2m),
            ("2025-06-30", 20m, 2m, 4m, 3m),
            ("2025-09-30", 30m, 3m, 5m, 4m),
            ("2025-12-31", 40m, 4m, 6m, 5m));

        var result = await GetFundamentalsAsync(BuildCorePayload(
            incomeQuarterly: income,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(100m, result.Snapshot!.RevenueTtm);
        Assert.All(result.Snapshot.Periods, period =>
        {
            Assert.Null(period.FiscalYear);
            Assert.Null(period.FiscalQuarter);
        });
    }

    [Fact]
    public async Task GetFundamentalsAsync_RealisticEarningsHistory_DoesNotAssignFiscalIdentity()
    {
        var income = BuildIncomeModule(("2026-04-01", 100m, 10m, null, null));
        var earningsHistory = BuildEarningsHistoryModule(("2026-04-01", "-1q"));

        var result = await GetFundamentalsAsync(BuildCorePayload(
            incomeQuarterly: income,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: earningsHistory,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal(new DateTime(2026, 4, 1), period.PeriodEndDate);
        Assert.Null(period.FiscalYear);
        Assert.Null(period.FiscalQuarter);
        var earningsEvent = Assert.Single(result.Snapshot.EarningsEvents);
        Assert.Equal(new DateTime(2026, 4, 1), earningsEvent.FiscalPeriodEnd);
        Assert.Equal("2026-04-01", earningsEvent.FiscalPeriod);
    }

    [Fact]
    public async Task GetFundamentalsAsync_EarningsHistoryDateMismatch_DoesNotAssignFiscalIdentity()
    {
        var income = BuildIncomeModule(("2026-04-01", 100m, 10m, null, null));
        var earningsHistory = BuildEarningsHistoryModule(("2026-04-02", "-1q"));

        var result = await GetFundamentalsAsync(BuildCorePayload(
            incomeQuarterly: income,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: earningsHistory,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal(new DateTime(2026, 4, 1), period.PeriodEndDate);
        Assert.Null(period.FiscalYear);
        Assert.Null(period.FiscalQuarter);
        Assert.DoesNotContain(
            result.Snapshot.EarningsEvents,
            earningsEvent => earningsEvent.FiscalPeriodEnd == new DateTime(2026, 4, 1));
        var earningsEvent = Assert.Single(result.Snapshot.EarningsEvents);
        Assert.Equal(new DateTime(2026, 4, 2), earningsEvent.FiscalPeriodEnd);
        Assert.Equal("2026-04-02", earningsEvent.FiscalPeriod);
    }

    [Fact]
    public async Task GetFundamentalsAsync_EarningsHistoryWithoutUsableQuarterData_DoesNotAssignFiscalIdentity()
    {
        var income = BuildIncomeModule(
            ("2025-03-31", 10m, 1m, null, null),
            ("2025-06-30", 20m, 2m, null, null),
            ("2025-09-30", 30m, 3m, null, null),
            ("2025-12-31", 40m, 4m, null, null));
        const string earningsHistory =
            """{"history":[{"period":"-1q","epsActual":{"raw":1.0}},{"period":"-2q","quarter":{"fmt":"2025-12-31"},"epsEstimate":{"raw":0.9}}]}""";

        var result = await GetFundamentalsAsync(BuildCorePayload(
            incomeQuarterly: income,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: earningsHistory,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(100m, result.Snapshot!.RevenueTtm);
        Assert.All(result.Snapshot.Periods, period =>
        {
            Assert.Null(period.FiscalYear);
            Assert.Null(period.FiscalQuarter);
        });
    }

    [Fact]
    public async Task GetFundamentalsAsync_NonStandardQuarterIntervalsWithoutExplicitFiscalIdentity_ReturnsNullTtm()
    {
        var currentTime = new FixedTimeProvider(new DateTimeOffset(2025, 12, 15, 0, 0, 0, TimeSpan.Zero));
        var income = BuildIncomeModule(
            ("2024-10-31", 10m, 1m, 3m, 2m),
            ("2025-03-05", 20m, 2m, 4m, 3m),
            ("2025-07-10", 30m, 3m, 5m, 4m),
            ("2025-11-15", 40m, 4m, 6m, 5m));
        var earningsHistory = BuildEarningsHistoryModule(
            ("2024-10-31", "-4q"),
            ("2025-03-05", "-3q"),
            ("2025-07-10", "-2q"),
            ("2025-11-15", "-1q"));

        var result = await GetFundamentalsAsync(
            BuildCorePayload(
                incomeQuarterly: income,
                balanceQuarterly: null,
                cashflowQuarterly: null,
                earningsHistory: earningsHistory,
                calendarEvents: null),
            currentTime);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Null(result.Snapshot!.RevenueTtm);
        Assert.All(result.Snapshot.Periods, period =>
        {
            Assert.Null(period.FiscalYear);
            Assert.Null(period.FiscalQuarter);
        });
    }

    [Fact]
    public async Task GetFundamentalsAsync_ExplicitStatementFiscalIdentity_AllowsNonStandardQuarterIntervals()
    {
        var currentTime = new FixedTimeProvider(new DateTimeOffset(2025, 12, 15, 0, 0, 0, TimeSpan.Zero));
        const string income =
            """
            {"incomeStatementHistory":[
              {"endDate":"2024-10-31","currencyCode":"USD","fiscalYear":{"raw":2025},"fiscalQuarter":{"raw":1},"totalRevenue":{"raw":10},"netIncome":{"raw":1}},
              {"endDate":"2025-03-05","currencyCode":"USD","fiscalYear":{"raw":2025},"fiscalQuarter":{"raw":2},"totalRevenue":{"raw":20},"netIncome":{"raw":2}},
              {"endDate":"2025-07-10","currencyCode":"USD","fiscalYear":{"raw":2025},"fiscalQuarter":{"raw":3},"totalRevenue":{"raw":30},"netIncome":{"raw":3}},
              {"endDate":"2025-11-15","currencyCode":"USD","fiscalYear":{"raw":2025},"fiscalQuarter":{"raw":4},"totalRevenue":{"raw":40},"netIncome":{"raw":4}}
            ]}
            """;

        var result = await GetFundamentalsAsync(
            BuildCorePayload(
                incomeQuarterly: income,
                balanceQuarterly: null,
                cashflowQuarterly: null,
                earningsHistory: null,
                calendarEvents: null),
            currentTime);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(100m, result.Snapshot!.RevenueTtm);
        Assert.Equal(10m, result.Snapshot.NetIncomeTtm);
        Assert.Equal(4, result.Snapshot.Periods.Count);
        Assert.All(result.Snapshot.Periods, period =>
        {
            Assert.Equal(2025, period.FiscalYear);
            Assert.InRange(period.FiscalQuarter ?? 0, 1, 4);
        });
    }

    [Fact]
    public async Task GetFundamentalsAsync_UsesCookieAndUrlEncodedCrumbPair()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, ValidMinimalPayload);
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=cookie123; B=2", "ab+c/==", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.False(result.IsComplete);
        Assert.Equal(123456m, result.Snapshot!.MarketCap);
        var request = Assert.Single(coordinator.Requests, x => x.Url.Contains("/quoteSummary/STX?", StringComparison.Ordinal));
        Assert.Contains("crumb=ab%2Bc%2F%3D%3D", request.Url);
        Assert.Contains("/quoteSummary/STX?", request.Url, StringComparison.Ordinal);
        Assert.Equal("A1=cookie123; B=2", request.Headers["Cookie"]);
        var timeseriesRequest = Assert.Single(coordinator.Requests, x => x.Url.Contains("/fundamentals-timeseries/", StringComparison.Ordinal));
        Assert.Contains("/fundamentals-timeseries/v1/finance/timeseries/STX?", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.Equal("A1=cookie123; B=2", timeseriesRequest.Headers["Cookie"]);
    }

    [Fact]
    public async Task GetFundamentalsAsync_InvalidCrumb_RefreshesSessionAndRetriesExactlyOnce()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.Unauthorized, """{"finance":{"result":null,"error":{"code":"Unauthorized","description":"Invalid Crumb"}}}""");
        coordinator.Enqueue(HttpStatusCode.OK, ValidMinimalPayload);
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=oldCookie", "oldCrumb", DateTimeOffset.UtcNow.AddMinutes(20))),
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=newCookie", "newCrumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        var quoteSummaryRequests = coordinator.Requests
            .Where(x => x.Url.Contains("/quoteSummary/", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(2, quoteSummaryRequests.Count);
        Assert.Equal(1, sessions.InvalidateCalls);
        Assert.Contains("crumb=oldCrumb", quoteSummaryRequests[0].Url);
        Assert.Contains("crumb=newCrumb", quoteSummaryRequests[1].Url);
        var timeseriesRequest = Assert.Single(coordinator.Requests, x => x.Url.Contains("/fundamentals-timeseries/", StringComparison.Ordinal));
        Assert.Contains("crumb=newCrumb", timeseriesRequest.Url);
    }

    [Fact]
    public async Task GetFundamentalsAsync_SecondUnauthorizedAfterRefresh_ReturnsFailureWithoutLoop()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.Unauthorized, """{"finance":{"result":null,"error":{"code":"Unauthorized","description":"Invalid Crumb"}}}""");
        coordinator.Enqueue(HttpStatusCode.Unauthorized, """{"finance":{"result":null,"error":{"code":"Unauthorized","description":"Invalid Crumb"}}}""");
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=firstCookie", "first", DateTimeOffset.UtcNow.AddMinutes(20))),
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=secondCookie", "second", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.False(result.IsSuccess);
        Assert.Equal(StatusCodes.Status502BadGateway, result.StatusCode);
        Assert.Equal(YahooFundamentalsFailureCategory.ProviderUnauthorized, result.FailureCategory);
        Assert.Equal(2, coordinator.Requests.Count);
    }

    [Theory]
    [InlineData((int)HttpStatusCode.Forbidden, StatusCodes.Status502BadGateway, YahooFundamentalsFailureCategory.ProviderForbidden)]
    [InlineData((int)HttpStatusCode.NotFound, StatusCodes.Status502BadGateway, YahooFundamentalsFailureCategory.ProviderNotFound)]
    [InlineData((int)HttpStatusCode.TooManyRequests, StatusCodes.Status429TooManyRequests, YahooFundamentalsFailureCategory.ProviderRateLimited)]
    [InlineData((int)HttpStatusCode.InternalServerError, StatusCodes.Status502BadGateway, YahooFundamentalsFailureCategory.ProviderServerError)]
    public async Task GetFundamentalsAsync_MapsProviderStatusCodes(int providerStatus, int expectedStatus, YahooFundamentalsFailureCategory expectedCategory)
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue((HttpStatusCode)providerStatus, "{}");
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.False(result.IsSuccess);
        Assert.Equal(expectedStatus, result.StatusCode);
        Assert.Equal(expectedCategory, result.FailureCategory);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"quoteSummary":{}}""")]
    [InlineData("""{"quoteSummary":{"result":null}}""")]
    [InlineData("""{"quoteSummary":{"result":[]}}""")]
    [InlineData("""{"quoteSummary":{"result":[{}]}}""")]
    [InlineData("""{"quoteSummary":{"result":[null]}}""")]
    [InlineData("""{"quoteSummary":{"result":["not-an-object"]}}""")]
    [InlineData("""{"quoteSummary":{"result":[{"summaryDetail":{}}]}}""")]
    [InlineData("""{"quoteSummary":{"result":[{"summaryDetail":null}]}}""")]
    [InlineData("""{"quoteSummary":{"result":[{"summaryDetail":{"currency":"USD"}}]}}""")]
    [InlineData("""{"quoteSummary":{"result":[{"summaryDetail":{},"financialData":{}}]}}""")]
    public async Task GetFundamentalsAsync_StructurallyEmptyResponse_ReturnsTypedFailure(string payload)
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, payload);
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.False(result.IsSuccess);
        Assert.Equal(StatusCodes.Status502BadGateway, result.StatusCode);
        Assert.Equal(YahooFundamentalsFailureCategory.InvalidProviderResponse, result.FailureCategory);
        Assert.Null(result.Snapshot);
    }

    [Fact]
    public async Task GetFundamentalsAsync_SingleUsefulModule_IsAccepted()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, """{"quoteSummary":{"result":[{"financialData":{"totalDebt":{"raw":987654},"financialCurrency":"USD"}}]}}""");
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.False(result.IsComplete);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(987654m, result.Snapshot!.TotalDebt);
    }

    [Fact]
    public async Task GetFundamentalsAsync_CompleteCoreModules_SetsIsComplete()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, CompleteCoreModulesPayload);
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(1000m, result.Snapshot!.MarketCap);
        Assert.Equal(100m, result.Snapshot.TotalDebt);
        Assert.Equal(50m, result.Snapshot.CashAndEquivalents);
        Assert.Contains(result.Snapshot.Periods, period => period.Revenue == 100m && period.TotalAssets == 500m && period.FreeCashFlow == 20m);
        Assert.Contains(result.Snapshot.EarningsEvents, earningsEvent => earningsEvent.ReportDate.HasValue);
    }

    [Fact]
    public async Task GetFundamentalsAsync_MissingCoreModule_IsAcceptedButNotComplete()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, MissingBalanceAndCashFlowPayload);
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.False(result.IsComplete);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(1000m, result.Snapshot!.MarketCap);
        Assert.Equal(100m, result.Snapshot.TotalDebt);
    }

    [Fact]
    public async Task GetFundamentalsAsync_InvalidJson_ReturnsTypedInvalidResponseFailure()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, "not-valid-json");
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.False(result.IsSuccess);
        Assert.Equal(StatusCodes.Status502BadGateway, result.StatusCode);
        Assert.Equal(YahooFundamentalsFailureCategory.InvalidProviderResponse, result.FailureCategory);
    }

    [Fact]
    public async Task GetFundamentalsAsync_SessionFailure_ReturnsTypedSessionFailure()
    {
        var coordinator = new StubYahooRequestCoordinator();
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Failure(
                YahooSessionFailureCategory.ConsentFailure,
                StatusCodes.Status502BadGateway,
                "consent failed"));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.False(result.IsSuccess);
        Assert.Equal(YahooFundamentalsFailureCategory.ProviderConsentFailure, result.FailureCategory);
        Assert.Empty(coordinator.Requests);
    }

    [Fact]
    public async Task GetFundamentalsAsync_DoesNotLogCrumbOrCookieValues()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.Unauthorized, """{"finance":{"result":null,"error":{"code":"Unauthorized","description":"Invalid Crumb"}}}""");
        coordinator.Enqueue(HttpStatusCode.Unauthorized, """{"finance":{"result":null,"error":{"code":"Unauthorized","description":"Invalid Crumb"}}}""");
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=superSecretCookie", "superSecretCrumb", DateTimeOffset.UtcNow.AddMinutes(20))),
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=newSecretCookie", "newSecretCrumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions, logger);

        _ = await service.GetFundamentalsAsync("STX");

        var joined = string.Join('\n', logger.Messages);
        Assert.DoesNotContain("superSecretCookie", joined, StringComparison.Ordinal);
        Assert.DoesNotContain("superSecretCrumb", joined, StringComparison.Ordinal);
        Assert.DoesNotContain("newSecretCookie", joined, StringComparison.Ordinal);
        Assert.DoesNotContain("newSecretCrumb", joined, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetFundamentalsAsync_RealCashFlowModuleNames_AreRecognized()
    {
        const string annualCashflow = """{"cashflowStatements":[{"endDate":{"raw":1775001600},"currencyCode":"USD","freeCashFlow":{"raw":25}}]}""";

        var result = await GetFundamentalsAsync(BuildCorePayload(
            cashflowQuarterly: DefaultCashflowQuarterlyModule,
            cashflowAnnual: annualCashflow));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport!.GetStatus("cashflowStatementHistoryQuarterly"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport.GetStatus("cashflowStatementHistory"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("cashflowStatementQuarterly"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("cashflowStatement"));
        Assert.True(result.ModuleReport.HasCashFlowData);
        Assert.Contains(result.Snapshot!.Periods, period => period.PeriodType == PeriodType.Quarterly && period.FreeCashFlow == 20m);
        Assert.Contains(result.Snapshot.Periods, period => period.PeriodType == PeriodType.Annual && period.FreeCashFlow == 25m);
    }

    [Fact]
    public async Task GetFundamentalsAsync_LegacyCashFlowModuleNames_AreIgnored()
    {
        const string payload =
            """
            {
              "quoteSummary": {
                "result": [
                  {
                    "summaryDetail": { "marketCap": { "raw": 1000 }, "currency": "USD" },
                    "financialData": { "totalDebt": { "raw": 100 }, "totalCash": { "raw": 50 }, "financialCurrency": "USD" },
                    "incomeStatementHistoryQuarterly": {
                      "incomeStatementHistory": [
                        { "endDate": { "raw": 1775001600 }, "currencyCode": "USD", "totalRevenue": { "raw": 100 }, "netIncome": { "raw": 10 } }
                      ]
                    },
                    "cashflowStatement": {
                      "cashflowStatements": [
                        { "endDate": { "raw": 1775001600 }, "freeCashFlow": { "raw": 30 } }
                      ]
                    },
                    "cashflowStatementQuarterly": {
                      "cashflowStatements": [
                        { "endDate": { "raw": 1775001600 }, "freeCashFlow": { "raw": 30 } }
                      ]
                    }
                  }
                ]
              }
            }
            """;

        var result = await GetFundamentalsAsync(payload);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport!.GetStatus("cashflowStatement"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("cashflowStatementQuarterly"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("cashflowStatementHistory"));
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("cashflowStatementHistoryQuarterly"));
        Assert.False(result.ModuleReport.HasCashFlowData);
        Assert.All(result.Snapshot!.Periods, period => Assert.Null(period.FreeCashFlow));
        Assert.True(result.ModuleReport.HasValuationMetrics);
        Assert.True(result.ModuleReport.HasFinancialData);
        Assert.True(result.ModuleReport.HasIncomeStatementData);
    }

    [Theory]
    [InlineData("""{}""", YahooFundamentalsModuleStatus.Empty)]
    [InlineData("""null""", YahooFundamentalsModuleStatus.Empty)]
    [InlineData("""{"cashflowStatements":[]}""", YahooFundamentalsModuleStatus.Empty)]
    [InlineData("""{"cashflowStatements":[{"endDate":{"raw":1775001600}}]}""", YahooFundamentalsModuleStatus.Empty)]
    [InlineData("""{"cashflowStatements":[{"endDate":{"raw":1775001600},"currencyCode":"USD","totalCashFromOperatingActivities":{"raw":30}}]}""", YahooFundamentalsModuleStatus.PartialData)]
    [InlineData("""{"cashflowStatements":[{"endDate":{"raw":1775001600},"currencyCode":"USD","freeCashFlow":{"raw":20}}]}""", YahooFundamentalsModuleStatus.Available)]
    [InlineData("""{"cashflowStatements":{"bad":"shape"}}""", YahooFundamentalsModuleStatus.Failed)]
    [InlineData("""{"cashflowStatements":[{"endDate":{"raw":1775001600},"currencyCode":"USD","totalCashFromOperatingActivities":{"raw":30}},{"unexpected":true}]}""", YahooFundamentalsModuleStatus.PartialData)]
    [InlineData("""{"error":{"code":"Failed"}}""", YahooFundamentalsModuleStatus.Failed)]
    [InlineData("""[]""", YahooFundamentalsModuleStatus.Failed)]
    public async Task GetFundamentalsAsync_CashFlowModuleStatus_ReflectsActualResponse(
        string cashflowModule,
        YahooFundamentalsModuleStatus expectedStatus)
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(cashflowQuarterly: cashflowModule));

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        var report = result.ModuleReport!;
        Assert.Equal(expectedStatus, report.GetStatus("cashflowStatementHistoryQuarterly"));
        Assert.Equal(YahooFundamentalsModuleReport.IsUsableStatus(expectedStatus), report.HasCashFlowData);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, report.GetStatus("summaryDetail"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, report.GetStatus("financialData"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, report.GetStatus("incomeStatementHistoryQuarterly"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, report.GetStatus("balanceSheetHistoryQuarterly"));
        Assert.True(report.HasValuationMetrics);
        Assert.True(report.HasFinancialData);
        Assert.True(report.HasIncomeStatementData);
        Assert.True(report.HasBalanceSheetData);

        if (expectedStatus == YahooFundamentalsModuleStatus.PartialData)
        {
            Assert.Contains(result.Snapshot!.Periods, period =>
                period.OperatingCashFlow == 30m && period.FreeCashFlow is null);
        }
        else if (expectedStatus == YahooFundamentalsModuleStatus.Available)
        {
            Assert.Contains(result.Snapshot!.Periods, period => period.FreeCashFlow == 20m);
        }
        else
        {
            Assert.All(result.Snapshot!.Periods, period => Assert.Null(period.FreeCashFlow));
        }
    }

    [Theory]
    [InlineData((int)HttpStatusCode.InternalServerError, "{}", YahooFundamentalsFailureCategory.ProviderServerError)]
    [InlineData(200, "not-valid-json", YahooFundamentalsFailureCategory.InvalidProviderResponse)]
    public async Task GetFundamentalsAsync_CashFlowHttpOrInvalidResponse_ReturnsFailure(
        int httpStatusCode,
        string payload,
        YahooFundamentalsFailureCategory expectedCategory)
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue((HttpStatusCode)httpStatusCode, payload);
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);

        var result = await service.GetFundamentalsAsync("STX");

        Assert.False(result.IsSuccess);
        Assert.Null(result.Snapshot);
        Assert.Equal(expectedCategory, result.FailureCategory);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FinancialDataIndicators_AreMappedToExistingSnapshotFields()
    {
        const string financialData =
            """{"totalDebt":{"raw":100},"totalCash":{"raw":50},"totalRevenue":{"raw":1234.5,"fmt":"1.23K"},"ebitda":{"raw":321.5},"freeCashflow":{"raw":111.25},"operatingCashflow":{"raw":222.5},"financialCurrency":"USD"}""";

        var result = await GetFundamentalsAsync(BuildCorePayload(
            financialData: financialData,
            incomeQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(1234.5m, result.Snapshot!.RevenueTtm);
        Assert.Equal(321.5m, result.Snapshot.EbitdaTtm);
        Assert.Equal(111.25m, result.Snapshot.FreeCashFlowTtm);
        Assert.Null(result.Snapshot.OperatingIncomeTtm);
        Assert.Null(result.Snapshot.NetIncomeTtm);
        Assert.Equal(100m, result.Snapshot.TotalDebt);
        Assert.Equal(50m, result.Snapshot.CashAndEquivalents);
        Assert.Equal("USD", result.Snapshot.Currency);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport!.GetStatus("financialData"));
    }

    [Fact]
    public async Task GetFundamentalsAsync_FinancialDataMissingIndicators_RemainNull()
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(
            financialData: """{"totalDebt":{"raw":100},"totalCash":{"raw":50},"financialCurrency":"USD"}""",
            incomeQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Null(result.Snapshot!.RevenueTtm);
        Assert.Null(result.Snapshot.EbitdaTtm);
        Assert.Null(result.Snapshot.FreeCashFlowTtm);
        Assert.Null(result.Snapshot.OperatingIncomeTtm);
        Assert.Equal(100m, result.Snapshot.TotalDebt);
        Assert.Equal(50m, result.Snapshot.CashAndEquivalents);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FinancialDataRawNumberAndFmtNodes_AreHandledSafely()
    {
        const string financialData =
            """{"totalDebt":100,"totalCash":{"raw":"50","fmt":"50"},"financialCurrency":"USD","totalRevenue":{"raw":123.45,"fmt":"123.45"},"ebitda":200.5,"freeCashflow":{"fmt":"150.75"}}""";

        var result = await GetFundamentalsAsync(BuildCorePayload(
            financialData: financialData,
            incomeQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(100m, result.Snapshot!.TotalDebt);
        Assert.Equal(50m, result.Snapshot.CashAndEquivalents);
        Assert.Equal(123.45m, result.Snapshot.RevenueTtm);
        Assert.Equal(200.5m, result.Snapshot.EbitdaTtm);
        Assert.Null(result.Snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FinancialDataInvalidNodes_DoNotThrowAndRemainNull()
    {
        const string financialData =
            """{"totalDebt":{"raw":null},"totalCash":{},"financialCurrency":"USD","totalRevenue":{"raw":"not-a-number"},"ebitda":[],"freeCashflow":{"raw":false}}""";

        var result = await GetFundamentalsAsync(BuildCorePayload(
            financialData: financialData,
            incomeQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Null(result.Snapshot!.TotalDebt);
        Assert.Null(result.Snapshot.CashAndEquivalents);
        Assert.Null(result.Snapshot.RevenueTtm);
        Assert.Null(result.Snapshot.EbitdaTtm);
        Assert.Null(result.Snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FinancialDataCurrencyMismatch_DoesNotMixValues()
    {
        const string financialData =
            """{"totalDebt":{"raw":12345},"totalCash":{"raw":50},"totalRevenue":{"raw":1000},"ebitda":{"raw":300},"freeCashflow":{"raw":120},"financialCurrency":"EUR"}""";

        var result = await GetFundamentalsAsync(BuildCorePayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"priceToBook":{"raw":3},"currency":"USD"}""",
            financialData: financialData,
            incomeQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal("USD", result.Snapshot!.QuoteCurrency);
        Assert.Equal("EUR", result.Snapshot.FinancialCurrency);
        Assert.Equal("USD", result.Snapshot.Currency);
        Assert.Equal(12345m, result.Snapshot.TotalDebt);
        Assert.Equal(50m, result.Snapshot.CashAndEquivalents);
        Assert.Equal(1000m, result.Snapshot.RevenueTtm);
        Assert.Equal(300m, result.Snapshot.EbitdaTtm);
        Assert.Equal(120m, result.Snapshot.FreeCashFlowTtm);
        Assert.Equal(20m, result.Snapshot.PeRatio);
        Assert.Equal(3m, result.Snapshot.PbRatio);
    }

    [Theory]
    [InlineData("EUR", "EUR", true)]
    [InlineData("USD", "USD", true)]
    [InlineData("EUR", "USD", false)]
    [InlineData("USD", "EUR", false)]
    [InlineData("EUR", null, false)]
    [InlineData("EUR", "", false)]
    [InlineData(null, "USD", true)]
    [InlineData("", "USD", true)]
    [InlineData("  ", "USD", true)]
    [InlineData(null, null, false)]
    [InlineData("GBp", "GBP", false)]
    [InlineData("GBP", "GBp", false)]
    [InlineData("GBX", "GBp", false)]
    [InlineData(" USD ", "USD", true)]
    [InlineData(" usd ", " usd ", true)]
    public void FinancialDataIndicators_AreAppliedOnlyForCompatibleCurrencies(
        string? financialDataCurrency,
        string? snapshotCurrency,
        bool expected)
    {
        var (revenueTtm, ebitdaTtm, freeCashFlowTtm) =
            YahooFundamentalsService.ApplyFinancialDataCurrencyCompatibility(
                financialDataCurrency,
                snapshotCurrency,
                1000m,
                300m,
                120m);

        if (expected)
        {
            Assert.Equal(1000m, revenueTtm);
            Assert.Equal(300m, ebitdaTtm);
            Assert.Equal(120m, freeCashFlowTtm);
        }
        else
        {
            Assert.Null(revenueTtm);
            Assert.Null(ebitdaTtm);
            Assert.Null(freeCashFlowTtm);
        }
    }

    [Fact]
    public async Task GetFundamentalsAsync_FinancialDataKnownCurrencyAndEmptySnapshotCurrency_DoesNotMixValues()
    {
        const string financialData =
            """{"totalDebt":{"raw":100},"totalCash":{"raw":50},"totalRevenue":{"raw":1000},"ebitda":{"raw":300},"freeCashflow":{"raw":120},"financialCurrency":"EUR"}""";

        var result = await GetFundamentalsAsync(BuildCorePayload(
            summaryDetail: """{"marketCap":{"raw":1000},"currency":""}""",
            financialData: financialData,
            incomeQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Null(result.Snapshot!.QuoteCurrency);
        Assert.Equal("EUR", result.Snapshot.FinancialCurrency);
        Assert.Equal("EUR", result.Snapshot.Currency);
        Assert.Equal(1000m, result.Snapshot.RevenueTtm);
        Assert.Equal(300m, result.Snapshot.EbitdaTtm);
        Assert.Equal(120m, result.Snapshot.FreeCashFlowTtm);
        Assert.Equal(100m, result.Snapshot.TotalDebt);
        Assert.Equal(50m, result.Snapshot.CashAndEquivalents);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FinancialDataMatchingEurCurrency_MapsFallbackIndicators()
    {
        const string financialData =
            """{"totalDebt":{"raw":100},"totalCash":{"raw":50},"totalRevenue":{"raw":1000},"ebitda":{"raw":300},"freeCashflow":{"raw":120},"financialCurrency":"EUR"}""";

        var result = await GetFundamentalsAsync(BuildCorePayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"currency":"EUR"}""",
            financialData: financialData,
            incomeQuarterly: null,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal("EUR", result.Snapshot!.Currency);
        Assert.Equal(1000m, result.Snapshot.RevenueTtm);
        Assert.Equal(300m, result.Snapshot.EbitdaTtm);
        Assert.Equal(120m, result.Snapshot.FreeCashFlowTtm);
        Assert.Equal(100m, result.Snapshot.TotalDebt);
        Assert.Equal(50m, result.Snapshot.CashAndEquivalents);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FinancialDataWithoutCurrency_OmitsUncurrenciedValues()
    {
        const string financialData =
            """{"totalDebt":{"raw":100},"totalCash":{"raw":50},"totalRevenue":{"raw":1234.5},"ebitda":{"raw":321.5},"freeCashflow":{"raw":111.25}}""";

        var result = await GetFundamentalsAsync(BuildCorePayload(
            financialData: financialData,
            incomeQuarterly: null,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal("USD", result.Snapshot!.QuoteCurrency);
        Assert.Null(result.Snapshot.FinancialCurrency);
        Assert.Equal("USD", result.Snapshot.Currency);
        Assert.Null(result.Snapshot.RevenueTtm);
        Assert.Null(result.Snapshot.EbitdaTtm);
        Assert.Null(result.Snapshot.FreeCashFlowTtm);
        Assert.Null(result.Snapshot.TotalDebt);
        Assert.Null(result.Snapshot.CashAndEquivalents);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FinancialDataEurCurrencyWithMissingSummaryCurrency_KeepsSnapshotCurrencyFallback()
    {
        const string financialData =
            """{"totalDebt":{"raw":100},"totalCash":{"raw":50},"totalRevenue":{"raw":1000},"ebitda":{"raw":300},"freeCashflow":{"raw":120},"financialCurrency":"EUR"}""";

        var result = await GetFundamentalsAsync(BuildCorePayload(
            summaryDetail: """{"marketCap":{"raw":1000}}""",
            financialData: financialData,
            incomeQuarterly: null,
            balanceQuarterly: null,
            cashflowQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal("EUR", result.Snapshot!.Currency);
        Assert.Equal(1000m, result.Snapshot.RevenueTtm);
        Assert.Equal(300m, result.Snapshot.EbitdaTtm);
        Assert.Equal(120m, result.Snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_CalculatedTtmTakesPrecedenceOverConflictingFinancialData()
    {
        var income = BuildIncomeModule(
            ("2025-03-31", 10m, 1m, 2m, 1m),
            ("2025-06-30", 20m, 2m, 3m, 2m),
            ("2025-09-30", 30m, 3m, 4m, 3m),
            ("2025-12-31", 40m, 4m, 5m, 4m));
        var cashflow = BuildCashflowModule(
            ("2025-03-31", 4m),
            ("2025-06-30", 5m),
            ("2025-09-30", 6m),
            ("2025-12-31", 7m));

        var result = await GetFundamentalsAsync(BuildCorePayload(
            financialData: """{"totalDebt":{"raw":100},"totalCash":{"raw":50},"totalRevenue":{"raw":999},"ebitda":{"raw":888},"freeCashflow":{"raw":777},"financialCurrency":"USD"}""",
            incomeQuarterly: income,
            cashflowQuarterly: cashflow,
            balanceQuarterly: null,
            earningsHistory: null,
            calendarEvents: null));

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(100m, result.Snapshot!.RevenueTtm);
        Assert.Equal(14m, result.Snapshot.EbitdaTtm);
        Assert.Equal(22m, result.Snapshot.FreeCashFlowTtm);
    }

    private static async Task<YahooFundamentalsResult> GetFundamentalsAsync(
        string payload,
        TimeProvider? timeProvider = null)
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, payload);
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions, timeProvider: timeProvider);
        return await service.GetFundamentalsAsync("STX");
    }

    private static string BuildCorePayload(
        string? summaryDetail = DefaultSummaryDetailModule,
        string? financialData = DefaultFinancialDataModule,
        string? defaultKeyStatistics = DefaultDefaultKeyStatisticsModule,
        string? incomeQuarterly = DefaultIncomeQuarterlyModule,
        string? balanceQuarterly = DefaultBalanceQuarterlyModule,
        string? cashflowQuarterly = DefaultCashflowQuarterlyModule,
        string? earningsHistory = DefaultEarningsHistoryModule,
        string? calendarEvents = DefaultCalendarEventsModule,
        string? incomeAnnual = null,
        string? cashflowAnnual = null)
    {
        var modules = new List<string>();
        AddModule(modules, "summaryDetail", summaryDetail);
        AddModule(modules, "financialData", financialData);
        AddModule(modules, "defaultKeyStatistics", defaultKeyStatistics);
        AddModule(modules, "incomeStatementHistoryQuarterly", incomeQuarterly);
        AddModule(modules, "balanceSheetHistoryQuarterly", balanceQuarterly);
        AddModule(modules, "cashflowStatementHistoryQuarterly", cashflowQuarterly);
        AddModule(modules, "incomeStatementHistory", incomeAnnual);
        AddModule(modules, "cashflowStatementHistory", cashflowAnnual);
        AddModule(modules, "earningsHistory", earningsHistory);
        AddModule(modules, "calendarEvents", calendarEvents);

        return "{\"quoteSummary\":{\"result\":[{" + string.Join(",", modules) + "}]}}";
    }

    private static string BuildIncomeModule(
        params (string EndDate, decimal? Revenue, decimal? NetIncome, decimal? Ebitda, decimal? OperatingIncome)[] quarters)
    {
        var entries = quarters.Select(quarter =>
        {
            var fields = new List<string> { $"\"endDate\":\"{quarter.EndDate}\"", "\"currencyCode\":\"USD\"" };
            AddDecimalField(fields, "totalRevenue", quarter.Revenue);
            AddDecimalField(fields, "netIncome", quarter.NetIncome);
            AddDecimalField(fields, "ebitda", quarter.Ebitda);
            AddDecimalField(fields, "operatingIncome", quarter.OperatingIncome);
            return "{" + string.Join(",", fields) + "}";
        });

        return "{\"incomeStatementHistory\":[" + string.Join(",", entries) + "]}";
    }

    private static string BuildCashflowModule(
        params (string EndDate, decimal? FreeCashFlow)[] quarters)
    {
        var entries = quarters.Select(quarter =>
        {
            var fields = new List<string> { $"\"endDate\":\"{quarter.EndDate}\"", "\"currencyCode\":\"USD\"" };
            AddDecimalField(fields, "freeCashFlow", quarter.FreeCashFlow);
            return "{" + string.Join(",", fields) + "}";
        });

        return "{\"cashflowStatements\":[" + string.Join(",", entries) + "]}";
    }

    private static string BuildEarningsHistoryModule(
        params (string QuarterDate, string Period)[] entries)
    {
        var items = entries.Select(entry =>
        {
            var date = DateTime.ParseExact(entry.QuarterDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None);
            var raw = new DateTimeOffset(date, TimeSpan.Zero).ToUnixTimeSeconds();
            return $"{{\"period\":\"{entry.Period}\",\"quarter\":{{\"raw\":{raw},\"fmt\":\"{entry.QuarterDate}\"}},\"epsActual\":{{\"raw\":1,\"fmt\":\"1.00\"}},\"epsEstimate\":{{\"raw\":0.9,\"fmt\":\"0.90\"}},\"currency\":\"USD\"}}";
        });

        return "{\"history\":[" + string.Join(",", items) + "]}";
    }

    private static void AddDecimalField(List<string> fields, string name, decimal? value)
    {
        if (!value.HasValue)
        {
            return;
        }

        fields.Add($"\"{name}\":{{\"raw\":{value.Value.ToString(CultureInfo.InvariantCulture)}}}");
    }

    private static void AddModule(List<string> modules, string moduleName, string? moduleJson)
    {
        if (moduleJson is not null)
        {
            modules.Add($"\"{moduleName}\":{moduleJson}");
        }
    }

    private static YahooFundamentalsService CreateService(
        StubYahooRequestCoordinator coordinator,
        StubYahooSessionService sessionService,
        ILogger<YahooFundamentalsService>? logger = null,
        TimeProvider? timeProvider = null)
    {
        return new YahooFundamentalsService(
            coordinator,
            sessionService,
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<YahooFundamentalsService>.Instance,
            timeProvider ?? TimeProvider.System);
    }

    private sealed class StubYahooRequestCoordinator : IYahooRequestCoordinator
    {
        private readonly Queue<YahooHttpResponse> _responses = new();

        public List<YahooRequest> Requests { get; } = [];

        public void Enqueue(HttpStatusCode statusCode, string content) =>
            _responses.Enqueue(new YahooHttpResponse(statusCode, content));

        public Task<YahooHttpResponse> GetAsync(
            string url,
            string requestLabel,
            YahooRequestExecutionOptions executionOptions,
            CancellationToken cancellationToken = default,
            IReadOnlyDictionary<string, string>? additionalHeaders = null)
        {
            Requests.Add(new YahooRequest(
                url,
                requestLabel,
                additionalHeaders is null
                    ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(additionalHeaders, StringComparer.OrdinalIgnoreCase)));

            if (_responses.Count == 0)
            {
                return Task.FromResult(new YahooHttpResponse(
                    HttpStatusCode.OK,
                    """{"timeseries":{"result":[],"error":null}}"""));
            }

            return Task.FromResult(_responses.Dequeue());
        }
    }

    private sealed record YahooRequest(string Url, string RequestLabel, IReadOnlyDictionary<string, string> Headers);

    private sealed class StubYahooSessionService(params YahooSessionAcquisitionResult[] sessionResults) : IYahooSessionService
    {
        private readonly Queue<YahooSessionAcquisitionResult> _results = new(sessionResults);

        public int InvalidateCalls { get; private set; }

        public Task<YahooSessionAcquisitionResult> GetSessionAsync(CancellationToken cancellationToken = default)
        {
            if (_results.Count == 0)
            {
                throw new InvalidOperationException("No session result configured.");
            }

            return Task.FromResult(_results.Dequeue());
        }

        public Task InvalidateSessionAsync(CancellationToken cancellationToken = default)
        {
            InvalidateCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
