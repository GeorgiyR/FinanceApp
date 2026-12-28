using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace FinanceApp.Core.Tests;

public class FundamentalsCurrencySchemaTests
{
    private const string PreviousMigration = "20261227132534_AddCashFlowComponentsToFinancialPeriods";
    private const string CurrentMigration = "20261228164305_AddCurrencySplitToFundamentals";
    private const string DefaultConnectionString = "Server=example.invalid;Port=3306;Database=financeapp";

    [Fact]
    public void Model_ConfiguresCurrencySplitColumnsAsNullableVarchar8()
    {
        using var context = CreateMySqlContext();

        var snapshotEntity = context.Model.FindEntityType(typeof(CompanyFundamentalsSnapshot));
        Assert.NotNull(snapshotEntity);
        foreach (var propertyName in new[]
                 {
                     nameof(CompanyFundamentalsSnapshot.Currency),
                     nameof(CompanyFundamentalsSnapshot.QuoteCurrency),
                     nameof(CompanyFundamentalsSnapshot.FinancialCurrency)
                 })
        {
            var property = snapshotEntity!.FindProperty(propertyName);
            Assert.NotNull(property);
            Assert.True(property!.IsNullable);
            Assert.Equal(8, property.GetMaxLength());
            Assert.Equal("varchar(8)", property.GetColumnType());
            Assert.Null(property.GetDefaultValue());
            Assert.Null(property.GetDefaultValueSql());
        }

        var earningsEntity = context.Model.FindEntityType(typeof(EarningsEvent));
        Assert.NotNull(earningsEntity);
        var reportedCurrency = earningsEntity!.FindProperty(nameof(EarningsEvent.ReportedCurrency));
        Assert.NotNull(reportedCurrency);
        Assert.True(reportedCurrency!.IsNullable);
        Assert.Equal(8, reportedCurrency.GetMaxLength());
        Assert.Equal("varchar(8)", reportedCurrency.GetColumnType());
        Assert.Null(reportedCurrency.GetDefaultValue());
        Assert.Null(reportedCurrency.GetDefaultValueSql());

        var periodEntity = context.Model.FindEntityType(typeof(FinancialPeriod));
        Assert.NotNull(periodEntity);
        var periodReportedCurrency = periodEntity!.FindProperty(nameof(FinancialPeriod.ReportedCurrency));
        Assert.NotNull(periodReportedCurrency);
        Assert.True(periodReportedCurrency!.IsNullable);
        Assert.Equal(8, periodReportedCurrency.GetMaxLength());
        Assert.Equal("varchar(8)", periodReportedCurrency.GetColumnType());
    }

    [Fact]
    public void Migration_AddsNullableCurrencyColumnsWithoutBackfillOrSchemaChangesToPeriods()
    {
        using var context = CreateMySqlContext();
        var migrations = context.Database.GetMigrations().ToList();
        Assert.Contains(CurrentMigration, migrations);

        var migrator = context.GetService<IMigrator>();
        var script = migrator.GenerateScript(PreviousMigration, CurrentMigration);

        Assert.Contains("ALTER TABLE `FundamentalsSnapshots` ADD `FinancialCurrency` varchar(8)", script);
        Assert.Contains("ALTER TABLE `FundamentalsSnapshots` ADD `QuoteCurrency` varchar(8)", script);
        Assert.Contains("ALTER TABLE `EarningsEvents` ADD `ReportedCurrency` varchar(8)", script);
        Assert.DoesNotContain("FinancialPeriods", script);
        Assert.DoesNotContain("`Currency`", script);
        Assert.DoesNotContain("UPDATE", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DEFAULT", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DROP", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Migration_RollsBackByDroppingOnlyCurrencyColumns()
    {
        using var context = CreateMySqlContext();
        var migrator = context.GetService<IMigrator>();

        var script = migrator.GenerateScript(CurrentMigration, PreviousMigration);

        Assert.Contains("DROP COLUMN `FinancialCurrency`", script);
        Assert.Contains("DROP COLUMN `QuoteCurrency`", script);
        Assert.Contains("DROP COLUMN `ReportedCurrency`", script);
        Assert.DoesNotContain("FinancialPeriods", script);
    }

    [Fact]
    public async Task CurrencySplitFields_RoundTripThroughEfCore_WithoutBackfillingLegacyCurrency()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var fetchedAt = new DateTime(2026, 12, 28, 8, 0, 0, DateTimeKind.Utc);

        await using (var context = new AppDbContext(options))
        {
            context.Stocks.AddRange(
                new Stock
                {
                    Id = 1,
                    Ticker = "SAP",
                    Exchange = StockExchanges.Nyse,
                    Name = "SAP SE",
                    CommonName = "SAP"
                },
                new Stock
                {
                    Id = 2,
                    Ticker = "AAPL",
                    Exchange = StockExchanges.Nasdaq,
                    Name = "Apple",
                    CommonName = "Apple"
                });
            context.FundamentalsSnapshots.AddRange(
                new CompanyFundamentalsSnapshot
                {
                    StockId = 1,
                    SourceSymbol = "SAP",
                    Currency = "USD",
                    QuoteCurrency = "USD",
                    FinancialCurrency = "EUR",
                    FetchedAtUtc = fetchedAt
                },
                new CompanyFundamentalsSnapshot
                {
                    StockId = 2,
                    SourceSymbol = "AAPL",
                    Currency = "USD",
                    FetchedAtUtc = fetchedAt
                });
            await context.SaveChangesAsync();

            var sapSnapshotId = await context.FundamentalsSnapshots
                .Where(x => x.StockId == 1)
                .Select(x => x.Id)
                .SingleAsync();
            context.EarningsEvents.Add(new EarningsEvent
            {
                SnapshotId = sapSnapshotId,
                FiscalPeriod = "4Q2026",
                ReportDate = new DateTime(2026, 10, 28),
                ReportedCurrency = "EUR",
                RevenueReported = 9000000000m,
                FetchedAtUtc = fetchedAt
            });
            await context.SaveChangesAsync();
        }

        await using (var verifyContext = new AppDbContext(options))
        {
            var sap = await verifyContext.FundamentalsSnapshots.SingleAsync(x => x.StockId == 1);
            Assert.Equal("USD", sap.Currency);
            Assert.Equal("USD", sap.QuoteCurrency);
            Assert.Equal("EUR", sap.FinancialCurrency);

            var legacy = await verifyContext.FundamentalsSnapshots.SingleAsync(x => x.StockId == 2);
            Assert.Equal("USD", legacy.Currency);
            Assert.Null(legacy.QuoteCurrency);
            Assert.Null(legacy.FinancialCurrency);

            var earnings = await verifyContext.EarningsEvents.SingleAsync();
            Assert.Equal("EUR", earnings.ReportedCurrency);
            Assert.Equal(9000000000m, earnings.RevenueReported);
        }
    }

    private static AppDbContext CreateMySqlContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(
                Environment.GetEnvironmentVariable("FINANCEAPP_TEST_MYSQL_CONNECTION")
                    ?? DefaultConnectionString,
                new MariaDbServerVersion(new Version(10, 5, 23)))
            .Options;

        return new AppDbContext(options);
    }
}
