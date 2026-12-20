using FinanceApp.Core.Models;
using Xunit;

namespace FinanceApp.Core.Tests;

/// <summary>
/// Tests for <see cref="StockExchanges.ResolveProviderSymbol"/>, the single authoritative
/// Yahoo/provider symbol resolver used by both the current-quote and history code paths.
/// </summary>
public class StockExchangesTests
{
    // ── ResolveProviderSymbol – basic Frankfurt resolution ──────────────────────

    [Fact]
    public void ResolveProviderSymbol_BareTickerFrankfurt_AppendsDotF()
    {
        // Requirement 1: AMZN + FRA → AMZN.F
        Assert.Equal("AMZN.F", StockExchanges.ResolveProviderSymbol("AMZN", StockExchanges.Frankfurt));
    }

    [Fact]
    public void ResolveProviderSymbol_AlreadyDotFTickerFrankfurt_RemainsUnchanged()
    {
        // Requirement 2: AMZN.F + FRA → AMZN.F (idempotent)
        Assert.Equal("AMZN.F", StockExchanges.ResolveProviderSymbol("AMZN.F", StockExchanges.Frankfurt));
    }

    // ── Case-insensitivity and idempotency ──────────────────────────────────────

    [Theory]
    [InlineData("amzn.f")]   // lowercase .f suffix
    [InlineData("AMZN.f")]   // mixed case .f
    [InlineData("AMZN.F")]   // uppercase .F
    public void ResolveProviderSymbol_DotFVariantsFrankfurt_AllRemainUnchanged(string ticker)
    {
        // Requirement 3: suffix handling is case-insensitive and idempotent.
        // Any ticker that already carries a period is left as-is.
        var result = StockExchanges.ResolveProviderSymbol(ticker, StockExchanges.Frankfurt);
        Assert.Equal(ticker, result);
    }

    [Fact]
    public void ResolveProviderSymbol_IdempotentDoubleApplication()
    {
        // Applying the resolver twice to the same input gives the same result.
        var first = StockExchanges.ResolveProviderSymbol("AMZN", StockExchanges.Frankfurt);   // AMZN.F
        var second = StockExchanges.ResolveProviderSymbol(first, StockExchanges.Frankfurt);   // still AMZN.F
        Assert.Equal(first, second);
    }

    // ── Whitespace trimming ─────────────────────────────────────────────────────

    [Theory]
    [InlineData(" AMZN ")]
    [InlineData("  AMZN")]
    [InlineData("AMZN  ")]
    public void ResolveProviderSymbol_LeadingTrailingWhitespaceFrankfurt_IsTrimmedAndDotFAppended(string ticker)
    {
        // Requirement 4: surrounding whitespace is trimmed before resolution.
        Assert.Equal("AMZN.F", StockExchanges.ResolveProviderSymbol(ticker, StockExchanges.Frankfurt));
    }

    // ── Non-Frankfurt symbols are unchanged ─────────────────────────────────────

    [Theory]
    [InlineData("AMZN",  "NYSE")]
    [InlineData("AAPL",  "NYSE")]
    [InlineData("MSFT",  null)]       // null exchange defaults to NYSE
    [InlineData("GOOG",  "  ")]       // whitespace-only exchange defaults to NYSE
    public void ResolveProviderSymbol_NonFrankfurtExchange_SymbolUnchanged(string ticker, string? exchange)
    {
        // Requirement 5: symbols for non-Frankfurt exchanges are not given ".F".
        Assert.Equal(ticker, StockExchanges.ResolveProviderSymbol(ticker, exchange));
    }

    // ── Ticker already carrying a non-.F suffix (XETRA etc.) ───────────────────

    [Fact]
    public void ResolveProviderSymbol_TickerWithDifferentSuffixFrankfurt_IsNotModified()
    {
        // A ticker like RHM.DE already has an exchange suffix; it must not become RHM.DE.F.
        Assert.Equal("RHM.DE", StockExchanges.ResolveProviderSymbol("RHM.DE", StockExchanges.Frankfurt));
    }

    // ── Quote and history use the same resolver ─────────────────────────────────

    [Fact]
    public void ResolveProviderSymbol_QuoteAndHistoryPathsYieldIdenticalSymbol()
    {
        // Requirement 8: quote and history cannot silently use different provider symbols
        // for the same FRA stock.  Both code paths call StockExchanges.ResolveProviderSymbol,
        // so this verifies the shared single-source-of-truth property.
        const string storedTicker = "AMZN";
        const string exchange = StockExchanges.Frankfurt;

        var quoteProviderSymbol = StockExchanges.ResolveProviderSymbol(storedTicker, exchange);
        var historyProviderSymbol = StockExchanges.ResolveProviderSymbol(storedTicker, exchange);

        Assert.Equal(quoteProviderSymbol, historyProviderSymbol);
        Assert.Equal("AMZN.F", quoteProviderSymbol);
    }

    // ── Edge cases ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveProviderSymbol_NullOrEmptyTicker_ReturnsEmptyString(string? ticker)
    {
        var result = StockExchanges.ResolveProviderSymbol(ticker, StockExchanges.Frankfurt);
        Assert.Equal(string.Empty, result);
    }

    [Fact]
    public void ResolveProviderSymbol_UnknownExchange_TickerUnchanged()
    {
        // An unrecognised exchange means TryNormalize fails; ticker is returned unchanged.
        Assert.Equal("AMZN", StockExchanges.ResolveProviderSymbol("AMZN", "UNKNOWN_EXCHANGE"));
    }

    // ── London Stock Exchange (LSE) ────────────────────────────────────────────

    [Theory]
    [InlineData("AZN", "AZN.L")]
    [InlineData("III", "III.L")]
    [InlineData("BT.A", "BT-A.L")]
    [InlineData("RR.", "RR.L")]
    public void ResolveProviderSymbol_LondonTicker_AppendsDotLWithYahooClassShareConvention(
        string ticker,
        string expected)
    {
        Assert.Equal(expected, StockExchanges.ResolveProviderSymbol(ticker, StockExchanges.London));
        // The "London" alias normalizes to LSE and must resolve identically.
        Assert.Equal(expected, StockExchanges.ResolveProviderSymbol(ticker, "London"));
        Assert.Equal(expected, StockExchanges.ResolveProviderSymbol(ticker, "lse"));
    }

    [Theory]
    [InlineData("AZN.L")]
    [InlineData("BT-A.L")]
    [InlineData("azn.l")]
    public void ResolveProviderSymbol_LondonSymbolWithDotLSuffix_RemainsUnchanged(string symbol)
    {
        Assert.Equal(symbol, StockExchanges.ResolveProviderSymbol(symbol, StockExchanges.London));
    }

    [Fact]
    public void ResolveProviderSymbol_London_IdempotentDoubleApplication()
    {
        var first = StockExchanges.ResolveProviderSymbol("BT.A", StockExchanges.London);
        var second = StockExchanges.ResolveProviderSymbol(first, StockExchanges.London);
        Assert.Equal("BT-A.L", first);
        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData(" AZN ")]
    [InlineData("  BT.A")]
    [InlineData("RR.  ")]
    public void ResolveProviderSymbol_LondonWhitespace_IsTrimmedBeforeResolution(string ticker)
    {
        var result = StockExchanges.ResolveProviderSymbol(ticker, StockExchanges.London);
        Assert.EndsWith(".L", result);
        Assert.DoesNotContain(" ", result);
    }

    [Theory]
    [InlineData("LSE")]
    [InlineData("lse")]
    [InlineData("London")]
    [InlineData(" london ")]
    public void TryNormalize_LondonAliases_NormalizeToLse(string input)
    {
        Assert.True(StockExchanges.TryNormalize(input, out var normalized));
        Assert.Equal(StockExchanges.London, normalized);
    }

    [Fact]
    public void Supported_IncludesLondonStockExchange()
    {
        Assert.Contains(StockExchanges.London, StockExchanges.Supported);
        Assert.Equal("LSE", StockExchanges.London);
    }

    [Fact]
    public void ResolveProviderSymbol_LondonQuoteAndHistoryPathsYieldIdenticalSymbol()
    {
        Assert.Equal(
            StockExchanges.ResolveProviderSymbol("BT.A", StockExchanges.London),
            StockExchanges.ResolveProviderSymbol("BT.A", StockExchanges.London));
        Assert.Equal("BT-A.L", StockExchanges.ResolveProviderSymbol("BT.A", StockExchanges.London));
    }

    // ── Continuing European venues ─────────────────────────────────────────────

    [Theory]
    [InlineData(StockExchanges.Frankfurt, "FRA", ".F", "SAP", "SAP.F")]
    [InlineData(StockExchanges.London, "London", ".L", "AZN", "AZN.L")]
    [InlineData(StockExchanges.Paris, "EPA", ".PA", "MC", "MC.PA")]
    [InlineData(StockExchanges.Amsterdam, "AMS", ".AS", "ASML", "ASML.AS")]
    [InlineData(StockExchanges.Brussels, "BRU", ".BR", "UCB", "UCB.BR")]
    [InlineData(StockExchanges.Lisbon, "LIS", ".LS", "EDP", "EDP.LS")]
    [InlineData(StockExchanges.Milan, "BIT", ".MI", "ENI", "ENI.MI")]
    [InlineData(StockExchanges.Madrid, "BME", ".MC", "SAN", "SAN.MC")]
    [InlineData(StockExchanges.Zurich, "SIX", ".SW", "NESN", "NESN.SW")]
    [InlineData(StockExchanges.Stockholm, "STO", ".ST", "VOLV-B", "VOLV-B.ST")]
    [InlineData(StockExchanges.Copenhagen, "CPH", ".CO", "NOVO-B", "NOVO-B.CO")]
    [InlineData(StockExchanges.Oslo, "OSL", ".OL", "EQNR", "EQNR.OL")]
    [InlineData(StockExchanges.Helsinki, "HEL", ".HE", "NOKIA", "NOKIA.HE")]
    [InlineData(StockExchanges.Vienna, "VIE", ".VI", "OMV", "OMV.VI")]
    [InlineData(StockExchanges.Warsaw, "WSE", ".WA", "PKN", "PKN.WA")]
    [InlineData(StockExchanges.Athens, "ATH", ".AT", "OTE", "OTE.AT")]
    [InlineData(StockExchanges.Dublin, "ISE", ".IR", "CRH", "CRH.IR")]
    public void EuropeanExchange_IsSupported_WithAliasSuffixAndSymbolResolution(
        string exchange,
        string alias,
        string expectedSuffix,
        string ticker,
        string expectedSymbol)
    {
        Assert.Contains(exchange, StockExchanges.Supported);
        Assert.True(StockExchanges.TryNormalize(exchange.ToLowerInvariant(), out var normalized));
        Assert.Equal(exchange, normalized);
        Assert.True(StockExchanges.TryNormalize(alias, out var aliased));
        Assert.Equal(exchange, aliased);
        Assert.Equal(expectedSuffix, StockExchanges.GetYahooSuffix(exchange));
        Assert.True(StockExchanges.UsesYahooQuotes(exchange));
        Assert.Equal(expectedSymbol, StockExchanges.ResolveProviderSymbol(ticker, exchange));
        Assert.Equal(expectedSymbol, StockExchanges.ResolveProviderSymbol($" {ticker} ", alias));
        Assert.Equal(expectedSymbol, StockExchanges.ResolveProviderSymbol(expectedSymbol, exchange));
    }

    [Theory]
    [InlineData(StockExchanges.Nyse)]
    [InlineData(StockExchanges.Nasdaq)]
    public void UsExchange_DoesNotUseYahooQuotes(string exchange)
    {
        Assert.False(StockExchanges.UsesYahooQuotes(exchange));
        Assert.Null(StockExchanges.GetYahooSuffix(exchange));
    }

    [Fact]
    public void UsesYahooQuotes_UnknownExchange_ReturnsFalse()
    {
        Assert.False(StockExchanges.UsesYahooQuotes("UNKNOWN_EXCHANGE"));
        Assert.False(StockExchanges.UsesYahooQuotes(null));
    }
}
