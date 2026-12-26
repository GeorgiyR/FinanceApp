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
                    { "endDate": { "raw": 1775001600 }, "totalRevenue": { "raw": 100 }, "netIncome": { "raw": 10 } }
                  ]
                },
                "balanceSheetHistoryQuarterly": {
                  "balanceSheetStatements": [
                    { "endDate": { "raw": 1775001600 }, "totalAssets": { "raw": 500 }, "totalLiab": { "raw": 200 } }
                  ]
                },
                "cashflowStatementQuarterly": {
                  "cashflowStatements": [
                    { "endDate": { "raw": 1775001600 }, "totalCashFromOperatingActivities": { "raw": 30 }, "capitalExpenditures": { "raw": -10 } }
                  ]
                },
                "earningsHistory": {
                  "history": [
                    {
                      "quarter": { "raw": 1775001600, "fmt": "1Q2026" },
                      "epsActual": { "raw": 1.0 },
                      "epsEstimate": { "raw": 0.9 },
                      "revenueEstimate": { "raw": 80 },
                      "revenueActual": { "raw": 90 }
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
                    { "endDate": { "raw": 1775001600 }, "totalRevenue": { "raw": 100 }, "netIncome": { "raw": 10 } }
                  ]
                },
                "earningsHistory": {
                  "history": [
                    { "quarter": { "raw": 1775001600, "fmt": "1Q2026" }, "epsActual": { "raw": 1.0 } }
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
        """{"incomeStatementHistory":[{"endDate":{"raw":1775001600},"totalRevenue":{"raw":100},"operatingIncome":{"raw":20},"netIncome":{"raw":10}}]}""";

    private const string DefaultBalanceQuarterlyModule =
        """{"balanceSheetStatements":[{"endDate":{"raw":1775001600},"totalAssets":{"raw":500},"totalLiab":{"raw":200}}]}""";

    private const string DefaultCashflowQuarterlyModule =
        """{"cashflowStatements":[{"endDate":{"raw":1775001600},"totalCashFromOperatingActivities":{"raw":30},"capitalExpenditures":{"raw":-10}}]}""";

    private const string DefaultEarningsHistoryModule =
        """{"history":[{"quarter":{"raw":1775001600,"fmt":"1Q2026"},"epsActual":{"raw":1.0},"epsEstimate":{"raw":0.9},"revenueEstimate":{"raw":80},"revenueActual":{"raw":90}}]}""";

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
        Assert.Equal(YahooFundamentalsModuleStatus.Available, result.ModuleReport.GetStatus("cashflowStatementQuarterly"));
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
        Assert.Equal(YahooFundamentalsModuleStatus.Missing, result.ModuleReport!.GetStatus("cashflowStatementQuarterly"));
        Assert.False(result.ModuleReport.HasCashFlowData);
        Assert.All(result.Snapshot!.Periods, period => Assert.Null(period.FreeCashFlow));
    }

    [Fact]
    public async Task GetFundamentalsAsync_DebtWithoutCash_IsPartialModuleButComplete()
    {
        var result = await GetFundamentalsAsync(BuildCorePayload(
            financialData: """{"totalDebt":{"raw":100}}"""));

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
            financialData: """{"totalCash":{"raw":50}}"""));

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
            """{"quoteSummary":{"result":[{"financialData":{"totalDebt":{"raw":987654}}}]}}""");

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
        var request = Assert.Single(coordinator.Requests);
        Assert.Contains("crumb=ab%2Bc%2F%3D%3D", request.Url);
        Assert.Contains("/quoteSummary/STX?", request.Url, StringComparison.Ordinal);
        Assert.Equal("A1=cookie123; B=2", request.Headers["Cookie"]);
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
        Assert.Equal(2, coordinator.Requests.Count);
        Assert.Equal(1, sessions.InvalidateCalls);
        Assert.Contains("crumb=oldCrumb", coordinator.Requests[0].Url);
        Assert.Contains("crumb=newCrumb", coordinator.Requests[1].Url);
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
        coordinator.Enqueue(HttpStatusCode.OK, """{"quoteSummary":{"result":[{"financialData":{"totalDebt":{"raw":987654}}}]}}""");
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

    private static async Task<YahooFundamentalsResult> GetFundamentalsAsync(string payload)
    {
        var coordinator = new StubYahooRequestCoordinator();
        coordinator.Enqueue(HttpStatusCode.OK, payload);
        var sessions = new StubYahooSessionService(
            YahooSessionAcquisitionResult.Success(new YahooSession("A1=sessionCookie", "crumb", DateTimeOffset.UtcNow.AddMinutes(20))));
        var service = CreateService(coordinator, sessions);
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
        string? calendarEvents = DefaultCalendarEventsModule)
    {
        var modules = new List<string>();
        AddModule(modules, "summaryDetail", summaryDetail);
        AddModule(modules, "financialData", financialData);
        AddModule(modules, "defaultKeyStatistics", defaultKeyStatistics);
        AddModule(modules, "incomeStatementHistoryQuarterly", incomeQuarterly);
        AddModule(modules, "balanceSheetHistoryQuarterly", balanceQuarterly);
        AddModule(modules, "cashflowStatementQuarterly", cashflowQuarterly);
        AddModule(modules, "earningsHistory", earningsHistory);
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

    private static YahooFundamentalsService CreateService(
        StubYahooRequestCoordinator coordinator,
        StubYahooSessionService sessionService,
        ILogger<YahooFundamentalsService>? logger = null)
    {
        return new YahooFundamentalsService(
            coordinator,
            sessionService,
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<YahooFundamentalsService>.Instance,
            TimeProvider.System);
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
                throw new InvalidOperationException("No response configured.");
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
