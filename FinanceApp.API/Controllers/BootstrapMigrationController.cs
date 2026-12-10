using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FinanceApp.API.Controllers;

/// <summary>
/// Temporary one-time migration helper. Production deployments do not execute EF Core
/// migrations automatically, so the watcher IsEnabled migration is applied explicitly.
/// This controller is removed immediately after the migration has been applied.
/// </summary>
[ApiController]
[Route("api/bootstrap")]
public class BootstrapMigrationController : ControllerBase
{
    private const string BootstrapKey = "84ffaa7a28dd4b29883b6acc037bfc3d";

    private readonly AppDbContext _context;

    public BootstrapMigrationController(AppDbContext context)
    {
        _context = context;
    }

    [AllowAnonymous]
    [HttpPost("watcher-is-enabled")]
    public async Task<IActionResult> AddWatcherIsEnabled(
        [FromHeader(Name = "X-Bootstrap-Key")] string? key)
    {
        if (!string.Equals(key, BootstrapKey, StringComparison.Ordinal))
        {
            return NotFound();
        }

        const string columnCheckSql =
            "SELECT COUNT(*) AS `Value` FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'PriceWatchers' AND COLUMN_NAME = 'IsEnabled'";

        var columnCount = await _context.Database.SqlQueryRaw<int>(columnCheckSql).SingleAsync();
        if (columnCount == 0)
        {
            await _context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE `PriceWatchers` ADD COLUMN `IsEnabled` tinyint(1) NOT NULL DEFAULT 1");
        }

        await _context.Database.ExecuteSqlRawAsync(
            "INSERT INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`) " +
            "SELECT '20261210095735_AddPriceWatcherIsEnabled', '8.0.11' WHERE NOT EXISTS (" +
            "SELECT 1 FROM `__EFMigrationsHistory` " +
            "WHERE `MigrationId` = '20261210095735_AddPriceWatcherIsEnabled')");

        return Ok(new { migrated = true, columnWasPresent = columnCount > 0 });
    }
}
