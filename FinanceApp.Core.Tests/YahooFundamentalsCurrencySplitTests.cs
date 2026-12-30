using System.Globalization;
using System.Net;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FinanceApp.Core.Tests;

public class YahooFundamentalsCurrencySplitTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    private const string DefaultSummaryDetail =
        """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"priceToBook":{"raw":3},"currency":"USD"}""";

    private const string DefaultFinancialData =
        """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"USD"}""";

    private const string DefaultKeyStatistics =
        """{"enterpriseValue":{"raw":900}}""";

    // Scenario 1: SAP-style split quote currency USD vs financial currency EUR.
    [Fact]
    public async Task GetFundamentalsAsync_SapQuoteUsdFinancialEur_SeparatesCurrenciesWithoutMixing()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"priceToBook":{"raw":3},"currency":"USD"}""",
            financialData:
            """{"totalDebt":{"raw":12345},"totalCash":{"raw":50},"totalRevenue":{"raw":999},"ebitda":{"raw":888},"freeCashflow":{"raw":777},"financialCurrency":"EUR"}""",
            defaultKeyStatistics: DefaultKeyStatistics);
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyTotalAssets", "3M", "EUR", "2026-09-30", 700m),
            TimeseriesEntry("quarterlyTotalLiabilitiesNetMinorityInterest", "3M", "EUR", "2026-09-30", 350m));

        var result = await GetFundamentalsAsync(legacy, timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(1000m, snapshot.MarketCap);
        Assert.Equal(12345m, snapshot.TotalDebt);
        Assert.Equal(50m, snapshot.CashAndEquivalents);
        Assert.Equal(999m, snapshot.RevenueTtm);
        Assert.Equal(888m, snapshot.EbitdaTtm);
        Assert.Equal(777m, snapshot.FreeCashFlowTtm);
        Assert.Equal(700m, snapshot.TotalAssets);
        Assert.Equal(350m, snapshot.TotalLiabilities);
        Assert.Equal(20m, snapshot.PeRatio);
        Assert.Equal(3m, snapshot.PbRatio);
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal("EUR", period.ReportedCurrency);
    }

    // Scenario 2: AAPL-style same quote and financial currency with TTM calculation.
    [Fact]
    public async Task GetFundamentalsAsync_AaplQuoteUsdFinancialUsd_AcceptsValuesAndCalculatesFcfTtm()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":5000},"trailingPE":{"raw":30},"priceToBook":{"raw":40},"currency":"USD"}""",
            financialData: """{"totalDebt":{"raw":100},"totalCash":{"raw":50},"financialCurrency":"USD"}""");
        var timeseries = Timeseries(CashFlowSeries(
            "quarterly",
            new CashFlowPoint("2025-12-31", Fcf: 10m),
            new CashFlowPoint("2026-03-31", Fcf: 20m),
            new CashFlowPoint("2026-06-30", Fcf: 30m),
            new CashFlowPoint("2026-09-30", Fcf: 40m)));

        var result = await GetFundamentalsAsync(legacy, timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("USD", snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(5000m, snapshot.MarketCap);
        Assert.Equal(100m, snapshot.TotalDebt);
        Assert.Equal(50m, snapshot.CashAndEquivalents);
        Assert.Equal(100m, snapshot.FreeCashFlowTtm);
        Assert.Equal(30m, snapshot.PeRatio);
        Assert.Equal(40m, snapshot.PbRatio);
        Assert.All(snapshot.Periods, period => Assert.Equal("USD", period.ReportedCurrency));
    }

    // Scenario 3: absence of financialData.financialCurrency and no monetary periods.
    [Fact]
    public async Task GetFundamentalsAsync_NoFinancialCurrencyAndNoMonetaryPeriods_LeavesFinancialCurrencyNull()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"totalDebt":{"raw":100},"totalCash":{"raw":50}}""");

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Null(snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(1000m, snapshot.MarketCap);
        Assert.Null(snapshot.TotalDebt);
        Assert.Null(snapshot.CashAndEquivalents);
        Assert.Empty(snapshot.Periods);
        Assert.Contains(logger.Messages, message =>
            message.Contains("financialData indicators omitted", StringComparison.Ordinal));
    }

    // Scenario 4: unambiguous fallback to currency of monetary periods.
    [Fact]
    public async Task GetFundamentalsAsync_NoFinancialCurrency_UnambiguousPeriodCurrency_InfersFinancialCurrency()
    {
        var legacy = BuildLegacyPayload(
            financialData: """{"totalDebt":{"raw":100},"totalCash":{"raw":50}}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", "EUR", revenue: 100m)),
            balanceQuarterly: BalanceModule(BalanceStatement("2026-09-30", "EUR", totalAssets: 500m, totalLiabilities: 200m)));

        var result = await GetFundamentalsAsync(legacy);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(500m, snapshot.TotalAssets);
        Assert.Equal(200m, snapshot.TotalLiabilities);
        Assert.Equal(100m, snapshot.TotalDebt);
        Assert.Equal(50m, snapshot.CashAndEquivalents);
    }

    // Scenario 5a: conflicting currencies across monetary periods block fallback.
    [Fact]
    public async Task GetFundamentalsAsync_NoFinancialCurrency_ConflictingPeriodCurrencies_LeavesFinancialCurrencyNull()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"totalDebt":{"raw":100}}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", "EUR", revenue: 100m)),
            balanceQuarterly: BalanceModule(BalanceStatement("2026-06-30", "USD", totalAssets: 500m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Null(snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Null(snapshot.TotalDebt);
        Assert.Null(snapshot.TotalAssets);
        Assert.Contains(logger.Messages, message =>
            message.Contains("conflicting currencies", StringComparison.Ordinal));
    }

    // Scenario 5b: an unknown monetary period currency also blocks fallback.
    [Fact]
    public async Task GetFundamentalsAsync_NoFinancialCurrency_UnknownPeriodCurrency_LeavesFinancialCurrencyNull()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"totalDebt":{"raw":100}}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", "USD", revenue: 100m)),
            balanceQuarterly: BalanceModule(BalanceStatement("2026-06-30", currency: null, totalAssets: 500m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Null(snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Null(snapshot.TotalDebt);
        Assert.Null(snapshot.TotalAssets);
        Assert.Contains(logger.Messages, message =>
            message.Contains("at least one monetary period has no reported currency", StringComparison.Ordinal));
    }

    // Scenario 6: TTM from four consecutive quarters in one currency.
    [Fact]
    public async Task GetFundamentalsAsync_IncomeTtm_FourQuartersSameCurrency_CalculatesTtm()
    {
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"EUR"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-12-31", "EUR", revenue: 10m, netIncome: 1m),
                IncomeStatement("2026-03-31", "EUR", revenue: 20m, netIncome: 2m),
                IncomeStatement("2026-06-30", "EUR", revenue: 30m, netIncome: 3m),
                IncomeStatement("2026-09-30", "EUR", revenue: 40m, netIncome: 4m)));

        var result = await GetFundamentalsAsync(legacy);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal(100m, snapshot.RevenueTtm);
        Assert.Equal(10m, snapshot.NetIncomeTtm);
    }

    // Scenario 7: a selected period with null currency rejects TTM even when required currency is known.
    [Fact]
    public async Task GetFundamentalsAsync_IncomeTtm_SelectedQuarterWithNullCurrency_OmitsTtm()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-12-31", "USD", revenue: 10m),
                IncomeStatement("2026-03-31", "USD", revenue: 20m),
                IncomeStatement("2026-06-30", "USD", revenue: 30m),
                IncomeStatement("2026-09-30", currency: null, revenue: 40m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Snapshot!.RevenueTtm);
        Assert.Contains(logger.Messages, message =>
            message.Contains("income TTM omitted", StringComparison.Ordinal) &&
            message.Contains("PeriodCurrencyUnknown", StringComparison.Ordinal));
    }

    // Scenario 8: an old unselected period in another currency does not block TTM.
    [Fact]
    public async Task GetFundamentalsAsync_IncomeTtm_OlderUnselectedPeriodInOtherCurrency_DoesNotBlockTtm()
    {
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"EUR"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-09-30", "USD", revenue: 999m),
                IncomeStatement("2025-12-31", "EUR", revenue: 10m),
                IncomeStatement("2026-03-31", "EUR", revenue: 20m),
                IncomeStatement("2026-06-30", "EUR", revenue: 30m),
                IncomeStatement("2026-09-30", "EUR", revenue: 40m)));

        var result = await GetFundamentalsAsync(legacy);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal(100m, snapshot.RevenueTtm);
        var oldPeriod = snapshot.Periods.Single(period => period.PeriodEndDate == new DateTime(2025, 9, 30));
        Assert.Equal("USD", oldPeriod.ReportedCurrency);
        Assert.Equal(999m, oldPeriod.Revenue);
    }

    // Scenario 9: annual fallback checks only the selected annual period.
    [Fact]
    public async Task GetFundamentalsAsync_IncomeTtm_AnnualFallbackWithMatchingCurrency_CalculatesTtm()
    {
        var now = new DateTimeOffset(2026, 2, 15, 8, 0, 0, TimeSpan.Zero);
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"EUR"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-06-30", "EUR", revenue: 20m),
                IncomeStatement("2025-09-30", "EUR", revenue: 30m)),
            incomeAnnual: IncomeModule(IncomeStatement("2025-12-31", "EUR", revenue: 100m)));

        var result = await GetFundamentalsAsync(legacy, now: now);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal(100m, snapshot.RevenueTtm);
        var annual = Assert.Single(snapshot.Periods, period => period.PeriodType == PeriodType.Annual);
        Assert.Equal("EUR", annual.ReportedCurrency);
    }

    // Scenario 10: annual fallback in another currency is rejected.
    [Fact]
    public async Task GetFundamentalsAsync_IncomeTtm_AnnualFallbackWithOtherCurrency_OmitsTtm()
    {
        var now = new DateTimeOffset(2026, 2, 15, 8, 0, 0, TimeSpan.Zero);
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"EUR"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-06-30", "EUR", revenue: 20m),
                IncomeStatement("2025-09-30", "EUR", revenue: 30m)),
            incomeAnnual: IncomeModule(IncomeStatement("2025-12-31", "USD", revenue: 100m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger, now: now);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Snapshot!.RevenueTtm);
        Assert.Contains(logger.Messages, message =>
            message.Contains("income TTM omitted", StringComparison.Ordinal) &&
            message.Contains("PeriodCurrencyMismatch", StringComparison.Ordinal));
    }

    // Scenario 11: direct FCF in timeseries.
    [Fact]
    public async Task GetFundamentalsAsync_FreeCashFlowTtm_DirectFcfSameCurrency_CalculatesTtm()
    {
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"EUR"}""");
        var timeseries = Timeseries(CashFlowSeries(
            "quarterly",
            new CashFlowPoint("2025-12-31", "EUR", Fcf: 10m),
            new CashFlowPoint("2026-03-31", "EUR", Fcf: 20m),
            new CashFlowPoint("2026-06-30", "EUR", Fcf: 30m),
            new CashFlowPoint("2026-09-30", "EUR", Fcf: 40m)));

        var result = await GetFundamentalsAsync(legacy, timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(100m, snapshot.FreeCashFlowTtm);
        Assert.Equal(
            new[] { 10m, 20m, 30m, 40m },
            snapshot.Periods.OrderBy(period => period.PeriodEndDate).Select(period => period.FreeCashFlow!.Value));
        Assert.All(snapshot.Periods, period => Assert.Equal("EUR", period.ReportedCurrency));
    }

    // Scenario 12: FCF through OCF + CapEx with the original CapEx sign preserved.
    [Fact]
    public async Task GetFundamentalsAsync_FreeCashFlowTtm_OperatingCashFlowPlusCapEx_PreservesCapexSign()
    {
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""");
        var timeseries = Timeseries(CashFlowSeries(
            "quarterly",
            new CashFlowPoint("2025-12-31", Ocf: 100m, Capex: -30m),
            new CashFlowPoint("2026-03-31", Ocf: 100m, Capex: -30m),
            new CashFlowPoint("2026-06-30", Ocf: 100m, Capex: -30m),
            new CashFlowPoint("2026-09-30", Ocf: 100m, Capex: -30m)));

        var result = await GetFundamentalsAsync(legacy, timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.FinancialCurrency);
        Assert.Equal(280m, snapshot.FreeCashFlowTtm);
        Assert.All(snapshot.Periods, period =>
        {
            Assert.Equal("USD", period.ReportedCurrency);
            Assert.Equal(100m, period.OperatingCashFlow);
            Assert.Equal(-30m, period.CapitalExpenditures);
            Assert.Equal(70m, period.FreeCashFlow);
        });
    }

    [Theory]
    [InlineData(100, -30, null, 70)]
    [InlineData(100, 30, null, 130)]
    [InlineData(100, -30, 55, 55)]
    [InlineData(100, null, null, null)]
    [InlineData(null, -30, null, null)]
    [InlineData(null, null, 55, 55)]
    [InlineData(null, null, null, null)]
    public void ResolveFreeCashFlow_DoesNotChangeCapExSignOrSubstituteZero(
        int? operatingCashFlow,
        int? capitalExpenditures,
        int? reportedFreeCashFlow,
        int? expected)
    {
        var actual = YahooFundamentalsService.ResolveFreeCashFlow(
            operatingCashFlow,
            capitalExpenditures,
            reportedFreeCashFlow);

        Assert.Equal((decimal?)expected, actual);
    }

    // Scenario 13a: conflicting OCF/CapEx currencies inside one timeseries period drop the cash flow values.
    [Fact]
    public async Task GetFundamentalsAsync_FreeCashFlowTtm_ConflictingOcfAndCapexCurrenciesInPeriod_OmitsTtm()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""");
        var entries = new List<string>();
        foreach (var date in new[] { "2025-12-31", "2026-03-31", "2026-06-30" })
        {
            entries.Add(TimeseriesEntry("quarterlyOperatingCashFlow", "3M", "USD", date, 100m));
            entries.Add(TimeseriesEntry("quarterlyCapitalExpenditure", "3M", "USD", date, -30m));
        }

        entries.Add(TimeseriesEntry("quarterlyOperatingCashFlow", "3M", "EUR", "2026-09-30", 100m));
        entries.Add(TimeseriesEntry("quarterlyCapitalExpenditure", "3M", "USD", "2026-09-30", -30m));

        var result = await GetFundamentalsAsync(legacy, Timeseries(entries.ToArray()), logger: logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Null(snapshot.FreeCashFlowTtm);
        Assert.Equal(3, snapshot.Periods.Count);
        Assert.All(snapshot.Periods, period =>
        {
            Assert.Equal("USD", period.ReportedCurrency);
            Assert.Equal(70m, period.FreeCashFlow);
        });
        Assert.Contains(logger.Messages, message =>
            message.Contains("conflicting currencies in one period", StringComparison.Ordinal));
    }

    // Scenario 13b: conflicting currency of a second legacy cashflow statement on the same period.
    [Fact]
    public async Task GetFundamentalsAsync_LegacyCashflowConflictOnSamePeriod_PreservesFirstCurrencyAndValues()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            cashflowQuarterly: CashflowModule(
                CashflowStatement("2026-09-30", "USD", ocf: 100m, capex: -30m),
                CashflowStatement("2026-09-30", "EUR", ocf: 100m, capex: -30m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(100m, period.OperatingCashFlow);
        Assert.Equal(-30m, period.CapitalExpenditures);
        Assert.Equal(70m, period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("legacy currency conflict", StringComparison.Ordinal));
    }

    // Scenario 14: P/E and P/B are not disabled when quote and financial currencies differ.
    [Fact]
    public async Task GetFundamentalsAsync_DifferentQuoteAndFinancialCurrencies_PreservesPeAndPb()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":15},"forwardPE":{"raw":12},"currency":"USD"}""",
            financialData: """{"totalDebt":{"raw":111},"financialCurrency":"EUR"}""",
            defaultKeyStatistics: """{"enterpriseValue":{"raw":900},"priceToBook":{"raw":2.5}}""");

        var result = await GetFundamentalsAsync(legacy);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(1000m, snapshot.MarketCap);
        Assert.Equal(900m, snapshot.EnterpriseValue);
        Assert.Equal(15m, snapshot.PeRatio);
        Assert.Equal(12m, snapshot.ForwardPeRatio);
        Assert.Equal(2.5m, snapshot.PbRatio);
    }

    // Scenario 15a: GBp quote currency stays distinct from GBX financial currency and GBP periods.
    [Fact]
    public async Task GetFundamentalsAsync_PenceQuoteAndFinancialCodes_AreNotMergedWithPounds()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"currency":"GBp"}""",
            financialData: """{"totalDebt":{"raw":111},"financialCurrency":"GBX"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-12-31", "GBP", revenue: 10m),
                IncomeStatement("2026-03-31", "GBP", revenue: 20m),
                IncomeStatement("2026-06-30", "GBP", revenue: 30m),
                IncomeStatement("2026-09-30", "GBP", revenue: 40m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("GBp", snapshot.QuoteCurrency);
        Assert.Equal("GBX", snapshot.FinancialCurrency);
        Assert.Equal("GBp", snapshot.Currency);
        Assert.Equal(111m, snapshot.TotalDebt);
        Assert.Null(snapshot.RevenueTtm);
        Assert.All(snapshot.Periods, period => Assert.Equal("GBP", period.ReportedCurrency));
        Assert.Contains(logger.Messages, message =>
            message.Contains("income TTM omitted", StringComparison.Ordinal) &&
            message.Contains("PeriodCurrencyMismatch", StringComparison.Ordinal));
    }

    // Scenario 15b: normalized pence codes remain GBp and match only identical GBp periods.
    [Fact]
    public async Task GetFundamentalsAsync_PenceCodesNormalized_KeepCaseAndCalculateTtm()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"currency":" gbx "}""",
            financialData: """{"totalDebt":{"raw":111},"financialCurrency":" GBp "}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-12-31", "GBp", revenue: 10m),
                IncomeStatement("2026-03-31", "GBp", revenue: 20m),
                IncomeStatement("2026-06-30", "GBp", revenue: 30m),
                IncomeStatement("2026-09-30", "GBp", revenue: 40m)));

        var result = await GetFundamentalsAsync(legacy);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("GBX", snapshot.QuoteCurrency);
        Assert.Equal("GBp", snapshot.FinancialCurrency);
        Assert.Equal("GBX", snapshot.Currency);
        Assert.Equal(111m, snapshot.TotalDebt);
        Assert.Equal(100m, snapshot.RevenueTtm);
        Assert.All(snapshot.Periods, period => Assert.Equal("GBp", period.ReportedCurrency));
    }

    [Fact]
    public async Task GetFundamentalsAsync_LegacyStatementWithConflictingCurrencyFields_IsSkipped()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2026-09-30", "USD", revenue: 100m, reportedCurrency: "EUR")));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Snapshot!.Periods);
        Assert.Contains(logger.Messages, message =>
            message.Contains("conflicting currencyCode/reportedCurrency", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_LegacyUnknownCurrencyPeriodWithValues_IsNotRelabeled()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", currency: null, revenue: 100m)),
            cashflowQuarterly: CashflowModule(CashflowStatement("2026-09-30", "USD", fcf: 50m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Null(period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Null(period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("unknown currency preserved", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesProviderCurrencyConflict_PreservesLegacyPeriod()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"EUR"}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", "EUR", revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal("EUR", period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Null(period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("currency conflict", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesKnownCurrencyOnUnknownLegacyPeriod_AdoptsCurrencyAndMerges()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(IncomeStatement("2026-09-30", currency: null, revenue: 100m)));
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyFreeCashFlow", "3M", "USD", "2026-09-30", 50m));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Equal(50m, period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("known currency adopted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_EarningsCurrency_NormalizedAndConflictingEntrySkipped()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            earningsHistory: EarningsHistory(
                EarningsHistoryEntry("2026-09-30", currency: " gbp ", epsActual: 1m),
                EarningsHistoryEntry("2026-06-30", currency: "GBp", epsActual: 0.5m),
                EarningsHistoryEntry("2026-03-31", currency: "GBP", currencyCode: "GBp", epsActual: 0.2m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        var events = result.Snapshot!.EarningsEvents;
        Assert.Equal(2, events.Count);
        Assert.Equal("GBP", events.Single(e => e.FiscalPeriodEnd == new DateTime(2026, 9, 30)).ReportedCurrency);
        Assert.Equal("GBp", events.Single(e => e.FiscalPeriodEnd == new DateTime(2026, 6, 30)).ReportedCurrency);
        Assert.DoesNotContain(events, e => e.FiscalPeriodEnd == new DateTime(2026, 3, 31));
        Assert.Contains(logger.Messages, message =>
            message.Contains("conflicting currency values", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_EarningsTrendDifferentCurrency_DoesNotRelabelOrMergeEstimates()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            earningsHistory: EarningsHistory(
                EarningsHistoryEntry("2026-09-30", currency: "EUR", epsActual: 1m, fiscalPeriod: "-1q")),
            earningsTrend: EarningsTrend(
                EarningsTrendEntry("2026-09-30", "-1q", "USD", epsEstimate: 2.5m, revenueEstimate: 1000m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        var earningsEvent = Assert.Single(result.Snapshot!.EarningsEvents);
        Assert.Equal("EUR", earningsEvent.ReportedCurrency);
        Assert.Equal(1m, earningsEvent.EpsReported);
        Assert.Null(earningsEvent.EpsEstimate);
        Assert.Null(earningsEvent.RevenueEstimate);
        Assert.Contains(logger.Messages, message =>
            message.Contains("earnings currency conflict", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_EarningsTrendKnownCurrencyOnUnknownEvent_PreservesUnknownCurrency()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            earningsHistory: EarningsHistory(
                EarningsHistoryEntry("2026-09-30", epsActual: 1m, fiscalPeriod: "-1q")),
            earningsTrend: EarningsTrend(
                EarningsTrendEntry("2026-09-30", "-1q", "USD", epsEstimate: 2.5m)));

        var result = await GetFundamentalsAsync(legacy, logger: logger);

        Assert.True(result.IsSuccess);
        var earningsEvent = Assert.Single(result.Snapshot!.EarningsEvents);
        Assert.Null(earningsEvent.ReportedCurrency);
        Assert.Equal(1m, earningsEvent.EpsReported);
        Assert.Null(earningsEvent.EpsEstimate);
        Assert.Contains(logger.Messages, message =>
            message.Contains("unknown currency preserved", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_NoFinancialDataCurrency_DerivedFinancialCurrency_AcceptsCompatibleMonetaryValues()
    {
        var legacy = BuildLegacyPayload(
            financialData: """{"totalDebt":{"raw":100},"totalCash":{"raw":50},"totalRevenue":{"raw":999}}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-12-31", "EUR", revenue: 10m),
                IncomeStatement("2026-03-31", "EUR", revenue: 20m),
                IncomeStatement("2026-06-30", "EUR", revenue: 30m),
                IncomeStatement("2026-09-30", "EUR", revenue: 40m)),
            balanceQuarterly: BalanceModule(
                BalanceStatement("2026-09-30", "EUR", totalAssets: 500m, totalLiabilities: 200m)));

        var result = await GetFundamentalsAsync(legacy);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal(100m, snapshot.TotalDebt);
        Assert.Equal(50m, snapshot.CashAndEquivalents);
        Assert.Equal(100m, snapshot.RevenueTtm);
        Assert.Equal(FundamentalsFieldUpdateState.Present, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.TotalDebt));
        Assert.Equal(FundamentalsFieldUpdateState.Present, result.UpdateMetadata.GetState(FundamentalsSnapshotField.CashAndEquivalents));
        Assert.Equal(FundamentalsFieldUpdateState.Present, result.UpdateMetadata.GetState(FundamentalsSnapshotField.RevenueTtm));
    }

    [Fact]
    public async Task GetFundamentalsAsync_UpdateMetadata_ReportsPresentAbsentAndUnavailableFields()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"priceToBook":{"raw":3},"currency":"USD"}""",
            financialData: """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"EUR"}""",
            defaultKeyStatistics: """{"enterpriseValue":{"raw":900}}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-12-31", "EUR", revenue: 10m, netIncome: 1m, ebitda: 3m),
                IncomeStatement("2026-03-31", "EUR", revenue: 20m, netIncome: 2m, ebitda: 4m),
                IncomeStatement("2026-06-30", "EUR", revenue: 30m, netIncome: 3m, ebitda: 5m),
                IncomeStatement("2026-09-30", "EUR", revenue: 40m, netIncome: 4m, ebitda: 6m)),
            balanceQuarterly: BalanceModule(
                BalanceStatement("2026-09-30", "EUR", totalAssets: 500m, totalLiabilities: 200m)),
            cashflowQuarterly: CashflowModule(
                CashflowStatement("2025-12-31", "EUR", fcf: 4m),
                CashflowStatement("2026-03-31", "EUR", fcf: 5m),
                CashflowStatement("2026-06-30", "EUR", fcf: 6m),
                CashflowStatement("2026-09-30", "EUR", fcf: 7m)));

        var result = await GetFundamentalsAsync(legacy);

        Assert.True(result.IsSuccess);
        var metadata = Assert.IsType<FundamentalsSnapshotUpdateMetadata>(result.UpdateMetadata);
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.MarketCap));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.EnterpriseValue));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.TotalDebt));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.CashAndEquivalents));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.RevenueTtm));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.NetIncomeTtm));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.EbitdaTtm));
        Assert.Equal(FundamentalsFieldUpdateState.UnavailableInsufficientPeriods, metadata.GetState(FundamentalsSnapshotField.OperatingIncomeTtm));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.FreeCashFlowTtm));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.TotalAssets));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.TotalLiabilities));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.PeRatio));
        Assert.Equal(FundamentalsFieldUpdateState.Absent, metadata.GetState(FundamentalsSnapshotField.ForwardPeRatio));
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.PbRatio));
        Assert.Equal(FundamentalsFieldUpdateState.Absent, metadata.GetState(FundamentalsSnapshotField.DividendYield));
    }

    [Fact]
    public async Task GetFundamentalsAsync_UpdateMetadata_ReportsCurrencyConflictRejections()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"currency":"USD"}""",
            financialData: """{"totalDebt":{"raw":111},"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2025-12-31", "EUR", revenue: 10m),
                IncomeStatement("2026-03-31", "EUR", revenue: 20m),
                IncomeStatement("2026-06-30", "EUR", revenue: 30m),
                IncomeStatement("2026-09-30", "EUR", revenue: 40m)),
            balanceQuarterly: BalanceModule(
                BalanceStatement("2026-09-30", "EUR", totalAssets: 500m, totalLiabilities: 200m)),
            cashflowQuarterly: CashflowModule(
                CashflowStatement("2025-12-31", "EUR", fcf: 4m),
                CashflowStatement("2026-03-31", "EUR", fcf: 5m),
                CashflowStatement("2026-06-30", "EUR", fcf: 6m),
                CashflowStatement("2026-09-30", "EUR", fcf: 7m)));

        var result = await GetFundamentalsAsync(legacy);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.FinancialCurrency);
        Assert.Equal(111m, snapshot.TotalDebt);
        Assert.Null(snapshot.RevenueTtm);
        Assert.Null(snapshot.FreeCashFlowTtm);
        Assert.Null(snapshot.TotalAssets);
        Assert.Null(snapshot.TotalLiabilities);
        var metadata = result.UpdateMetadata!;
        Assert.Equal(FundamentalsFieldUpdateState.Present, metadata.GetState(FundamentalsSnapshotField.TotalDebt));
        Assert.Equal(FundamentalsFieldUpdateState.Absent, metadata.GetState(FundamentalsSnapshotField.CashAndEquivalents));
        Assert.Equal(FundamentalsFieldUpdateState.RejectedCurrencyConflict, metadata.GetState(FundamentalsSnapshotField.RevenueTtm));
        Assert.Equal(FundamentalsFieldUpdateState.UnavailableInsufficientPeriods, metadata.GetState(FundamentalsSnapshotField.NetIncomeTtm));
        Assert.Equal(FundamentalsFieldUpdateState.RejectedCurrencyConflict, metadata.GetState(FundamentalsSnapshotField.FreeCashFlowTtm));
        Assert.Equal(FundamentalsFieldUpdateState.RejectedCurrencyConflict, metadata.GetState(FundamentalsSnapshotField.TotalAssets));
        Assert.Equal(FundamentalsFieldUpdateState.RejectedCurrencyConflict, metadata.GetState(FundamentalsSnapshotField.TotalLiabilities));
    }

    [Fact]
    public async Task GetFundamentalsAsync_UpdateMetadata_ReportsUnavailableForUncurrenciedFinancialDataAndAbsentForMissingModules()
    {
        var legacy = BuildLegacyPayload(
            financialData: """{"totalDebt":{"raw":100}}""");

        var result = await GetFundamentalsAsync(legacy);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Null(snapshot.FinancialCurrency);
        Assert.Null(snapshot.TotalDebt);
        var metadata = result.UpdateMetadata!;
        Assert.Equal(FundamentalsFieldUpdateState.UnavailableInsufficientPeriods, metadata.GetState(FundamentalsSnapshotField.TotalDebt));
        Assert.Equal(FundamentalsFieldUpdateState.Absent, metadata.GetState(FundamentalsSnapshotField.CashAndEquivalents));
        Assert.Equal(FundamentalsFieldUpdateState.UnavailableInsufficientPeriods, metadata.GetState(FundamentalsSnapshotField.RevenueTtm));
        Assert.Equal(FundamentalsFieldUpdateState.Absent, metadata.GetState(FundamentalsSnapshotField.FreeCashFlowTtm));
        Assert.Equal(FundamentalsFieldUpdateState.Absent, metadata.GetState(FundamentalsSnapshotField.TotalAssets));
    }

    [Fact]
    public async Task GetFundamentalsAsync_UpdateMetadata_ReportsUnavailableForTooFewIncomePeriods()
    {
        var legacy = BuildLegacyPayload(
            financialData: """{"financialCurrency":"USD"}""",
            incomeQuarterly: IncomeModule(
                IncomeStatement("2026-06-30", "USD", revenue: 30m),
                IncomeStatement("2026-09-30", "USD", revenue: 40m)));

        var result = await GetFundamentalsAsync(legacy);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Snapshot!.RevenueTtm);
        Assert.Equal(
            FundamentalsFieldUpdateState.UnavailableInsufficientPeriods,
            result.UpdateMetadata!.GetState(FundamentalsSnapshotField.RevenueTtm));
        Assert.Equal(
            FundamentalsFieldUpdateState.Absent,
            result.UpdateMetadata.GetState(FundamentalsSnapshotField.FreeCashFlowTtm));
    }

    private static async Task<YahooFundamentalsResult> GetFundamentalsAsync(
        string legacyPayload,
        string? timeseriesPayload = null,
        ILogger<YahooFundamentalsService>? logger = null,
        DateTimeOffset? now = null)
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacyPayload);
        if (timeseriesPayload is not null)
        {
            coordinator.Enqueue(HttpStatusCode.OK, timeseriesPayload);
        }

        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(
                new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = new YahooFundamentalsService(
            coordinator,
            sessions,
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<YahooFundamentalsService>.Instance,
            new FixedTimeProvider(now ?? FixedNow));
        return await service.GetFundamentalsAsync("SAP");
    }

    private static string BuildLegacyPayload(
        string summaryDetail = DefaultSummaryDetail,
        string financialData = DefaultFinancialData,
        string defaultKeyStatistics = DefaultKeyStatistics,
        string? incomeQuarterly = null,
        string? incomeAnnual = null,
        string? balanceQuarterly = null,
        string? balanceAnnual = null,
        string? cashflowQuarterly = null,
        string? cashflowAnnual = null,
        string? earningsHistory = null,
        string? earningsTrend = null,
        string? calendarEvents = null)
    {
        var modules = new List<string>
        {
            $"\"summaryDetail\":{summaryDetail}",
            $"\"financialData\":{financialData}",
            $"\"defaultKeyStatistics\":{defaultKeyStatistics}"
        };
        AddModule(modules, "incomeStatementHistoryQuarterly", incomeQuarterly);
        AddModule(modules, "incomeStatementHistory", incomeAnnual);
        AddModule(modules, "balanceSheetHistoryQuarterly", balanceQuarterly);
        AddModule(modules, "balanceSheetHistory", balanceAnnual);
        AddModule(modules, "cashflowStatementHistoryQuarterly", cashflowQuarterly);
        AddModule(modules, "cashflowStatementHistory", cashflowAnnual);
        AddModule(modules, "earningsHistory", earningsHistory);
        AddModule(modules, "earningsTrend", earningsTrend);
        AddModule(modules, "calendarEvents", calendarEvents);
        return "{\"quoteSummary\":{\"result\":[{" + string.Join(",", modules) + "}]}}";
    }

    private static void AddModule(List<string> modules, string moduleName, string? moduleJson)
    {
        if (moduleJson is not null)
        {
            modules.Add($"\"{moduleName}\":{moduleJson}");
        }
    }

    private static string IncomeModule(params string[] entries) =>
        StatementModule("incomeStatementHistory", entries);

    private static string BalanceModule(params string[] entries) =>
        StatementModule("balanceSheetStatements", entries);

    private static string CashflowModule(params string[] entries) =>
        StatementModule("cashflowStatements", entries);

    private static string StatementModule(string arrayName, params string[] entries) =>
        "{\"" + arrayName + "\":[" + string.Join(",", entries) + "]}";

    private static string IncomeStatement(
        string endDate,
        string? currency = "USD",
        decimal? revenue = null,
        decimal? netIncome = null,
        decimal? ebitda = null,
        decimal? operatingIncome = null,
        string? reportedCurrency = null)
    {
        var fields = new List<string> { $"\"endDate\":\"{endDate}\"" };
        AddRawString(fields, "currencyCode", currency);
        AddRawString(fields, "reportedCurrency", reportedCurrency);
        AddDecimal(fields, "totalRevenue", revenue);
        AddDecimal(fields, "netIncome", netIncome);
        AddDecimal(fields, "ebitda", ebitda);
        AddDecimal(fields, "operatingIncome", operatingIncome);
        return "{" + string.Join(",", fields) + "}";
    }

    private static string BalanceStatement(
        string endDate,
        string? currency = "USD",
        decimal? totalAssets = null,
        decimal? totalLiabilities = null,
        decimal? totalDebt = null,
        string? reportedCurrency = null)
    {
        var fields = new List<string> { $"\"endDate\":\"{endDate}\"" };
        AddRawString(fields, "currencyCode", currency);
        AddRawString(fields, "reportedCurrency", reportedCurrency);
        AddDecimal(fields, "totalAssets", totalAssets);
        AddDecimal(fields, "totalLiab", totalLiabilities);
        AddDecimal(fields, "totalDebt", totalDebt);
        return "{" + string.Join(",", fields) + "}";
    }

    private static string CashflowStatement(
        string endDate,
        string? currency = "USD",
        decimal? ocf = null,
        decimal? capex = null,
        decimal? fcf = null,
        string? reportedCurrency = null)
    {
        var fields = new List<string> { $"\"endDate\":\"{endDate}\"" };
        AddRawString(fields, "currencyCode", currency);
        AddRawString(fields, "reportedCurrency", reportedCurrency);
        AddDecimal(fields, "totalCashFromOperatingActivities", ocf);
        AddDecimal(fields, "capitalExpenditures", capex);
        AddDecimal(fields, "freeCashFlow", fcf);
        return "{" + string.Join(",", fields) + "}";
    }

    private static string Timeseries(params string[] entries) =>
        "{\"timeseries\":{\"error\":null,\"result\":[" + string.Join(",", entries) + "]}}";

    private static string TimeseriesEntry(
        string typeName,
        string periodType,
        string currency,
        string asOfDate,
        decimal value) =>
        "{\"meta\":{\"type\":[\"" + typeName + "\"]},\"" + typeName + "\":[{" +
        "\"asOfDate\":\"" + asOfDate + "\"," +
        "\"periodType\":\"" + periodType + "\"," +
        "\"currencyCode\":\"" + currency + "\"," +
        "\"reportedValue\":{\"raw\":" + value.ToString(CultureInfo.InvariantCulture) + "}}]}";

    private sealed record CashFlowPoint(
        string AsOfDate,
        string Currency = "USD",
        decimal? Ocf = null,
        decimal? Capex = null,
        decimal? Fcf = null);

    private static string CashFlowSeries(string kind, params CashFlowPoint[] periods)
    {
        var periodType = kind == "annual" ? "12M" : "3M";
        var entries = new List<string>();
        foreach (var period in periods)
        {
            if (period.Ocf.HasValue)
            {
                entries.Add(TimeseriesEntry($"{kind}OperatingCashFlow", periodType, period.Currency, period.AsOfDate, period.Ocf.Value));
            }

            if (period.Capex.HasValue)
            {
                entries.Add(TimeseriesEntry($"{kind}CapitalExpenditure", periodType, period.Currency, period.AsOfDate, period.Capex.Value));
            }

            if (period.Fcf.HasValue)
            {
                entries.Add(TimeseriesEntry($"{kind}FreeCashFlow", periodType, period.Currency, period.AsOfDate, period.Fcf.Value));
            }
        }

        return string.Join(",", entries);
    }

    private static string EarningsHistory(params string[] entries) =>
        "{\"history\":[" + string.Join(",", entries) + "]}";

    private static string EarningsTrend(params string[] entries) =>
        "{\"trend\":[" + string.Join(",", entries) + "]}";

    private static string EarningsHistoryEntry(
        string date,
        string? currency = null,
        string? currencyCode = null,
        decimal? epsActual = null,
        string? fiscalPeriod = null)
    {
        var raw = ToUnixSeconds(date);
        var fields = new List<string>
        {
            "\"period\":\"-1q\"",
            $"\"quarter\":{{\"raw\":{raw},\"fmt\":\"{fiscalPeriod ?? date}\"}}"
        };
        AddRawString(fields, "currency", currency);
        AddRawString(fields, "currencyCode", currencyCode);
        AddDecimal(fields, "epsActual", epsActual);
        return "{" + string.Join(",", fields) + "}";
    }

    private static string EarningsTrendEntry(
        string date,
        string period,
        string? currency,
        decimal? epsEstimate = null,
        decimal? revenueEstimate = null)
    {
        var raw = ToUnixSeconds(date);
        var fields = new List<string>
        {
            $"\"period\":\"{period}\"",
            $"\"endDate\":{{\"raw\":{raw}}}"
        };
        AddRawString(fields, "currency", currency);
        if (epsEstimate.HasValue)
        {
            fields.Add($"\"earningsEstimate\":{{\"avg\":{{\"raw\":{epsEstimate.Value.ToString(CultureInfo.InvariantCulture)}}}}}");
        }

        if (revenueEstimate.HasValue)
        {
            fields.Add($"\"revenueEstimate\":{{\"avg\":{{\"raw\":{revenueEstimate.Value.ToString(CultureInfo.InvariantCulture)}}}}}");
        }

        return "{" + string.Join(",", fields) + "}";
    }

    private static long ToUnixSeconds(string date)
    {
        var parsed = DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None);
        return new DateTimeOffset(parsed, TimeSpan.Zero).ToUnixTimeSeconds();
    }

    private static void AddRawString(List<string> fields, string name, string? value)
    {
        if (value is not null)
        {
            fields.Add($"\"{name}\":\"{value}\"");
        }
    }

    private static void AddDecimal(List<string> fields, string name, decimal? value)
    {
        if (value.HasValue)
        {
            fields.Add($"\"{name}\":{{\"raw\":{value.Value.ToString(CultureInfo.InvariantCulture)}}}");
        }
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

    private sealed record YahooRequest(
        string Url,
        string RequestLabel,
        IReadOnlyDictionary<string, string> Headers);

    private sealed class StubYahooSessionService(params YahooSessionAcquisitionResult[] sessionResults)
        : IYahooSessionService
    {
        private readonly Queue<YahooSessionAcquisitionResult> _results = new(sessionResults);

        public Task<YahooSessionAcquisitionResult> GetSessionAsync(CancellationToken cancellationToken = default)
        {
            if (_results.Count == 0)
            {
                throw new InvalidOperationException("No session result configured.");
            }

            return Task.FromResult(_results.Dequeue());
        }

        public Task InvalidateSessionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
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
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
