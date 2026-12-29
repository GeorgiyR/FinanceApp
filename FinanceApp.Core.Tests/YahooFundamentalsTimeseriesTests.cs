using System.Globalization;
using System.Net;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceApp.Core.Tests;

public class YahooFundamentalsTimeseriesTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    private const string DefaultSummaryDetail =
        """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"currency":"USD"}""";

    private const string DefaultFinancialData =
        """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"USD"}""";

    private const string DefaultKeyStatistics =
        """{"enterpriseValue":{"raw":900},"priceToBook":{"raw":3}}""";

    private const string DefaultIncomeQuarterly =
        """{"incomeStatementHistory":[{"endDate":{"raw":1780185600},"currencyCode":"USD","totalRevenue":{"raw":100},"operatingIncome":{"raw":20},"netIncome":{"raw":10},"ebitda":{"raw":30}}]}""";

    [Theory]
    [InlineData("AAPL", "USD", 4, 5)]
    [InlineData("MSFT", "USD", 4, 5)]
    [InlineData("STX", "USD", 4, 5)]
    [InlineData("SAP", "EUR", 4, 5)]
    [InlineData("KO", "USD", 4, 5)]
    [InlineData("JPM", "USD", 4, 5)]
    public void Parser_RealFixture_ProducesAnnualAndQuarterlyBalanceSheetPeriods(
        string symbol,
        string expectedCurrency,
        int expectedAnnualCount,
        int expectedQuarterlyCount)
    {
        var logger = new ListLogger<YahooFundamentalsTimeseriesTests>();
        var parsed = YahooFundamentalsTimeseriesParser.Parse(LoadFixture(symbol), symbol, logger);

        Assert.Equal(YahooFundamentalsModuleStatus.Available, parsed.Status);
        Assert.Equal(expectedAnnualCount, parsed.Periods.Count(x => x.PeriodType == PeriodType.Annual));
        Assert.Equal(expectedQuarterlyCount, parsed.Periods.Count(x => x.PeriodType == PeriodType.Quarterly));
        Assert.All(parsed.Periods, period =>
        {
            Assert.Equal(expectedCurrency, period.Currency);
            Assert.True(period.TotalAssets.HasValue);
            Assert.True(period.TotalLiabilities.HasValue);
            Assert.True(period.TotalDebt.HasValue);
        });
        Assert.Contains(
            logger.Messages,
            message => message.Contains("ignored unknown type annualCurrentAssets", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_AaplFixture_PreservesExponentValueAndExactAsOfDateWithoutFiscalIdentity()
    {
        var logger = new ListLogger<YahooFundamentalsTimeseriesTests>();
        var parsed = YahooFundamentalsTimeseriesParser.Parse(LoadFixture("AAPL"), "AAPL", logger);

        var firstAnnual = Assert.Single(parsed.Periods, period =>
            period.PeriodType == PeriodType.Annual &&
            period.PeriodEndDate == new DateTime(2023, 9, 30));
        Assert.Equal(352583000000m, firstAnnual.TotalAssets);
        Assert.Equal(290437000000m, firstAnnual.TotalLiabilities);
        Assert.Equal(111088000000m, firstAnnual.TotalDebt);

        var quarterly = Assert.Single(parsed.Periods, period =>
            period.PeriodType == PeriodType.Quarterly &&
            period.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal(80111000000m, quarterly.TotalDebt);

        // Annual and quarterly periods on the same date remain distinct.
        Assert.Single(parsed.Periods, period =>
            period.PeriodType == PeriodType.Annual &&
            period.PeriodEndDate == new DateTime(2026, 9, 30));
    }

    [Fact]
    public void Parser_IsOrderIndependent_HandlesUnknownTypesExponentAndRejectsInvalidEntries()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "type": ["annualCurrentAssets"] },
                    "annualCurrentAssets": [
                      { "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 1 } }
                    ]
                  },
                  {
                    "meta": { "type": ["quarterlyTotalLiabilitiesNetMinorityInterest"] },
                    "quarterlyTotalLiabilitiesNetMinorityInterest": [
                      { "asOfDate": "2026-03-31", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 200 } }
                    ]
                  },
                  {
                    "meta": { "type": ["annualTotalDebt"] },
                    "annualTotalDebt": [
                      { "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 100 } }
                    ]
                  },
                  {
                    "meta": { "type": ["annualTotalAssets"] },
                    "annualTotalAssets": [
                      { "asOfDate": "not-a-date", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 1 } },
                      { "asOfDate": "2025-06-30", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 1 } },
                      { "asOfDate": "2025-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": null } },
                      { "asOfDate": "2025-10-31", "periodType": "12M", "currencyCode": "", "reportedValue": { "raw": 1 } },
                      { "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 3.52583E11 } }
                    ]
                  },
                  {
                    "meta": { "type": ["quarterlyTotalAssets"] },
                    "timestamp": [1767225600],
                    "quarterlyTotalAssets": [
                      { "asOfDate": "2026-03-31", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 300 } }
                    ]
                  }
                ]
              }
            }
            """;
        var logger = new ListLogger<YahooFundamentalsTimeseriesTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, parsed.Status);
        Assert.Equal(2, parsed.Periods.Count);

        var annual = Assert.Single(parsed.Periods, x => x.PeriodType == PeriodType.Annual);
        Assert.Equal(new DateTime(2025, 12, 31), annual.PeriodEndDate);
        Assert.Equal(352583000000m, annual.TotalAssets);
        Assert.Equal(100m, annual.TotalDebt);
        Assert.Null(annual.TotalLiabilities);

        var quarterly = Assert.Single(parsed.Periods, x => x.PeriodType == PeriodType.Quarterly);
        Assert.Equal(new DateTime(2026, 3, 31), quarterly.PeriodEndDate);
        Assert.Equal(200m, quarterly.TotalLiabilities);
        Assert.Null(quarterly.TotalAssets);

        Assert.DoesNotContain(parsed.Periods, x => x.PeriodEndDate == new DateTime(2025, 9, 30));
        Assert.DoesNotContain(parsed.Periods, x => x.PeriodEndDate == new DateTime(2025, 10, 31));
        Assert.DoesNotContain(parsed.Periods, x => x.PeriodEndDate == new DateTime(2026, 3, 31) && x.PeriodType == PeriodType.Quarterly && x.TotalAssets.HasValue);

        Assert.Contains(logger.Messages, x => x.Contains("ignored unknown type", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("invalid asOfDate", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("unexpected periodType", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("currencyCode is missing", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("timestamp disagrees with asOfDate", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_ConflictingCurrenciesInOnePeriod_RejectsPeriodAndLogs()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "type": ["annualTotalAssets"] },
                    "annualTotalAssets": [
                      { "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 100 } }
                    ]
                  },
                  {
                    "meta": { "type": ["annualTotalDebt"] },
                    "annualTotalDebt": [
                      { "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "EUR", "reportedValue": { "raw": 50 } }
                    ]
                  }
                ]
              }
            }
            """;
        var logger = new ListLogger<YahooFundamentalsTimeseriesTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        Assert.Empty(parsed.Periods);
        Assert.Contains(logger.Messages, x => x.Contains("conflicting currencies", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_ConflictingValuesForSameFieldAndPeriod_RejectsOnlyThatField()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "type": ["annualTotalAssets"] },
                    "annualTotalAssets": [
                      { "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 100 } },
                      { "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 101 } }
                    ]
                  },
                  {
                    "meta": { "type": ["annualTotalDebt"] },
                    "annualTotalDebt": [
                      { "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 50 } },
                      { "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 50 } }
                    ]
                  }
                ]
              }
            }
            """;
        var logger = new ListLogger<YahooFundamentalsTimeseriesTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        var period = Assert.Single(parsed.Periods);
        Assert.Null(period.TotalAssets);
        Assert.Equal(50m, period.TotalDebt);
        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, parsed.Status);
        Assert.Contains(logger.Messages, x => x.Contains("conflicting values", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("not-valid-json")]
    [InlineData("{}")]
    [InlineData("""{"timeseries":null}""")]
    [InlineData("""{"timeseries":{"error":{"code":"InternalError"},"result":[]}}""")]
    [InlineData("""{"timeseries":{}}""")]
    [InlineData("""{"timeseries":{"result":null}}""")]
    [InlineData("""{"timeseries":{"result":{}}}""")]
    [InlineData("""{"timeseries":{"result":[null]}}""")]
    [InlineData("""{"timeseries":{"result":[{"meta":{}}]}}""")]
    [InlineData("""{"timeseries":{"result":[{"meta":{"type":["annualTotalAssets"]},"annualTotalAssets":{}}]}}""")]
    public void Parser_InvalidEnvelopeOrMalformedData_ReturnsFailedWithoutThrowing(string payload)
    {
        var logger = new ListLogger<YahooFundamentalsTimeseriesTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        Assert.Equal(YahooFundamentalsModuleStatus.Failed, parsed.Status);
        Assert.Empty(parsed.Periods);
        Assert.NotEmpty(logger.Messages);
    }

    [Theory]
    [InlineData("""{"timeseries":{"result":[],"error":null}}""")]
    [InlineData("""{"timeseries":{"result":[{"meta":{"type":["annualTotalAssets"]}}],"error":null}}""")]
    [InlineData("""{"timeseries":{"result":[{"meta":{"type":["annualTotalAssets"]},"annualTotalAssets":[]}],"error":null}}""")]
    [InlineData("""{"timeseries":{"result":[{"meta":{"type":["annualTotalAssets"]},"annualTotalAssets":[{"asOfDate":"2026-09-30","periodType":"12M","currencyCode":"USD","reportedValue":{"raw":null}}]}],"error":null}}""")]
    public void Parser_EmptyOrNullValues_ReturnsEmptyNotZero(string payload)
    {
        var logger = new ListLogger<YahooFundamentalsTimeseriesTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        Assert.Equal(YahooFundamentalsModuleStatus.Empty, parsed.Status);
        Assert.Empty(parsed.Periods);
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesFixture_MergesByPeriodKeyAndDoesNotChangeTtm()
    {
        var income = BuildIncomeModule(
            ("2025-12-31", 10m, 1m, 3m, 2m),
            ("2026-03-31", 20m, 2m, 4m, 3m),
            ("2026-06-30", 30m, 3m, 5m, 4m),
            ("2026-09-30", 40m, 4m, 6m, 5m));
        var cashflow = BuildCashflowModule(
            ("2025-12-31", 4m),
            ("2026-03-31", 5m),
            ("2026-06-30", 6m),
            ("2026-09-30", 7m));
        var legacy = BuildLegacyPayload(incomeQuarterly: income, cashflowQuarterly: cashflow);
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, LoadFixture("AAPL"));
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("AAPL");

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.NotNull(result.ModuleReport);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport!.GetStatus("balanceSheetTimeseries"));
        Assert.True(result.ModuleReport.HasBalanceSheetData);

        var snapshot = result.Snapshot!;
        Assert.Equal(100m, snapshot.RevenueTtm);
        Assert.Equal(10m, snapshot.NetIncomeTtm);
        Assert.Equal(18m, snapshot.EbitdaTtm);
        Assert.Equal(14m, snapshot.OperatingIncomeTtm);
        Assert.Equal(22m, snapshot.FreeCashFlowTtm);
        Assert.Equal(111m, snapshot.TotalDebt); // financialData snapshot value remains untouched
        Assert.NotNull(snapshot.TotalAssets);
        Assert.NotNull(snapshot.TotalLiabilities);

        // 4 legacy quarterly periods, plus 1 older quarterly and 4 annual periods from timeseries.
        Assert.Equal(9, snapshot.Periods.Count);
        var latestQuarter = Assert.Single(snapshot.Periods, period =>
            period.PeriodType == PeriodType.Quarterly &&
            period.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal(40m, latestQuarter.Revenue);
        Assert.Equal(80111000000m, latestQuarter.TotalDebt);
        Assert.Equal("USD", latestQuarter.ReportedCurrency);
        Assert.Null(latestQuarter.FiscalYear);
        Assert.Null(latestQuarter.FiscalQuarter);

        var addedOlderQuarter = Assert.Single(snapshot.Periods, period =>
            period.PeriodType == PeriodType.Quarterly &&
            period.PeriodEndDate == new DateTime(2025, 9, 30));
        Assert.Null(addedOlderQuarter.Revenue);
        Assert.NotNull(addedOlderQuarter.TotalAssets);
        Assert.Equal(0, snapshot.Periods
            .GroupBy(x => (x.PeriodType, x.PeriodEndDate))
            .Count(group => group.Count() > 1));
    }

    [Fact]
    public async Task GetFundamentalsAsync_NewerBalanceOnlyQuarter_DoesNotNullOrChangeTtmOrFcf()
    {
        var now = new DateTimeOffset(2027, 2, 15, 8, 0, 0, TimeSpan.Zero);
        var income = BuildIncomeModule(
            ("2025-12-31", 10m, 1m, 3m, 2m),
            ("2026-03-31", 20m, 2m, 4m, 3m),
            ("2026-06-30", 30m, 3m, 5m, 4m),
            ("2026-09-30", 40m, 4m, 6m, 5m));
        var cashflow = BuildCashflowModule(
            ("2025-12-31", 4m),
            ("2026-03-31", 5m),
            ("2026-06-30", 6m),
            ("2026-09-30", 7m));
        const string timeseries =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "type": ["quarterlyTotalAssets"] },
                    "quarterlyTotalAssets": [
                      { "asOfDate": "2026-12-31", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 999 } }
                    ]
                  },
                  {
                    "meta": { "type": ["quarterlyTotalLiabilitiesNetMinorityInterest"] },
                    "quarterlyTotalLiabilitiesNetMinorityInterest": [
                      { "asOfDate": "2026-12-31", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 444 } }
                    ]
                  },
                  {
                    "meta": { "type": ["quarterlyTotalDebt"] },
                    "quarterlyTotalDebt": [
                      { "asOfDate": "2026-12-31", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 222 } }
                    ]
                  }
                ]
              }
            }
            """;
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(
            incomeQuarterly: income,
            cashflowQuarterly: cashflow));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(now));

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(100m, snapshot.RevenueTtm);
        Assert.Equal(10m, snapshot.NetIncomeTtm);
        Assert.Equal(18m, snapshot.EbitdaTtm);
        Assert.Equal(14m, snapshot.OperatingIncomeTtm);
        Assert.Equal(22m, snapshot.FreeCashFlowTtm);

        var newerBalanceOnly = Assert.Single(snapshot.Periods, period =>
            period.PeriodType == PeriodType.Quarterly &&
            period.PeriodEndDate == new DateTime(2026, 12, 31));
        Assert.Null(newerBalanceOnly.Revenue);
        Assert.Equal(999m, newerBalanceOnly.TotalAssets);
        Assert.Equal(444m, newerBalanceOnly.TotalLiabilities);
        Assert.Equal(222m, newerBalanceOnly.TotalDebt);
        Assert.Equal(5, snapshot.Periods.Count);
    }

    [Fact]
    public async Task GetFundamentalsAsync_SapFixture_UsesReportedCurrencyAndKeepsSnapshotCurrencyAndDebtSemantics()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"currency":"USD"}""",
            financialData: """{"totalDebt":{"raw":12345},"totalCash":{"raw":50},"totalRevenue":{"raw":999},"ebitda":{"raw":888},"freeCashflow":{"raw":777},"financialCurrency":"EUR"}""",
            incomeQuarterly: """{"incomeStatementHistory":[{"endDate":{"raw":1790726400},"currencyCode":"EUR","totalRevenue":{"raw":100},"operatingIncome":{"raw":20},"netIncome":{"raw":10}}]}""");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, LoadFixture("SAP"));
        var compiler = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, compiler, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("SAP");

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(12345m, snapshot.TotalDebt); // EUR financialData matches FinancialCurrency; not replaced by timeseries
        Assert.Equal(999m, snapshot.RevenueTtm);
        Assert.Equal(888m, snapshot.EbitdaTtm);
        Assert.Equal(777m, snapshot.FreeCashFlowTtm);
        Assert.DoesNotContain(compiler.Messages, message => message.Contains("financialData indicators omitted", StringComparison.Ordinal));
        var latestBalance = YahooFundamentalsService.SelectLatestBalancePeriod(snapshot.Periods);
        Assert.NotNull(latestBalance);
        Assert.Equal(latestBalance!.TotalAssets, snapshot.TotalAssets);
        Assert.Equal(latestBalance.TotalLiabilities, snapshot.TotalLiabilities);
        Assert.NotNull(snapshot.TotalAssets);
        Assert.NotNull(snapshot.TotalLiabilities);
        Assert.All(snapshot.Periods, period => Assert.Equal("EUR", period.ReportedCurrency));
        Assert.Equal(9, snapshot.Periods.Count);

        var latestQuarter = Assert.Single(snapshot.Periods, period =>
            period.PeriodType == PeriodType.Quarterly &&
            period.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal(10588000000m, latestQuarter.TotalDebt);
        Assert.NotNull(latestQuarter.TotalAssets);
        Assert.NotNull(latestQuarter.TotalLiabilities);
        Assert.Equal(100m, latestQuarter.Revenue);
    }

    [Fact]
    public async Task GetFundamentalsAsync_JpmFixture_IsCompleteUnderExistingBalanceSheetCriterion()
    {
        var legacy = BuildLegacyPayload(
            incomeQuarterly: """{"incomeStatementHistory":[{"endDate":{"raw":1790726400},"currencyCode":"USD","totalRevenue":{"raw":100},"operatingIncome":{"raw":20},"netIncome":{"raw":10}}]}""");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, LoadFixture("JPM"));
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("JPM");

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport!.GetStatus("balanceSheetTimeseries"));
        Assert.All(result.Snapshot!.Periods, period =>
        {
            Assert.True(period.TotalAssets.HasValue);
            Assert.True(period.TotalLiabilities.HasValue);
            Assert.True(period.TotalDebt.HasValue);
        });
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task GetFundamentalsAsync_TimeseriesHttpFailure_PreservesLegacyResultAndLegacyBalanceAvailability(int statusCode)
    {
        var legacy = BuildLegacyPayload(
            balanceQuarterly: """{"balanceSheetStatements":[{"endDate":{"raw":1780185600},"currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200},"totalDebt":{"raw":30}}]}""");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue((HttpStatusCode)statusCode, "{}");
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.Equal(YahooFundamentalsModuleStatus.Failed, result.ModuleReport!.GetStatus("balanceSheetTimeseries"));
        Assert.True(result.ModuleReport.HasBalanceSheetData);
        Assert.Equal(500m, result.Snapshot!.TotalAssets);
        Assert.Equal(200m, result.Snapshot.TotalLiabilities);
        Assert.Equal(111m, result.Snapshot.TotalDebt);
        Assert.Contains(logger.Messages, message => message.Contains("legacy fundamentals data preserved", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesTimeoutAndNetworkFailure_PreserveLegacy()
    {
        var legacy = BuildLegacyPayload();
        foreach (var exception in new Exception[]
                 {
                     new TaskCanceledException("timed out"),
                     new HttpRequestException("network failed")
                 })
        {
            var coordinator = new StubYahooRequestCoordinator();
            coordinator.Enqueue(HttpStatusCode.OK, legacy);
            coordinator.EnqueueException(exception);
            var logger = new ListLogger<YahooFundamentalsService>();
            var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

            var result = await service.GetFundamentalsAsync("STX");

            Assert.True(result.IsSuccess);
            Assert.False(result.IsComplete);
            Assert.False(result.ModuleReport!.HasBalanceSheetData);
            Assert.Equal(111m, result.Snapshot!.TotalDebt);
            Assert.Null(result.Snapshot.TotalAssets);
            Assert.Null(result.Snapshot.TotalLiabilities);
            Assert.Equal(YahooFundamentalsModuleStatus.Failed, result.ModuleReport.GetStatus("balanceSheetTimeseries"));
            Assert.Contains(logger.Messages, message => message.Contains("legacy fundamentals data preserved", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("not-valid-json")]
    [InlineData("""{"timeseries":{"error":{"code":"InternalError"},"result":[]}}""")]
    [InlineData("""{"timeseries":{}}""")]
    [InlineData("""{"timeseries":{"result":null}}""")]
    public async Task GetFundamentalsAsync_InvalidTimeseriesPayload_PreservesLegacyAndLegacyBalanceAvailability(string timeseriesPayload)
    {
        var legacy = BuildLegacyPayload(
            balanceQuarterly: """{"balanceSheetStatements":[{"endDate":{"raw":1780185600},"currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200}}]}""");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, timeseriesPayload);
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.True(result.ModuleReport!.HasBalanceSheetData);
        Assert.Equal(500m, result.Snapshot!.TotalAssets);
        Assert.Equal(YahooFundamentalsModuleStatus.Failed, result.ModuleReport.GetStatus("balanceSheetTimeseries"));
    }

    [Fact]
    public async Task GetFundamentalsAsync_MatchingSnapshotAndBalanceCurrency_PopulatesAggregates()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload());
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyTimeseries(700m, 350m, "USD", "2026-09-30"));
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.Equal("USD", result.Snapshot!.Currency);
        Assert.Equal(700m, result.Snapshot.TotalAssets);
        Assert.Equal(350m, result.Snapshot.TotalLiabilities);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport!.GetStatus("balanceSheetTimeseries"));
    }

    [Fact]
    public async Task GetFundamentalsAsync_MissingQuoteCurrency_InfersFinancialCurrencyFromPeriods()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20}}""",
            financialData: """{"totalDebt":{"raw":111},"totalCash":{"raw":50}}""",
            defaultKeyStatistics: """{"enterpriseValue":{"raw":900},"priceToBook":{"raw":3}}""");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyTimeseries(700m, 350m, "USD", "2026-09-30"));
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.Null(result.Snapshot!.QuoteCurrency);
        Assert.Equal("USD", result.Snapshot.FinancialCurrency);
        Assert.Equal("USD", result.Snapshot.Currency);
        Assert.Equal(700m, result.Snapshot.TotalAssets);
        Assert.Equal(350m, result.Snapshot.TotalLiabilities);
        var period = Assert.Single(result.Snapshot.Periods, x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(700m, period.TotalAssets);
        Assert.Equal(350m, period.TotalLiabilities);
    }

    [Fact]
    public async Task GetFundamentalsAsync_MissingOneSnapshotBalanceValue_DoesNotSubstituteZero()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload());
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyTimeseries(assets: 700m, liabilities: null, "USD", "2026-09-30"));
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.Equal("USD", result.Snapshot!.Currency);
        Assert.Equal(700m, result.Snapshot.TotalAssets);
        Assert.Null(result.Snapshot.TotalLiabilities);
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesAvailableWithLegacyBalance_PreservesLegacyAvailabilityAndUsesLatestBalance()
    {
        var legacy = BuildLegacyPayload(
            balanceQuarterly: """{"balanceSheetStatements":[{"endDate":{"raw":1780185600},"currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200}}]}""");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyTimeseries(700m, 350m, "USD", "2026-09-30"));
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.True(result.ModuleReport!.HasBalanceSheetData);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport.GetStatus("balanceSheetTimeseries"));
        Assert.Equal(700m, result.Snapshot!.TotalAssets);
        Assert.Equal(350m, result.Snapshot.TotalLiabilities);
        Assert.Contains(result.Snapshot.Periods, period => period.TotalAssets == 500m && period.TotalLiabilities == 200m);
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesEmptyWithLegacyBalance_UsesLegacyFallback()
    {
        var legacy = BuildLegacyPayload(
            balanceQuarterly: """{"balanceSheetStatements":[{"endDate":{"raw":1780185600},"currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200}}]}""");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, """{"timeseries":{"result":[],"error":null}}""");
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.True(result.ModuleReport!.HasBalanceSheetData);
        Assert.Equal(YahooFundamentalsModuleStatus.Empty, result.ModuleReport.GetStatus("balanceSheetTimeseries"));
        Assert.Equal(500m, result.Snapshot!.TotalAssets);
        Assert.Equal(200m, result.Snapshot.TotalLiabilities);
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesFailedWithoutLegacyBalance_HasNoBalanceSheetData()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload());
        coordinator.Enqueue(HttpStatusCode.InternalServerError, "{}");
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        Assert.False(result.IsComplete);
        Assert.False(result.ModuleReport!.HasBalanceSheetData);
        Assert.Equal(YahooFundamentalsModuleStatus.Failed, result.ModuleReport.GetStatus("balanceSheetTimeseries"));
        Assert.Null(result.Snapshot!.TotalAssets);
        Assert.Null(result.Snapshot.TotalLiabilities);
    }

    [Theory]
    [InlineData("AAPL", "USD", 4, 5)]
    [InlineData("MSFT", "USD", 4, 5)]
    [InlineData("STX", "USD", 4, 5)]
    [InlineData("SAP", "EUR", 4, 5)]
    [InlineData("KO", "USD", 4, 5)]
    [InlineData("JPM", "USD", 4, 5)]
    public async Task GetFundamentalsAsync_RealFixtures_PreserveBalancePeriodsAndSnapshotCurrencyConsistency(
        string symbol,
        string currency,
        int expectedAnnualCount,
        int expectedQuarterlyCount)
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"currency":"USD"}""",
            financialData: "{\"totalDebt\":{\"raw\":111},\"totalCash\":{\"raw\":50},\"financialCurrency\":\"" + currency + "\"}",
            incomeQuarterly: "{\"incomeStatementHistory\":[{\"endDate\":{\"raw\":1790726400},\"currencyCode\":\"" + currency +
                             "\",\"totalRevenue\":{\"raw\":100},\"operatingIncome\":{\"raw\":20},\"netIncome\":{\"raw\":10}}]}");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, LoadFixture(symbol));
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync(symbol);

        Assert.True(result.IsSuccess);
        Assert.True(result.IsComplete);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport!.GetStatus("balanceSheetTimeseries"));
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal(currency, snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(expectedAnnualCount, snapshot.Periods.Count(x => x.PeriodType == PeriodType.Annual));
        Assert.Equal(expectedQuarterlyCount, snapshot.Periods.Count(x => x.PeriodType == PeriodType.Quarterly));
        Assert.All(snapshot.Periods, period => Assert.Equal(currency, period.ReportedCurrency));

        var latestBalancePeriod = YahooFundamentalsService.SelectLatestBalancePeriod(snapshot.Periods)!;
        Assert.Equal(currency, latestBalancePeriod.ReportedCurrency);
        Assert.Equal(latestBalancePeriod.TotalAssets, snapshot.TotalAssets);
        Assert.Equal(latestBalancePeriod.TotalLiabilities, snapshot.TotalLiabilities);
        Assert.NotNull(latestBalancePeriod.TotalAssets);
        Assert.NotNull(latestBalancePeriod.TotalLiabilities);

        Assert.Equal(111m, snapshot.TotalDebt);
    }

    [Fact]
    public async Task EndToEnd_FailedTimeseriesWithLegacyBalanceButIncompleteOtherModules_ReturnsStaleAndKeepsFetchedAt()
    {
        var firstNow = new DateTimeOffset(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
        var originalFetchedAt = firstNow.AddDays(-2).UtcDateTime;
        var timeProvider = new MutableTimeProvider(firstNow);
        await using var context = CreateContext();
        context.Stocks.Add(new Stock
        {
            Id = 79,
            Ticker = "STX",
            Exchange = StockExchanges.Nyse,
            Name = "Seagate",
            CommonName = "Seagate"
        });
        context.FundamentalsSnapshots.Add(new CompanyFundamentalsSnapshot
        {
            StockId = 79,
            SourceSymbol = "STX",
            MarketCap = 100m,
            TotalDebt = 10m,
            RevenueTtm = 10m,
            NetIncomeTtm = 1m,
            EbitdaTtm = 2m,
            OperatingIncomeTtm = 1m,
            FreeCashFlowTtm = 3m,
            TotalAssets = 400m,
            TotalLiabilities = 150m,
            Currency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = originalFetchedAt.Date,
            FetchedAtUtc = originalFetchedAt
        });
        await context.SaveChangesAsync();

        var legacy = BuildLegacyPayload(
            incomeQuarterly: null,
            balanceQuarterly: """{"balanceSheetStatements":[{"endDate":{"raw":1780185600},"currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200},"totalDebt":{"raw":30}}]}""");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.InternalServerError, "{}");
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=session", "crumb", firstNow.AddMinutes(30))));
        var yahooService = CreateService(coordinator, sessions, new ListLogger<YahooFundamentalsService>(), timeProvider);
        var fundamentalsService = new FundamentalsService(
            context,
            yahooService,
            Options.Create(new YahooFinanceOptions
            {
                FundamentalsCacheDuration = TimeSpan.FromHours(24),
                EarningsCacheDuration = TimeSpan.FromHours(6)
            }),
            timeProvider,
            new ListLogger<FundamentalsService>());

        var result = await fundamentalsService.RefreshFundamentalsAsync(79);

        Assert.Equal(FundamentalsState.Stale, result.State);
        Assert.NotNull(result.WarningMessage);
        var persisted = await context.FundamentalsSnapshots
            .Include(x => x.Periods)
            .SingleAsync(x => x.StockId == 79);
        Assert.Equal(originalFetchedAt, persisted.FetchedAtUtc);
        Assert.Contains(persisted.Periods, period => period.TotalAssets == 500m && period.TotalLiabilities == 200m);
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesFailure_DoesNotLogCookieOrCrumb()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload());
        coordinator.Enqueue(HttpStatusCode.InternalServerError, "{}");
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession(
                "A1=topSecretCookie123",
                "topSecretCrumb456",
                DateTimeOffset.UtcNow.AddMinutes(20))));
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, sessions, logger, new FixedTimeProvider(FixedNow));

        _ = await service.GetFundamentalsAsync("STX");

        var joined = string.Join('\n', logger.Messages);
        Assert.DoesNotContain("topSecretCookie123", joined, StringComparison.Ordinal);
        Assert.DoesNotContain("topSecretCrumb456", joined, StringComparison.Ordinal);
        var timeseriesRequest = Assert.Single(coordinator.Requests, request =>
            request.Url.Contains("/fundamentals-timeseries/", StringComparison.Ordinal));
        Assert.Contains("/v1/finance/timeseries/STX?", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.Contains("type=annualTotalAssets,quarterlyTotalAssets", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.Contains("annualTotalLiabilitiesNetMinorityInterest", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.Contains("quarterlyTotalDebt", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.Contains("period1=", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.Contains("period2=", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.Contains("merge=false", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.Contains("crumb=topSecretCrumb456", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.Equal("A1=topSecretCookie123", timeseriesRequest.Headers["Cookie"]);
    }

    [Fact]
    public async Task GetFundamentalsAsync_StoredCurrencyConflict_PreservesExistingPeriodAndCurrency()
    {
        var legacy = BuildLegacyPayload(
            incomeQuarterly: """{"incomeStatementHistory":[{"endDate":{"raw":1767139200},"currencyCode":"EUR","totalRevenue":{"raw":100},"operatingIncome":{"raw":20},"netIncome":{"raw":10}}]}""");
        const string timeseries =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "type": ["quarterlyTotalAssets"] },
                    "quarterlyTotalAssets": [
                      { "asOfDate": "2025-12-31", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 999 } }
                    ]
                  },
                  {
                    "meta": { "type": ["quarterlyTotalLiabilitiesNetMinorityInterest"] },
                    "quarterlyTotalLiabilitiesNetMinorityInterest": [
                      { "asOfDate": "2025-12-31", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 444 } }
                    ]
                  }
                ]
              }
            }
            """;
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("STX");

        Assert.True(result.IsSuccess);
        var period = Assert.Single(result.Snapshot!.Periods);
        Assert.Equal("EUR", period.ReportedCurrency);
        Assert.Equal(100m, period.Revenue);
        Assert.Null(period.TotalAssets);
        Assert.Null(period.TotalLiabilities);
        Assert.Contains(logger.Messages, message => message.Contains("currency conflict", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EndToEnd_CompleteTimeseriesMakesSnapshotFresh_ThenTimeseriesFailureKeepsStaleAndPreservesStoredBalance()
    {
        var firstNow = new DateTimeOffset(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
        var secondNow = firstNow.AddHours(2);
        var timeProvider = new MutableTimeProvider(firstNow);
        await using var context = CreateContext();
        context.Stocks.Add(new Stock
        {
            Id = 77,
            Ticker = "STX",
            Exchange = StockExchanges.Nyse,
            Name = "Seagate",
            CommonName = "Seagate"
        });
        await context.SaveChangesAsync();

        var income = BuildIncomeModule(
            ("2025-12-31", 10m, 1m, 3m, 2m),
            ("2026-03-31", 20m, 2m, 4m, 3m),
            ("2026-06-30", 30m, 3m, 5m, 4m),
            ("2026-09-30", 40m, 4m, 6m, 5m));
        var cashflow = BuildCashflowModule(
            ("2025-12-31", 4m),
            ("2026-03-31", 5m),
            ("2026-06-30", 6m),
            ("2026-09-30", 7m));
        var legacy = BuildLegacyPayload(incomeQuarterly: income, cashflowQuarterly: cashflow);

        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, LoadFixture("STX"));
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.InternalServerError, "{}");
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=session", "crumb", firstNow.AddMinutes(30))),
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=session", "crumb", firstNow.AddMinutes(30))));
        var yahooService = CreateService(coordinator, sessions, new ListLogger<YahooFundamentalsService>(), timeProvider);
        var fundamentalsService = new FundamentalsService(
            context,
            yahooService,
            Options.Create(new YahooFinanceOptions
            {
                FundamentalsCacheDuration = TimeSpan.FromHours(24),
                EarningsCacheDuration = TimeSpan.FromHours(6)
            }),
            timeProvider,
            new ListLogger<FundamentalsService>());

        var first = await fundamentalsService.RefreshFundamentalsAsync(77);

        Assert.Equal(FundamentalsState.Fresh, first.State);
        Assert.NotNull(first.Snapshot);
        var firstAssets = first.Snapshot!.TotalAssets;
        var firstLiabilities = first.Snapshot.TotalLiabilities;
        Assert.NotNull(firstAssets);
        Assert.NotNull(firstLiabilities);
        Assert.Equal(firstNow.UtcDateTime, first.Snapshot.FetchedAtUtc);
        Assert.Contains(first.Snapshot.Periods, period =>
            period.PeriodType == PeriodType.Quarterly &&
            period.PeriodEndDate == new DateTime(2025, 9, 30) &&
            period.TotalAssets.HasValue);

        timeProvider.UtcNow = secondNow;
        var second = await fundamentalsService.RefreshFundamentalsAsync(77);

        Assert.Equal(FundamentalsState.Stale, second.State);
        Assert.NotNull(second.WarningMessage);
        Assert.Equal(firstNow.UtcDateTime, second.Snapshot!.FetchedAtUtc);
        Assert.Equal(firstAssets, second.Snapshot.TotalAssets);
        Assert.Equal(firstLiabilities, second.Snapshot.TotalLiabilities);
        Assert.Contains(second.Snapshot.Periods, period =>
            period.PeriodType == PeriodType.Quarterly &&
            period.PeriodEndDate == new DateTime(2025, 9, 30) &&
            period.TotalAssets.HasValue);
        Assert.Contains(second.Snapshot.Periods, period =>
            period.PeriodType == PeriodType.Annual &&
            period.PeriodEndDate == new DateTime(2026, 6, 30) &&
            period.TotalAssets.HasValue);
        Assert.Equal(100m, second.Snapshot.RevenueTtm);
        Assert.Equal(22m, second.Snapshot.FreeCashFlowTtm);
    }

    [Fact]
    public void SelectLatestBalancePeriod_AnnualNewerThanQuarterly_SelectsAnnual()
    {
        var annual = BalancePeriod(PeriodType.Annual, new DateTime(2026, 12, 31), assets: 900m);
        var quarterly = BalancePeriod(PeriodType.Quarterly, new DateTime(2025, 12, 31), assets: 100m);

        var selected = YahooFundamentalsService.SelectLatestBalancePeriod([quarterly, annual]);

        Assert.Same(annual, selected);
    }

    [Fact]
    public void SelectLatestBalancePeriod_QuarterlyNewerThanAnnual_SelectsQuarterly()
    {
        var quarterly = BalancePeriod(PeriodType.Quarterly, new DateTime(2026, 3, 31), assets: 300m);
        var annual = BalancePeriod(PeriodType.Annual, new DateTime(2025, 12, 31), assets: 100m);

        var selected = YahooFundamentalsService.SelectLatestBalancePeriod([annual, quarterly]);

        Assert.Same(quarterly, selected);
    }

    [Fact]
    public void SelectLatestBalancePeriod_SameDate_PrefersQuarterly()
    {
        var annual = BalancePeriod(PeriodType.Annual, new DateTime(2025, 12, 31), assets: 100m);
        var quarterly = BalancePeriod(PeriodType.Quarterly, new DateTime(2025, 12, 31), assets: 200m);

        var selected = YahooFundamentalsService.SelectLatestBalancePeriod([annual, quarterly]);

        Assert.Same(quarterly, selected);
    }

    [Fact]
    public void SelectLatestBalancePeriod_NewerPeriodWithoutBalanceValues_IsIgnored()
    {
        var annualWithValues = BalancePeriod(PeriodType.Annual, new DateTime(2025, 12, 31), assets: 100m);
        var newerQuarterlyWithoutValues = BalancePeriod(
            PeriodType.Quarterly,
            new DateTime(2026, 12, 31),
            totalDebt: 50m);

        var selected = YahooFundamentalsService.SelectLatestBalancePeriod([newerQuarterlyWithoutValues, annualWithValues]);

        Assert.Same(annualWithValues, selected);
    }

    [Fact]
    public void SelectLatestBalancePeriod_AllPeriodsWithoutBalanceValues_ReturnsNull()
    {
        var quarterly = BalancePeriod(PeriodType.Quarterly, new DateTime(2026, 9, 30), totalDebt: 50m);
        var annual = BalancePeriod(PeriodType.Annual, new DateTime(2025, 12, 31), totalDebt: 40m);

        var selected = YahooFundamentalsService.SelectLatestBalancePeriod([quarterly, annual]);

        Assert.Null(selected);
    }

    private static FinancialPeriod BalancePeriod(
        PeriodType periodType,
        DateTime periodEndDate,
        decimal? assets = null,
        decimal? liabilities = null,
        decimal? totalDebt = null) =>
        new()
        {
            PeriodType = periodType,
            PeriodEndDate = periodEndDate,
            TotalAssets = assets,
            TotalLiabilities = liabilities,
            TotalDebt = totalDebt
        };

    private static string BuildQuarterlyTimeseries(
        decimal? assets,
        decimal? liabilities,
        string currency = "USD",
        string asOfDate = "2026-09-30")
    {
        var entries = new List<string>();
        if (assets.HasValue)
        {
            entries.Add(
                "{\"meta\":{\"type\":[\"quarterlyTotalAssets\"]},\"quarterlyTotalAssets\":[{\"asOfDate\":\"" +
                asOfDate + "\",\"periodType\":\"3M\",\"currencyCode\":\"" + currency +
                "\",\"reportedValue\":{\"raw\":" + assets.Value.ToString(CultureInfo.InvariantCulture) + "}}]}");
        }

        if (liabilities.HasValue)
        {
            entries.Add(
                "{\"meta\":{\"type\":[\"quarterlyTotalLiabilitiesNetMinorityInterest\"]},\"quarterlyTotalLiabilitiesNetMinorityInterest\":[{\"asOfDate\":\"" +
                asOfDate + "\",\"periodType\":\"3M\",\"currencyCode\":\"" + currency +
                "\",\"reportedValue\":{\"raw\":" + liabilities.Value.ToString(CultureInfo.InvariantCulture) + "}}]}");
        }

        return "{\"timeseries\":{\"error\":null,\"result\":[" + string.Join(",", entries) + "]}}";
    }

    private static string LoadFixture(string symbol) =>
        File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "YahooFundamentalsTimeseries",
            $"{symbol}_timeseries.json"));

    private static string BuildLegacyPayload(
        string summaryDetail = DefaultSummaryDetail,
        string? financialData = DefaultFinancialData,
        string? defaultKeyStatistics = DefaultKeyStatistics,
        string? incomeQuarterly = DefaultIncomeQuarterly,
        string? balanceQuarterly = null,
        string? cashflowQuarterly = null,
        string? incomeAnnual = null,
        string? earningsHistory = null)
    {
        var modules = new List<string>();
        AddModule(modules, "summaryDetail", summaryDetail);
        AddModule(modules, "financialData", financialData);
        AddModule(modules, "defaultKeyStatistics", defaultKeyStatistics);
        AddModule(modules, "incomeStatementHistoryQuarterly", incomeQuarterly);
        AddModule(modules, "balanceSheetHistoryQuarterly", balanceQuarterly);
        AddModule(modules, "cashflowStatementHistoryQuarterly", cashflowQuarterly);
        AddModule(modules, "incomeStatementHistory", incomeAnnual);
        AddModule(modules, "earningsHistory", earningsHistory);

        return "{\"quoteSummary\":{\"result\":[{" + string.Join(",", modules) + "}]}}";
    }

    private static void AddModule(List<string> modules, string moduleName, string? moduleJson)
    {
        if (moduleJson is not null)
        {
            modules.Add($"\"{moduleName}\":{moduleJson}");
        }
    }

    private static string BuildIncomeModule(
        params (string EndDate, decimal? Revenue, decimal? NetIncome, decimal? Ebitda, decimal? OperatingIncome)[] quarters)
    {
        var entries = quarters.Select(quarter =>
        {
            var fields = new List<string>
            {
                $"\"endDate\":\"{quarter.EndDate}\"",
                "\"currencyCode\":\"USD\""
            };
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

    private static void AddDecimalField(List<string> fields, string name, decimal? value)
    {
        if (value.HasValue)
        {
            fields.Add($"\"{name}\":{{\"raw\":{value.Value.ToString(CultureInfo.InvariantCulture)}}}");
        }
    }

    private static YahooFundamentalsService CreateService(
        StubYahooRequestCoordinator coordinator,
        ListLogger<YahooFundamentalsService> logger,
        TimeProvider timeProvider) =>
        CreateService(
            coordinator,
            new StubYahooSessionService(
                YahooSessionAcquisitionResult.Success(new YahooSession(
                    "A1=sessionCookie",
                    "crumb",
                    DateTimeOffset.UtcNow.AddMinutes(20)))),
            logger,
            timeProvider);

    private static YahooFundamentalsService CreateService(
        StubYahooRequestCoordinator coordinator,
        StubYahooSessionService sessions,
        ListLogger<YahooFundamentalsService> logger,
        TimeProvider timeProvider) =>
        new(coordinator, sessions, logger, timeProvider);

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new AppDbContext(options);
    }

    private sealed class StubYahooRequestCoordinator : IYahooRequestCoordinator
    {
        private readonly Queue<StubReply> _replies = new();

        public List<YahooRequest> Requests { get; } = [];

        public void Enqueue(HttpStatusCode statusCode, string content) =>
            _replies.Enqueue(new StubReply(new YahooHttpResponse(statusCode, content), null));

        public void EnqueueException(Exception exception) =>
            _replies.Enqueue(new StubReply(null, exception));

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

            if (_replies.Count == 0)
            {
                throw new InvalidOperationException("No response configured.");
            }

            var reply = _replies.Dequeue();
            if (reply.Exception is not null)
            {
                throw reply.Exception;
            }

            return Task.FromResult(reply.Response!);
        }
    }

    private sealed record StubReply(YahooHttpResponse? Response, Exception? Exception);

    private sealed record YahooRequest(string Url, string RequestLabel, IReadOnlyDictionary<string, string> Headers);

    private sealed class StubYahooSessionService(params YahooSessionAcquisitionResult[] sessionResults) : IYahooSessionService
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

        public Task InvalidateSessionAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;

        public override DateTimeOffset GetUtcNow() => UtcNow;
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
