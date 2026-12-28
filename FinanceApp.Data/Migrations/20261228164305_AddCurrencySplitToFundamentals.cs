using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCurrencySplitToFundamentals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FinancialCurrency",
                table: "FundamentalsSnapshots",
                type: "varchar(8)",
                maxLength: 8,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "QuoteCurrency",
                table: "FundamentalsSnapshots",
                type: "varchar(8)",
                maxLength: 8,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ReportedCurrency",
                table: "EarningsEvents",
                type: "varchar(8)",
                maxLength: 8,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FinancialCurrency",
                table: "FundamentalsSnapshots");

            migrationBuilder.DropColumn(
                name: "QuoteCurrency",
                table: "FundamentalsSnapshots");

            migrationBuilder.DropColumn(
                name: "ReportedCurrency",
                table: "EarningsEvents");
        }
    }
}
