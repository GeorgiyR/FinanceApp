using FinanceApp.Core.Models;

namespace FinanceApp.API.Services;

/// <summary>
/// Routes index-constituent requests by stable market-index code.
/// </summary>
public sealed class IndexConstituentsProviderRouter : IIndexConstituentsProvider
{
    private const string DjiaCode = "DJIA";
    private const string Nasdaq100Code = "NDX";
    private const string Sp500Code = "SPX";
    private const string DaxCode = "DAX";
    private const string Ftse100Code = "UKX";
    private const string StoxxEurope600Code = "SXXP";

    private readonly IDjiaIndexConstituentsProvider _djiaProvider;
    private readonly INasdaq100IndexConstituentsProvider _nasdaq100Provider;
    private readonly ISp500IndexConstituentsProvider _sp500Provider;
    private readonly IDaxIndexConstituentsProvider _daxProvider;
    private readonly IFtse100IndexConstituentsProvider _ftse100Provider;
    private readonly IStoxxEurope600IndexConstituentsProvider? _stoxxEurope600Provider;
    private readonly IUnsupportedIndexConstituentsProvider _fallbackProvider;

    public IndexConstituentsProviderRouter(
        IDjiaIndexConstituentsProvider djiaProvider,
        INasdaq100IndexConstituentsProvider nasdaq100Provider,
        ISp500IndexConstituentsProvider sp500Provider,
        IDaxIndexConstituentsProvider daxProvider,
        IFtse100IndexConstituentsProvider ftse100Provider,
        IUnsupportedIndexConstituentsProvider fallbackProvider,
        IStoxxEurope600IndexConstituentsProvider? stoxxEurope600Provider = null)
    {
        _djiaProvider = djiaProvider;
        _nasdaq100Provider = nasdaq100Provider;
        _sp500Provider = sp500Provider;
        _daxProvider = daxProvider;
        _ftse100Provider = ftse100Provider;
        _fallbackProvider = fallbackProvider;
        _stoxxEurope600Provider = stoxxEurope600Provider;
    }

    public string ProviderName => "Index constituents router";

    public Task<IndexConstituentsResult> GetConstituentsAsync(
        MarketIndex index,
        CancellationToken cancellationToken = default)
    {
        var normalizedCode = NormalizeCode(index);
        if (string.Equals(normalizedCode, DjiaCode, StringComparison.Ordinal))
        {
            return _djiaProvider.GetConstituentsAsync(index, cancellationToken);
        }

        if (string.Equals(normalizedCode, Nasdaq100Code, StringComparison.Ordinal))
        {
            return _nasdaq100Provider.GetConstituentsAsync(index, cancellationToken);
        }

        if (string.Equals(normalizedCode, Sp500Code, StringComparison.Ordinal))
        {
            return _sp500Provider.GetConstituentsAsync(index, cancellationToken);
        }

        if (string.Equals(normalizedCode, DaxCode, StringComparison.Ordinal))
        {
            return _daxProvider.GetConstituentsAsync(index, cancellationToken);
        }

        if (string.Equals(normalizedCode, Ftse100Code, StringComparison.Ordinal))
        {
            return _ftse100Provider.GetConstituentsAsync(index, cancellationToken);
        }

        if (string.Equals(normalizedCode, StoxxEurope600Code, StringComparison.Ordinal)
            && _stoxxEurope600Provider is not null)
        {
            return _stoxxEurope600Provider.GetConstituentsAsync(index, cancellationToken);
        }

        return _fallbackProvider.GetConstituentsAsync(index, cancellationToken);
    }

    private static string NormalizeCode(MarketIndex index)
    {
        var candidate = string.IsNullOrWhiteSpace(index.NormalizedCode)
            ? index.Code
            : index.NormalizedCode;
        return candidate?.Trim().ToUpperInvariant() ?? string.Empty;
    }
}
