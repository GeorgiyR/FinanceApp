using FinanceApp.Core.Models;

namespace FinanceApp.API.Services;

internal readonly record struct TradingSessionSpec(
    string TimeZoneId,
    TimeSpan OpenLocalTime,
    TimeSpan CloseLocalTime,
    TradingHolidayCalendar HolidayCalendar);

internal readonly record struct TradingSessionWindow(
    DateOnly SessionDateLocal,
    DateTime SessionStartUtc,
    DateTime SessionEndUtc);

internal enum TradingHolidayCalendar
{
    None = 0,
    UsEquities = 1,
    GermanyXetra = 2,
    UnitedKingdom = 3,
    FranceEuronext = 4,
    NetherlandsEuronext = 5,
    BelgiumEuronext = 6,
    PortugalEuronext = 7,
    ItalyBorsa = 8,
    SpainBme = 9,
    SwitzerlandSix = 10,
    SwedenNasdaq = 11,
    DenmarkNasdaq = 12,
    NorwayOslo = 13,
    FinlandNasdaq = 14,
    AustriaWbag = 15,
    PolandWse = 16,
    GreeceAthex = 17,
    IrelandEuronext = 18,
}

internal static class TradingSessionCalendar
{
    public static bool TryGetSessionSpec(string? exchange, out TradingSessionSpec spec)
    {
        if (!StockExchanges.TryNormalize(exchange, out var normalizedExchange))
        {
            spec = default;
            return false;
        }

        spec = normalizedExchange switch
        {
            StockExchanges.Frankfurt => new TradingSessionSpec(
                "Europe/Berlin",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17.5),
                TradingHolidayCalendar.GermanyXetra),
            StockExchanges.London => new TradingSessionSpec(
                "Europe/London",
                TimeSpan.FromHours(8),
                TimeSpan.FromHours(16.5),
                TradingHolidayCalendar.UnitedKingdom),
            StockExchanges.Paris => new TradingSessionSpec(
                "Europe/Paris",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17.5),
                TradingHolidayCalendar.FranceEuronext),
            StockExchanges.Amsterdam => new TradingSessionSpec(
                "Europe/Amsterdam",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17.5),
                TradingHolidayCalendar.NetherlandsEuronext),
            StockExchanges.Brussels => new TradingSessionSpec(
                "Europe/Brussels",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17.5),
                TradingHolidayCalendar.BelgiumEuronext),
            StockExchanges.Lisbon => new TradingSessionSpec(
                "Europe/Lisbon",
                TimeSpan.FromHours(8),
                TimeSpan.FromHours(16.5),
                TradingHolidayCalendar.PortugalEuronext),
            StockExchanges.Milan => new TradingSessionSpec(
                "Europe/Rome",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17.5),
                TradingHolidayCalendar.ItalyBorsa),
            StockExchanges.Madrid => new TradingSessionSpec(
                "Europe/Madrid",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17.5),
                TradingHolidayCalendar.SpainBme),
            StockExchanges.Zurich => new TradingSessionSpec(
                "Europe/Zurich",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17.5),
                TradingHolidayCalendar.SwitzerlandSix),
            StockExchanges.Stockholm => new TradingSessionSpec(
                "Europe/Stockholm",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17.5),
                TradingHolidayCalendar.SwedenNasdaq),
            StockExchanges.Copenhagen => new TradingSessionSpec(
                "Europe/Copenhagen",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17),
                TradingHolidayCalendar.DenmarkNasdaq),
            StockExchanges.Oslo => new TradingSessionSpec(
                "Europe/Oslo",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(16.5),
                TradingHolidayCalendar.NorwayOslo),
            StockExchanges.Helsinki => new TradingSessionSpec(
                "Europe/Helsinki",
                TimeSpan.FromHours(10),
                TimeSpan.FromHours(18.5),
                TradingHolidayCalendar.FinlandNasdaq),
            StockExchanges.Vienna => new TradingSessionSpec(
                "Europe/Vienna",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17.5),
                TradingHolidayCalendar.AustriaWbag),
            StockExchanges.Warsaw => new TradingSessionSpec(
                "Europe/Warsaw",
                TimeSpan.FromHours(9),
                TimeSpan.FromHours(17),
                TradingHolidayCalendar.PolandWse),
            StockExchanges.Athens => new TradingSessionSpec(
                "Europe/Athens",
                new TimeSpan(10, 15, 0),
                new TimeSpan(17, 20, 0),
                TradingHolidayCalendar.GreeceAthex),
            StockExchanges.Dublin => new TradingSessionSpec(
                "Europe/Dublin",
                TimeSpan.FromHours(8),
                TimeSpan.FromHours(16.5),
                TradingHolidayCalendar.IrelandEuronext),
            StockExchanges.Nyse or StockExchanges.Nasdaq => new TradingSessionSpec(
                "America/New_York",
                TimeSpan.FromHours(9.5),
                TimeSpan.FromHours(16),
                TradingHolidayCalendar.UsEquities),
            _ => default
        };

        return !string.IsNullOrWhiteSpace(spec.TimeZoneId);
    }

    public static TimeZoneInfo? TryResolveTimeZone(TradingSessionSpec spec)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(spec.TimeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
    }

    public static DateOnly ConvertUtcToLocalDate(DateTime utcTimestamp, TimeZoneInfo timeZone)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcTimestamp, timeZone));

    public static bool IsTradingDay(DateOnly date, TradingSessionSpec spec)
    {
        var day = date.DayOfWeek;
        if (day is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            return false;
        }

        return !IsHoliday(date, spec.HolidayCalendar);
    }

    public static DateOnly GetPreviousTradingDay(DateOnly date, TradingSessionSpec spec)
    {
        var probe = date.AddDays(-1);
        while (!IsTradingDay(probe, spec))
        {
            probe = probe.AddDays(-1);
        }

        return probe;
    }

    public static DateOnly GetNextTradingDay(DateOnly date, TradingSessionSpec spec)
    {
        var probe = date;
        while (!IsTradingDay(probe, spec))
        {
            probe = probe.AddDays(1);
        }

        return probe;
    }

    public static TradingSessionWindow BuildSessionWindow(
        DateOnly sessionDateLocal,
        TradingSessionSpec spec,
        TimeZoneInfo timeZone)
    {
        var startUtc = ConvertLocalBoundaryToUtc(sessionDateLocal, spec.OpenLocalTime, timeZone);
        var endUtc = ConvertLocalBoundaryToUtc(sessionDateLocal, spec.CloseLocalTime, timeZone);
        return new TradingSessionWindow(sessionDateLocal, startUtc, endUtc);
    }

    public static bool IsWithinRegularSession(DateTime utcTimestamp, TradingSessionSpec spec, TimeZoneInfo timeZone, out DateOnly localDate)
    {
        var localTimestamp = TimeZoneInfo.ConvertTimeFromUtc(utcTimestamp, timeZone);
        localDate = DateOnly.FromDateTime(localTimestamp);
        if (!IsTradingDay(localDate, spec))
        {
            return false;
        }

        var localTime = localTimestamp.TimeOfDay;
        return localTime >= spec.OpenLocalTime && localTime <= spec.CloseLocalTime;
    }

    private static DateTime ConvertLocalBoundaryToUtc(DateOnly date, TimeSpan timeOfDay, TimeZoneInfo timeZone)
    {
        var local = date.ToDateTime(TimeOnly.FromTimeSpan(timeOfDay), DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(local, timeZone);
    }

    private static bool IsHoliday(DateOnly date, TradingHolidayCalendar calendar)
        => calendar switch
        {
            TradingHolidayCalendar.UsEquities => IsUsEquitiesHoliday(date),
            TradingHolidayCalendar.GermanyXetra => IsGermanyXetraHoliday(date),
            TradingHolidayCalendar.UnitedKingdom => IsUnitedKingdomHoliday(date),
            TradingHolidayCalendar.FranceEuronext => IsFranceHoliday(date),
            TradingHolidayCalendar.NetherlandsEuronext => IsNetherlandsHoliday(date),
            TradingHolidayCalendar.BelgiumEuronext => IsBelgiumHoliday(date),
            TradingHolidayCalendar.PortugalEuronext => IsPortugalHoliday(date),
            TradingHolidayCalendar.ItalyBorsa => IsItalyHoliday(date),
            TradingHolidayCalendar.SpainBme => IsSpainHoliday(date),
            TradingHolidayCalendar.SwitzerlandSix => IsSwitzerlandHoliday(date),
            TradingHolidayCalendar.SwedenNasdaq => IsSwedenHoliday(date),
            TradingHolidayCalendar.DenmarkNasdaq => IsDenmarkHoliday(date),
            TradingHolidayCalendar.NorwayOslo => IsNorwayHoliday(date),
            TradingHolidayCalendar.FinlandNasdaq => IsFinlandHoliday(date),
            TradingHolidayCalendar.AustriaWbag => IsAustriaHoliday(date),
            TradingHolidayCalendar.PolandWse => IsPolandHoliday(date),
            TradingHolidayCalendar.GreeceAthex => IsGreeceHoliday(date),
            TradingHolidayCalendar.IrelandEuronext => IsIrelandHoliday(date),
            _ => false
        };

    private static bool IsUsEquitiesHoliday(DateOnly date)
    {
        var year = date.Year;
        var observedNewYear = ObserveFixedHoliday(new DateOnly(year, 1, 1));
        var mlkDay = NthWeekdayOfMonth(year, 1, DayOfWeek.Monday, 3);
        var presidentsDay = NthWeekdayOfMonth(year, 2, DayOfWeek.Monday, 3);
        var goodFriday = CalculateEasterSunday(year).AddDays(-2);
        var memorialDay = LastWeekdayOfMonth(year, 5, DayOfWeek.Monday);
        var observedJuneteenth = ObserveFixedHoliday(new DateOnly(year, 6, 19));
        var observedIndependenceDay = ObserveFixedHoliday(new DateOnly(year, 7, 4));
        var laborDay = NthWeekdayOfMonth(year, 9, DayOfWeek.Monday, 1);
        var thanksgiving = NthWeekdayOfMonth(year, 11, DayOfWeek.Thursday, 4);
        var observedChristmas = ObserveFixedHoliday(new DateOnly(year, 12, 25));

        return date == observedNewYear
            || date == mlkDay
            || date == presidentsDay
            || date == goodFriday
            || date == memorialDay
            || date == observedJuneteenth
            || date == observedIndependenceDay
            || date == laborDay
            || date == thanksgiving
            || date == observedChristmas;
    }

    private static bool IsGermanyXetraHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == new DateOnly(year, 5, 1) // Labour Day
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26);
    }

    private static bool IsUnitedKingdomHoliday(DateOnly date)
    {
        // England & Wales bank holidays (London Stock Exchange trading calendar).
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);
        var observedNewYear = ObserveFixedHolidayForward(new DateOnly(year, 1, 1));
        var earlyMayBankHoliday = NthWeekdayOfMonth(year, 5, DayOfWeek.Monday, 1);
        var springBankHoliday = LastWeekdayOfMonth(year, 5, DayOfWeek.Monday);
        var summerBankHoliday = LastWeekdayOfMonth(year, 8, DayOfWeek.Monday);
        var (observedChristmas, observedBoxingDay) = GetUkChristmasAndBoxingDayObserved(year);

        return date == observedNewYear
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == earlyMayBankHoliday
            || date == springBankHoliday
            || date == summerBankHoliday
            || date == observedChristmas
            || date == observedBoxingDay;
    }

    private static bool IsFranceHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == new DateOnly(year, 5, 1)
            || date == new DateOnly(year, 5, 8)
            || date == easterSunday.AddDays(39) // Ascension
            || date == easterSunday.AddDays(50) // Whit Monday
            || date == new DateOnly(year, 7, 14)
            || date == new DateOnly(year, 8, 15)
            || date == new DateOnly(year, 11, 1)
            || date == new DateOnly(year, 11, 11)
            || date == new DateOnly(year, 12, 25);
    }

    private static bool IsNetherlandsHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);
        var kingsDay = new DateOnly(year, 4, 27);
        if (kingsDay.DayOfWeek == DayOfWeek.Sunday)
        {
            kingsDay = new DateOnly(year, 4, 26);
        }

        return date == new DateOnly(year, 1, 1)
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == kingsDay
            || date == easterSunday.AddDays(39) // Ascension
            || date == easterSunday.AddDays(50) // Whit Monday
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26);
    }

    private static bool IsBelgiumHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == new DateOnly(year, 5, 1)
            || date == easterSunday.AddDays(39) // Ascension
            || date == easterSunday.AddDays(50) // Whit Monday
            || date == new DateOnly(year, 7, 21)
            || date == new DateOnly(year, 8, 15)
            || date == new DateOnly(year, 11, 1)
            || date == new DateOnly(year, 11, 11)
            || date == new DateOnly(year, 12, 25);
    }

    private static bool IsPortugalHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == new DateOnly(year, 4, 25)
            || date == new DateOnly(year, 5, 1)
            || date == easterSunday.AddDays(60) // Corpus Christi
            || date == new DateOnly(year, 6, 10)
            || date == new DateOnly(year, 8, 15)
            || date == new DateOnly(year, 10, 5)
            || date == new DateOnly(year, 11, 1)
            || date == new DateOnly(year, 12, 1)
            || date == new DateOnly(year, 12, 8)
            || date == new DateOnly(year, 12, 25);
    }

    private static bool IsItalyHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == new DateOnly(year, 1, 6)
            || date == easterSunday.AddDays(1) // Easter Monday
            || date == new DateOnly(year, 4, 25)
            || date == new DateOnly(year, 5, 1)
            || date == new DateOnly(year, 6, 2)
            || date == new DateOnly(year, 8, 15)
            || date == new DateOnly(year, 11, 1)
            || date == new DateOnly(year, 12, 8)
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26);
    }

    private static bool IsSpainHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == new DateOnly(year, 1, 6)
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == new DateOnly(year, 5, 1)
            || date == new DateOnly(year, 5, 2) // Comunidad de Madrid
            || date == new DateOnly(year, 8, 15)
            || date == new DateOnly(year, 10, 12)
            || date == new DateOnly(year, 11, 1)
            || date == new DateOnly(year, 11, 9) // Almudena
            || date == new DateOnly(year, 12, 6)
            || date == new DateOnly(year, 12, 8)
            || date == new DateOnly(year, 12, 25);
    }

    private static bool IsSwitzerlandHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == new DateOnly(year, 1, 2) // Berchtoldstag (Zurich/SIX)
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == new DateOnly(year, 5, 1)
            || date == easterSunday.AddDays(39) // Ascension
            || date == easterSunday.AddDays(50) // Whit Monday
            || date == new DateOnly(year, 8, 1) // Swiss National Day
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26);
    }

    private static bool IsSwedenHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);
        var midsummerEve = FridayBetween(year, 6, 19, 25);

        return date == new DateOnly(year, 1, 1)
            || date == new DateOnly(year, 1, 6)
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == new DateOnly(year, 5, 1)
            || date == easterSunday.AddDays(39) // Ascension
            || date == new DateOnly(year, 6, 6)
            || date == midsummerEve
            || date == new DateOnly(year, 12, 24)
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26)
            || date == new DateOnly(year, 12, 31);
    }

    private static bool IsDenmarkHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == easterSunday.AddDays(-3) // Maundy Thursday
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == easterSunday.AddDays(39) // Ascension
            || date == easterSunday.AddDays(50) // Whit Monday
            || date == new DateOnly(year, 12, 24)
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26)
            || date == new DateOnly(year, 12, 31);
    }

    private static bool IsNorwayHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == easterSunday.AddDays(-3) // Maundy Thursday
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == new DateOnly(year, 5, 1)
            || date == new DateOnly(year, 5, 17)
            || date == easterSunday.AddDays(39) // Ascension
            || date == easterSunday.AddDays(50) // Whit Monday
            || date == new DateOnly(year, 12, 24)
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26)
            || date == new DateOnly(year, 12, 31);
    }

    private static bool IsFinlandHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);
        var midsummerEve = FridayBetween(year, 6, 19, 25);

        return date == new DateOnly(year, 1, 1)
            || date == new DateOnly(year, 1, 6)
            || date == easterSunday.AddDays(-2) // Good Friday
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == new DateOnly(year, 5, 1)
            || date == easterSunday.AddDays(39) // Ascension
            || date == midsummerEve
            || date == new DateOnly(year, 12, 6) // Independence Day
            || date == new DateOnly(year, 12, 24)
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26);
    }

    private static bool IsAustriaHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == new DateOnly(year, 1, 6)
            || date == easterSunday.AddDays(-2) // Good Friday (Wiener Börse)
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == new DateOnly(year, 5, 1)
            || date == easterSunday.AddDays(39) // Ascension
            || date == easterSunday.AddDays(50) // Whit Monday
            || date == easterSunday.AddDays(60) // Corpus Christi
            || date == new DateOnly(year, 8, 15)
            || date == new DateOnly(year, 10, 26)
            || date == new DateOnly(year, 11, 1)
            || date == new DateOnly(year, 12, 8)
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26);
    }

    private static bool IsPolandHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == new DateOnly(year, 1, 6)
            || date == easterSunday.AddDays(1)  // Easter Monday
            || date == new DateOnly(year, 5, 1)
            || date == new DateOnly(year, 5, 3)
            || date == easterSunday.AddDays(60) // Corpus Christi
            || date == new DateOnly(year, 8, 15)
            || date == new DateOnly(year, 11, 1)
            || date == new DateOnly(year, 11, 11)
            || date == new DateOnly(year, 12, 24)
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26);
    }

    private static bool IsGreeceHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);

        return date == new DateOnly(year, 1, 1)
            || date == new DateOnly(year, 1, 6)
            || date == easterSunday.AddDays(-48) // Clean Monday
            || date == new DateOnly(year, 3, 25)
            || date == easterSunday.AddDays(-2)  // Good Friday
            || date == easterSunday.AddDays(1)   // Easter Monday
            || date == new DateOnly(year, 5, 1)
            || date == easterSunday.AddDays(50)  // Whit Monday
            || date == new DateOnly(year, 8, 15)
            || date == new DateOnly(year, 10, 28)
            || date == new DateOnly(year, 12, 25)
            || date == new DateOnly(year, 12, 26);
    }

    private static bool IsIrelandHoliday(DateOnly date)
    {
        var year = date.Year;
        var easterSunday = CalculateEasterSunday(year);
        var observedNewYear = ObserveFixedHolidayForward(new DateOnly(year, 1, 1));
        var observedStPatrick = ObserveFixedHolidayForward(new DateOnly(year, 3, 17));
        var easterMonday = easterSunday.AddDays(1);
        var mayDay = NthWeekdayOfMonth(year, 5, DayOfWeek.Monday, 1);
        var juneBankHoliday = NthWeekdayOfMonth(year, 6, DayOfWeek.Monday, 1);
        var augustBankHoliday = NthWeekdayOfMonth(year, 8, DayOfWeek.Monday, 1);
        var octoberBankHoliday = LastWeekdayOfMonth(year, 10, DayOfWeek.Monday);
        var (observedChristmas, observedStStephens) = GetUkChristmasAndBoxingDayObserved(year);

        return date == observedNewYear
            || date == observedStPatrick
            || date == easterMonday
            || date == mayDay
            || date == juneBankHoliday
            || date == augustBankHoliday
            || date == octoberBankHoliday
            || date == observedChristmas
            || date == observedStStephens;
    }

    private static DateOnly FridayBetween(int year, int month, int startDay, int endDay)
    {
        for (var day = startDay; day <= endDay; day++)
        {
            var candidate = new DateOnly(year, month, day);
            if (candidate.DayOfWeek == DayOfWeek.Friday)
            {
                return candidate;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(startDay));
    }

    private static DateOnly ObserveFixedHolidayForward(DateOnly holiday)
    {
        var observed = holiday;
        while (observed.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            observed = observed.AddDays(1);
        }

        return observed;
    }

    private static (DateOnly Christmas, DateOnly BoxingDay) GetUkChristmasAndBoxingDayObserved(int year)
    {
        var christmas = new DateOnly(year, 12, 25);
        var boxingDay = new DateOnly(year, 12, 26);

        if (christmas.DayOfWeek == DayOfWeek.Sunday)
        {
            // Boxing Day (Monday) is observed on the day; Christmas substitute is Tuesday.
            return (boxingDay.AddDays(1), boxingDay);
        }

        if (christmas.DayOfWeek == DayOfWeek.Saturday)
        {
            // Both holidays fall on the weekend; substitutes are Monday and Tuesday.
            return (christmas.AddDays(2), christmas.AddDays(3));
        }

        return (christmas, boxingDay.DayOfWeek == DayOfWeek.Saturday ? boxingDay.AddDays(2) : boxingDay);
    }

    private static DateOnly ObserveFixedHoliday(DateOnly holiday)
        => holiday.DayOfWeek switch
        {
            DayOfWeek.Saturday => holiday.AddDays(-1),
            DayOfWeek.Sunday => holiday.AddDays(1),
            _ => holiday
        };

    private static DateOnly NthWeekdayOfMonth(int year, int month, DayOfWeek dayOfWeek, int occurrence)
    {
        var first = new DateOnly(year, month, 1);
        var delta = ((int)dayOfWeek - (int)first.DayOfWeek + 7) % 7;
        return first.AddDays(delta + (occurrence - 1) * 7);
    }

    private static DateOnly LastWeekdayOfMonth(int year, int month, DayOfWeek dayOfWeek)
    {
        var probe = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        while (probe.DayOfWeek != dayOfWeek)
        {
            probe = probe.AddDays(-1);
        }

        return probe;
    }

    private static DateOnly CalculateEasterSunday(int year)
    {
        // Anonymous Gregorian algorithm.
        var a = year % 19;
        var b = year / 100;
        var c = year % 100;
        var d = b / 4;
        var e = b % 4;
        var f = (b + 8) / 25;
        var g = (b - f + 1) / 3;
        var h = (19 * a + b - d - g + 15) % 30;
        var i = c / 4;
        var k = c % 4;
        var l = (32 + 2 * e + 2 * i - h - k) % 7;
        var m = (a + 11 * h + 22 * l) / 451;
        var month = (h + l - 7 * m + 114) / 31;
        var day = ((h + l - 7 * m + 114) % 31) + 1;
        return new DateOnly(year, month, day);
    }
}
