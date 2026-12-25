namespace FinanceApp.Blazor.Components.Models;

public sealed record ExchangeFilterOption(string Code, string Label);

public static class ExchangeFilters
{
    public static IReadOnlyList<ExchangeFilterOption> Options { get; } =
    [
        new("fra", "Frankfurt (FRA)"),
        new("us", "США (NYSE + NASDAQ)"),
        new("lse", "Лондон (LSE)"),
        new("paris", "Париж (Euronext Paris)"),
        new("amsterdam", "Амстердам (Euronext Amsterdam)"),
        new("brussels", "Брюссель (Euronext Brussels)"),
        new("lisbon", "Лиссабон (Euronext Lisbon)"),
        new("milan", "Милан (Borsa Italiana)"),
        new("madrid", "Мадрид (BME)"),
        new("zurich", "Цюрих (SIX)"),
        new("stockholm", "Стокгольм (Nasdaq Stockholm)"),
        new("copenhagen", "Копенгаген (Nasdaq Copenhagen)"),
        new("oslo", "Осло (Oslo Børs)"),
        new("helsinki", "Хельсинки (Nasdaq Helsinki)"),
        new("vienna", "Вена (WBAG)"),
        new("warsaw", "Варшава (GPW)"),
        new("athens", "Афины (ATHEX)"),
        new("dublin", "Дублин (Euronext Dublin)"),
    ];

    private static readonly Dictionary<string, string> GroupsByExchange = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fra"] = "fra",
        ["frankfurt"] = "fra",
        ["frankfurt stock exchange"] = "fra",
        ["xetra"] = "fra",
        ["us"] = "us",
        ["nyse"] = "us",
        ["nasdaq"] = "us",
        ["lse"] = "lse",
        ["london"] = "lse",
        ["london stock exchange"] = "lse",
        ["paris"] = "paris",
        ["par"] = "paris",
        ["euronext paris"] = "paris",
        ["paris stock exchange"] = "paris",
        ["amsterdam"] = "amsterdam",
        ["ams"] = "amsterdam",
        ["euronext amsterdam"] = "amsterdam",
        ["brussels"] = "brussels",
        ["bru"] = "brussels",
        ["ebs"] = "brussels",
        ["euronext brussels"] = "brussels",
        ["lisbon"] = "lisbon",
        ["lis"] = "lisbon",
        ["euronext lisbon"] = "lisbon",
        ["lisbon stock exchange"] = "lisbon",
        ["milan"] = "milan",
        ["mil"] = "milan",
        ["bit"] = "milan",
        ["borsa italiana"] = "milan",
        ["milan stock exchange"] = "milan",
        ["madrid"] = "madrid",
        ["mad"] = "madrid",
        ["bme"] = "madrid",
        ["bolsa de madrid"] = "madrid",
        ["madrid stock exchange"] = "madrid",
        ["zurich"] = "zurich",
        ["six"] = "zurich",
        ["swx"] = "zurich",
        ["zrh"] = "zurich",
        ["six swiss exchange"] = "zurich",
        ["stockholm"] = "stockholm",
        ["sto"] = "stockholm",
        ["nasdaq stockholm"] = "stockholm",
        ["stockholmsbörsen"] = "stockholm",
        ["stockholmsborsen"] = "stockholm",
        ["copenhagen"] = "copenhagen",
        ["cph"] = "copenhagen",
        ["nasdaq copenhagen"] = "copenhagen",
        ["omx copenhagen"] = "copenhagen",
        ["oslo"] = "oslo",
        ["ol"] = "oslo",
        ["osl"] = "oslo",
        ["oslo børs"] = "oslo",
        ["oslo bors"] = "oslo",
        ["euronext oslo"] = "oslo",
        ["helsinki"] = "helsinki",
        ["hel"] = "helsinki",
        ["hex"] = "helsinki",
        ["nasdaq helsinki"] = "helsinki",
        ["vienna"] = "vienna",
        ["vie"] = "vienna",
        ["wbag"] = "vienna",
        ["wiener börse"] = "vienna",
        ["wiener boerse"] = "vienna",
        ["vienna stock exchange"] = "vienna",
        ["warsaw"] = "warsaw",
        ["wse"] = "warsaw",
        ["war"] = "warsaw",
        ["gpw"] = "warsaw",
        ["warsaw stock exchange"] = "warsaw",
        ["athens"] = "athens",
        ["ath"] = "athens",
        ["athex"] = "athens",
        ["athens exchange"] = "athens",
        ["euronext athens"] = "athens",
        ["dublin"] = "dublin",
        ["ise"] = "dublin",
        ["dub"] = "dublin",
        ["euronext dublin"] = "dublin",
        ["irish stock exchange"] = "dublin",
    };

    public static string? ResolveGroup(string? exchange)
    {
        var key = exchange?.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        return GroupsByExchange.TryGetValue(key, out var group) ? group : null;
    }

    public static List<string> Normalize(IEnumerable<string> exchanges)
    {
        var selected = exchanges
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return Options
            .Select(option => option.Code)
            .Where(selected.Contains)
            .ToList();
    }
}
