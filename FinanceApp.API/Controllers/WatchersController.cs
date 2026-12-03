using System.Security.Claims;
using System.Text.Json;
using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FinanceApp.API.Controllers;

[ApiController]
[Route("api/Portfolios/{portfolioId}/watchers")]
[Authorize]
public class WatchersController : ControllerBase
{
    private readonly AppDbContext _context;
    private readonly IEnumerable<IWatcherEvaluator> _evaluators;
    private readonly TimeProvider _timeProvider;

    public WatchersController(
        AppDbContext context,
        IEnumerable<IWatcherEvaluator> evaluators,
        TimeProvider timeProvider)
    {
        _context = context;
        _evaluators = evaluators;
        _timeProvider = timeProvider;
    }

    private int GetUserId() => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private Task<bool> PortfolioBelongsToUser(int portfolioId) =>
        _context.Portfolios.AnyAsync(p => p.Id == portfolioId && p.UserId == GetUserId());

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<WatcherDto>>> GetAll(int portfolioId)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var watchers = await _context.PriceWatchers
            .AsNoTracking()
            .Where(w => w.PortfolioId == portfolioId)
            .Include(w => w.Stock)
            .OrderByDescending(w => w.CreatedAt)
            .ThenByDescending(w => w.Id)
            .ToListAsync();

        var positions = await LoadPositionLookupAsync(portfolioId);

        return Ok(watchers.Select(w =>
        {
            positions.TryGetValue(w.StockId, out var position);
            return WatcherDto.FromEntity(w, position);
        }).ToList());
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<WatcherDto>> GetById(int portfolioId, int id)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var watcher = await _context.PriceWatchers
            .AsNoTracking()
            .Include(w => w.Stock)
            .FirstOrDefaultAsync(w => w.Id == id && w.PortfolioId == portfolioId);
        if (watcher is null) return NotFound();

        var positions = await LoadPositionLookupAsync(portfolioId);
        positions.TryGetValue(watcher.StockId, out var position);
        return Ok(WatcherDto.FromEntity(watcher, position));
    }

    [HttpPost]
    public async Task<ActionResult<WatcherDto>> Create(int portfolioId, CreateWatcherDto dto)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var stock = await _context.Stocks
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == dto.StockId);
        if (stock is null) return BadRequest("Акция не найдена.");

        var evaluator = FindEvaluator(dto.Type);
        if (evaluator is null)
        {
            return BadRequest($"Неизвестный тип наблюдения: {dto.Type}.");
        }

        var parametersJson = dto.Parameters?.GetRawText() ?? "{}";
        var position = await LoadPositionAsync(portfolioId, dto.StockId);
        var watcher = new PriceWatcher
        {
            PortfolioId = portfolioId,
            StockId = dto.StockId,
            Type = evaluator.Descriptor.Type,
            ParametersJson = parametersJson,
            Note = TrimNote(dto.Note),
            Status = WatcherStatus.Active,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime,
        };

        var validation = evaluator.Validate(watcher, position);
        if (!validation.IsValid)
        {
            return BadRequest(validation.Error);
        }

        watcher.UpdatedAt = watcher.CreatedAt;
        watcher.ReferenceValue = TryResolveInitialReference(watcher, stock, position);

        _context.PriceWatchers.Add(watcher);
        await _context.SaveChangesAsync();
        watcher.Stock = stock;

        return CreatedAtAction(
            nameof(GetById),
            new { portfolioId, id = watcher.Id },
            WatcherDto.FromEntity(watcher, position));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<WatcherDto>> Update(int portfolioId, int id, UpdateWatcherDto dto)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var watcher = await _context.PriceWatchers
            .Include(w => w.Stock)
            .FirstOrDefaultAsync(w => w.Id == id && w.PortfolioId == portfolioId);
        if (watcher is null) return NotFound();

        var evaluator = FindEvaluator(dto.Type ?? watcher.Type);
        if (evaluator is null)
        {
            return BadRequest($"Неизвестный тип наблюдения: {dto.Type}.");
        }

        var position = await LoadPositionAsync(portfolioId, watcher.StockId);
        var parametersJson = dto.Parameters?.GetRawText() ?? watcher.ParametersJson;
        var candidate = new PriceWatcher
        {
            PortfolioId = portfolioId,
            StockId = watcher.StockId,
            Type = evaluator.Descriptor.Type,
            ParametersJson = parametersJson,
            Note = dto.Note is null ? watcher.Note : TrimNote(dto.Note),
            Status = watcher.Status,
        };

        var validation = evaluator.Validate(candidate, position);
        if (!validation.IsValid)
        {
            return BadRequest(validation.Error);
        }

        watcher.Type = candidate.Type;
        watcher.ParametersJson = candidate.ParametersJson;
        watcher.Note = candidate.Note;
        watcher.ReferenceValue = TryResolveInitialReference(watcher, watcher.Stock, position);
        watcher.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;

        await _context.SaveChangesAsync();

        return Ok(WatcherDto.FromEntity(watcher, position));
    }

    [HttpPost("{id:int}/reset")]
    public async Task<ActionResult<WatcherDto>> Reset(int portfolioId, int id)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var watcher = await _context.PriceWatchers
            .Include(w => w.Stock)
            .FirstOrDefaultAsync(w => w.Id == id && w.PortfolioId == portfolioId);
        if (watcher is null) return NotFound();

        watcher.Status = WatcherStatus.Active;
        watcher.TriggeredAt = null;
        watcher.TriggeredPrice = null;
        watcher.TriggeredValue = null;
        watcher.ReferenceValue = null;
        watcher.LastEvaluatedAt = null;
        watcher.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;

        var position = await LoadPositionAsync(portfolioId, watcher.StockId);
        watcher.ReferenceValue = TryResolveInitialReference(watcher, watcher.Stock, position);

        await _context.SaveChangesAsync();

        return Ok(WatcherDto.FromEntity(watcher, position));
    }

    [HttpPost("{id:int}/pause")]
    public async Task<ActionResult<WatcherDto>> Pause(int portfolioId, int id)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var watcher = await _context.PriceWatchers
            .Include(w => w.Stock)
            .FirstOrDefaultAsync(w => w.Id == id && w.PortfolioId == portfolioId);
        if (watcher is null) return NotFound();

        watcher.Status = WatcherStatus.Paused;
        watcher.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
        await _context.SaveChangesAsync();

        var position = await LoadPositionAsync(portfolioId, watcher.StockId);
        return Ok(WatcherDto.FromEntity(watcher, position));
    }

    [HttpPost("{id:int}/resume")]
    public async Task<ActionResult<WatcherDto>> Resume(int portfolioId, int id)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var watcher = await _context.PriceWatchers
            .Include(w => w.Stock)
            .FirstOrDefaultAsync(w => w.Id == id && w.PortfolioId == portfolioId);
        if (watcher is null) return NotFound();

        watcher.Status = WatcherStatus.Active;
        watcher.TriggeredAt = null;
        watcher.TriggeredPrice = null;
        watcher.TriggeredValue = null;
        watcher.LastEvaluatedAt = null;
        watcher.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;

        var position = await LoadPositionAsync(portfolioId, watcher.StockId);
        watcher.ReferenceValue = TryResolveInitialReference(watcher, watcher.Stock, position);

        await _context.SaveChangesAsync();

        return Ok(WatcherDto.FromEntity(watcher, position));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int portfolioId, int id)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var watcher = await _context.PriceWatchers
            .FirstOrDefaultAsync(w => w.Id == id && w.PortfolioId == portfolioId);
        if (watcher is null) return NotFound();

        _context.PriceWatchers.Remove(watcher);
        await _context.SaveChangesAsync();
        return NoContent();
    }

    private IWatcherEvaluator? FindEvaluator(string? type) =>
        _evaluators.FirstOrDefault(e =>
            string.Equals(e.Descriptor.Type, type?.Trim(), StringComparison.OrdinalIgnoreCase));

    private async Task<PortfolioItem?> LoadPositionAsync(int portfolioId, int stockId)
    {
        var positions = await _context.PortfolioItems
            .AsNoTracking()
            .Where(i => i.PortfolioId == portfolioId && i.StockId == stockId)
            .ToListAsync();

        return CombinePositions(positions);
    }

    private async Task<Dictionary<int, PortfolioItem>> LoadPositionLookupAsync(int portfolioId)
    {
        var positions = await _context.PortfolioItems
            .AsNoTracking()
            .Where(i => i.PortfolioId == portfolioId)
            .ToListAsync();

        var result = new Dictionary<int, PortfolioItem>();
        foreach (var group in positions.GroupBy(i => i.StockId))
        {
            var combined = CombinePositions(group.ToList());
            if (combined is not null)
            {
                result[combined.StockId] = combined;
            }
        }

        return result;
    }

    private static PortfolioItem? CombinePositions(IReadOnlyList<PortfolioItem> positions)
    {
        if (positions.Count == 0) return null;

        var quantity = positions.Sum(p => p.Quantity);
        var totalCost = positions.Sum(p => p.Quantity * p.BuyPrice);
        return new PortfolioItem
        {
            PortfolioId = positions[0].PortfolioId,
            StockId = positions[0].StockId,
            Quantity = quantity,
            BuyPrice = quantity > 0m ? totalCost / quantity : 0m,
            BoughtAt = positions.Min(p => p.BoughtAt),
        };
    }

    private static decimal? TryResolveInitialReference(
        PriceWatcher watcher,
        Stock? stock,
        PortfolioItem? position)
    {
        if (!WatcherParameters.TryParse(watcher.ParametersJson, out var root, out _))
        {
            return null;
        }

        if (string.Equals(watcher.Type, DrawdownPercentWatcherEvaluator.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            var referenceType = WatcherParameters.Normalize(
                WatcherParameters.GetString(root, "referenceType"));
            if (string.IsNullOrWhiteSpace(referenceType)
                || referenceType == DrawdownPercentWatcherEvaluator.AverageBuyPriceReference)
            {
                return position?.BuyPrice;
            }

            if (referenceType == DrawdownPercentWatcherEvaluator.FixedPriceReference)
            {
                return WatcherParameters.GetDecimal(root, "referencePrice");
            }

            if (referenceType == DrawdownPercentWatcherEvaluator.MaxSinceCreatedReference)
            {
                return stock?.CurrentPrice > 0m ? stock.CurrentPrice : null;
            }
        }

        if (string.Equals(watcher.Type, PriceTargetWatcherEvaluator.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            return WatcherParameters.GetDecimal(root, "targetPrice");
        }

        return null;
    }

    private static string? TrimNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        note = note.Trim();
        return note.Length > 500 ? note[..500] : note;
    }
}

public sealed class CreateWatcherDto
{
    public int StockId { get; set; }
    public string Type { get; set; } = string.Empty;
    public JsonElement? Parameters { get; set; }
    public string? Note { get; set; }
}

public sealed class UpdateWatcherDto
{
    public string? Type { get; set; }
    public JsonElement? Parameters { get; set; }
    public string? Note { get; set; }
}

public sealed class WatcherDto
{
    public int Id { get; init; }
    public int PortfolioId { get; init; }
    public int StockId { get; init; }
    public string? StockTicker { get; init; }
    public string? StockName { get; init; }
    public string Type { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public JsonElement Parameters { get; init; }
    public decimal? ReferenceValue { get; init; }
    public decimal? CurrentPrice { get; init; }
    public decimal? PositionQuantity { get; init; }
    public decimal? AverageBuyPrice { get; init; }
    public decimal? TriggeredPrice { get; init; }
    public decimal? TriggeredValue { get; init; }
    public DateTime? TriggeredAt { get; init; }
    public string? Note { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public DateTime? LastEvaluatedAt { get; init; }

    public static WatcherDto FromEntity(PriceWatcher watcher, PortfolioItem? position)
    {
        JsonElement parameters;
        try
        {
            using var document = JsonDocument.Parse(
                string.IsNullOrWhiteSpace(watcher.ParametersJson) ? "{}" : watcher.ParametersJson);
            parameters = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            parameters = JsonDocument.Parse("{}").RootElement.Clone();
        }

        return new WatcherDto
        {
            Id = watcher.Id,
            PortfolioId = watcher.PortfolioId,
            StockId = watcher.StockId,
            StockTicker = watcher.Stock?.Ticker,
            StockName = watcher.Stock?.Name,
            Type = watcher.Type,
            Status = watcher.Status.ToString(),
            Parameters = parameters,
            ReferenceValue = watcher.ReferenceValue,
            CurrentPrice = watcher.Stock?.CurrentPrice,
            PositionQuantity = position?.Quantity,
            AverageBuyPrice = position?.BuyPrice,
            TriggeredPrice = watcher.TriggeredPrice,
            TriggeredValue = watcher.TriggeredValue,
            TriggeredAt = watcher.TriggeredAt,
            Note = watcher.Note,
            CreatedAt = watcher.CreatedAt,
            UpdatedAt = watcher.UpdatedAt,
            LastEvaluatedAt = watcher.LastEvaluatedAt,
        };
    }
}
