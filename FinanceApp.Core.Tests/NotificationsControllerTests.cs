using System.Security.Claims;
using FinanceApp.API.Controllers;
using FinanceApp.Core.Models;
using FinanceApp.Data.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceApp.Core.Tests;

public class NotificationsControllerTests
{
    [Fact]
    public async Task GetAll_ReturnsOnlyNotificationsFromLastTwoDays()
    {
        await using var context = CreateContext();
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        context.Notifications.AddRange(
            NewNotification(1, userId: 1, now.AddDays(-1), "recent"),
            NewNotification(2, userId: 1, now.AddDays(-2), "boundary"),
            NewNotification(3, userId: 1, now.AddDays(-2).AddSeconds(-1), "old"),
            NewNotification(4, userId: 2, now.AddHours(-1), "other user"));
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId: 1, now);
        var result = await controller.GetAll();

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var items = Assert.IsAssignableFrom<IReadOnlyList<NotificationDto>>(ok.Value);
        Assert.Equal(["recent", "boundary"], items.Select(x => x.Title));
    }

    [Fact]
    public async Task GetUnreadCount_CountsOnlyRecentUnreadNotifications()
    {
        await using var context = CreateContext();
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        context.Notifications.AddRange(
            NewNotification(1, userId: 1, now.AddHours(-1), "recent unread"),
            NewNotification(2, userId: 1, now.AddDays(-1), "recent unread 2"),
            NewNotification(3, userId: 1, now.AddDays(-3), "old unread"),
            NewNotification(4, userId: 1, now.AddHours(-2), "recent read", readAt: now.AddHours(-1)),
            NewNotification(5, userId: 2, now.AddHours(-1), "other user unread"));
        await context.SaveChangesAsync();

        var controller = CreateController(context, userId: 1, now);
        var result = await controller.GetUnreadCount();

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(2, Assert.IsType<NotificationUnreadCountDto>(ok.Value).Count);
    }

    private static Notification NewNotification(
        int id,
        int userId,
        DateTimeOffset createdAt,
        string title,
        DateTimeOffset? readAt = null) =>
        new()
        {
            Id = id,
            UserId = userId,
            Type = "test",
            DedupKey = $"test:{id}",
            Title = title,
            Message = "message",
            CreatedAt = createdAt.UtcDateTime,
            ReadAt = readAt?.UtcDateTime,
        };

    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;

        return new AppDbContext(options);
    }

    private static NotificationsController CreateController(
        AppDbContext context,
        int userId,
        DateTimeOffset now) =>
        new(context, new FixedTimeProvider(now))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                    ], "TestAuth"))
                }
            }
        };

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
