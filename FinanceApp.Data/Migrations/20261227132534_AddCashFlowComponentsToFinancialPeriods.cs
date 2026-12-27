using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCashFlowComponentsToFinancialPeriods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "CapitalExpenditures",
                table: "FinancialPeriods",
                type: "decimal(28,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "OperatingCashFlow",
                table: "FinancialPeriods",
                type: "decimal(28,2)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CapitalExpenditures",
                table: "FinancialPeriods");

            migrationBuilder.DropColumn(
                name: "OperatingCashFlow",
                table: "FinancialPeriods");
        }
    }
}
