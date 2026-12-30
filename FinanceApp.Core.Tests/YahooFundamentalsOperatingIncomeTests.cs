using System.Globalization;
using System.Net;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceApp.Core.Tests;

public class YahooFundamentalsOperatingIncomeTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

    private static readonly string[] FourQuarterDates =
    {
        "2025-12-31",
        "2026-03-31",
        "2026-06-30",
        "2026-09-30"
    };

    private const string DefaultSummaryDetail =
        """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"currency":"USD"}""";

    private const string DefaultFinancialData =
        """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"USD"}""";

    private const string DefaultKeyStatistics =
        """{"enterpriseValue":{"raw":900},"priceToBook":{"raw":3}}""";

    [Fact]
    public void Parser_AnnualAndQuarterlyOperatingIncome_ExtractsRawAndIgnoresTrailingAndUnrelatedTypes()
    {
        var payload = Timeseries(
            TimeseriesItemWithTimestamps(
                "annualOperatingIncome",
                new[] { 1767139200L },
                OiEntry("2025-12-31", "12M", "USD", "123.5")),
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2026-09-30", "3M", "USD", "40"),
                OiEntry("2026-06-30", "3M", "USD", "30")),
            TimeseriesItem("trailingOperatingIncome", OiEntry("2026-09-30", "TTM", "USD", "100")),
            TimeseriesItem("annualEBITDA", OiEntry("2025-12-31", "12M", "USD", "200")),
            TimeseriesItem("totalOperatingIncomeAsReported", OiEntry("2025-12-31", "12M", "USD", "999")));
        var logger = new ListLogger<YahooFundamentalsOperatingIncomeTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, parsed.Status);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, parsed.OperatingIncomeStatus);
        Assert.False(parsed.HasBalanceSheetData);
        Assert.False(parsed.HasCashFlowData);
        Assert.Equal(3, parsed.Periods.Count);

        var annual = Assert.Single(parsed.Periods, x => x.PeriodType == PeriodType.Annual);
        Assert.Equal(new DateTime(2025, 12, 31), annual.PeriodEndDate);
        Assert.Equal("USD", annual.Currency);
        Assert.Equal(123.5m, annual.OperatingIncome);
        Assert.Null(annual.TotalAssets);

        var latestQuarter = Assert.Single(parsed.Periods, x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal(40m, latestQuarter.OperatingIncome);
        Assert.Null(latestQuarter.TotalAssets);
        Assert.Contains(parsed.Periods, x =>
            x.PeriodType == PeriodType.Quarterly &&
            x.PeriodEndDate == new DateTime(2026, 6, 30) &&
            x.OperatingIncome == 30m);

        Assert.Contains(logger.Messages, x => x.Contains("ignored unknown type trailingOperatingIncome", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("ignored unknown type annualEBITDA", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("ignored unknown type totalOperatingIncomeAsReported", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_OperatingIncomeNullAndMetaOnly_ReturnsEmptyNotZero()
    {
        var payload = Timeseries(
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2026-09-30", "3M", "USD", "null"),
                "{\"asOfDate\":\"2026-06-30\",\"periodType\":\"3M\",\"currencyCode\":\"USD\"}"),
            "{\"meta\":{\"type\":[\"annualOperatingIncome\"]}}");
        var logger = new ListLogger<YahooFundamentalsOperatingIncomeTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        Assert.Equal(YahooFundamentalsModuleStatus.Empty, parsed.Status);
        Assert.Equal(YahooFundamentalsModuleStatus.Empty, parsed.OperatingIncomeStatus);
        Assert.Empty(parsed.Periods);
    }

    [Fact]
    public void Parser_OperatingIncomeInvalidEntries_MarkOnlyIncomeCategoryMalformed()
    {
        var payload = Timeseries(
            TimeseriesItem(
                "quarterlyTotalAssets",
                OiEntry("2026-09-30", "3M", "USD", "700")),
            TimeseriesItem(
                "quarterlyTotalLiabilitiesNetMinorityInterest",
                OiEntry("2026-09-30", "3M", "USD", "350")),
            TimeseriesItem(
                "quarterlyOperatingCashFlow",
                OiEntry("2026-09-30", "3M", "USD", "50")),
            TimeseriesItemWithTimestamps(
                "quarterlyOperatingIncome",
                new[] { 1767139200L },
                OiEntry("2026-06-30", "3M", "USD", "30")),
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2026-09-30", "TTM", "USD", "40")),
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2026-03-31", "3M", "USD", "\"not-a-number\"")),
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2025-12-31", "3M", null, "60")));
        var logger = new ListLogger<YahooFundamentalsOperatingIncomeTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        var period = Assert.Single(parsed.Periods);
        Assert.Equal(new DateTime(2026, 9, 30), period.PeriodEndDate);
        Assert.Equal(700m, period.TotalAssets);
        Assert.Equal(350m, period.TotalLiabilities);
        Assert.Equal(50m, period.OperatingCashFlow);
        Assert.Null(period.OperatingIncome);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, parsed.BalanceSheetStatus);
        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, parsed.CashFlowStatus);
        Assert.Equal(YahooFundamentalsModuleStatus.Failed, parsed.OperatingIncomeStatus);
        Assert.Contains(logger.Messages, x => x.Contains("timestamp disagrees with asOfDate", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("unexpected periodType", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("non-numeric reportedValue.raw", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("currencyCode is missing", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_OperatingIncomeCurrencyConflicts_DiscardOnlyOperatingIncomeInAnyOrder()
    {
        var payload = Timeseries(
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2026-06-30", "3M", "USD", "60")),
            TimeseriesItem(
                "quarterlyTotalAssets",
                OiEntry("2026-09-30", "3M", "USD", "700"),
                OiEntry("2026-06-30", "3M", "EUR", "600")),
            TimeseriesItem(
                "quarterlyTotalLiabilitiesNetMinorityInterest",
                OiEntry("2026-09-30", "3M", "USD", "350"),
                OiEntry("2026-06-30", "3M", "EUR", "300")),
            TimeseriesItem(
                "quarterlyOperatingCashFlow",
                OiEntry("2026-09-30", "3M", "USD", "50"),
                OiEntry("2026-06-30", "3M", "EUR", "40")),
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2026-09-30", "3M", "EUR", "80")),
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2026-03-31", "3M", "USD", "10"),
                OiEntry("2026-03-31", "3M", "EUR", "20")));
        var logger = new ListLogger<YahooFundamentalsOperatingIncomeTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        Assert.Equal(2, parsed.Periods.Count);
        var usdPeriod = Assert.Single(parsed.Periods, x => x.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal("USD", usdPeriod.Currency);
        Assert.Equal(700m, usdPeriod.TotalAssets);
        Assert.Equal(350m, usdPeriod.TotalLiabilities);
        Assert.Equal(50m, usdPeriod.OperatingCashFlow);
        Assert.Null(usdPeriod.OperatingIncome);

        var eurPeriod = Assert.Single(parsed.Periods, x => x.PeriodEndDate == new DateTime(2026, 6, 30));
        Assert.Equal("EUR", eurPeriod.Currency);
        Assert.Equal(600m, eurPeriod.TotalAssets);
        Assert.Equal(300m, eurPeriod.TotalLiabilities);
        Assert.Equal(40m, eurPeriod.OperatingCashFlow);
        Assert.Null(eurPeriod.OperatingIncome);

        Assert.DoesNotContain(parsed.Periods, x => x.PeriodEndDate == new DateTime(2026, 3, 31));
        Assert.Equal(YahooFundamentalsModuleStatus.Available, parsed.BalanceSheetStatus);
        Assert.Contains(logger.Messages, x =>
            x.Contains("conflicting currencies", StringComparison.Ordinal) &&
            x.Contains("operating income values are ignored", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_ConflictingOperatingIncomeValues_RejectsOnlyOperatingIncome()
    {
        var payload = Timeseries(
            TimeseriesItem(
                "quarterlyTotalAssets",
                OiEntry("2026-09-30", "3M", "USD", "700")),
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2026-09-30", "3M", "USD", "10"),
                OiEntry("2026-09-30", "3M", "USD", "11")));
        var logger = new ListLogger<YahooFundamentalsOperatingIncomeTests>();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        var period = Assert.Single(parsed.Periods);
        Assert.Equal(700m, period.TotalAssets);
        Assert.Null(period.OperatingIncome);
        Assert.Contains(logger.Messages, x =>
            x.Contains("conflicting values", StringComparison.Ordinal) &&
            x.Contains("OperatingIncome", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_OperatingIncomeOnlyTimeseries_CreatesOiOnlyPeriodsAndCalculatesTtm()
    {
        var timeseries = BuildQuarterlyOiTimeseries("USD", 10m, 20m, 30m, 40m);
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: null));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(100m, snapshot.OperatingIncomeTtm);
        Assert.Equal(FundamentalsFieldUpdateState.Present, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.OperatingIncomeTtm));
        Assert.Null(snapshot.TotalAssets);
        Assert.Null(snapshot.TotalLiabilities);
        Assert.False(result.ModuleReport!.HasBalanceSheetData);
        Assert.False(result.ModuleReport.HasCashFlowData);
        Assert.True(FundamentalsCompleteness.HasIncomeStatementData(snapshot));
        Assert.False(FundamentalsCompleteness.HasBalanceSheetData(snapshot));
        Assert.Equal(4, snapshot.Periods.Count);
        Assert.All(snapshot.Periods, period =>
        {
            Assert.Equal(PeriodType.Quarterly, period.PeriodType);
            Assert.Equal("USD", period.ReportedCurrency);
            Assert.Equal("Yahoo Finance", period.Source);
            Assert.Equal(period.PeriodEndDate, period.AsOfDate);
            Assert.Equal(FixedNow.UtcDateTime, period.FetchedAtUtc);
            Assert.Null(period.TotalAssets);
            Assert.Null(period.TotalLiabilities);
            Assert.Null(period.Revenue);
            Assert.Null(period.NetIncome);
            Assert.NotNull(period.OperatingIncome);
        });

        var timeseriesRequest = Assert.Single(coordinator.Requests, request =>
            request.Url.Contains("/fundamentals-timeseries/", StringComparison.Ordinal));
        Assert.Contains("annualOperatingIncome", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.Contains("quarterlyOperatingIncome", timeseriesRequest.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("trailingOperatingIncome", timeseriesRequest.Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesOi_MergesIntoLegacyPeriodsAndReplacesLegacyOiWithWarning()
    {
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2025-12-31", Revenue: 10m, NetIncome: 1m, Ebitda: 3m, OperatingIncome: 1m),
            new IncomeQuarter("2026-03-31", Revenue: 20m, NetIncome: 2m, Ebitda: 4m, OperatingIncome: 2m),
            new IncomeQuarter("2026-06-30", Revenue: 30m, NetIncome: 3m, Ebitda: 5m, OperatingIncome: 3m),
            new IncomeQuarter("2026-09-30", Revenue: 40m, NetIncome: 4m, Ebitda: 6m, OperatingIncome: 4m));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyOiTimeseries("USD", 10m, 20m, 30m, 40m));
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(100m, snapshot.RevenueTtm);
        Assert.Equal(100m, snapshot.OperatingIncomeTtm);
        Assert.Equal(4, snapshot.Periods.Count);
        Assert.Equal(0, snapshot.Periods.GroupBy(x => (x.PeriodType, x.PeriodEndDate)).Count(group => group.Count() > 1));
        Assert.All(snapshot.Periods.OrderBy(x => x.PeriodEndDate), period =>
        {
            Assert.NotNull(period.Revenue);
            Assert.NotNull(period.OperatingIncome);
            Assert.Equal("USD", period.ReportedCurrency);
        });
        Assert.Equal(10m, snapshot.Periods.Single(x => x.PeriodEndDate == new DateTime(2025, 12, 31)).OperatingIncome);
        Assert.Equal(40m, snapshot.Periods.Single(x => x.PeriodEndDate == new DateTime(2026, 9, 30)).OperatingIncome);
        Assert.Contains(logger.Messages, message =>
            message.Contains("value conflict", StringComparison.Ordinal) &&
            message.Contains("field OperatingIncome", StringComparison.Ordinal) &&
            message.Contains("provider value replaces the legacy value", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_EqualLegacyAndTimeseriesOi_DoesNotLogValueConflict()
    {
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2025-12-31", Revenue: 10m, OperatingIncome: 2m),
            new IncomeQuarter("2026-03-31", Revenue: 20m, OperatingIncome: 3m),
            new IncomeQuarter("2026-06-30", Revenue: 30m, OperatingIncome: 4m),
            new IncomeQuarter("2026-09-30", Revenue: 40m, OperatingIncome: 5m));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyOiTimeseries("USD", 2m, 3m, 4m, 5m));
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        Assert.Equal(14m, result.Snapshot!.OperatingIncomeTtm);
        Assert.Equal(FundamentalsFieldUpdateState.Present, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.OperatingIncomeTtm));
        Assert.DoesNotContain(logger.Messages, message => message.Contains("field OperatingIncome", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_MissingTimeseriesOi_PreservesLegacyOiAndExcludesNewerBalanceOnlyQuarterFromOiTtm()
    {
        var now = new DateTimeOffset(2027, 2, 15, 8, 0, 0, TimeSpan.Zero);
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2025-12-31", Revenue: 10m, NetIncome: 1m, Ebitda: 3m, OperatingIncome: 2m),
            new IncomeQuarter("2026-03-31", Revenue: 20m, NetIncome: 2m, Ebitda: 4m, OperatingIncome: 3m),
            new IncomeQuarter("2026-06-30", Revenue: 30m, NetIncome: 3m, Ebitda: 5m, OperatingIncome: 4m),
            new IncomeQuarter("2026-09-30", Revenue: 40m, NetIncome: 4m, Ebitda: 6m, OperatingIncome: 5m));
        var timeseries = Timeseries(
            TimeseriesItem(
                "quarterlyTotalAssets",
                OiEntry("2026-12-31", "3M", "USD", "999"),
                OiEntry("2026-09-30", "3M", "USD", "700")),
            TimeseriesItem(
                "quarterlyTotalLiabilitiesNetMinorityInterest",
                OiEntry("2026-12-31", "3M", "USD", "444"),
                OiEntry("2026-09-30", "3M", "USD", "350")),
            TimeseriesItem(
                "quarterlyTotalDebt",
                OiEntry("2026-12-31", "3M", "USD", "222")),
            "{\"meta\":{\"type\":[\"quarterlyOperatingIncome\"]}}");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(now));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(100m, snapshot.RevenueTtm);
        Assert.Equal(14m, snapshot.OperatingIncomeTtm);
        Assert.Equal(FundamentalsFieldUpdateState.Present, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.OperatingIncomeTtm));
        Assert.Equal(5, snapshot.Periods.Count);

        var newerBalanceOnly = Assert.Single(snapshot.Periods, x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 12, 31));
        Assert.Null(newerBalanceOnly.OperatingIncome);
        Assert.Null(newerBalanceOnly.Revenue);
        Assert.Equal(999m, newerBalanceOnly.TotalAssets);
        Assert.Equal(444m, newerBalanceOnly.TotalLiabilities);
        Assert.Equal(222m, newerBalanceOnly.TotalDebt);

        var mergedLegacyQuarter = Assert.Single(snapshot.Periods, x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 9, 30));
        Assert.Equal(5m, mergedLegacyQuarter.OperatingIncome);
        Assert.Equal(40m, mergedLegacyQuarter.Revenue);
        Assert.Equal(700m, mergedLegacyQuarter.TotalAssets);
        Assert.Equal(350m, mergedLegacyQuarter.TotalLiabilities);
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesOiDifferentCurrencySameLegacyPeriod_PreservesLegacyPeriodAndOi()
    {
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2025-12-31", Revenue: 10m, OperatingIncome: 2m),
            new IncomeQuarter("2026-03-31", Revenue: 20m, OperatingIncome: 3m),
            new IncomeQuarter("2026-06-30", Revenue: 30m, OperatingIncome: 4m),
            new IncomeQuarter("2026-09-30", Revenue: 40m, OperatingIncome: 5m));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyOiTimeseries("EUR", 10m, 20m, 30m, 40m));
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(14m, snapshot.OperatingIncomeTtm);
        Assert.Equal(4, snapshot.Periods.Count);
        Assert.All(snapshot.Periods, period =>
        {
            Assert.Equal("USD", period.ReportedCurrency);
            Assert.InRange(period.OperatingIncome!.Value, 2m, 5m);
        });
        Assert.Contains(logger.Messages, message => message.Contains("currency conflict", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, message => message.Contains("field OperatingIncome", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_SapQuoteUsdFinancialEur_CalculatesOiTtmFromEurTimeseries()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"currency":"USD"}""",
            financialData: """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"EUR"}""",
            incomeQuarterly: null);
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyOiTimeseries("EUR", 10m, 20m, 30m, 40m));
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("SAP");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(100m, snapshot.OperatingIncomeTtm);
        Assert.Equal(FundamentalsFieldUpdateState.Present, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.OperatingIncomeTtm));
        Assert.Equal(4, snapshot.Periods.Count);
        Assert.All(snapshot.Periods, period =>
        {
            Assert.Equal("EUR", period.ReportedCurrency);
            Assert.NotNull(period.OperatingIncome);
        });
        Assert.DoesNotContain(logger.Messages, message =>
            message.Contains("income TTM omitted", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, message =>
            message.Contains("conflicting currencies", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_NewTimeseriesOiPeriodsWithForeignCurrency_AreStoredButTtmIsRejected()
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: null));
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyOiTimeseries("EUR", 10m, 20m, 30m, 40m));
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.FinancialCurrency);
        Assert.Null(snapshot.OperatingIncomeTtm);
        Assert.Equal(FundamentalsFieldUpdateState.RejectedCurrencyConflict, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.OperatingIncomeTtm));
        Assert.Equal(4, snapshot.Periods.Count);
        Assert.All(snapshot.Periods, period =>
        {
            Assert.Equal("EUR", period.ReportedCurrency);
            Assert.NotNull(period.OperatingIncome);
        });
        Assert.Contains(logger.Messages, message => message.Contains("metric=OperatingIncomeTtm", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_OperatingIncomeCurrencyConflictInsideTimeseries_PreservesBalanceSheetAndCashFlow()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"currency":"USD"}""",
            financialData: """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"EUR"}""",
            incomeQuarterly: null);
        var timeseries = Timeseries(
            TimeseriesItem("quarterlyOperatingIncome", OiEntry("2026-09-30", "3M", "USD", "80")),
            TimeseriesItem("quarterlyTotalAssets", OiEntry("2026-09-30", "3M", "EUR", "700")),
            TimeseriesItem("quarterlyTotalLiabilitiesNetMinorityInterest", OiEntry("2026-09-30", "3M", "EUR", "350")),
            TimeseriesItem("quarterlyOperatingCashFlow", OiEntry("2026-09-30", "3M", "EUR", "50")));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("SAP");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(700m, snapshot.TotalAssets);
        Assert.Equal(350m, snapshot.TotalLiabilities);
        Assert.Null(snapshot.OperatingIncomeTtm);
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal("EUR", period.ReportedCurrency);
        Assert.Equal(700m, period.TotalAssets);
        Assert.Equal(350m, period.TotalLiabilities);
        Assert.Equal(50m, period.OperatingCashFlow);
        Assert.Null(period.OperatingIncome);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport!.GetStatus("balanceSheetTimeseries"));
        Assert.Contains(logger.Messages, message =>
            message.Contains("operating income values are ignored", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_MissingFinancialCurrency_InfersFromOiOnlyPeriodsInsteadOfQuoteCurrency()
    {
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"currency":"USD"}""",
            financialData: """{"totalDebt":{"raw":111},"totalCash":{"raw":50}}""",
            incomeQuarterly: null);
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyOiTimeseries("EUR", 10m, 20m, 30m, 40m));
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("SAP");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal("USD", snapshot.Currency);
        Assert.Equal(100m, snapshot.OperatingIncomeTtm);
        Assert.Equal(FundamentalsFieldUpdateState.Present, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.OperatingIncomeTtm));
        Assert.All(snapshot.Periods, period => Assert.Equal("EUR", period.ReportedCurrency));
    }

    [Fact]
    public async Task GetFundamentalsAsync_TimeseriesOiWithoutCurrency_IsIgnoredAndLegacyOiStillCalculated()
    {
        var income = BuildIncomeModule(
            "EUR",
            new IncomeQuarter("2025-12-31", Revenue: 10m, OperatingIncome: 2m),
            new IncomeQuarter("2026-03-31", Revenue: 20m, OperatingIncome: 3m),
            new IncomeQuarter("2026-06-30", Revenue: 30m, OperatingIncome: 4m),
            new IncomeQuarter("2026-09-30", Revenue: 40m, OperatingIncome: 5m));
        var legacy = BuildLegacyPayload(
            summaryDetail: """{"marketCap":{"raw":1000},"trailingPE":{"raw":20},"currency":"USD"}""",
            financialData: """{"totalDebt":{"raw":111},"totalCash":{"raw":50}}""",
            incomeQuarterly: income);
        var timeseries = Timeseries(
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2025-12-31", "3M", null, "50"),
                OiEntry("2026-03-31", "3M", null, "50"),
                OiEntry("2026-06-30", "3M", null, "50"),
                OiEntry("2026-09-30", "3M", null, "50")));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.QuoteCurrency);
        Assert.Equal("EUR", snapshot.FinancialCurrency);
        Assert.Equal(14m, snapshot.OperatingIncomeTtm);
        Assert.Equal(4, snapshot.Periods.Count);
        Assert.All(snapshot.Periods, period =>
        {
            Assert.Equal("EUR", period.ReportedCurrency);
            Assert.InRange(period.OperatingIncome!.Value, 2m, 5m);
        });
        Assert.Contains(logger.Messages, message => message.Contains("currencyCode is missing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetFundamentalsAsync_AnnualOiTimeseries_IsUsedAsAnnualFallback()
    {
        var timeseries = Timeseries(
            TimeseriesItem("annualOperatingIncome", OiEntry("2025-12-31", "12M", "USD", "123")));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: null));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal(123m, snapshot.OperatingIncomeTtm);
        Assert.Equal(FundamentalsFieldUpdateState.Present, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.OperatingIncomeTtm));
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal(PeriodType.Annual, period.PeriodType);
        Assert.Equal(new DateTime(2025, 12, 31), period.PeriodEndDate);
        Assert.Equal(123m, period.OperatingIncome);
        Assert.Equal("USD", period.ReportedCurrency);
    }

    [Fact]
    public async Task GetFundamentalsAsync_MixedFiscalIdentity_BlocksOiTtmWithoutFabricatingIdentity()
    {
        var now = new DateTimeOffset(2027, 2, 15, 8, 0, 0, TimeSpan.Zero);
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2025-12-31", Revenue: 10m, OperatingIncome: 2m, FiscalYear: 2025, FiscalQuarter: 4),
            new IncomeQuarter("2026-03-31", Revenue: 20m, OperatingIncome: 3m, FiscalYear: 2026, FiscalQuarter: 1),
            new IncomeQuarter("2026-06-30", Revenue: 30m, OperatingIncome: 4m, FiscalYear: 2026, FiscalQuarter: 2),
            new IncomeQuarter("2026-09-30", Revenue: 40m, OperatingIncome: 5m, FiscalYear: 2026, FiscalQuarter: 3));
        var timeseries = Timeseries(
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2026-12-31", "3M", "USD", "50")));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var service = CreateService(coordinator, new ListLogger<YahooFundamentalsService>(), new FixedTimeProvider(now));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Null(snapshot.OperatingIncomeTtm);
        Assert.Equal(FundamentalsFieldUpdateState.UnavailableInsufficientPeriods, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.OperatingIncomeTtm));
        var newQuarter = Assert.Single(snapshot.Periods, x =>
            x.PeriodType == PeriodType.Quarterly && x.PeriodEndDate == new DateTime(2026, 12, 31));
        Assert.Null(newQuarter.FiscalYear);
        Assert.Null(newQuarter.FiscalQuarter);
        Assert.Equal(50m, newQuarter.OperatingIncome);
    }

    [Fact]
    public async Task GetFundamentalsAsync_LegacyPeriodWithUnknownCurrency_AdoptsTimeseriesCurrencyAndMergesOi()
    {
        var income = BuildIncomeModule(
            null,
            new IncomeQuarter("2026-09-30", Revenue: 40m, OperatingIncome: 20m));
        var timeseries = Timeseries(
            TimeseriesItem(
                "quarterlyOperatingIncome",
                OiEntry("2026-09-30", "3M", "USD", "99")));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var logger = new ListLogger<YahooFundamentalsService>();
        var service = CreateService(coordinator, logger, new FixedTimeProvider(FixedNow));

        var result = await service.GetFundamentalsAsync("TEST");

        Assert.True(result.IsSuccess);
        var snapshot = result.Snapshot!;
        Assert.Equal("USD", snapshot.FinancialCurrency);
        Assert.Null(snapshot.OperatingIncomeTtm);
        Assert.Equal(FundamentalsFieldUpdateState.UnavailableInsufficientPeriods, result.UpdateMetadata!.GetState(FundamentalsSnapshotField.OperatingIncomeTtm));
        var period = Assert.Single(snapshot.Periods);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(99m, period.OperatingIncome);
        Assert.Equal(40m, period.Revenue);
        Assert.Contains(logger.Messages, message =>
            message.Contains("known currency adopted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Refresh_OperatingIncomeTimeseries_PersistsTtmAndPeriods_AndReloadIsIdempotent()
    {
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2025-12-31", Revenue: 10m, NetIncome: 1m, Ebitda: 3m),
            new IncomeQuarter("2026-03-31", Revenue: 20m, NetIncome: 2m, Ebitda: 4m),
            new IncomeQuarter("2026-06-30", Revenue: 30m, NetIncome: 3m, Ebitda: 5m),
            new IncomeQuarter("2026-09-30", Revenue: 40m, NetIncome: 4m, Ebitda: 6m));
        var legacy = BuildLegacyPayload(
            incomeQuarterly: income,
            balanceQuarterly: """{"balanceSheetStatements":[{"endDate":"2026-09-30","currencyCode":"USD","totalAssets":{"raw":500},"totalLiab":{"raw":200}}]}""");
        var timeseries = BuildQuarterlyOiTimeseries("USD", 10m, 20m, 30m, 40m);
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);

        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(79, "STX"));
        await context.SaveChangesAsync();
        var yahooService = CreateService(
            coordinator,
            new StubYahooSessionService(),
            new ListLogger<YahooFundamentalsService>(),
            new FixedTimeProvider(FixedNow));
        var fundamentalsService = CreateFundamentalsService(context, yahooService);

        var first = await fundamentalsService.RefreshFundamentalsAsync(79);
        var afterFirst = await ReloadSnapshotAsync(context);

        Assert.Equal(FundamentalsState.Fresh, first.State);
        Assert.Equal(100m, afterFirst.OperatingIncomeTtm);
        Assert.Equal("USD", afterFirst.FinancialCurrency);
        Assert.Equal(4, afterFirst.Periods.Count);
        Assert.All(afterFirst.Periods, period =>
        {
            Assert.NotNull(period.OperatingIncome);
            Assert.NotNull(period.Revenue);
        });
        var firstIds = afterFirst.Periods.Select(x => x.Id).OrderBy(x => x).ToArray();

        var second = await fundamentalsService.RefreshFundamentalsAsync(79);
        var afterSecond = await ReloadSnapshotAsync(context);

        Assert.Equal(FundamentalsState.Fresh, second.State);
        Assert.Equal(100m, afterSecond.OperatingIncomeTtm);
        Assert.Equal(4, afterSecond.Periods.Count);
        Assert.Equal(firstIds, afterSecond.Periods.Select(x => x.Id).OrderBy(x => x).ToArray());
        Assert.Equal(0, afterSecond.Periods.GroupBy(x => (x.PeriodType, x.PeriodEndDate)).Count(group => group.Count() > 1));
        Assert.All(afterSecond.Periods, period =>
        {
            Assert.Equal("USD", period.ReportedCurrency);
            Assert.NotNull(period.OperatingIncome);
        });
    }

    [Fact]
    public async Task Refresh_FinancialCurrencyChangeToEurWithNewOiTimeseries_ReplacesOiTtmAndPreservesOldUsdPeriods()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(79, "STX"));
        context.FundamentalsSnapshots.Add(new CompanyFundamentalsSnapshot
        {
            StockId = 79,
            SourceSymbol = "STX",
            MarketCap = 1000m,
            TotalDebt = 111m,
            OperatingIncomeTtm = 55m,
            QuoteCurrency = "USD",
            FinancialCurrency = "USD",
            Currency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = new DateTime(2024, 9, 30),
            FetchedAtUtc = FixedNow.AddDays(-1).UtcDateTime,
            Periods =
            {
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2024, 9, 30),
                    ReportedCurrency = "USD",
                    OperatingIncome = 7m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2024, 9, 30),
                    FetchedAtUtc = FixedNow.AddDays(-1).UtcDateTime
                }
            }
        });
        await context.SaveChangesAsync();
        var legacy = BuildLegacyPayload(
            financialData: """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"EUR"}""",
            incomeQuarterly: null);
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, BuildQuarterlyOiTimeseries("EUR", 10m, 20m, 30m, 40m));
        var yahooService = CreateService(
            coordinator,
            new StubYahooSessionService(),
            new ListLogger<YahooFundamentalsService>(),
            new FixedTimeProvider(FixedNow));
        var fundamentalsService = CreateFundamentalsService(context, yahooService);

        await fundamentalsService.RefreshFundamentalsAsync(79);
        var persisted = await ReloadSnapshotAsync(context);

        Assert.Equal("EUR", persisted.FinancialCurrency);
        Assert.Equal(100m, persisted.OperatingIncomeTtm);
        Assert.Equal(5, persisted.Periods.Count);
        var oldUsdPeriod = Assert.Single(persisted.Periods, x =>
            x.ReportedCurrency == "USD" && x.PeriodEndDate == new DateTime(2024, 9, 30));
        Assert.Equal(7m, oldUsdPeriod.OperatingIncome);
        Assert.Equal(4, persisted.Periods.Count(x =>
            x.ReportedCurrency == "EUR" && x.OperatingIncome.HasValue));
    }

    [Fact]
    public async Task Refresh_FinancialCurrencyChangeWithoutNewOi_ClearsStaleOiTtmAndKeepsStoredPeriods()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(79, "STX"));
        context.FundamentalsSnapshots.Add(new CompanyFundamentalsSnapshot
        {
            StockId = 79,
            SourceSymbol = "STX",
            MarketCap = 1000m,
            TotalDebt = 111m,
            OperatingIncomeTtm = 55m,
            QuoteCurrency = "USD",
            FinancialCurrency = "USD",
            Currency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = new DateTime(2026, 9, 30),
            FetchedAtUtc = FixedNow.AddDays(-1).UtcDateTime,
            Periods =
            {
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 9, 30),
                    ReportedCurrency = "USD",
                    OperatingIncome = 5m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 9, 30),
                    FetchedAtUtc = FixedNow.AddDays(-1).UtcDateTime
                }
            }
        });
        await context.SaveChangesAsync();
        var legacy = BuildLegacyPayload(
            financialData: """{"totalDebt":{"raw":111},"totalCash":{"raw":50},"financialCurrency":"EUR"}""",
            incomeQuarterly: null);
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, legacy);
        coordinator.Enqueue(HttpStatusCode.OK, """{"timeseries":{"result":[],"error":null}}""");
        var yahooService = CreateService(
            coordinator,
            new StubYahooSessionService(),
            new ListLogger<YahooFundamentalsService>(),
            new FixedTimeProvider(FixedNow));
        var fundamentalsService = CreateFundamentalsService(context, yahooService);

        await fundamentalsService.RefreshFundamentalsAsync(79);
        var persisted = await ReloadSnapshotAsync(context);

        Assert.Equal("EUR", persisted.FinancialCurrency);
        Assert.Null(persisted.OperatingIncomeTtm);
        var period = Assert.Single(persisted.Periods);
        Assert.Equal("USD", period.ReportedCurrency);
        Assert.Equal(5m, period.OperatingIncome);
    }

    [Fact]
    public async Task Refresh_TimeseriesWithoutOi_PreservesStoredOiTtmAndPeriodOperatingIncome()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(79, "STX"));
        context.FundamentalsSnapshots.Add(new CompanyFundamentalsSnapshot
        {
            StockId = 79,
            SourceSymbol = "STX",
            MarketCap = 1000m,
            TotalDebt = 111m,
            OperatingIncomeTtm = 25m,
            QuoteCurrency = "USD",
            FinancialCurrency = "USD",
            Currency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = new DateTime(2026, 9, 30),
            FetchedAtUtc = FixedNow.AddDays(-1).UtcDateTime,
            Periods =
            {
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 9, 30),
                    ReportedCurrency = "USD",
                    Revenue = 40m,
                    OperatingIncome = 5m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 9, 30),
                    FetchedAtUtc = FixedNow.AddDays(-1).UtcDateTime
                }
            }
        });
        await context.SaveChangesAsync();
        var income = BuildIncomeModule(
            "USD",
            new IncomeQuarter("2026-09-30", Revenue: 45m, NetIncome: 4m, Ebitda: 6m));
        var timeseries = Timeseries(
            TimeseriesItem("quarterlyTotalAssets", OiEntry("2026-09-30", "3M", "USD", "700")),
            "{\"meta\":{\"type\":[\"quarterlyOperatingIncome\"]}}");
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: income));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var yahooService = CreateService(
            coordinator,
            new StubYahooSessionService(),
            new ListLogger<YahooFundamentalsService>(),
            new FixedTimeProvider(FixedNow));
        var fundamentalsService = CreateFundamentalsService(context, yahooService);

        await fundamentalsService.RefreshFundamentalsAsync(79);
        var persisted = await ReloadSnapshotAsync(context);

        Assert.Equal(25m, persisted.OperatingIncomeTtm);
        var period = Assert.Single(persisted.Periods);
        Assert.Equal(5m, period.OperatingIncome);
        Assert.Equal(45m, period.Revenue);
        Assert.Equal(700m, period.TotalAssets);
        Assert.Equal("USD", period.ReportedCurrency);
    }

    [Fact]
    public async Task Refresh_DuplicateStoredPeriods_AreAllUpdatedWithTimeseriesOperatingIncome()
    {
        await using var context = CreateContext();
        context.Stocks.Add(CreateStock(79, "STX"));
        context.FundamentalsSnapshots.Add(new CompanyFundamentalsSnapshot
        {
            StockId = 79,
            SourceSymbol = "STX",
            MarketCap = 1000m,
            TotalDebt = 111m,
            OperatingIncomeTtm = 25m,
            QuoteCurrency = "USD",
            FinancialCurrency = "USD",
            Currency = "USD",
            Source = "Yahoo Finance",
            AsOfDate = new DateTime(2026, 9, 30),
            FetchedAtUtc = FixedNow.AddDays(-1).UtcDateTime,
            Periods =
            {
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 9, 30),
                    ReportedCurrency = "USD",
                    OperatingIncome = 1m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 9, 30),
                    FetchedAtUtc = FixedNow.AddDays(-1).UtcDateTime
                },
                new FinancialPeriod
                {
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 9, 30),
                    ReportedCurrency = "USD",
                    OperatingIncome = 2m,
                    Source = "Yahoo Finance",
                    AsOfDate = new DateTime(2026, 9, 30),
                    FetchedAtUtc = FixedNow.AddDays(-1).UtcDateTime
                }
            }
        });
        await context.SaveChangesAsync();
        var timeseries = Timeseries(
            TimeseriesItem("quarterlyOperatingIncome", OiEntry("2026-09-30", "3M", "USD", "50")));
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, BuildLegacyPayload(incomeQuarterly: null));
        coordinator.Enqueue(HttpStatusCode.OK, timeseries);
        var yahooService = CreateService(
            coordinator,
            new StubYahooSessionService(),
            new ListLogger<YahooFundamentalsService>(),
            new FixedTimeProvider(FixedNow));
        var fundamentalsService = CreateFundamentalsService(context, yahooService);

        await fundamentalsService.RefreshFundamentalsAsync(79);
        var persisted = await ReloadSnapshotAsync(context);

        Assert.Equal(2, persisted.Periods.Count);
        Assert.All(persisted.Periods, period =>
        {
            Assert.Equal("USD", period.ReportedCurrency);
            Assert.Equal(50m, period.OperatingIncome);
        });
    }

    private sealed record IncomeQuarter(
        string EndDate,
        decimal? Revenue = null,
        decimal? NetIncome = null,
        decimal? Ebitda = null,
        decimal? OperatingIncome = null,
        int? FiscalYear = null,
        int? FiscalQuarter = null);

    private static string BuildQuarterlyOiTimeseries(string currency, params decimal?[] values)
    {
        var entries = new string[FourQuarterDates.Length];
        for (var index = 0; index < FourQuarterDates.Length; index++)
        {
            var value = index < values.Length ? values[index] : null;
            var raw = value.HasValue
                ? value.Value.ToString(CultureInfo.InvariantCulture)
                : "null";
            entries[index] = OiEntry(FourQuarterDates[index], "3M", currency, raw);
        }

        return Timeseries(TimeseriesItem("quarterlyOperatingIncome", entries));
    }

    private static string Timeseries(params string[] items) =>
        "{\"timeseries\":{\"error\":null,\"result\":[" + string.Join(",", items) + "]}}";

    private static string TimeseriesItem(string typeName, params string[] entries) =>
        "{\"meta\":{\"type\":[\"" + typeName + "\"]},\"" + typeName + "\":[" +
        string.Join(",", entries) + "]}";

    private static string TimeseriesItemWithTimestamps(
        string typeName,
        IEnumerable<long> timestamps,
        params string[] entries) =>
        "{\"meta\":{\"type\":[\"" + typeName + "\"]},\"timestamp\":[" +
        string.Join(",", timestamps.Select(x => x.ToString(CultureInfo.InvariantCulture))) + "],\"" +
        typeName + "\":[" + string.Join(",", entries) + "]}";

    private static string OiEntry(
        string asOfDate,
        string periodType,
        string? currency,
        string rawValue)
    {
        var fields = new List<string>
        {
            $"\"asOfDate\":\"{asOfDate}\"",
            $"\"periodType\":\"{periodType}\""
        };
        if (currency is not null)
        {
            fields.Add($"\"currencyCode\":\"{currency}\"");
        }

        fields.Add($"\"reportedValue\":{{\"raw\":{rawValue}}}");
        return "{" + string.Join(",", fields) + "}";
    }

    private static string BuildLegacyPayload(
        string summaryDetail = DefaultSummaryDetail,
        string? financialData = DefaultFinancialData,
        string? defaultKeyStatistics = DefaultKeyStatistics,
        string? incomeQuarterly = null,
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

    private static string BuildIncomeModule(string? currency, params IncomeQuarter[] quarters)
    {
        var entries = quarters.Select(quarter =>
        {
            var fields = new List<string> { $"\"endDate\":\"{quarter.EndDate}\"" };
            if (currency is not null)
            {
                fields.Add($"\"currencyCode\":\"{currency}\"");
            }

            AddDecimalField(fields, "totalRevenue", quarter.Revenue);
            AddDecimalField(fields, "netIncome", quarter.NetIncome);
            AddDecimalField(fields, "ebitda", quarter.Ebitda);
            AddDecimalField(fields, "operatingIncome", quarter.OperatingIncome);
            if (quarter.FiscalYear.HasValue)
            {
                fields.Add($"\"fiscalYear\":{quarter.FiscalYear.Value}");
            }

            if (quarter.FiscalQuarter.HasValue)
            {
                fields.Add($"\"fiscalQuarter\":{quarter.FiscalQuarter.Value}");
            }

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

    private static YahooFundamentalsService CreateService(
        StubYahooRequestCoordinator coordinator,
        ListLogger<YahooFundamentalsService> logger,
        TimeProvider timeProvider) =>
        CreateService(coordinator, new StubYahooSessionService(), logger, timeProvider);

    private static YahooFundamentalsService CreateService(
        StubYahooRequestCoordinator coordinator,
        StubYahooSessionService sessions,
        ListLogger<YahooFundamentalsService> logger,
        TimeProvider timeProvider) =>
        new(coordinator, sessions, logger, timeProvider);

    private static FundamentalsService CreateFundamentalsService(
        AppDbContext context,
        IYahooFundamentalsService yahooService) =>
        new(
            context,
            yahooService,
            Options.Create(new YahooFinanceOptions
            {
                FundamentalsCacheDuration = TimeSpan.FromHours(24),
                EarningsCacheDuration = TimeSpan.FromHours(6)
            }),
            new FixedTimeProvider(FixedNow),
            NullLogger<FundamentalsService>.Instance);

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new AppDbContext(options);
    }

    private static Task<CompanyFundamentalsSnapshot> ReloadSnapshotAsync(AppDbContext context) =>
        context.FundamentalsSnapshots
            .AsNoTracking()
            .Include(x => x.Periods)
            .SingleAsync(x => x.StockId == 79);

    private static Stock CreateStock(int id, string ticker) =>
        new()
        {
            Id = id,
            Ticker = ticker,
            Exchange = StockExchanges.Nyse,
            Name = ticker,
            CommonName = ticker
        };

    private sealed class StubYahooRequestCoordinator : IYahooRequestCoordinator
    {
        private readonly Queue<StubReply> _replies = new();

        public List<YahooRequest> Requests { get; } = [];

        public void Enqueue(HttpStatusCode statusCode, string content) =>
            _replies.Enqueue(new StubReply(new YahooHttpResponse(statusCode, content), null));

        public Task<YahooHttpResponse> GetAsync(
            string url,
            string requestLabel,
            YahooRequestExecutionOptions executionOptions,
            CancellationToken cancellationToken = default,
            IReadOnlyDictionary<string, string>? additionalHeaders = null)
        {
            Requests.Add(new YahooRequest(url, requestLabel));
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

    private sealed record YahooRequest(string Url, string RequestLabel);

    private sealed class StubYahooSessionService : IYahooSessionService
    {
        public Task<YahooSessionAcquisitionResult> GetSessionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(YahooSessionAcquisitionResult.Success(new YahooSession(
                "A1=sessionCookie",
                "crumb",
                DateTimeOffset.UtcNow.AddMinutes(20))));

        public Task InvalidateSessionAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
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
