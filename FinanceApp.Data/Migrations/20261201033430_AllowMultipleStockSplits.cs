using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class AllowMultipleStockSplits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Drop and recreate the supporting index in one statement: MySQL does not
            // allow dropping an index that backs a foreign key unless a replacement
            // is added in the same ALTER.
            migrationBuilder.Sql(@"
ALTER TABLE `stocksplits`
    DROP INDEX `IX_StockSplits_StockId_SplitDate`,
    ADD INDEX `IX_stocksplits_StockId_SplitDate` (`StockId`, `SplitDate`);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER TABLE `stocksplits`
    DROP INDEX `IX_stocksplits_StockId_SplitDate`,
    ADD UNIQUE INDEX `IX_StockSplits_StockId_SplitDate` (`StockId`, `SplitDate`);");
        }
    }
}
