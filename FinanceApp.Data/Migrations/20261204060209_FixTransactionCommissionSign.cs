using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinanceApp.Data.Migrations
{
    /// <inheritdoc />
    public partial class FixTransactionCommissionSign : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Non-trade transactions never carry a commission.
            migrationBuilder.Sql(
                "UPDATE `Transactions` " +
                "SET `Commission` = NULL " +
                "WHERE `Type` NOT IN (2, 3);");

            // Signed commission: buys store the fee as a negative expense, sells
            // keep the difference as-is (negative when proceeds are net of fees).
            migrationBuilder.Sql(
                "UPDATE `Transactions` " +
                "SET `Commission` = ROUND(CASE " +
                "WHEN `Type` = 2 THEN (`Quantity` * `UnitPrice`) - `Amount` " +
                "ELSE `Amount` - (`Quantity` * `UnitPrice`) END, 2) " +
                "WHERE `Type` IN (2, 3) " +
                "AND `Quantity` IS NOT NULL " +
                "AND `UnitPrice` IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE `Transactions` " +
                "SET `Commission` = ROUND(ABS(`Amount` - (`Quantity` * `UnitPrice`)), 2) " +
                "WHERE `Type` IN (2, 3) " +
                "AND `Quantity` IS NOT NULL " +
                "AND `UnitPrice` IS NOT NULL;");
        }
    }
}
