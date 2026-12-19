using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using Xunit;

namespace FinanceApp.Core.Tests;

public class TradingSessionCalendarTests
{
    [Theory]
    [InlineData("LSE")]
    [InlineData("lse")]
    [InlineData("London")]
    public void TryGetSessionSpec_LondonAliases_ReturnLseSessionSpec(string exchange)
    {
        Assert.True(TradingSessionCalendar.TryGetSessionSpec(exchange, out var spec));
        Assert.Equal("Europe/London", spec.TimeZoneId);
        Assert.Equal(TimeSpan.FromHours(8), spec.OpenLocalTime);
        Assert.Equal(TimeSpan.FromHours(16.5), spec.CloseLocalTime);
        Assert.Equal(TradingHolidayCalendar.UnitedKingdom, spec.HolidayCalendar);
    }

    [Fact]
    public void TryResolveTimeZone_LondonSpec_ResolvesEuropeLondon()
    {
        Assert.True(TradingSessionCalendar.TryGetSessionSpec(StockExchanges.London, out var spec));
        var timeZone = TradingSessionCalendar.TryResolveTimeZone(spec);
        Assert.NotNull(timeZone);
    }

    [Theory]
    [InlineData(2026, 1, 1)]   // New Year's Day
    [InlineData(2026, 4, 3)]   // Good Friday
    [InlineData(2026, 4, 6)]   // Easter Monday
    [InlineData(2026, 5, 4)]   // Early May bank holiday
    [InlineData(2026, 5, 25)]  // Spring bank holiday
    [InlineData(2026, 8, 31)]  // Summer bank holiday
    [InlineData(2026, 12, 25)] // Christmas Day
    [InlineData(2026, 12, 28)] // Boxing Day substitute (26 Dec 2026 is Saturday)
    [InlineData(2027, 12, 27)] // Christmas substitute (25 Dec 2027 is Saturday)
    [InlineData(2027, 12, 28)] // Boxing Day substitute (26 Dec 2027 is Sunday)
    [InlineData(2022, 12, 26)] // Boxing Day observed
    [InlineData(2022, 12, 27)] // Christmas substitute (25 Dec 2022 is Sunday)
    public void IsTradingDay_London_IsFalse_OnUkBankHolidays(int year, int month, int day)
    {
        Assert.True(TradingSessionCalendar.TryGetSessionSpec(StockExchanges.London, out var spec));
        Assert.False(TradingSessionCalendar.IsTradingDay(new DateOnly(year, month, day), spec));
    }

    [Theory]
    [InlineData(2026, 12, 18)] // Friday
    [InlineData(2026, 12, 24)] // Christmas Eve is not a UK bank holiday
    [InlineData(2026, 5, 1)]   // Friday before the early May bank holiday
    [InlineData(2026, 4, 2)]   // Maundy Thursday
    public void IsTradingDay_London_IsTrue_OnNormalWeekdays(int year, int month, int day)
    {
        Assert.True(TradingSessionCalendar.TryGetSessionSpec(StockExchanges.London, out var spec));
        Assert.True(TradingSessionCalendar.IsTradingDay(new DateOnly(year, month, day), spec));
    }

    [Theory]
    [InlineData(2026, 12, 19)] // Saturday
    [InlineData(2026, 12, 20)] // Sunday
    public void IsTradingDay_London_IsFalse_OnWeekends(int year, int month, int day)
    {
        Assert.True(TradingSessionCalendar.TryGetSessionSpec(StockExchanges.London, out var spec));
        Assert.False(TradingSessionCalendar.IsTradingDay(new DateOnly(year, month, day), spec));
    }

    [Fact]
    public void BuildSessionWindow_London_OpensAt0800AndClosesAt1630Local()
    {
        Assert.True(TradingSessionCalendar.TryGetSessionSpec(StockExchanges.London, out var londonSpec));
        // Use UTC as the time zone for a deterministic winter session boundary check.
        var spec = londonSpec with { TimeZoneId = "UTC" };

        var window = TradingSessionCalendar.BuildSessionWindow(
            new DateOnly(2026, 12, 18),
            spec,
            TimeZoneInfo.Utc);

        Assert.Equal(new DateTime(2026, 12, 18, 8, 0, 0, DateTimeKind.Utc), window.SessionStartUtc);
        Assert.Equal(new DateTime(2026, 12, 18, 16, 30, 0, DateTimeKind.Utc), window.SessionEndUtc);
    }

    [Theory]
    [InlineData(2026, 12, 18, 7, 59, false)]
    [InlineData(2026, 12, 18, 8, 0, true)]
    [InlineData(2026, 12, 18, 16, 30, true)]
    [InlineData(2026, 12, 18, 16, 31, false)]
    [InlineData(2026, 12, 25, 10, 0, false)] // Christmas Day
    [InlineData(2026, 12, 19, 10, 0, false)] // Saturday
    public void IsWithinRegularSession_London_RespectsSessionHoursAndHolidays(
        int year,
        int month,
        int day,
        int hour,
        int minute,
        bool expected)
    {
        Assert.True(TradingSessionCalendar.TryGetSessionSpec(StockExchanges.London, out var londonSpec));
        var spec = londonSpec with { TimeZoneId = "UTC" };
        var timestamp = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Utc);

        var actual = TradingSessionCalendar.IsWithinRegularSession(timestamp, spec, TimeZoneInfo.Utc, out var localDate);

        Assert.Equal(expected, actual);
        Assert.Equal(new DateOnly(year, month, day), localDate);
    }
}
