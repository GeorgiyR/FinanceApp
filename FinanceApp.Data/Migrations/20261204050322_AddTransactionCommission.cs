using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTransactionCommission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Commission",
                table: "Transactions",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            // Backfill existing trades: commission = |amount - quantity * unit price|.
            migrationBuilder.Sql(
                "UPDATE `Transactions` " +
                "SET `Commission` = ROUND(ABS(`Amount` - (`Quantity` * `UnitPrice`)), 2) " +
                "WHERE `Type` IN (2, 3) " +
                "AND `Quantity` IS NOT NULL " +
                "AND `UnitPrice` IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Commission",
                table: "Transactions");
        }
    }
}
