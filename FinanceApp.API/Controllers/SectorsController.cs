using FinanceApp.API.Models;
using FinanceApp.Core.Classification;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FinanceApp.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class SectorsController : ControllerBase
{
    private readonly AppDbContext _context;

    public SectorsController(AppDbContext context)
    {
        _context = context;
    }

    [HttpGet]
    public async Task<ActionResult<IEnumerable<SectorTreeItemDto>>> GetAll([FromQuery] bool includeArchived = false)
    {
        var sectors = await _context.Sectors
            .AsNoTracking()
            .Where(x => includeArchived || !x.IsArchived)
            .Include(x => x.Industries.Where(i => includeArchived || !i.IsArchived))
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Name)
            .ToListAsync();

        var stockCounts = await LoadStockCountsAsync(
            sectors.Select(x => x.Id),
            sectors.SelectMany(x => x.Industries).Select(x => x.Id));

        return Ok(sectors.Select(x => MapSector(x, stockCounts)));
    }

    [HttpPost]
    public async Task<ActionResult<SectorTreeItemDto>> CreateSector(UpsertSectorRequest request)
    {
        var normalized = NormalizeReferenceName(request.Name);
        if (string.IsNullOrEmpty(normalized))
        {
            return BadRequest("Название сектора обязательно.");
        }

        if (!FinancialTaxonomy.TryGetCanonicalSector(request.Name, out var canonicalSector))
        {
            return BadRequest(CreateNonCanonicalSectorMessage());
        }

        normalized = NormalizeReferenceName(canonicalSector);
        if (await _context.Sectors.AnyAsync(x => x.NormalizedName == normalized))
        {
            return Conflict("Сектор с таким названием уже существует.");
        }

        var now = DateTime.UtcNow;
        var sector = new Sector
        {
            Name = canonicalSector,
            NormalizedName = normalized,
            SortOrder = request.SortOrder,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        _context.Sectors.Add(sector);

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsDuplicateKeyException(ex))
        {
            return Conflict("Сектор с таким названием уже существует.");
        }

        return StatusCode(StatusCodes.Status201Created, await LoadSectorAsync(sector.Id));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<SectorTreeItemDto>> UpdateSector(int id, UpsertSectorRequest request)
    {
        var sector = await _context.Sectors.FirstOrDefaultAsync(x => x.Id == id);
        if (sector is null)
        {
            return NotFound("Сектор не найден.");
        }

        var normalized = NormalizeReferenceName(request.Name);
        if (string.IsNullOrEmpty(normalized))
        {
            return BadRequest("Название сектора обязательно.");
        }

        if (!FinancialTaxonomy.TryGetCanonicalSector(request.Name, out var canonicalSector))
        {
            return BadRequest(CreateNonCanonicalSectorMessage());
        }

        normalized = NormalizeReferenceName(canonicalSector);
        if (await _context.Sectors.AnyAsync(x => x.Id != id && x.NormalizedName == normalized))
        {
            return Conflict("Сектор с таким названием уже существует.");
        }

        sector.Name = canonicalSector;
        sector.NormalizedName = normalized;
        sector.SortOrder = request.SortOrder;
        sector.UpdatedAtUtc = DateTime.UtcNow;

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsDuplicateKeyException(ex))
        {
            return Conflict("Сектор с таким названием уже существует.");
        }

        return Ok(await LoadSectorAsync(sector.Id));
    }

    [HttpPost("{id:int}/archive")]
    public async Task<ActionResult<SectorTreeItemDto>> ArchiveSector(int id)
    {
        var sector = await _context.Sectors.FirstOrDefaultAsync(x => x.Id == id);
        if (sector is null)
        {
            return NotFound("Сектор не найден.");
        }

        sector.IsArchived = true;
        sector.UpdatedAtUtc = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        return Ok(await LoadSectorAsync(id));
    }

    [HttpPost("{id:int}/restore")]
    public async Task<ActionResult<SectorTreeItemDto>> RestoreSector(int id)
    {
        var sector = await _context.Sectors.FirstOrDefaultAsync(x => x.Id == id);
        if (sector is null)
        {
            return NotFound("Сектор не найден.");
        }

        sector.IsArchived = false;
        sector.UpdatedAtUtc = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        return Ok(await LoadSectorAsync(id));
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> DeleteSector(int id)
    {
        var sector = await _context.Sectors.FirstOrDefaultAsync(x => x.Id == id);
        if (sector is null)
        {
            return NotFound("Сектор не найден.");
        }

        if (await _context.Industries.AnyAsync(x => x.SectorId == id))
        {
            return Conflict("Нельзя удалить сектор, в котором есть отрасли.");
        }

        if (await _context.Stocks.AnyAsync(x => x.SectorId == id))
        {
            return Conflict("Нельзя удалить сектор, к которому напрямую привязаны акции.");
        }

        _context.Sectors.Remove(sector);
        await _context.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("{sectorId:int}/industries")]
    public async Task<ActionResult<IndustryTreeItemDto>> CreateIndustry(int sectorId, UpsertIndustryRequest request)
    {
        var sector = await _context.Sectors.FirstOrDefaultAsync(x => x.Id == sectorId);
        if (sector is null)
        {
            return NotFound("Сектор не найден.");
        }

        if (sector.IsArchived)
        {
            return Conflict("Нельзя создать отрасль в архивном секторе.");
        }

        if (!FinancialTaxonomy.IsCanonicalSector(sector.Name))
        {
            return BadRequest("Сектор не относится к канонической классификации.");
        }

        var normalized = NormalizeReferenceName(request.Name);
        if (string.IsNullOrEmpty(normalized))
        {
            return BadRequest("Название отрасли обязательно.");
        }

        if (!FinancialTaxonomy.TryGetCanonicalIndustry(sector.Name, request.Name, out var canonicalIndustry))
        {
            return BadRequest("Отрасль не входит в каноническую классификацию выбранного сектора.");
        }

        normalized = NormalizeReferenceName(canonicalIndustry);
        if (await _context.Industries.AnyAsync(x => x.SectorId == sectorId && x.NormalizedName == normalized))
        {
            return Conflict("Отрасль с таким названием уже существует в этом секторе.");
        }

        var now = DateTime.UtcNow;
        var industry = new Industry
        {
            SectorId = sectorId,
            Name = canonicalIndustry,
            NormalizedName = normalized,
            SortOrder = request.SortOrder,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        _context.Industries.Add(industry);

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsDuplicateKeyException(ex))
        {
            return Conflict("Отрасль с таким названием уже существует в этом секторе.");
        }

        return StatusCode(StatusCodes.Status201Created, await LoadIndustryAsync(sectorId, industry.Id));
    }

    [HttpPut("{sectorId:int}/industries/{industryId:int}")]
    public async Task<ActionResult<IndustryTreeItemDto>> UpdateIndustry(int sectorId, int industryId, UpsertIndustryRequest request)
    {
        var industry = await _context.Industries
            .Include(x => x.Sector)
            .FirstOrDefaultAsync(x => x.Id == industryId && x.SectorId == sectorId);
        if (industry is null)
        {
            return NotFound("Отрасль не найдена.");
        }

        if (!FinancialTaxonomy.IsCanonicalSector(industry.Sector?.Name))
        {
            return BadRequest("Сектор не относится к канонической классификации.");
        }

        var normalized = NormalizeReferenceName(request.Name);
        if (string.IsNullOrEmpty(normalized))
        {
            return BadRequest("Название отрасли обязательно.");
        }

        if (!FinancialTaxonomy.TryGetCanonicalIndustry(industry.Sector!.Name, request.Name, out var canonicalIndustry))
        {
            return BadRequest("Отрасль не входит в каноническую классификацию выбранного сектора.");
        }

        normalized = NormalizeReferenceName(canonicalIndustry);
        if (await _context.Industries.AnyAsync(x => x.Id != industryId && x.SectorId == sectorId && x.NormalizedName == normalized))
        {
            return Conflict("Отрасль с таким названием уже существует в этом секторе.");
        }

        industry.Name = canonicalIndustry;
        industry.NormalizedName = normalized;
        industry.SortOrder = request.SortOrder;
        industry.UpdatedAtUtc = DateTime.UtcNow;

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsDuplicateKeyException(ex))
        {
            return Conflict("Отрасль с таким названием уже существует в этом секторе.");
        }

        return Ok(await LoadIndustryAsync(industry.SectorId, industry.Id));
    }

    [HttpPost("{sectorId:int}/industries/{industryId:int}/archive")]
    public async Task<ActionResult<IndustryTreeItemDto>> ArchiveIndustry(int sectorId, int industryId)
    {
        var industry = await _context.Industries.FirstOrDefaultAsync(x => x.Id == industryId && x.SectorId == sectorId);
        if (industry is null)
        {
            return NotFound("Отрасль не найдена.");
        }

        industry.IsArchived = true;
        industry.UpdatedAtUtc = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        return Ok(await LoadIndustryAsync(sectorId, industryId));
    }

    [HttpPost("{sectorId:int}/industries/{industryId:int}/restore")]
    public async Task<ActionResult<IndustryTreeItemDto>> RestoreIndustry(int sectorId, int industryId)
    {
        var industry = await _context.Industries
            .Include(x => x.Sector)
            .FirstOrDefaultAsync(x => x.Id == industryId && x.SectorId == sectorId);
        if (industry is null)
        {
            return NotFound("Отрасль не найдена.");
        }

        if (industry.Sector.IsArchived)
        {
            return Conflict("Нельзя восстановить отрасль в архивном секторе.");
        }

        industry.IsArchived = false;
        industry.UpdatedAtUtc = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        return Ok(await LoadIndustryAsync(sectorId, industryId));
    }

    [HttpDelete("{sectorId:int}/industries/{industryId:int}")]
    public async Task<IActionResult> DeleteIndustry(int sectorId, int industryId)
    {
        var industry = await _context.Industries.FirstOrDefaultAsync(x => x.Id == industryId && x.SectorId == sectorId);
        if (industry is null)
        {
            return NotFound("Отрасль не найдена.");
        }

        if (await _context.Stocks.AnyAsync(x => x.IndustryId == industryId))
        {
            return Conflict("Нельзя удалить отрасль, к которой привязаны акции.");
        }

        _context.Industries.Remove(industry);
        await _context.SaveChangesAsync();
        return NoContent();
    }

    [HttpPatch("{sectorId:int}/industries/{industryId:int}/move")]
    public async Task<ActionResult<IndustryTreeItemDto>> MoveIndustry(int sectorId, int industryId, MoveIndustryRequest request)
    {
        var industry = await _context.Industries
            .Include(x => x.Sector)
            .FirstOrDefaultAsync(x => x.Id == industryId && x.SectorId == sectorId);
        if (industry is null)
        {
            return NotFound("Отрасль не найдена.");
        }

        if (request.TargetSectorId == sectorId)
        {
            return BadRequest("Новый сектор должен отличаться от текущего.");
        }

        var targetSector = await _context.Sectors.FirstOrDefaultAsync(x => x.Id == request.TargetSectorId);
        if (targetSector is null)
        {
            return NotFound("Целевой сектор не найден.");
        }

        if (targetSector.IsArchived)
        {
            return Conflict("Нельзя переместить отрасль в архивный сектор.");
        }

        if (!FinancialTaxonomy.IsCanonicalSector(targetSector.Name))
        {
            return BadRequest("Целевой сектор не относится к канонической классификации.");
        }

        if (!FinancialTaxonomy.TryGetCanonicalIndustry(targetSector.Name, industry.Name, out var canonicalIndustry))
        {
            return BadRequest("Отрасль не входит в каноническую классификацию целевого сектора.");
        }

        var targetNormalized = NormalizeReferenceName(canonicalIndustry);
        if (await _context.Industries.AnyAsync(x =>
                x.Id != industryId &&
                x.SectorId == request.TargetSectorId &&
                x.NormalizedName == targetNormalized))
        {
            return Conflict("В целевом секторе уже есть отрасль с таким названием.");
        }

        industry.SectorId = request.TargetSectorId;
        industry.Name = canonicalIndustry;
        industry.NormalizedName = targetNormalized;
        industry.UpdatedAtUtc = DateTime.UtcNow;

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsDuplicateKeyException(ex))
        {
            return Conflict("В целевом секторе уже есть отрасль с таким названием.");
        }

        return Ok(await LoadIndustryAsync(industry.SectorId, industry.Id));
    }

    // Post-mutation helper: always loads all industries (including archived)
    // so the caller receives the full, consistent state after an operation.
    private async Task<SectorTreeItemDto> LoadSectorAsync(int sectorId)
    {
        var sector = await _context.Sectors
            .AsNoTracking()
            .Include(x => x.Industries)
            .FirstAsync(x => x.Id == sectorId);

        var stockCounts = await LoadStockCountsAsync(
            new[] { sector.Id },
            sector.Industries.Select(x => x.Id));

        return MapSector(sector, stockCounts);
    }

    private async Task<IndustryTreeItemDto> LoadIndustryAsync(int sectorId, int industryId)
    {
        var industry = await _context.Industries
            .AsNoTracking()
            .FirstAsync(x => x.Id == industryId && x.SectorId == sectorId);

        var stockCounts = await LoadStockCountsAsync(
            new[] { sectorId },
            new[] { industry.Id });

        return MapIndustry(industry, stockCounts);
    }

    private async Task<StockCountSnapshot> LoadStockCountsAsync(
        IEnumerable<int> sectorIds,
        IEnumerable<int> industryIds)
    {
        var sectorIdArray = sectorIds.Distinct().ToArray();
        var ids = industryIds.Distinct().ToArray();
        if (sectorIdArray.Length == 0 && ids.Length == 0)
        {
            return StockCountSnapshot.Empty;
        }

        var industryStockCounts = ids.Length == 0
            ? new Dictionary<int, int>()
            : await _context.Stocks
                .AsNoTracking()
                .Where(x => x.IndustryId.HasValue && ids.Contains(x.IndustryId.Value))
                .Select(x => new { StockId = x.Id, IndustryId = x.IndustryId!.Value })
                .GroupBy(x => x.IndustryId)
                .Select(x => new { IndustryId = x.Key, Count = x.Select(i => i.StockId).Distinct().Count() })
                .ToDictionaryAsync(x => x.IndustryId, x => x.Count);

        var sectorStockCounts = sectorIdArray.Length == 0
            ? new Dictionary<int, int>()
            : await (
                from stock in _context.Stocks.AsNoTracking()
                join industry in _context.Industries.AsNoTracking()
                    on stock.IndustryId equals (int?)industry.Id into industryGroup
                from industry in industryGroup.DefaultIfEmpty()
                let effectiveSectorId = industry != null ? (int?)industry.SectorId : stock.SectorId
                where effectiveSectorId.HasValue && sectorIdArray.Contains(effectiveSectorId.Value)
                select new { StockId = stock.Id, SectorId = effectiveSectorId.Value }
            )
                .GroupBy(x => x.SectorId)
                .Select(x => new { SectorId = x.Key, Count = x.Select(i => i.StockId).Distinct().Count() })
                .ToDictionaryAsync(x => x.SectorId, x => x.Count);

        return new StockCountSnapshot(industryStockCounts, sectorStockCounts);
    }

    private static SectorTreeItemDto MapSector(Sector sector, StockCountSnapshot stockCounts)
    {
        var industries = sector.Industries
            .OrderBy(x => x.SortOrder)
            .ThenBy(x => x.Name)
            .Select(x => MapIndustry(x, stockCounts))
            .ToArray();

        return new SectorTreeItemDto
        {
            Id = sector.Id,
            Name = sector.Name,
            NormalizedName = sector.NormalizedName,
            IsArchived = sector.IsArchived,
            SortOrder = sector.SortOrder,
            IndustryCount = industries.Length,
            StockCount = stockCounts.SectorStockCounts.GetValueOrDefault(sector.Id),
            CreatedAtUtc = sector.CreatedAtUtc,
            UpdatedAtUtc = sector.UpdatedAtUtc,
            Industries = industries
        };
    }

    private static IndustryTreeItemDto MapIndustry(Industry industry, StockCountSnapshot stockCounts)
        => new()
        {
            Id = industry.Id,
            SectorId = industry.SectorId,
            Name = industry.Name,
            NormalizedName = industry.NormalizedName,
            IsArchived = industry.IsArchived,
            SortOrder = industry.SortOrder,
            StockCount = stockCounts.IndustryStockCounts.GetValueOrDefault(industry.Id),
            CreatedAtUtc = industry.CreatedAtUtc,
            UpdatedAtUtc = industry.UpdatedAtUtc
        };

    private sealed record StockCountSnapshot(
        IReadOnlyDictionary<int, int> IndustryStockCounts,
        IReadOnlyDictionary<int, int> SectorStockCounts)
    {
        public static readonly StockCountSnapshot Empty = new(
            new Dictionary<int, int>(),
            new Dictionary<int, int>());
    }

    private static string NormalizeReferenceName(string? value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToUpperInvariant();

    private static string CreateNonCanonicalSectorMessage()
        => $"Сектор не относится к канонической классификации. Допустимые значения: {string.Join(", ", FinancialTaxonomy.CanonicalSectors)}.";

    private static bool IsDuplicateKeyException(DbUpdateException ex)
        => ex.InnerException?.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase) == true
        || ex.InnerException?.Message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase) == true;
}
