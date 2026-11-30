using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FinanceApp.API.Controllers;

[ApiController]
[Route("api/stock-splits")]
[Authorize]
public class StockSplitsController : ControllerBase
{
    private readonly AppDbContext _context;

    public StockSplitsController(AppDbContext context)
    {
        _context = context;
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<StockSplitDto>>> GetAll()
    {
        var splits = await _context.StockSplits
            .AsNoTracking()
            .Include(x => x.Stock)
            .OrderByDescending(x => x.SplitDate)
            .ThenBy(x => x.Stock!.Ticker)
            .ToListAsync();

        return Ok(splits.Select(StockSplitDto.FromEntity).ToList());
    }

    [HttpPost]
    public async Task<ActionResult<StockSplitDto>> Create(SaveStockSplitDto dto)
    {
        var validation = Validate(dto);
        if (validation is not null) return validation;

        if (!await _context.Stocks.AnyAsync(x => x.Id == dto.StockId))
        {
            return BadRequest("Stock not found.");
        }

        var splitDate = dto.SplitDate.Date;
        if (await _context.StockSplits.AnyAsync(x => x.StockId == dto.StockId && x.SplitDate == splitDate))
        {
            return Conflict("A split with this date already exists for the stock.");
        }

        var split = new StockSplit
        {
            StockId = dto.StockId,
            SplitDate = splitDate,
            Factor = dto.Factor,
            CreatedAt = DateTime.UtcNow,
        };
        _context.StockSplits.Add(split);
        await _context.SaveChangesAsync();

        await _context.Entry(split).Reference(x => x.Stock).LoadAsync();
        return CreatedAtAction(nameof(GetAll), new { id = split.Id }, StockSplitDto.FromEntity(split));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<StockSplitDto>> Update(int id, SaveStockSplitDto dto)
    {
        var validation = Validate(dto);
        if (validation is not null) return validation;

        var split = await _context.StockSplits.Include(x => x.Stock).FirstOrDefaultAsync(x => x.Id == id);
        if (split is null) return NotFound();

        if (!await _context.Stocks.AnyAsync(x => x.Id == dto.StockId))
        {
            return BadRequest("Stock not found.");
        }

        var splitDate = dto.SplitDate.Date;
        if (await _context.StockSplits.AnyAsync(x => x.Id != id && x.StockId == dto.StockId && x.SplitDate == splitDate))
        {
            return Conflict("A split with this date already exists for the stock.");
        }

        split.StockId = dto.StockId;
        split.SplitDate = splitDate;
        split.Factor = dto.Factor;
        await _context.SaveChangesAsync();

        await _context.Entry(split).Reference(x => x.Stock).LoadAsync();
        return Ok(StockSplitDto.FromEntity(split));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var split = await _context.StockSplits.FirstOrDefaultAsync(x => x.Id == id);
        if (split is null) return NotFound();

        _context.StockSplits.Remove(split);
        await _context.SaveChangesAsync();
        return NoContent();
    }

    private ActionResult? Validate(SaveStockSplitDto dto)
    {
        if (dto.StockId <= 0) return BadRequest("StockId is required.");
        if (dto.Factor <= 0m) return BadRequest("Factor must be greater than zero.");
        if (dto.SplitDate == default) return BadRequest("Split date is required.");
        return null;
    }
}

public sealed class SaveStockSplitDto
{
    public int StockId { get; set; }
    public DateTime SplitDate { get; set; }
    public decimal Factor { get; set; }
}

public sealed class StockSplitDto
{
    public int Id { get; init; }
    public int StockId { get; init; }
    public string Ticker { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Isin { get; init; }
    public DateTime SplitDate { get; init; }
    public decimal Factor { get; init; }

    public static StockSplitDto FromEntity(StockSplit split) => new()
    {
        Id = split.Id,
        StockId = split.StockId,
        Ticker = split.Stock?.Ticker ?? string.Empty,
        Name = split.Stock?.Name ?? string.Empty,
        Isin = split.Stock?.Isin,
        SplitDate = split.SplitDate,
        Factor = split.Factor,
    };
}
