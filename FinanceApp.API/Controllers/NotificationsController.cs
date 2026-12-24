using System.Security.Claims;
using System.Text.Json;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FinanceApp.API.Controllers;

[ApiController]
[Route("api/notifications")]
[Authorize]
public class NotificationsController : ControllerBase
{
    private const int NotificationVisibleDays = 2;

    private readonly AppDbContext _context;
    private readonly TimeProvider _timeProvider;

    public NotificationsController(AppDbContext context, TimeProvider timeProvider)
    {
        _context = context;
        _timeProvider = timeProvider;
    }

    private int GetUserId() => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<NotificationDto>>> GetAll(
        bool unreadOnly = false,
        int take = 100)
    {
        var userId = GetUserId();
        take = Math.Clamp(take, 1, 200);
        var visibleSince = _timeProvider.GetUtcNow().UtcDateTime.AddDays(-NotificationVisibleDays);

        var query = _context.Notifications
            .AsNoTracking()
            .Where(n => n.UserId == userId && n.CreatedAt >= visibleSince);

        if (unreadOnly)
        {
            query = query.Where(n => n.ReadAt == null);
        }

        var notifications = await query
            .Include(n => n.Portfolio)
            .Include(n => n.Stock)
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Take(take)
            .ToListAsync();

        return Ok(notifications.Select(NotificationDto.FromEntity).ToList());
    }

    [HttpGet("unread-count")]
    public async Task<ActionResult<NotificationUnreadCountDto>> GetUnreadCount()
    {
        var userId = GetUserId();
        var visibleSince = _timeProvider.GetUtcNow().UtcDateTime.AddDays(-NotificationVisibleDays);
        var count = await _context.Notifications
            .AsNoTracking()
            .CountAsync(n => n.UserId == userId && n.ReadAt == null && n.CreatedAt >= visibleSince);

        return Ok(new NotificationUnreadCountDto(count));
    }

    [HttpPost("{id:int}/read")]
    public async Task<IActionResult> MarkRead(int id)
    {
        var userId = GetUserId();
        var notification = await _context.Notifications
            .FirstOrDefaultAsync(n => n.Id == id && n.UserId == userId);
        if (notification is null) return NotFound();

        if (notification.ReadAt is null)
        {
            notification.ReadAt = _timeProvider.GetUtcNow().UtcDateTime;
            await _context.SaveChangesAsync();
        }

        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<ActionResult<NotificationUnreadCountDto>> MarkAllRead()
    {
        var userId = GetUserId();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var unread = await _context.Notifications
            .Where(n => n.UserId == userId && n.ReadAt == null)
            .ToListAsync();

        foreach (var notification in unread)
        {
            notification.ReadAt = now;
        }

        if (unread.Count > 0)
        {
            await _context.SaveChangesAsync();
        }

        return Ok(new NotificationUnreadCountDto(0));
    }
}

public sealed record NotificationUnreadCountDto(int Count);

public sealed class NotificationDto
{
    public int Id { get; init; }
    public int? PortfolioId { get; init; }
    public string? PortfolioName { get; init; }
    public int? StockId { get; init; }
    public string? StockTicker { get; init; }
    public string? StockName { get; init; }
    public int? WatcherId { get; init; }
    public int? OrderId { get; init; }
    public string Type { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public JsonElement? Metadata { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? ReadAt { get; init; }

    public static NotificationDto FromEntity(Notification notification)
    {
        JsonElement? metadata = null;
        if (!string.IsNullOrWhiteSpace(notification.MetadataJson))
        {
            try
            {
                using var document = JsonDocument.Parse(notification.MetadataJson);
                metadata = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                metadata = null;
            }
        }

        return new NotificationDto
        {
            Id = notification.Id,
            PortfolioId = notification.PortfolioId,
            PortfolioName = notification.Portfolio?.Name,
            StockId = notification.StockId,
            StockTicker = notification.Stock?.Ticker,
            StockName = notification.Stock?.Name,
            WatcherId = notification.WatcherId,
            OrderId = notification.OrderId,
            Type = notification.Type,
            Title = notification.Title,
            Message = notification.Message,
            Metadata = metadata,
            CreatedAt = notification.CreatedAt,
            ReadAt = notification.ReadAt,
        };
    }
}
