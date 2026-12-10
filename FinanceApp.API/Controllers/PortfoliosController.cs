using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using FinanceApp.API.Services;
using FinanceApp.Data.Data;
using FinanceApp.Core.Models;
using System.Security.Claims;
using System.ComponentModel.DataAnnotations;

namespace FinanceApp.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class PortfoliosController : ControllerBase
{
    private readonly AppDbContext _context;
    public PortfoliosController(AppDbContext context) { _context = context; }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<Portfolio>>> GetAll()
    {
        var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var portfolios = await _context.Portfolios
            .AsNoTracking()
            .Where(p => p.UserId == userId)
            .Include(p => p.Items)
            .ThenInclude(i => i.Stock)
            .Include(p => p.Orders.Where(o => o.Status == OrderStatus.Pending || o.Status == OrderStatus.Triggered))
            .ToListAsync();

        await ApplyFreshestIsinQuotesAsync(portfolios);
        return portfolios;
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<Portfolio>> GetById(int id)
    {
        var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var portfolio = await _context.Portfolios
            .AsNoTracking()
            .Include(p => p.Items)
            .ThenInclude(i => i.Stock)
            .FirstOrDefaultAsync(p => p.Id == id && p.UserId == userId);
        if (portfolio == null) return NotFound();

        await ApplyFreshestIsinQuotesAsync([portfolio]);
        return portfolio;
    }

    [HttpPost]
    public async Task<ActionResult<Portfolio>> Create(CreatePortfolioDto dto)
    {
        var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var portfolio = new Portfolio
        {
            Name = dto.Name,
            UserId = userId,
            CreatedAt = DateTime.UtcNow,
            IsDemo = dto.IsDemo
        };
        _context.Portfolios.Add(portfolio);
        await _context.SaveChangesAsync();
        return CreatedAtAction(nameof(GetById), new { id = portfolio.Id }, portfolio);
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, UpdatePortfolioDto dto)
    {
        var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var portfolio = await _context.Portfolios
            .FirstOrDefaultAsync(p => p.Id == id && p.UserId == userId);
        if (portfolio is null) return NotFound();

        portfolio.Name = dto.Name;
        portfolio.IsDemo = dto.IsDemo;
        await _context.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("{id}/items")]
    public async Task<ActionResult<PortfolioItem>> AddItem(int id, AddItemDto dto)
    {
        var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var mutationResult = await ExecuteMutationWithExecutionStrategyAsync(async ct =>
        {
            if (!await _context.Portfolios.AnyAsync(p => p.Id == id && p.UserId == userId, ct))
            {
                return new AddItemMutationResult(ActionResult: NotFound("Portfolio not found"));
            }

            var stock = await _context.Stocks.FirstOrDefaultAsync(s => s.Id == dto.StockId, ct);
            if (stock is null)
            {
                return new AddItemMutationResult(ActionResult: BadRequest("Stock not found"));
            }

            var item = new PortfolioItem
            {
                PortfolioId = id,
                StockId = dto.StockId,
                Quantity = dto.Quantity,
                BuyPrice = dto.BuyPrice,
                BoughtAt = DateTime.UtcNow
            };
            _context.PortfolioItems.Add(item);

            if (stock.PurchaseCandidatePriority != StockPurchaseCandidatePriority.None)
            {
                stock.PurchaseCandidatePriority = StockPurchaseCandidatePriority.None;
                stock.UpdatedAt = DateTime.UtcNow;
            }

            await _context.SaveChangesAsync(ct);
            return new AddItemMutationResult(Item: item);
        }, HttpContext.RequestAborted);

        if (mutationResult.ActionResult is not null)
        {
            return mutationResult.ActionResult;
        }

        return Ok(mutationResult.Item);
    }

    [HttpPut("{id}/items/{itemId}")]
    public async Task<IActionResult> UpdateItem(int id, int itemId, AddItemDto dto)
    {
        var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (!await _context.Portfolios.AnyAsync(p => p.Id == id && p.UserId == userId))
            return NotFound("Portfolio not found");
        var item = await _context.PortfolioItems
            .FirstOrDefaultAsync(i => i.Id == itemId && i.PortfolioId == id);
        if (item == null) return NotFound("Item not found");
        item.StockId = dto.StockId;
        item.Quantity = dto.Quantity;
        item.BuyPrice = dto.BuyPrice;
        await _context.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("{id}/items/{itemId}")]
    public async Task<IActionResult> DeleteItem(int id, int itemId)
    {
        var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (!await _context.Portfolios.AnyAsync(p => p.Id == id && p.UserId == userId))
            return NotFound("Portfolio not found");
        var item = await _context.PortfolioItems
            .FirstOrDefaultAsync(i => i.Id == itemId && i.PortfolioId == id);
        if (item == null) return NotFound("Item not found");
        _context.PortfolioItems.Remove(item);
        await _context.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var userId = int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var portfolio = await _context.Portfolios
            .FirstOrDefaultAsync(p => p.Id == id && p.UserId == userId);
        if (portfolio == null) return NotFound();

        if (await _context.PortfolioItems.AnyAsync(i => i.PortfolioId == id))
        {
            return Conflict("Нельзя удалить портфель, в котором есть позиции.");
        }

        _context.Portfolios.Remove(portfolio);
        await _context.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>
    /// A position must show the freshest quote of its security, not only the quote of
    /// the listing linked to the position. The resolved snapshot is applied to the
    /// in-memory entity graph only (no SaveChanges) so persisted rows stay untouched.
    /// </summary>
    private async Task ApplyFreshestIsinQuotesAsync(IReadOnlyCollection<Portfolio> portfolios)
    {
        var stocks = portfolios
            .SelectMany(p => p.Items)
            .Select(i => i.Stock)
            .Where(s => s is not null)
            .Select(s => s!)
            .GroupBy(s => s.Id)
            .Select(g => g.First())
            .ToList();

        if (stocks.Count == 0)
        {
            return;
        }

        var quotes = await WatcherQuoteResolver.ResolveAsync(
            _context, stocks, HttpContext.RequestAborted);

        foreach (var stock in stocks)
        {
            if (!quotes.TryGetValue(stock.Id, out var quote) || quote.Price <= 0m)
            {
                continue;
            }

            stock.CurrentPrice = quote.Price;
            stock.CurrentPriceChange = quote.Change;
            stock.CurrentPriceChangePercent = quote.ChangePercent;
            if (quote.QuoteAt != default)
            {
                stock.CurrentPriceAt = quote.QuoteAt;
            }
            stock.CurrentPriceIsDelayed = quote.IsDelayed;
        }
    }

    private async Task<TMutationResult> ExecuteMutationWithExecutionStrategyAsync<TMutationResult>(
        Func<CancellationToken, Task<TMutationResult>> mutation,
        CancellationToken cancellationToken)
    {
        var strategy = _context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = _context.Database.IsRelational()
                ? await _context.Database.BeginTransactionAsync(cancellationToken)
                : null;

            try
            {
                var result = await mutation(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                return result;
            }
            catch
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                }

                throw;
            }
        });
    }

    private sealed record AddItemMutationResult(
        ActionResult<PortfolioItem>? ActionResult = null,
        PortfolioItem? Item = null);
}

public class CreatePortfolioDto
{
    public string Name { get; set; } = string.Empty;
    public bool IsDemo { get; set; }
}

public class UpdatePortfolioDto
{
    [Required]
    [StringLength(100)]
    public string Name { get; set; } = string.Empty;
    public bool IsDemo { get; set; }
}

public class AddItemDto
{
    public int StockId { get; set; }
    public decimal Quantity { get; set; }
    public decimal BuyPrice { get; set; }
}
