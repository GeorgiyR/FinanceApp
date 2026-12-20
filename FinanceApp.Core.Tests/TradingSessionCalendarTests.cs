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

    [Theory]
    [InlineData(StockExchanges.Frankfurt, "Europe/Berlin", 540, 1050, (int)TradingHolidayCalendar.GermanyXetra)]
    [InlineData(StockExchanges.London, "Europe/London", 480, 990, (int)TradingHolidayCalendar.UnitedKingdom)]
    [InlineData(StockExchanges.Paris, "Europe/Paris", 540, 1050, (int)TradingHolidayCalendar.FranceEuronext)]
    [InlineData(StockExchanges.Amsterdam, "Europe/Amsterdam", 540, 1050, (int)TradingHolidayCalendar.NetherlandsEuronext)]
    [InlineData(StockExchanges.Brussels, "Europe/Brussels", 540, 1050, (int)TradingHolidayCalendar.BelgiumEuronext)]
    [InlineData(StockExchanges.Lisbon, "Europe/Lisbon", 480, 990, (int)TradingHolidayCalendar.PortugalEuronext)]
    [InlineData(StockExchanges.Milan, "Europe/Rome", 540, 1050, (int)TradingHolidayCalendar.ItalyBorsa)]
    [InlineData(StockExchanges.Madrid, "Europe/Madrid", 540, 1050, (int)TradingHolidayCalendar.SpainBme)]
    [InlineData(StockExchanges.Zurich, "Europe/Zurich", 540, 1050, (int)TradingHolidayCalendar.SwitzerlandSix)]
    [InlineData(StockExchanges.Stockholm, "Europe/Stockholm", 540, 1050, (int)TradingHolidayCalendar.SwedenNasdaq)]
    [InlineData(StockExchanges.Copenhagen, "Europe/Copenhagen", 540, 1020, (int)TradingHolidayCalendar.DenmarkNasdaq)]
    [InlineData(StockExchanges.Oslo, "Europe/Oslo", 540, 990, (int)TradingHolidayCalendar.NorwayOslo)]
    [InlineData(StockExchanges.Helsinki, "Europe/Helsinki", 600, 1110, (int)TradingHolidayCalendar.FinlandNasdaq)]
    [InlineData(StockExchanges.Vienna, "Europe/Vienna", 540, 1050, (int)TradingHolidayCalendar.AustriaWbag)]
    [InlineData(StockExchanges.Warsaw, "Europe/Warsaw", 540, 1020, (int)TradingHolidayCalendar.PolandWse)]
    [InlineData(StockExchanges.Athens, "Europe/Athens", 615, 1040, (int)TradingHolidayCalendar.GreeceAthex)]
    [InlineData(StockExchanges.Dublin, "Europe/Dublin", 480, 990, (int)TradingHolidayCalendar.IrelandEuronext)]
    public void TryGetSessionSpec_EuropeanVenue_ReturnsExpectedSpec(
        string exchange,
        string expectedTimeZone,
        int openMinutes,
        int closeMinutes,
        int expectedCalendar)
    {
        Assert.True(TradingSessionCalendar.TryGetSessionSpec(exchange, out var spec));
        Assert.Equal(expectedTimeZone, spec.TimeZoneId);
        Assert.Equal(TimeSpan.FromMinutes(openMinutes), spec.OpenLocalTime);
        Assert.Equal(TimeSpan.FromMinutes(closeMinutes), spec.CloseLocalTime);
        Assert.Equal(expectedCalendar, (int)spec.HolidayCalendar);
        Assert.NotNull(TradingSessionCalendar.TryResolveTimeZone(spec));
    }

    [Theory]
    [InlineData(StockExchanges.Paris, 2026, 7, 14)]
    [InlineData(StockExchanges.Amsterdam, 2026, 4, 27)]
    [InlineData(StockExchanges.Brussels, 2026, 7, 21)]
    [InlineData(StockExchanges.Lisbon, 2026, 6, 10)]
    [InlineData(StockExchanges.Milan, 2026, 6, 2)]
    [InlineData(StockExchanges.Madrid, 2026, 10, 12)]
    [InlineData(StockExchanges.Zurich, 2026, 1, 2)]
    [InlineData(StockExchanges.Stockholm, 2026, 6, 19)]
    [InlineData(StockExchanges.Copenhagen, 2026, 4, 2)]
    [InlineData(StockExchanges.Oslo, 2026, 5, 1)]
    [InlineData(StockExchanges.Helsinki, 2026, 6, 19)]
    [InlineData(StockExchanges.Vienna, 2026, 10, 26)]
    [InlineData(StockExchanges.Warsaw, 2026, 11, 11)]
    [InlineData(StockExchanges.Athens, 2026, 3, 25)]
    [InlineData(StockExchanges.Dublin, 2026, 3, 17)]
    public void IsTradingDay_EuropeanVenue_IsFalse_OnNationalHoliday(
        string exchange,
        int year,
        int month,
        int day)
    {
        Assert.True(TradingSessionCalendar.TryGetSessionSpec(exchange, out var spec));
        Assert.False(TradingSessionCalendar.IsTradingDay(new DateOnly(year, month, day), spec));
    }

    [Theory]
    [InlineData(StockExchanges.Paris, 2026, 7, 15)]
    [InlineData(StockExchanges.Amsterdam, 2026, 6, 11)]
    [InlineData(StockExchanges.Brussels, 2026, 7, 22)]
    [InlineData(StockExchanges.Lisbon, 2026, 6, 11)]
    [InlineData(StockExchanges.Milan, 2026, 6, 3)]
    [InlineData(StockExchanges.Madrid, 2026, 10, 13)]
    [InlineData(StockExchanges.Zurich, 2026, 1, 5)]
    [InlineData(StockExchanges.Stockholm, 2026, 6, 18)]
    [InlineData(StockExchanges.Copenhagen, 2026, 4, 1)]
    [InlineData(StockExchanges.Oslo, 2026, 4, 30)]
    [InlineData(StockExchanges.Helsinki, 2026, 6, 18)]
    [InlineData(StockExchanges.Vienna, 2026, 10, 27)]
    [InlineData(StockExchanges.Warsaw, 2026, 11, 12)]
    [InlineData(StockExchanges.Athens, 2026, 3, 26)]
    [InlineData(StockExchanges.Dublin, 2026, 3, 18)]
    public void IsTradingDay_EuropeanVenue_IsTrue_OnNormalWeekday(
        string exchange,
        int year,
        int month,
        int day)
    {
        Assert.True(TradingSessionCalendar.TryGetSessionSpec(exchange, out var spec));
        Assert.True(TradingSessionCalendar.IsTradingDay(new DateOnly(year, month, day), spec));
    }
}
