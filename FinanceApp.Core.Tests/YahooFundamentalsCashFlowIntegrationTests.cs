using System.Globalization;
using System.Net;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FinanceApp.Core.Tests;

public class YahooFundamentalsCashFlowIntegrationTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);

    private const string DefaultSummaryDetail =
        """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"priceToBook":{"raw":3},"currency":"USD"}""";

    private const string DefaultFinancialData =
        """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"USD"}""";

    private const string DefaultKeyStatistics =
        """{"enterpriseValue":{"raw":900},"priceToBook":{"raw":3}}""";

    // A. Period-level FCF calculation (cases 1-8).

    [Fact]
    public async Task GetFundamentalsAsync_ReportedFreeCashFlowWithoutComponents_UsesReportedValue()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            Timeseries(CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2026-09-30", fcf: 55m))));

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal(new DateTime(2026, 9, 30), period.PeriodEndDate);
        Assert.Null(period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Equal(55m, period.FreeCashFlow);
        Assert.Null(result.Snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_OperatingCashFlowAndNegativeCapex_CalculatesFreeCashFlow()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            Timeseries(CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2026-09-30", ocf: 100m, capex: -30m))));

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal(100m, period.OperatingCashFlow);
        Assert.Equal(-30m, period.CapitalExpenditures);
        Assert.Equal(70m, period.FreeCashFlow);
    }

    [Fact]
    public async Task GetFundamentalsAsync_OperatingCashFlowAndPositiveCapex_PreservesSignInFreeCashFlow()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            Timeseries(CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2026-09-30", ocf: 100m, capex: 30m))));

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal(100m, period.OperatingCashFlow);
        Assert.Equal(30m, period.CapitalExpenditures);
        Assert.Equal(130m, period.FreeCashFlow);
    }

    [Fact]
    public async Task GetFundamentalsAsync_OnlyOperatingCashFlow_LeavesFreeCashFlowNull()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            Timeseries(CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2026-09-30", ocf: 100m))));

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal(100m, period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Null(period.FreeCashFlow);
    }

    [Fact]
    public async Task GetFundamentalsAsync_OnlyCapitalExpenditures_LeavesFreeCashFlowNull()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            Timeseries(CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2026-09-30", capex: -30m))));

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Null(period.OperatingCashFlow);
        Assert.Equal(-30m, period.CapitalExpenditures);
        Assert.Null(period.FreeCashFlow);
    }

    [Fact]
    public async Task GetFundamentalsAsync_NoCashFlowIndicators_LeavesFreeCashFlowNull()
    {
        var legacy = BuildLegacyPayload(
            cashflowQuarterly: """{"cashflowStatements":[{"endDate":"2026-09-30","currencyCode":"USD"}]}""");

        var result = await GetFundamentalsAsync(legacy, Timeseries());

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Null(period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Null(period.FreeCashFlow);
        Assert.Null(result.Snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_JpmLikeReportedFreeCashFlowWithoutCapex_PreservesReportedValue()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            Timeseries(CashFlowEntries(
                "annual",
                CashFlowPeriod("2026-09-30", ocf: 145097000000m, fcf: 136056000000m))));

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal(PeriodType.Annual, period.PeriodType);
        Assert.Equal(145097000000m, period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Equal(136056000000m, period.FreeCashFlow);
        Assert.Equal(136056000000m, result.Snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_ConflictingCurrenciesWithinCashFlowPeriod_DoesNotCalculateFreeCashFlow()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyOperatingCashFlow", "3M", "USD", "2026-09-30", 100m),
            TimeseriesEntry("quarterlyCapitalExpenditure", "3M", "EUR", "2026-09-30", -30m));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries, logger);

        Assert.True(result.IsSuccess);
        Assert.DoesNotContain(result.Snapshot!.Periods, period =>
            period.OperatingCashFlow.HasValue ||
            period.CapitalExpenditures.HasValue ||
            period.FreeCashFlow.HasValue);
        Assert.Null(result.Snapshot.FreeCashFlowTtm);
        Assert.Contains(logger.Messages, message =>
            message.Contains("conflicting currencies", StringComparison.Ordinal));
    }

    // B. Integration and periods (cases 9-14).

    [Fact]
    public async Task GetFundamentalsAsync_CashFlowOnlyPeriod_IsPersistedWithSourceAndDates()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            Timeseries(CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2026-09-30", ocf: 100m, capex: -30m))));

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.False(result.ModuleReport!.HasBalanceSheetData);
        Assert.True(result.ModuleReport.HasCashFlowData);
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport.GetStatus("balanceSheetTimeseries"));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport.GetStatus("cashFlowTimeseries"));
        Assert.False(FundamentalsCompleteness.HasBalanceSheetData(snapshot));
        Assert.True(FundamentalsCompleteness.HasCashFlowData(snapshot));

        var period = Assert.Single(snapshot.Periods);
        Assert.Equal(PeriodType.Quarterly, period.PeriodType);
        Assert.Equal(new DateTime(2026, 9, 30), period.PeriodEndDate);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Null(period.TotalAssets);
        Assert.Null(period.TotalLiabilities);
        Assert.Null(period.TotalDebt);
        Assert.Equal(100m, period.OperatingCashFlow);
        Assert.Equal(-30m, period.CapitalExpenditures);
        Assert.Equal(70m, period.FreeCashFlow);
        Assert.Equal("Yahoo Finance", period.Source);
        Assert.Equal(new DateTime(2026, 9, 30), period.AsOfDate);
        Assert.Equal(FixedNow.UtcDateTime, period.FetchedAtUtc);
    }

    [Fact]
    public async Task GetFundamentalsAsync_CashFlowMergesIntoExistingLegacyPeriodByKey()
    {
        var legacy = BuildLegacyPayload(
            balanceQuarterly:
            """{"balanceSheetStatements":[{"endDate":"2026-03-31","currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200}}]}""");

        var result = await GetFundamentalsAsync(
            legacy,
            Timeseries(CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2026-03-31", ocf: 100m, capex: -30m))));

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        var period = Assert.Single(snapshot.Periods, item =>
            item.PeriodType == PeriodType.Quarterly &&
            item.PeriodEndDate == new DateTime(2026, 3, 31));
        Assert.Single(snapshot.Periods);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(500m, period.TotalAssets);
        Assert.Equal(200m, period.TotalLiabilities);
        Assert.Equal(100m, period.OperatingCashFlow);
        Assert.Equal(-30m, period.CapitalExpenditures);
        Assert.Equal(70m, period.FreeCashFlow);
        Assert.Equal(FixedNow.UtcDateTime, period.FetchedAtUtc);
    }

    [Fact]
    public async Task GetFundamentalsAsync_AnnualAndQuarterlySameDate_AreNotMerged()
    {
        var legacy = BuildLegacyPayload(
            incomeAnnual: IncomeModule(("2026-03-31", 999m, 40m, null, 50m)));

        var result = await GetFundamentalsAsync(
            legacy,
            Timeseries(CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2026-03-31", ocf: 100m, capex: -30m))));

        Assert.True(result.IsSuccess);
        var periods = result.Snapshot!.Periods
            .Where(item => item.PeriodEndDate == new DateTime(2026, 3, 31))
            .ToList();
        Assert.Equal(2, periods.Count);
        var annual = Assert.Single(periods, item => item.PeriodType == PeriodType.Annual);
        Assert.Equal(999m, annual.Revenue);
        Assert.Null(annual.OperatingCashFlow);
        Assert.Null(annual.CapitalExpenditures);
        Assert.Null(annual.FreeCashFlow);
        var quarterly = Assert.Single(periods, item => item.PeriodType == PeriodType.Quarterly);
        Assert.Null(quarterly.Revenue);
        Assert.Equal(100m, quarterly.OperatingCashFlow);
        Assert.Equal(-30m, quarterly.CapitalExpenditures);
        Assert.Equal(70m, quarterly.FreeCashFlow);
    }

    [Fact]
    public async Task GetFundamentalsAsync_BalanceSheetAndCashFlowSamePeriod_CreateSinglePeriod()
    {
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyTotalAssets", "3M", "USD", "2026-09-30", 700m),
            TimeseriesEntry("quarterlyTotalLiabilitiesNetMinorityInterest", "3M", "USD", "2026-09-30", 350m),
            TimeseriesEntry("quarterlyTotalDebt", "3M", "USD", "2026-09-30", 100m),
            CashFlowEntries("quarterly", CashFlowPeriod("2026-09-30", ocf: 150m, capex: -30m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal(PeriodType.Quarterly, period.PeriodType);
        Assert.Equal(new DateTime(2026, 9, 30), period.PeriodEndDate);
        Assert.Equal(700m, period.TotalAssets);
        Assert.Equal(350m, period.TotalLiabilities);
        Assert.Equal(100m, period.TotalDebt);
        Assert.Equal(150m, period.OperatingCashFlow);
        Assert.Equal(-30m, period.CapitalExpenditures);
        Assert.Equal(120m, period.FreeCashFlow);
        Assert.Equal(700m, snapshot.TotalAssets);
        Assert.Equal(350m, snapshot.TotalLiabilities);
    }

    [Fact]
    public async Task GetFundamentalsAsync_SapEurCashFlow_PersistedWithEurReportedCurrency()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            Timeseries(CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2026-09-30", currency: "EUR", ocf: 150m, capex: -30m))));

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.Currency);
        Assert.Null(snapshot.TotalAssets);
        Assert.Null(snapshot.FreeCashFlowTtm);
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal("EUR", period.ReportedCurrency);
        Assert.Equal(150m, period.OperatingCashFlow);
        Assert.Equal(-30m, period.CapitalExpenditures);
        Assert.Equal(120m, period.FreeCashFlow);
    }

    [Fact]
    public async Task GetFundamentalsAsync_StoredCurrencyConflict_DoesNotMixCashFlowValues()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var legacy = BuildLegacyPayload(
            balanceQuarterly:
            """{"balanceSheetStatements":[{"endDate":"2026-03-31","currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200}}]}""");
        var timeseries = Timeseries(
            TimeseriesEntry("quarterlyTotalAssets", "3M", "EUR", "2026-03-31", 999m),
            TimeseriesEntry("quarterlyTotalLiabilitiesNetMinorityInterest", "3M", "EUR", "2026-03-31", 888m),
            CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2026-03-31", currency: "EUR", ocf: 150m, capex: -30m)));

        var result = await GetFundamentalsAsync(legacy, timeseries, logger);

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal(new DateTime(2026, 3, 31), period.PeriodEndDate);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(500m, period.TotalAssets);
        Assert.Equal(200m, period.TotalLiabilities);
        Assert.Null(period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Null(period.FreeCashFlow);
        Assert.Contains(logger.Messages, message =>
            message.Contains("currency conflict", StringComparison.Ordinal));
    }

    // C. FCF TTM (cases 15-22).

    [Fact]
    public async Task GetFundamentalsAsync_FourConsecutiveQuartersWithFreeCashFlow_CalculatesTtm()
    {
        var timeseries = Timeseries(CashFlowEntries(
            "quarterly",
            CashFlowPeriod("2025-12-31", ocf: 15m, capex: -5m),
            CashFlowPeriod("2026-03-31", fcf: 20m),
            CashFlowPeriod("2026-06-30", ocf: 40m, capex: -10m),
            CashFlowPeriod("2026-09-30", ocf: 60m, capex: -20m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(100m, snapshot.FreeCashFlowTtm);
        Assert.Equal(10m, PeriodAt(snapshot, "2025-12-31").FreeCashFlow);
        Assert.Equal(20m, PeriodAt(snapshot, "2026-03-31").FreeCashFlow);
        Assert.Equal(30m, PeriodAt(snapshot, "2026-06-30").FreeCashFlow);
        Assert.Equal(40m, PeriodAt(snapshot, "2026-09-30").FreeCashFlow);
    }

    [Fact]
    public async Task GetFundamentalsAsync_OneQuarterWithoutFreeCashFlow_DoesNotCalculateTtm()
    {
        var timeseries = Timeseries(CashFlowEntries(
            "quarterly",
            CashFlowPeriod("2025-12-31", fcf: 10m),
            CashFlowPeriod("2026-03-31", ocf: 20m),
            CashFlowPeriod("2026-06-30", fcf: 30m),
            CashFlowPeriod("2026-09-30", fcf: 40m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Null(snapshot.FreeCashFlowTtm);
        var incompleteQuarter = PeriodAt(snapshot, "2026-03-31");
        Assert.Equal(20m, incompleteQuarter.OperatingCashFlow);
        Assert.Null(incompleteQuarter.FreeCashFlow);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task GetFundamentalsAsync_FewerThanFourQuarters_DoesNotCalculateTtm(int quarterCount)
    {
        var dates = quarterCount == 2
            ? new[] { "2026-06-30", "2026-09-30" }
            : new[] { "2026-03-31", "2026-06-30", "2026-09-30" };
        var periods = dates.Select(date => CashFlowPeriod(date, fcf: 10m)).ToArray();

        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            Timeseries(CashFlowEntries("quarterly", periods)));

        Assert.True(result.IsSuccess);
        Assert.Equal(quarterCount, result.Snapshot!.Periods.Count);
        Assert.Null(result.Snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_AnnualFreeCashFlowFallback_CalculatesTtm()
    {
        var result = await GetFundamentalsAsync(
            BuildLegacyPayload(),
            Timeseries(CashFlowEntries(
                "annual",
                CashFlowPeriod("2026-03-31", ocf: 100m, capex: -23m))));

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal(PeriodType.Annual, period.PeriodType);
        Assert.Equal(77m, period.FreeCashFlow);
        Assert.Equal(77m, snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_AnnualAndQuarterlyFreeCashFlow_AreNeverSummed()
    {
        var fourQuarters = new[]
        {
            CashFlowPeriod("2025-12-31", fcf: 10m),
            CashFlowPeriod("2026-03-31", fcf: 20m),
            CashFlowPeriod("2026-06-30", fcf: 30m),
            CashFlowPeriod("2026-09-30", fcf: 40m)
        };
        var quarterlyAndAnnual = Timeseries(
            CashFlowEntries("quarterly", fourQuarters),
            CashFlowEntries("annual", CashFlowPeriod("2026-09-30", fcf: 999m)));

        var resultWithFourQuarters = await GetFundamentalsAsync(BuildLegacyPayload(), quarterlyAndAnnual);

        Assert.True(resultWithFourQuarters.IsSuccess);
        Assert.Equal(100m, resultWithFourQuarters.Snapshot!.FreeCashFlowTtm);

        var olderQuartersAndAnnual = Timeseries(
            CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2025-06-30", fcf: 11m),
                CashFlowPeriod("2025-09-30", fcf: 22m)),
            CashFlowEntries("annual", CashFlowPeriod("2026-03-31", fcf: 77m)));

        var resultWithAnnualFallback = await GetFundamentalsAsync(BuildLegacyPayload(), olderQuartersAndAnnual);

        Assert.True(resultWithAnnualFallback.IsSuccess);
        Assert.Equal(77m, resultWithAnnualFallback.Snapshot!.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_DifferentCurrenciesInQuarters_DoesNotCalculateTtm()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var timeseries = Timeseries(CashFlowEntries(
            "quarterly",
            CashFlowPeriod("2025-12-31", currency: "USD", fcf: 10m),
            CashFlowPeriod("2026-03-31", currency: "USD", fcf: 20m),
            CashFlowPeriod("2026-06-30", currency: "USD", fcf: 30m),
            CashFlowPeriod("2026-09-30", currency: "EUR", fcf: 40m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Null(snapshot.FreeCashFlowTtm);
        Assert.Equal("EUR", PeriodAt(snapshot, "2026-09-30").ReportedCurrency);
        Assert.Equal(40m, PeriodAt(snapshot, "2026-09-30").FreeCashFlow);
        Assert.Equal("USD", PeriodAt(snapshot, "2025-12-31").ReportedCurrency);
        Assert.Contains(logger.Messages, message =>
            message.Contains("FCF TTM omitted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_EurQuarters_PopulateEurFinancialCurrencyFreeCashFlowTtm()
    {
        var legacy = BuildLegacyPayload(
            financialData:
            """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"freeCashflow":{"raw":777},"financialCurrency":"EUR"}""");
        var timeseries = Timeseries(CashFlowEntries(
            "quarterly",
            CashFlowPeriod("2025-12-31", currency: "EUR", fcf: 10m),
            CashFlowPeriod("2026-03-31", currency: "EUR", fcf: 20m),
            CashFlowPeriod("2026-06-30", currency: "EUR", fcf: 30m),
            CashFlowPeriod("2026-09-30", currency: "EUR", fcf: 40m)));

        var result = await GetFundamentalsAsync(legacy, timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(100m, snapshot.FreeCashFlowTtm);
        Assert.Equal(4, snapshot.Periods.Count);
        Assert.All(snapshot.Periods, period => Assert.Equal("EUR", period.ReportedCurrency));
        Assert.Equal(10m, PeriodAt(snapshot, "2025-12-31").FreeCashFlow);
        Assert.Equal(40m, PeriodAt(snapshot, "2026-09-30").FreeCashFlow);
    }

    [Fact]
    public async Task GetFundamentalsAsync_CashFlowOnlyPeriods_DoNotChangeIncomeTtm()
    {
        var legacy = BuildLegacyPayload(
            incomeQuarterly: IncomeModule(
                ("2025-12-31", 10m, 1m, 2m, 3m),
                ("2026-03-31", 20m, 2m, 3m, 4m),
                ("2026-06-30", 30m, 3m, 4m, 5m),
                ("2026-09-30", 40m, 4m, 5m, 6m)));
        var timeseries = Timeseries(CashFlowEntries(
            "quarterly",
            CashFlowPeriod("2025-12-31", fcf: 1m),
            CashFlowPeriod("2026-03-31", fcf: 2m),
            CashFlowPeriod("2026-06-30", fcf: 3m),
            CashFlowPeriod("2026-09-30", fcf: 4m),
            CashFlowPeriod("2026-12-31", fcf: 5m)));
        var now = new DateTimeOffset(2027, 2, 15, 8, 0, 0, TimeSpan.Zero);

        var result = await GetFundamentalsAsync(legacy, timeseries, now: now);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(100m, snapshot.RevenueTtm);
        Assert.Equal(10m, snapshot.NetIncomeTtm);
        Assert.Equal(14m, snapshot.EbitdaTtm);
        Assert.Equal(18m, snapshot.OperatingIncomeTtm);
        Assert.Equal(14m, snapshot.FreeCashFlowTtm);
    }

    // D. FCF TTM currency scope regressions (task 4.5.2.1).

    [Fact]
    public async Task GetFundamentalsAsync_FourLatestUsdQuartersAndOlderEurQuarter_CalculatesTtm()
    {
        var timeseries = Timeseries(CashFlowEntries(
            "quarterly",
            CashFlowPeriod("2025-09-30", currency: "EUR", fcf: 999m),
            CashFlowPeriod("2025-12-31", currency: "USD", fcf: 10m),
            CashFlowPeriod("2026-03-31", currency: "USD", fcf: 20m),
            CashFlowPeriod("2026-06-30", currency: "USD", fcf: 30m),
            CashFlowPeriod("2026-09-30", currency: "USD", fcf: 40m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(100m, snapshot.FreeCashFlowTtm);
        Assert.Equal("EUR", PeriodAt(snapshot, "2025-09-30").ReportedCurrency);
        Assert.Equal(999m, PeriodAt(snapshot, "2025-09-30").FreeCashFlow);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FourLatestUsdQuartersAndOlderEurAnnual_CalculatesTtm()
    {
        var timeseries = Timeseries(
            CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2025-12-31", fcf: 10m),
                CashFlowPeriod("2026-03-31", fcf: 20m),
                CashFlowPeriod("2026-06-30", fcf: 30m),
                CashFlowPeriod("2026-09-30", fcf: 40m)),
            CashFlowEntries(
                "annual",
                CashFlowPeriod("2024-12-31", currency: "EUR", fcf: 555m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries);

        Assert.True(result.IsSuccess);
        Assert.Equal(100m, result.Snapshot!.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_OneUsedEurQuarterAmongUsdQuarters_DoesNotCalculateTtm()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var timeseries = Timeseries(CashFlowEntries(
            "quarterly",
            CashFlowPeriod("2025-12-31", fcf: 10m),
            CashFlowPeriod("2026-03-31", currency: "EUR", fcf: 20m),
            CashFlowPeriod("2026-06-30", fcf: 30m),
            CashFlowPeriod("2026-09-30", fcf: 40m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries, logger);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Snapshot!.FreeCashFlowTtm);
        Assert.Contains(logger.Messages, message =>
            message.Contains("FCF TTM omitted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_AllEurQuartersWithUsdSnapshot_DoesNotCalculateTtm()
    {
        var timeseries = Timeseries(CashFlowEntries(
            "quarterly",
            CashFlowPeriod("2025-12-31", currency: "EUR", fcf: 10m),
            CashFlowPeriod("2026-03-31", currency: "EUR", fcf: 20m),
            CashFlowPeriod("2026-06-30", currency: "EUR", fcf: 30m),
            CashFlowPeriod("2026-09-30", currency: "EUR", fcf: 40m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.Currency);
        Assert.Null(snapshot.FreeCashFlowTtm);
        Assert.All(snapshot.Periods, period => Assert.Equal("EUR", period.ReportedCurrency));
    }

    [Fact]
    public async Task GetFundamentalsAsync_EurAnnualFallbackWithUsdSnapshot_DoesNotCalculateTtm()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var timeseries = Timeseries(CashFlowEntries(
            "annual",
            CashFlowPeriod("2026-03-31", currency: "EUR", fcf: 77m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries, logger);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.Currency);
        Assert.Null(snapshot.FreeCashFlowTtm);
        Assert.Contains(logger.Messages, message =>
            message.Contains("FCF TTM omitted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_UsdAnnualFallbackWithOlderEurPeriod_CalculatesTtm()
    {
        var logger = new ListLogger<YahooFundamentalsService>();
        var timeseries = Timeseries(
            CashFlowEntries(
                "annual",
                CashFlowPeriod("2025-03-31", currency: "EUR", fcf: 555m),
                CashFlowPeriod("2026-03-31", currency: "USD", fcf: 77m)),
            CashFlowEntries(
                "quarterly",
                CashFlowPeriod("2025-09-30", currency: "EUR", fcf: 999m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries, logger);

        Assert.True(result.IsSuccess);
        Assert.Equal(77m, result.Snapshot!.FreeCashFlowTtm);
        Assert.DoesNotContain(logger.Messages, message =>
            message.Contains("FCF TTM omitted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_FourConsecutiveUsdQuartersWithoutOlderPeriods_CalculatesTtm()
    {
        var timeseries = Timeseries(CashFlowEntries(
            "quarterly",
            CashFlowPeriod("2025-12-31", fcf: 15m),
            CashFlowPeriod("2026-03-31", fcf: 25m),
            CashFlowPeriod("2026-06-30", fcf: 35m),
            CashFlowPeriod("2026-09-30", fcf: 45m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(4, snapshot.Periods.Count);
        Assert.Equal(120m, snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public async Task GetFundamentalsAsync_FewerThanFourQuartersWithoutAnnualFallback_DoesNotCalculateTtm()
    {
        var timeseries = Timeseries(CashFlowEntries(
            "quarterly",
            CashFlowPeriod("2026-03-31", fcf: 10m),
            CashFlowPeriod("2026-06-30", fcf: 20m),
            CashFlowPeriod("2026-09-30", fcf: 30m)));

        var result = await GetFundamentalsAsync(BuildLegacyPayload(), timeseries);

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(3, snapshot.Periods.Count);
        Assert.Null(snapshot.FreeCashFlowTtm);
    }

    // Legacy quoteSummary cashflow module: FCF never substitutes a missing component with zero.

    [Theory]
    [InlineData(100, -30, null, 70)]
    [InlineData(100, 30, null, 130)]
    [InlineData(100, null, null, null)]
    [InlineData(null, -30, null, null)]
    [InlineData(null, null, null, null)]
    [InlineData(100, -30, 55, 55)]
    [InlineData(null, null, 55, 55)]
    public async Task GetFundamentalsAsync_LegacyCashflow_ResolvesFreeCashFlowWithoutZeroSubstitution(
        int? operatingCashFlow,
        int? capitalExpenditures,
        int? reportedFreeCashFlow,
        int? expectedFreeCashFlow)
    {
        var fields = new List<string>
        {
            "\"endDate\":\"2026-09-30\"",
            "\"currencyCode\":\"USD\""
        };
        AddDecimalField(fields, "totalCashFromOperatingActivities", operatingCashFlow);
        AddDecimalField(fields, "capitalExpenditures", capitalExpenditures);
        AddDecimalField(fields, "freeCashFlow", reportedFreeCashFlow);
        var legacy = BuildLegacyPayload(
            cashflowQuarterly: "{\"cashflowStatements\":[{" + string.Join(",", fields) + "}]}");

        var result = await GetFundamentalsAsync(legacy, Timeseries());

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal((decimal?)operatingCashFlow, period.OperatingCashFlow);
        Assert.Equal((decimal?)capitalExpenditures, period.CapitalExpenditures);
        Assert.Equal((decimal?)expectedFreeCashFlow, period.FreeCashFlow);
    }

    private static FinancialPeriod PeriodAt(CompanyFundamentalsSnapshot snapshot, string date) =>
        Assert.Single(snapshot.Periods, period =>
            period.PeriodType == PeriodType.Quarterly &&
            period.PeriodEndDate == DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture));

    private static async Task<YahooFundamentalsResult> GetFundamentalsAsync(
        string legacyPayload,
        string timeseriesPayload,
        ILogger<YahooFundamentalsService>? logger = null,
        DateTimeOffset? now = null)
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacyPayload);
        coordinator.Enqueue(HttpStatusCode.OK, timeseriesPayload);
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(
                new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = new YahooFundamentalsService(
            coordinator,
            sessions,
            logger ?? NullLogger<YahooFundamentalsService>.Instance,
            new FixedTimeProvider(now ?? FixedNow));
        return await service.GetFundamentalsAsync("STX");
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
        string? cashflowAnnual = null)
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
        return "{\"quoteSummary\":{\"result\":[{" + string.Join(",", modules) + "}]}}";
    }

    private static void AddModule(List<string> modules, string moduleName, string? moduleJson)
    {
        if (moduleJson is not null)
        {
            modules.Add($"\"{moduleName}\":{moduleJson}");
        }
    }

    private static string Timeseries(params string[] entries) =>
        "{\"timeseries\":{\"error\":null,\"result\":[" + string.Join(",", entries) + "]}}";

    private static string TimeseriesEntry(
        string typeName,
        string periodType,
        string currency,
        string asOfDate,
        decimal rawValue) =>
        "{\"meta\":{\"type\":[\"" + typeName + "\"]},\"" + typeName + "\":[{" +
        "\"asOfDate\":\"" + asOfDate + "\"," +
        "\"periodType\":\"" + periodType + "\"," +
        "\"currencyCode\":\"" + currency + "\"," +
        "\"reportedValue\":{\"raw\":" + rawValue.ToString(CultureInfo.InvariantCulture) + "}}]}";

    private static (string AsOfDate, string Currency, decimal? Ocf, decimal? Capex, decimal? Fcf) CashFlowPeriod(
        string asOfDate,
        string currency = "USD",
        decimal? ocf = null,
        decimal? capex = null,
        decimal? fcf = null) =>
        (asOfDate, currency, ocf, capex, fcf);

    private static string CashFlowEntries(
        string kind,
        params (string AsOfDate, string Currency, decimal? Ocf, decimal? Capex, decimal? Fcf)[] periods)
    {
        var periodType = kind == "annual" ? "12M" : "3M";
        var entries = new List<string>();
        foreach (var period in periods)
        {
            if (period.Ocf.HasValue)
            {
                entries.Add(TimeseriesEntry(
                    $"{kind}OperatingCashFlow",
                    periodType,
                    period.Currency,
                    period.AsOfDate,
                    period.Ocf.Value));
            }

            if (period.Capex.HasValue)
            {
                entries.Add(TimeseriesEntry(
                    $"{kind}CapitalExpenditure",
                    periodType,
                    period.Currency,
                    period.AsOfDate,
                    period.Capex.Value));
            }

            if (period.Fcf.HasValue)
            {
                entries.Add(TimeseriesEntry(
                    $"{kind}FreeCashFlow",
                    periodType,
                    period.Currency,
                    period.AsOfDate,
                    period.Fcf.Value));
            }
        }

        return string.Join(",", entries);
    }

    private static string IncomeModule(
        params (string EndDate, decimal? Revenue, decimal? NetIncome, decimal? Ebitda, decimal? OperatingIncome)[] periods)
    {
        var entries = periods.Select(period =>
        {
            var fields = new List<string>
            {
                $"\"endDate\":\"{period.EndDate}\"",
                "\"currencyCode\":\"USD\""
            };
            AddDecimalField(fields, "totalRevenue", period.Revenue);
            AddDecimalField(fields, "netIncome", period.NetIncome);
            AddDecimalField(fields, "ebitda", period.Ebitda);
            AddDecimalField(fields, "operatingIncome", period.OperatingIncome);
            return "{" + string.Join(",", fields) + "}";
        });

        return "{\"incomeStatementHistory\":[" + string.Join(",", entries) + "]}";
    }

    private static void AddDecimalField(List<string> fields, string name, decimal? value)
    {
        if (value.HasValue)
        {
            fields.Add($"\"{name}\":{{\"raw\":{value.Value.ToString(CultureInfo.InvariantCulture)}}}");
        }
    }

    private sealed class StubYahooRequestCoordinator : IYahooRequestCoordinator
    {
        private readonly Queue<YahooHttpResponse> _responses = new();

        public void Enqueue(HttpStatusCode statusCode, string content) =>
            _responses.Enqueue(new YahooHttpResponse(statusCode, content));

        public Task<YahooHttpResponse> GetAsync(
            string url,
            string requestLabel,
            YahooRequestExecutionOptions executionOptions,
            CancellationToken cancellationToken = default,
            IReadOnlyDictionary<string, string>? additionalHeaders = null) =>
            Task.FromResult(_responses.Dequeue());
    }

    private sealed class StubYahooSessionService(YahooSessionAcquisitionResult sessionResult) : IYahooSessionService
    {
        private readonly Queue<YahooSessionAcquisitionResult> _results = new([sessionResult]);

        public Task<YahooSessionAcquisitionResult> GetSessionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_results.Dequeue());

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
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
