using System.Text.Json;
using System.Text.Json.Serialization;
using FinanceApp.API.Controllers;
using FinanceApp.API.Models;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceApp.Core.Tests;

public class FundamentalsControllerCashFlowTests
{
    [Fact]
    public async Task Get_MapsCashFlowComponentsCurrenciesNullsAndZeros()
    {
        await using var context = CreateContext();
        var snapshot = new CompanyFundamentalsSnapshot
        {
            Id = 10,
            StockId = 7,
            SourceSymbol = "AAPL",
            MarketCap = 2_500_000_000_000m,
            FreeCashFlowTtm = 55m,
            Currency = "USD",
            Periods =
            [
                new FinancialPeriod
                {
                    Id = 101,
                    PeriodType = PeriodType.Annual,
                    PeriodEndDate = new DateTime(2026, 9, 30),
                    ReportedCurrency = "USD",
                    Revenue = 1_000m,
                    OperatingIncome = 200m,
                    NetIncome = 150m,
                    Ebitda = 250m,
                    OperatingCashFlow = 100m,
                    CapitalExpenditures = -30m,
                    FreeCashFlow = 55m
                },
                new FinancialPeriod
                {
                    Id = 102,
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 6, 30),
                    ReportedCurrency = "EUR",
                    Revenue = 0m,
                    OperatingCashFlow = 0m,
                    CapitalExpenditures = null,
                    FreeCashFlow = 0m
                }
            ]
        };
        var controller = new FundamentalsController(
            new StubFundamentalsService(FundamentalsResult.FromSnapshot(snapshot, FundamentalsState.Fresh)),
            context);

        var result = await controller.Get(7, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<FundamentalsResponse>(ok.Value);
        Assert.NotNull(response.Snapshot);
        Assert.Equal(55m, response.Snapshot.FreeCashFlowTtm);
        Assert.Equal("USD", response.Snapshot.Currency);

        var annual = Assert.Single(response.Periods, x => x.PeriodType == "Annual");
        Assert.Equal("USD", annual.ReportedCurrency);
        Assert.Equal(100m, annual.OperatingCashFlow);
        Assert.Equal(-30m, annual.CapitalExpenditures);
        Assert.Equal(55m, annual.FreeCashFlow);
        Assert.NotEqual(annual.OperatingCashFlow + annual.CapitalExpenditures, annual.FreeCashFlow);

        var quarterly = Assert.Single(response.Periods, x => x.PeriodType == "Quarterly");
        Assert.Equal("EUR", quarterly.ReportedCurrency);
        Assert.Equal(0m, quarterly.OperatingCashFlow);
        Assert.Null(quarterly.CapitalExpenditures);
        Assert.Equal(0m, quarterly.FreeCashFlow);
    }

    [Fact]
    public async Task Get_SerializesCashFlowFieldsWithExpectedJsonContract()
    {
        await using var context = CreateContext();
        var snapshot = new CompanyFundamentalsSnapshot
        {
            Id = 11,
            StockId = 8,
            SourceSymbol = "SAP",
            FreeCashFlowTtm = 70m,
            Currency = "EUR",
            Periods =
            [
                new FinancialPeriod
                {
                    Id = 201,
                    PeriodType = PeriodType.Quarterly,
                    PeriodEndDate = new DateTime(2026, 6, 30),
                    ReportedCurrency = "EUR",
                    OperatingCashFlow = 100m,
                    CapitalExpenditures = -30m,
                    FreeCashFlow = 70m
                },
                new FinancialPeriod
                {
                    Id = 202,
                    PeriodType = PeriodType.Annual,
                    PeriodEndDate = new DateTime(2025, 12, 31),
                    ReportedCurrency = "EUR",
                    OperatingCashFlow = 0m,
                    CapitalExpenditures = null,
                    FreeCashFlow = 0m
                }
            ]
        };
        var controller = new FundamentalsController(
            new StubFundamentalsService(FundamentalsResult.FromSnapshot(snapshot, FundamentalsState.Fresh)),
            context);

        var result = await controller.Get(8, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var response = Assert.IsType<FundamentalsResponse>(ok.Value);

        var json = JsonSerializer.Serialize(response, CreateMvcJsonOptions());
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var jsonSnapshot = root.GetProperty("snapshot");
        Assert.Equal(70m, jsonSnapshot.GetProperty("freeCashFlowTtm").GetDecimal());
        Assert.Equal("EUR", jsonSnapshot.GetProperty("currency").GetString());

        var periods = root.GetProperty("periods");
        Assert.Equal(2, periods.GetArrayLength());

        var first = periods[0];
        Assert.Equal(100m, first.GetProperty("operatingCashFlow").GetDecimal());
        Assert.Equal(-30m, first.GetProperty("capitalExpenditures").GetDecimal());
        Assert.Equal(70m, first.GetProperty("freeCashFlow").GetDecimal());
        Assert.Equal("EUR", first.GetProperty("reportedCurrency").GetString());

        var second = periods[1];
        Assert.Equal(0m, second.GetProperty("operatingCashFlow").GetDecimal());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("capitalExpenditures").ValueKind);
        Assert.Equal(0m, second.GetProperty("freeCashFlow").GetDecimal());
        Assert.Equal("EUR", second.GetProperty("reportedCurrency").GetString());
    }

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;

        return new AppDbContext(options);
    }

    private static JsonSerializerOptions CreateMvcJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            ReferenceHandler = ReferenceHandler.IgnoreCycles
        };
        return options;
    }

    private sealed class StubFundamentalsService(FundamentalsResult result) : IFundamentalsService
    {
        public Task<FundamentalsResult> GetFundamentalsAsync(int stockId, CancellationToken ct = default) =>
            Task.FromResult(result);

        public Task<FundamentalsResult> RefreshFundamentalsAsync(int stockId, CancellationToken ct = default) =>
            Task.FromResult(result);
    }
}
