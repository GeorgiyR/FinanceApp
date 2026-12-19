using FinanceApp.API.Services;
using FinanceApp.Core.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FinanceApp.Core.Tests;

public class StockQuoteFetchServiceTests
{
    [Theory]
    [InlineData("AZN", StockExchanges.London, "AZN.L")]
    [InlineData("BT.A", StockExchanges.London, "BT-A.L")]
    [InlineData("RR", StockExchanges.London, "RR.L")]
    [InlineData("AZN", "London", "AZN.L")]
    [InlineData("AZN.L", StockExchanges.London, "AZN.L")]
    [InlineData("BT-A.L", StockExchanges.London, "BT-A.L")]
    public async Task FetchAsync_London_UsesYahooWithResolvedDotLSymbolAndNotFinnhub(
        string ticker,
        string exchange,
        string expectedYahooSymbol)
    {
        var finnhub = new TrackingFinnhubQuoteService(
            FinnhubQuoteResult.Failure(StatusCodes.Status502BadGateway, "Should not be called"));
        var yahoo = new CapturingYahooQuoteService(
            YahooQuoteResult.Success(new YahooQuoteData(
                expectedYahooSymbol, 10500m, 10300m, 1.94m, "GBp", "GBp", "REGULAR")));
        var service = CreateService(finnhub, yahoo);

        var result = await service.FetchAsync(ticker, exchange, null);

        Assert.True(result.IsSuccess);
        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal(expectedYahooSymbol, yahoo.LastRequestedSymbol);
        Assert.Equal(0, finnhub.CallCount);
        Assert.NotNull(result.Quote);
        Assert.Equal(expectedYahooSymbol, result.Quote!.Symbol);
        Assert.Equal("GBp", result.Quote.Currency);
        Assert.Equal(0.01m, result.Quote.QuoteUnitMultiplier);
        Assert.Equal(105m, result.Quote.NormalizedCurrentPrice);
        Assert.Equal(122.85m, result.Quote.CurrentPriceEur);
    }

    [Fact]
    public async Task FetchAsync_London_YahooRateLimited_ReturnsRateLimitWithRetryAfter()
    {
        var finnhub = new TrackingFinnhubQuoteService(
            FinnhubQuoteResult.Failure(StatusCodes.Status502BadGateway, "Should not be called"));
        var yahoo = new CapturingYahooQuoteService(
            YahooQuoteResult.Failure(
                StatusCodes.Status429TooManyRequests,
                "Too many requests",
                TimeSpan.FromSeconds(30)));
        var service = CreateService(finnhub, yahoo);

        var result = await service.FetchAsync("AZN", StockExchanges.London, null);

        Assert.False(result.IsSuccess);
        Assert.True(result.IsRateLimited);
        Assert.Equal(StatusCodes.Status429TooManyRequests, result.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), result.RetryAfterDelay);
        Assert.Equal("Too many requests", result.ErrorMessage);
        Assert.Equal(0, finnhub.CallCount);
        Assert.Equal("AZN.L", yahoo.LastRequestedSymbol);
    }

    [Fact]
    public async Task FetchAsync_London_YahooProviderFailure_ReturnsFailureStatus()
    {
        var finnhub = new TrackingFinnhubQuoteService(
            FinnhubQuoteResult.Failure(StatusCodes.Status502BadGateway, "Should not be called"));
        var yahoo = new CapturingYahooQuoteService(
            YahooQuoteResult.Failure(StatusCodes.Status502BadGateway, "Quote provider request failed."));
        var service = CreateService(finnhub, yahoo);

        var result = await service.FetchAsync("BT.A", StockExchanges.London, null);

        Assert.False(result.IsSuccess);
        Assert.False(result.IsRateLimited);
        Assert.Equal(StatusCodes.Status502BadGateway, result.StatusCode);
        Assert.Equal("Quote provider request failed.", result.ErrorMessage);
        Assert.Equal(0, finnhub.CallCount);
        Assert.Equal("BT-A.L", yahoo.LastRequestedSymbol);
    }

    private static StockQuoteFetchService CreateService(
        IFinnhubQuoteService finnhub,
        IYahooQuoteService yahoo)
    {
        return new StockQuoteFetchService(
            finnhub,
            yahoo,
            new DisabledFinanzenNetQuoteService(),
            new StockQuoteConversionService(new StubExchangeRateService(("GBP", 1.17m))),
            NullLogger<StockQuoteFetchService>.Instance);
    }

    private sealed class TrackingFinnhubQuoteService(FinnhubQuoteResult result) : IFinnhubQuoteService
    {
        public int CallCount { get; private set; }

        public Task<FinnhubQuoteResult> GetQuoteAsync(string symbol, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(result);
        }
    }

    private sealed class CapturingYahooQuoteService(YahooQuoteResult result) : IYahooQuoteService
    {
        public string? LastRequestedSymbol { get; private set; }

        public Task<YahooQuoteResult> GetQuoteAsync(string symbol, CancellationToken cancellationToken = default)
        {
            LastRequestedSymbol = symbol;
            return Task.FromResult(result);
        }
    }

    private sealed class StubExchangeRateService(params (string Currency, decimal? RateToEur)[] configuredRates)
        : IExchangeRateService
    {
        private readonly Dictionary<string, decimal?> _rates = configuredRates
            .ToDictionary(x => x.Currency, x => x.RateToEur, StringComparer.OrdinalIgnoreCase);

        public Task<ExchangeRateResult> GetRateToEurAsync(
            string? sourceCurrency,
            CancellationToken cancellationToken = default)
        {
            if (string.Equals(sourceCurrency, "EUR", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new ExchangeRateResult("EUR", 1m, DateTime.UtcNow, "stub", null));
            }

            if (!string.IsNullOrWhiteSpace(sourceCurrency)
                && _rates.TryGetValue(sourceCurrency, out var rateToEur)
                && rateToEur.HasValue)
            {
                return Task.FromResult(new ExchangeRateResult(
                    sourceCurrency.ToUpperInvariant(),
                    rateToEur.Value,
                    DateTime.UtcNow,
                    "stub",
                    null));
            }

            return Task.FromResult(new ExchangeRateResult(
                sourceCurrency?.ToUpperInvariant(),
                null,
                null,
                "stub",
                "rate unavailable"));
        }
    }

    private sealed class DisabledFinanzenNetQuoteService : IFinanzenNetQuoteService
    {
        public bool IsEnabled => false;

        public Task<FinanzenNetQuoteResult> GetPreMarketQuoteAsync(
            string slug,
            CancellationToken cancellationToken = default)
            => Task.FromResult(FinanzenNetQuoteResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "Disabled"));
    }
}
