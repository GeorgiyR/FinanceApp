using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace FinanceApp.Core.Tests;

public class FinancialPeriodCashFlowPersistenceTests
{
    private const string PreviousMigration = "20261225083935_AddStockCommentHtml";
    private const string CurrentMigration = "20261227132534_AddCashFlowComponentsToFinancialPeriods";
    private const string DefaultConnectionString = "Server=example.invalid;Port=3306;Database=financeapp";

    [Fact]
    public void Model_ConfiguresCashFlowColumnsAsNullableDecimal28_2()
    {
        using var context = CreateMySqlContext();
        var entityType = context.Model.FindEntityType(typeof(FinancialPeriod));
        Assert.NotNull(entityType);

        foreach (var propertyName in new[]
                 {
                     nameof(FinancialPeriod.OperatingCashFlow),
                     nameof(FinancialPeriod.CapitalExpenditures),
                     nameof(FinancialPeriod.FreeCashFlow)
                 })
        {
            var property = entityType!.FindProperty(propertyName);
            Assert.NotNull(property);
            Assert.True(property!.IsNullable);
            Assert.Equal("decimal(28,2)", property.GetColumnType());
            Assert.Null(property.GetDefaultValue());
            Assert.Null(property.GetDefaultValueSql());
        }
    }

    [Fact]
    public void MigrationScript_AddsNullableCashFlowColumnsWithoutBackfillOrSnapshotChanges()
    {
        using var context = CreateMySqlContext();
        var migrator = context.GetService<IMigrator>();

        var script = migrator.GenerateScript(PreviousMigration, CurrentMigration);

        Assert.Contains("ALTER TABLE `FinancialPeriods` ADD `CapitalExpenditures` decimal(28,2) NULL", script);
        Assert.Contains("ALTER TABLE `FinancialPeriods` ADD `OperatingCashFlow` decimal(28,2) NULL", script);
        Assert.DoesNotContain("FundamentalsSnapshots", script);
        Assert.DoesNotContain("UPDATE", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DEFAULT", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MigrationScript_RollsBackByDroppingCashFlowColumns()
    {
        using var context = CreateMySqlContext();
        var migrator = context.GetService<IMigrator>();

        var script = migrator.GenerateScript(CurrentMigration, PreviousMigration);

        Assert.Contains("DROP COLUMN `CapitalExpenditures`", script);
        Assert.Contains("DROP COLUMN `OperatingCashFlow`", script);
    }

    [Fact]
    public async Task FinancialPeriod_CashFlowComponents_RoundTripThroughEfCore()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var fetchedAt = new DateTime(2026, 12, 27, 8, 0, 0, DateTimeKind.Utc);

        await using (var context = new AppDbContext(options))
        {
            context.Stocks.Add(new Stock
            {
                Id = 1,
                Ticker = "AAPL",
                Exchange = StockExchanges.Nasdaq,
                Name = "Apple",
                CommonName = "Apple"
            });
            context.FundamentalsSnapshots.Add(new CompanyFundamentalsSnapshot
            {
                StockId = 1,
                SourceSymbol = "AAPL",
                Currency = "USD",
                FetchedAtUtc = fetchedAt
            });
            await context.SaveChangesAsync();

            var snapshotId = await context.FundamentalsSnapshots
                .Where(x => x.StockId == 1)
                .Select(x => x.Id)
                .SingleAsync();
            context.FinancialPeriods.Add(new FinancialPeriod
            {
                SnapshotId = snapshotId,
                PeriodType = PeriodType.Annual,
                PeriodEndDate = new DateTime(2026, 9, 30),
                ReportedCurrency = "USD",
                OperatingCashFlow = 145097000000m,
                CapitalExpenditures = -9041000000m,
                FreeCashFlow = 136056000000m,
                FetchedAtUtc = fetchedAt
            });
            context.FinancialPeriods.Add(new FinancialPeriod
            {
                SnapshotId = snapshotId,
                PeriodType = PeriodType.Quarterly,
                PeriodEndDate = new DateTime(2026, 9, 30),
                ReportedCurrency = "USD",
                OperatingCashFlow = 28101000000m,
                CapitalExpenditures = null,
                FreeCashFlow = null,
                FetchedAtUtc = fetchedAt
            });
            await context.SaveChangesAsync();
        }

        await using (var verifyContext = new AppDbContext(options))
        {
            var periods = await verifyContext.FinancialPeriods
                .OrderBy(x => x.Id)
                .ToListAsync();
            Assert.Equal(2, periods.Count);

            var annual = Assert.Single(periods, x => x.PeriodType == PeriodType.Annual);
            Assert.Equal("USD", annual.ReportedCurrency);
            Assert.Equal(145097000000m, annual.OperatingCashFlow);
            Assert.Equal(-9041000000m, annual.CapitalExpenditures);
            Assert.Equal(136056000000m, annual.FreeCashFlow);

            var quarterly = Assert.Single(periods, x => x.PeriodType == PeriodType.Quarterly);
            Assert.Equal(28101000000m, quarterly.OperatingCashFlow);
            Assert.Null(quarterly.CapitalExpenditures);
            Assert.Null(quarterly.FreeCashFlow);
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
