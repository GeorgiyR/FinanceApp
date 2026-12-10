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
        var quotes = await ResolveQuotesAsync(watchers.Select(w => w.Stock));

        return Ok(watchers.Select(w =>
        {
            positions.TryGetValue(w.StockId, out var position);
            quotes.TryGetValue(w.StockId, out var quote);
            return WatcherDto.FromEntity(w, position, quote);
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
        var quotes = await ResolveQuotesAsync([watcher.Stock]);
        quotes.TryGetValue(watcher.StockId, out var quote);
        return Ok(WatcherDto.FromEntity(watcher, position, quote));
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
            IsEnabled = true,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime,
        };

        var validation = evaluator.Validate(watcher, position);
        if (!validation.IsValid)
        {
            return BadRequest(validation.Error);
        }

        var quotes = await ResolveQuotesAsync([stock]);
        quotes.TryGetValue(stock.Id, out var quote);

        watcher.UpdatedAt = watcher.CreatedAt;
        watcher.ReferenceValue = TryResolveInitialReference(watcher, stock, position, quote);

        _context.PriceWatchers.Add(watcher);
        await _context.SaveChangesAsync();
        watcher.Stock = stock;

        return CreatedAtAction(
            nameof(GetById),
            new { portfolioId, id = watcher.Id },
            WatcherDto.FromEntity(watcher, position, quote));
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
        if (dto.IsEnabled is bool isEnabled)
        {
            watcher.IsEnabled = isEnabled;
        }
        var quotes = await ResolveQuotesAsync([watcher.Stock]);
        quotes.TryGetValue(watcher.StockId, out var quote);
        watcher.ReferenceValue = TryResolveInitialReference(watcher, watcher.Stock, position, quote);
        watcher.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;

        await _context.SaveChangesAsync();

        return Ok(WatcherDto.FromEntity(watcher, position, quote));
    }

    [HttpPut("block")]
    public async Task<ActionResult<IReadOnlyList<WatcherDto>>> SaveBlock(int portfolioId, SaveWatcherBlockDto dto)
    {
        if (!await PortfolioBelongsToUser(portfolioId)) return NotFound();

        var stock = await _context.Stocks
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == dto.StockId);
        if (stock is null) return BadRequest("Акция не найдена.");

        var position = await LoadPositionAsync(portfolioId, dto.StockId);
        var existing = await _context.PriceWatchers
            .Where(w => w.PortfolioId == portfolioId && w.StockId == dto.StockId)
            .ToListAsync();
        var existingById = existing.ToDictionary(w => w.Id);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var stockQuotes = await ResolveQuotesAsync([stock]);
        stockQuotes.TryGetValue(stock.Id, out var stockQuote);

        foreach (var condition in dto.Conditions ?? [])
        {
            if (!TryNormalizeType(condition.Type, out var type))
            {
                // An unknown legacy condition can be kept as-is when it already exists,
                // but it can never be created from the block dialog.
                if (condition.Id is int legacyId
                    && existingById.TryGetValue(legacyId, out var legacy)
                    && legacy.StockId == dto.StockId)
                {
                    legacy.IsEnabled = condition.IsEnabled;
                    legacy.UpdatedAt = now;
                }
                continue;
            }

            var evaluator = FindEvaluator(type);
            if (evaluator is null)
            {
                continue;
            }

            if (condition.Id is int existingId)
            {
                if (!existingById.TryGetValue(existingId, out var watcher)
                    || watcher.StockId != dto.StockId)
                {
                    continue;
                }

                var parametersJson = condition.Parameters?.GetRawText() ?? watcher.ParametersJson;
                var typeChanged = !string.Equals(watcher.Type, evaluator.Descriptor.Type, StringComparison.OrdinalIgnoreCase);
                var parametersChanged = !string.Equals(watcher.ParametersJson, parametersJson, StringComparison.Ordinal);

                var candidate = new PriceWatcher
                {
                    PortfolioId = portfolioId,
                    StockId = watcher.StockId,
                    Type = evaluator.Descriptor.Type,
                    ParametersJson = parametersJson,
                    Note = condition.Note is null ? watcher.Note : TrimNote(condition.Note),
                    Status = watcher.Status,
                };

                // Disabled conditions are allowed to keep incomplete parameters; they are not evaluated.
                if (condition.IsEnabled)
                {
                    var validation = evaluator.Validate(candidate, position);
                    if (!validation.IsValid)
                    {
                        return BadRequest(validation.Error);
                    }
                }

                watcher.Type = candidate.Type;
                watcher.ParametersJson = candidate.ParametersJson;
                watcher.Note = candidate.Note;
                watcher.IsEnabled = condition.IsEnabled;
                if (condition.IsEnabled && (typeChanged || parametersChanged))
                {
                    watcher.ReferenceValue = TryResolveInitialReference(watcher, stock, position, stockQuote);
                }
                watcher.UpdatedAt = now;
                continue;
            }

            if (!condition.IsEnabled)
            {
                // New disabled slots are not persisted; the user can enable them later.
                continue;
            }

            var newWatcher = new PriceWatcher
            {
                PortfolioId = portfolioId,
                StockId = dto.StockId,
                Type = evaluator.Descriptor.Type,
                ParametersJson = condition.Parameters?.GetRawText() ?? "{}",
                Note = TrimNote(condition.Note),
                Status = WatcherStatus.Active,
                IsEnabled = true,
                CreatedAt = now,
                UpdatedAt = now,
            };

            var newValidation = evaluator.Validate(newWatcher, position);
            if (!newValidation.IsValid)
            {
                return BadRequest(newValidation.Error);
            }

            newWatcher.ReferenceValue = TryResolveInitialReference(newWatcher, stock, position, stockQuote);
            _context.PriceWatchers.Add(newWatcher);
        }

        await _context.SaveChangesAsync();

        var all = await _context.PriceWatchers
            .AsNoTracking()
            .Where(w => w.PortfolioId == portfolioId && w.StockId == dto.StockId)
            .Include(w => w.Stock)
            .OrderBy(w => w.Id)
            .ToListAsync();

        var quotesForBlock = await ResolveQuotesAsync(all.Select(w => w.Stock));
        quotesForBlock.TryGetValue(dto.StockId, out var blockQuote);

        return Ok(all.Select(w => WatcherDto.FromEntity(w, position, blockQuote)).ToList());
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
        var quotes = await ResolveQuotesAsync([watcher.Stock]);
        quotes.TryGetValue(watcher.StockId, out var quote);
        watcher.ReferenceValue = TryResolveInitialReference(watcher, watcher.Stock, position, quote);

        await _context.SaveChangesAsync();

        return Ok(WatcherDto.FromEntity(watcher, position, quote));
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
        var quotes = await ResolveQuotesAsync([watcher.Stock]);
        quotes.TryGetValue(watcher.StockId, out var quote);
        return Ok(WatcherDto.FromEntity(watcher, position, quote));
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
        var quotes = await ResolveQuotesAsync([watcher.Stock]);
        quotes.TryGetValue(watcher.StockId, out var quote);
        watcher.ReferenceValue = TryResolveInitialReference(watcher, watcher.Stock, position, quote);

        await _context.SaveChangesAsync();

        return Ok(WatcherDto.FromEntity(watcher, position, quote));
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

    private async Task<Dictionary<int, WatcherQuoteSnapshot>> ResolveQuotesAsync(IEnumerable<Stock?> stockRows)
    {
        var targets = stockRows
            .Where(s => s is not null)
            .Select(s => s!)
            .GroupBy(s => s.Id)
            .Select(g => g.First())
            .ToList();

        if (targets.Count == 0)
        {
            return [];
        }

        var isins = targets
            .Select(s => WatcherQuoteResolver.NormalizeIsin(s.Isin))
            .Where(x => x is not null)
            .Select(x => x!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var listings = new List<Stock>(targets);
        if (isins.Count > 0)
        {
            var stored = await _context.Stocks
                .AsNoTracking()
                .Where(s => s.Isin != null && isins.Contains(s.Isin))
                .ToListAsync();
            listings.AddRange(stored);
        }

        return WatcherQuoteResolver.Resolve(targets, listings);
    }

    private IWatcherEvaluator? FindEvaluator(string? type) =>
        _evaluators.FirstOrDefault(e =>
            string.Equals(e.Descriptor.Type, type?.Trim(), StringComparison.OrdinalIgnoreCase));

    private bool TryNormalizeType(string? type, out string normalized)
    {
        var evaluator = FindEvaluator(type);
        normalized = evaluator?.Descriptor.Type ?? string.Empty;
        return evaluator is not null;
    }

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
        PortfolioItem? position,
        WatcherQuoteSnapshot? quote = null)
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
                var price = quote is { Price: > 0m } ? quote.Price : stock?.CurrentPrice ?? 0m;
                return price > 0m ? price : null;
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
    public bool? IsEnabled { get; set; }
}

public sealed class SaveWatcherBlockDto
{
    public int StockId { get; set; }
    public List<SaveWatcherConditionDto>? Conditions { get; set; }
}

public sealed class SaveWatcherConditionDto
{
    public int? Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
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
    public string? StockIsin { get; init; }
    public string Type { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public bool IsEnabled { get; init; }
    public JsonElement Parameters { get; init; }
    public decimal? ReferenceValue { get; init; }
    public decimal? CurrentPrice { get; init; }
    public decimal? CurrentPriceChangePercent { get; init; }
    public decimal? PositionQuantity { get; init; }
    public decimal? AverageBuyPrice { get; init; }
    public decimal? TriggeredPrice { get; init; }
    public decimal? TriggeredValue { get; init; }
    public DateTime? TriggeredAt { get; init; }
    public string? Note { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public DateTime? LastEvaluatedAt { get; init; }
    public string? QuoteTicker { get; init; }
    public string? QuoteExchange { get; init; }
    public DateTime? QuoteAt { get; init; }
    public bool QuoteIsDelayed { get; init; }
    public bool QuoteIsCrossListing { get; init; }

    public static WatcherDto FromEntity(
        PriceWatcher watcher,
        PortfolioItem? position,
        WatcherQuoteSnapshot? quote = null)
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

        var currentPrice = quote is { Price: > 0m } ? quote.Price : watcher.Stock?.CurrentPrice;

        return new WatcherDto
        {
            Id = watcher.Id,
            PortfolioId = watcher.PortfolioId,
            StockId = watcher.StockId,
            StockTicker = watcher.Stock?.Ticker,
            StockName = watcher.Stock?.Name,
            StockIsin = watcher.Stock?.Isin,
            Type = watcher.Type,
            Status = watcher.Status.ToString(),
            IsEnabled = watcher.IsEnabled,
            Parameters = parameters,
            ReferenceValue = watcher.ReferenceValue,
            CurrentPrice = currentPrice,
            CurrentPriceChangePercent = quote is not null
                ? quote.ChangePercent
                : watcher.Stock?.CurrentPriceChangePercent,
            PositionQuantity = position?.Quantity,
            AverageBuyPrice = position?.BuyPrice,
            TriggeredPrice = watcher.TriggeredPrice,
            TriggeredValue = watcher.TriggeredValue,
            TriggeredAt = watcher.TriggeredAt,
            Note = watcher.Note,
            CreatedAt = watcher.CreatedAt,
            UpdatedAt = watcher.UpdatedAt,
            LastEvaluatedAt = watcher.LastEvaluatedAt,
            QuoteTicker = quote?.Ticker ?? watcher.Stock?.Ticker,
            QuoteExchange = quote?.Exchange ?? watcher.Stock?.Exchange,
            QuoteAt = quote is null || quote.QuoteAt == default ? null : quote.QuoteAt,
            QuoteIsDelayed = quote?.IsDelayed ?? watcher.Stock?.CurrentPriceIsDelayed ?? false,
            QuoteIsCrossListing = quote?.IsCrossListing ?? false,
        };
    }
}
