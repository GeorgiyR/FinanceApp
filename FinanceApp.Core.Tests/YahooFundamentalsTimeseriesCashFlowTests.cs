using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FinanceApp.Core.Tests;

public class YahooFundamentalsTimeseriesCashFlowTests
{
    [Fact]
    public void Parser_AnnualCashFlow_ParsesOcfCapexAndFreeCashFlow()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["AAPL"], "type": ["annualOperatingCashFlow"] },
                    "timestamp": [1790726400],
                    "annualOperatingCashFlow": [
                      { "dataId": 26014, "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 145097000000, "fmt": "145.10B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["AAPL"], "type": ["annualCapitalExpenditure"] },
                    "timestamp": [1790726400],
                    "annualCapitalExpenditure": [
                      { "dataId": 26005, "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": -9041000000, "fmt": "-9.04B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["AAPL"], "type": ["annualFreeCashFlow"] },
                    "timestamp": [1790726400],
                    "annualFreeCashFlow": [
                      { "dataId": 26185, "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 136056000000, "fmt": "136.06B" } }
                    ]
                  }
                ]
              }
            }
            """;
        var logger = new ListLogger();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "AAPL", logger);

        var period = Assert.Single(parsed.Periods);
        Assert.Equal(PeriodType.Annual, period.PeriodType);
        Assert.Equal(new DateTime(2026, 9, 30), period.PeriodEndDate);
        Assert.Equal("USD", period.Currency);
        Assert.Equal(145097000000m, period.OperatingCashFlow);
        Assert.Equal(-9041000000m, period.CapitalExpenditures);
        Assert.Equal(136056000000m, period.FreeCashFlow);
        Assert.Null(period.TotalAssets);
        Assert.Null(period.TotalLiabilities);
        Assert.Null(period.TotalDebt);
        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, parsed.Status);
    }

    [Fact]
    public void Parser_QuarterlyCashFlow_ParsesOcfCapexAndFreeCashFlow()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["AAPL"], "type": ["quarterlyOperatingCashFlow"] },
                    "timestamp": [1790726400],
                    "quarterlyOperatingCashFlow": [
                      { "dataId": 26014, "asOfDate": "2026-09-30", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 28101000000, "fmt": "28.10B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["AAPL"], "type": ["quarterlyCapitalExpenditure"] },
                    "timestamp": [1790726400],
                    "quarterlyCapitalExpenditure": [
                      { "dataId": 26005, "asOfDate": "2026-09-30", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": -2242000000, "fmt": "-2.24B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["AAPL"], "type": ["quarterlyFreeCashFlow"] },
                    "timestamp": [1790726400],
                    "quarterlyFreeCashFlow": [
                      { "dataId": 26185, "asOfDate": "2026-09-30", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 25859000000, "fmt": "25.86B" } }
                    ]
                  }
                ]
              }
            }
            """;

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "AAPL", new ListLogger());

        var period = Assert.Single(parsed.Periods);
        Assert.Equal(PeriodType.Quarterly, period.PeriodType);
        Assert.Equal(new DateTime(2026, 9, 30), period.PeriodEndDate);
        Assert.Equal("USD", period.Currency);
        Assert.Equal(28101000000m, period.OperatingCashFlow);
        Assert.Equal(-2242000000m, period.CapitalExpenditures);
        Assert.Equal(25859000000m, period.FreeCashFlow);
        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, parsed.Status);
    }

    [Fact]
    public void Parser_MissingCapex_LeavesCapexNullAndParsesOtherCashFlowFields()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualOperatingCashFlow"] },
                    "annualOperatingCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 500 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualFreeCashFlow"] },
                    "annualFreeCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 450 } }
                    ]
                  }
                ]
              }
            }
            """;

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", new ListLogger());

        var period = Assert.Single(parsed.Periods);
        Assert.Equal(500m, period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Equal(450m, period.FreeCashFlow);
    }

    [Fact]
    public void Parser_MissingOcf_LeavesOcfNullAndParsesOtherCashFlowFields()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualCapitalExpenditure"] },
                    "annualCapitalExpenditure": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": -50 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualFreeCashFlow"] },
                    "annualFreeCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 450 } }
                    ]
                  }
                ]
              }
            }
            """;

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", new ListLogger());

        var period = Assert.Single(parsed.Periods);
        Assert.Null(period.OperatingCashFlow);
        Assert.Equal(-50m, period.CapitalExpenditures);
        Assert.Equal(450m, period.FreeCashFlow);
    }

    [Fact]
    public void Parser_MissingDirectFreeCashFlow_LeavesFcfNullAndDoesNotCalculateIt()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualOperatingCashFlow"] },
                    "annualOperatingCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 500 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualCapitalExpenditure"] },
                    "annualCapitalExpenditure": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": -50 } }
                    ]
                  }
                ]
              }
            }
            """;

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", new ListLogger());

        var period = Assert.Single(parsed.Periods);
        Assert.Equal(500m, period.OperatingCashFlow);
        Assert.Equal(-50m, period.CapitalExpenditures);
        Assert.Null(period.FreeCashFlow);
    }

    [Fact]
    public void Parser_JpmLikeResponse_AllowsMissingCapexArraysAndReadsOcfAndDirectFcf()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["JPM"], "type": ["annualOperatingCashFlow"] },
                    "timestamp": [1767139200],
                    "annualOperatingCashFlow": [
                      { "dataId": 26014, "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": -1.47782E11, "fmt": "-147.78B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["JPM"], "type": ["quarterlyOperatingCashFlow"] },
                    "timestamp": [1790726400],
                    "quarterlyOperatingCashFlow": [
                      { "dataId": 26014, "asOfDate": "2026-09-30", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 3.3161E10, "fmt": "33.16B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["JPM"], "type": ["annualFreeCashFlow"] },
                    "timestamp": [1767139200],
                    "annualFreeCashFlow": [
                      { "dataId": 26185, "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": -1.47782E11, "fmt": "-147.78B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["JPM"], "type": ["quarterlyFreeCashFlow"] },
                    "timestamp": [1790726400],
                    "quarterlyFreeCashFlow": [
                      { "dataId": 26185, "asOfDate": "2026-09-30", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 3.3161E10, "fmt": "33.16B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["JPM"], "type": ["annualCapitalExpenditure"] }
                  },
                  {
                    "meta": { "symbol": ["JPM"], "type": ["quarterlyCapitalExpenditure"] }
                  }
                ]
              }
            }
            """;

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "JPM", new ListLogger());

        Assert.Equal(YahooFundamentalsModuleStatus.PartialData, parsed.Status);
        Assert.Equal(2, parsed.Periods.Count);

        var annual = Assert.Single(parsed.Periods, x => x.PeriodType == PeriodType.Annual);
        Assert.Equal(new DateTime(2025, 12, 31), annual.PeriodEndDate);
        Assert.Equal(-147782000000m, annual.OperatingCashFlow);
        Assert.Null(annual.CapitalExpenditures);
        Assert.Equal(-147782000000m, annual.FreeCashFlow);

        var quarterly = Assert.Single(parsed.Periods, x => x.PeriodType == PeriodType.Quarterly);
        Assert.Equal(new DateTime(2026, 9, 30), quarterly.PeriodEndDate);
        Assert.Equal(33161000000m, quarterly.OperatingCashFlow);
        Assert.Null(quarterly.CapitalExpenditures);
        Assert.Equal(33161000000m, quarterly.FreeCashFlow);
    }

    [Fact]
    public void Parser_SapLikeResponse_PreservesEurCurrencyAndCashFlowValues()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["SAP"], "type": ["annualOperatingCashFlow"] },
                    "timestamp": [1767139200],
                    "annualOperatingCashFlow": [
                      { "dataId": 26014, "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "EUR", "reportedValue": { "raw": 9.156E9, "fmt": "9.16B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["SAP"], "type": ["annualCapitalExpenditure"] },
                    "timestamp": [1767139200],
                    "annualCapitalExpenditure": [
                      { "dataId": 26005, "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "EUR", "reportedValue": { "raw": -7.39E8, "fmt": "-739.00M" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["SAP"], "type": ["annualFreeCashFlow"] },
                    "timestamp": [1767139200],
                    "annualFreeCashFlow": [
                      { "dataId": 26185, "asOfDate": "2025-12-31", "periodType": "12M", "currencyCode": "EUR", "reportedValue": { "raw": 8.417E9, "fmt": "8.42B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["SAP"], "type": ["quarterlyOperatingCashFlow"] },
                    "timestamp": [1790726400],
                    "quarterlyOperatingCashFlow": [
                      { "dataId": 26014, "asOfDate": "2026-09-30", "periodType": "3M", "currencyCode": "EUR", "reportedValue": { "raw": 1.92E9, "fmt": "1.92B" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["SAP"], "type": ["quarterlyCapitalExpenditure"] },
                    "timestamp": [1790726400],
                    "quarterlyCapitalExpenditure": [
                      { "dataId": 26005, "asOfDate": "2026-09-30", "periodType": "3M", "currencyCode": "EUR", "reportedValue": { "raw": -1.67E8, "fmt": "-167.00M" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["SAP"], "type": ["quarterlyFreeCashFlow"] },
                    "timestamp": [1790726400],
                    "quarterlyFreeCashFlow": [
                      { "dataId": 26185, "asOfDate": "2026-09-30", "periodType": "3M", "currencyCode": "EUR", "reportedValue": { "raw": 1.753E9, "fmt": "1.75B" } }
                    ]
                  }
                ]
              }
            }
            """;

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "SAP", new ListLogger());

        Assert.Equal(2, parsed.Periods.Count);
        Assert.All(parsed.Periods, period => Assert.Equal("EUR", period.Currency));

        var annual = Assert.Single(parsed.Periods, x => x.PeriodType == PeriodType.Annual);
        Assert.Equal(9156000000m, annual.OperatingCashFlow);
        Assert.Equal(-739000000m, annual.CapitalExpenditures);
        Assert.Equal(8417000000m, annual.FreeCashFlow);

        var quarterly = Assert.Single(parsed.Periods, x => x.PeriodType == PeriodType.Quarterly);
        Assert.Equal(1920000000m, quarterly.OperatingCashFlow);
        Assert.Equal(-167000000m, quarterly.CapitalExpenditures);
        Assert.Equal(1753000000m, quarterly.FreeCashFlow);
    }

    [Fact]
    public void Parser_CashFlowCurrencyConflict_DiscardsCashFlowButPreservesBalanceSheet()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualTotalAssets"] },
                    "annualTotalAssets": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 1000 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualTotalLiabilitiesNetMinorityInterest"] },
                    "annualTotalLiabilitiesNetMinorityInterest": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 400 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualOperatingCashFlow"] },
                    "annualOperatingCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 100 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualCapitalExpenditure"] },
                    "annualCapitalExpenditure": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "EUR", "reportedValue": { "raw": -20 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualFreeCashFlow"] },
                    "annualFreeCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 80 } }
                    ]
                  }
                ]
              }
            }
            """;
        var logger = new ListLogger();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        var period = Assert.Single(parsed.Periods);
        Assert.Equal("USD", period.Currency);
        Assert.Equal(1000m, period.TotalAssets);
        Assert.Equal(400m, period.TotalLiabilities);
        Assert.Null(period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Null(period.FreeCashFlow);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, parsed.Status);
        Assert.Contains(logger.Messages, x => x.Contains("conflicting currencies", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, x => x.Contains("cash flow values are ignored", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_CashFlowCurrencyDiffersFromBalance_DiscardsCashFlowAndPreservesBalanceSheetRegardlessOfOrder()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualOperatingCashFlow"] },
                    "annualOperatingCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "EUR", "reportedValue": { "raw": 100 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualCapitalExpenditure"] },
                    "annualCapitalExpenditure": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "EUR", "reportedValue": { "raw": -20 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualFreeCashFlow"] },
                    "annualFreeCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "EUR", "reportedValue": { "raw": 80 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualTotalAssets"] },
                    "annualTotalAssets": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 1000 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualTotalLiabilitiesNetMinorityInterest"] },
                    "annualTotalLiabilitiesNetMinorityInterest": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 400 } }
                    ]
                  }
                ]
              }
            }
            """;
        var logger = new ListLogger();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        var period = Assert.Single(parsed.Periods);
        Assert.Equal("USD", period.Currency);
        Assert.Equal(1000m, period.TotalAssets);
        Assert.Equal(400m, period.TotalLiabilities);
        Assert.Null(period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Null(period.FreeCashFlow);
        Assert.Equal(YahooFundamentalsModuleStatus.Available, parsed.Status);
        Assert.Contains(logger.Messages, x => x.Contains("conflicting currencies", StringComparison.Ordinal));
    }

    [Fact]
    public void Parser_AnnualAndQuarterlyOnSameDate_RemainSeparatePeriods()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["MSFT"], "type": ["annualOperatingCashFlow"] },
                    "annualOperatingCashFlow": [
                      { "asOfDate": "2026-06-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 182935000000 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["MSFT"], "type": ["annualCapitalExpenditure"] },
                    "annualCapitalExpenditure": [
                      { "asOfDate": "2026-06-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": -115948000000 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["MSFT"], "type": ["annualFreeCashFlow"] },
                    "annualFreeCashFlow": [
                      { "asOfDate": "2026-06-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 66987000000 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["MSFT"], "type": ["quarterlyOperatingCashFlow"] },
                    "quarterlyOperatingCashFlow": [
                      { "asOfDate": "2026-06-30", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 55441000000 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["MSFT"], "type": ["quarterlyCapitalExpenditure"] },
                    "quarterlyCapitalExpenditure": [
                      { "asOfDate": "2026-06-30", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": -35802000000 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["MSFT"], "type": ["quarterlyFreeCashFlow"] },
                    "quarterlyFreeCashFlow": [
                      { "asOfDate": "2026-06-30", "periodType": "3M", "currencyCode": "USD", "reportedValue": { "raw": 19639000000 } }
                    ]
                  }
                ]
              }
            }
            """;

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "MSFT", new ListLogger());

        Assert.Equal(2, parsed.Periods.Count);

        var annual = Assert.Single(parsed.Periods, x => x.PeriodType == PeriodType.Annual);
        Assert.Equal(new DateTime(2026, 6, 30), annual.PeriodEndDate);
        Assert.Equal(182935000000m, annual.OperatingCashFlow);
        Assert.Equal(-115948000000m, annual.CapitalExpenditures);
        Assert.Equal(66987000000m, annual.FreeCashFlow);

        var quarterly = Assert.Single(parsed.Periods, x => x.PeriodType == PeriodType.Quarterly);
        Assert.Equal(new DateTime(2026, 6, 30), quarterly.PeriodEndDate);
        Assert.Equal(55441000000m, quarterly.OperatingCashFlow);
        Assert.Equal(-35802000000m, quarterly.CapitalExpenditures);
        Assert.Equal(19639000000m, quarterly.FreeCashFlow);
    }

    [Fact]
    public void Parser_ExponentNotation_ParsesCashFlowRawValues()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["AAPL"], "type": ["annualOperatingCashFlow"] },
                    "annualOperatingCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 1.45097E11 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["AAPL"], "type": ["annualCapitalExpenditure"] },
                    "annualCapitalExpenditure": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": -9.041E9 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["AAPL"], "type": ["annualFreeCashFlow"] },
                    "annualFreeCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 1.36056E11 } }
                    ]
                  }
                ]
              }
            }
            """;

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "AAPL", new ListLogger());

        var period = Assert.Single(parsed.Periods);
        Assert.Equal(145097000000m, period.OperatingCashFlow);
        Assert.Equal(-9041000000m, period.CapitalExpenditures);
        Assert.Equal(136056000000m, period.FreeCashFlow);
    }

    [Fact]
    public void Parser_InvalidCashFlowValue_DoesNotBreakOtherIndicatorsAndLogsDiagnostic()
    {
        const string payload =
            """
            {
              "timeseries": {
                "error": null,
                "result": [
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualOperatingCashFlow"] },
                    "annualOperatingCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 100 } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualCapitalExpenditure"] },
                    "annualCapitalExpenditure": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": "not-a-number" } }
                    ]
                  },
                  {
                    "meta": { "symbol": ["TEST"], "type": ["annualFreeCashFlow"] },
                    "annualFreeCashFlow": [
                      { "asOfDate": "2026-09-30", "periodType": "12M", "currencyCode": "USD", "reportedValue": { "raw": 80 } }
                    ]
                  }
                ]
              }
            }
            """;
        var logger = new ListLogger();

        var parsed = YahooFundamentalsTimeseriesParser.Parse(payload, "TEST", logger);

        var period = Assert.Single(parsed.Periods);
        Assert.Equal(100m, period.OperatingCashFlow);
        Assert.Null(period.CapitalExpenditures);
        Assert.Equal(80m, period.FreeCashFlow);
        Assert.Contains(logger.Messages, x => x.Contains("non-numeric reportedValue.raw", StringComparison.Ordinal));
    }

    [Fact]
    public void RequestedTypesCsv_ContainsAllBalanceSheetAndCashFlowTypes()
    {
        var types = YahooFundamentalsTimeseries.RequestedTypesCsv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(16, types.Length);
        Assert.Equal(types.Length, types.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("annualTotalAssets", types);
        Assert.Contains("quarterlyTotalAssets", types);
        Assert.Contains("annualTotalLiabilitiesNetMinorityInterest", types);
        Assert.Contains("quarterlyTotalLiabilitiesNetMinorityInterest", types);
        Assert.Contains("annualTotalDebt", types);
        Assert.Contains("quarterlyTotalDebt", types);
        Assert.Contains("annualOperatingCashFlow", types);
        Assert.Contains("quarterlyOperatingCashFlow", types);
        Assert.Contains("annualCapitalExpenditure", types);
        Assert.Contains("quarterlyCapitalExpenditure", types);
        Assert.Contains("annualFreeCashFlow", types);
        Assert.Contains("quarterlyFreeCashFlow", types);
        Assert.Contains("annualOperatingIncome", types);
        Assert.Contains("quarterlyOperatingIncome", types);
        Assert.Contains("annualNormalizedEBITDA", types);
        Assert.Contains("quarterlyNormalizedEBITDA", types);
        Assert.DoesNotContain("trailingOperatingIncome", types);
        Assert.DoesNotContain("annualEBITDA", types);
        Assert.DoesNotContain("quarterlyEBITDA", types);
        Assert.DoesNotContain("trailingEBITDA", types);
    }

    private sealed class ListLogger : ILogger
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
