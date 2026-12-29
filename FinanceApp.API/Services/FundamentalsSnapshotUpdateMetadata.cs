namespace FinanceApp.API.Services;

/// <summary>
/// Describes how a provider response treated an individual snapshot field.
/// It allows the persistence layer to distinguish an ordinary partial response
/// (the field was not present and the stored value should be preserved) from a
/// field that was authoritatively rejected because of a currency conflict
/// (the stored value must be cleared) or from a metric that could not be
/// computed because the response did not contain enough periods.
/// </summary>
public enum FundamentalsFieldUpdateState
{
    /// <summary>The provider response did not contain this field.</summary>
    Absent = 0,
    /// <summary>The provider response contained a usable, currency-compatible value.</summary>
    Present,
    /// <summary>The provider value or derived metric was rejected due to a currency conflict.</summary>
    RejectedCurrencyConflict,
    /// <summary>The metric could not be computed because periods or currency context were insufficient.</summary>
    UnavailableInsufficientPeriods
}

public enum FundamentalsSnapshotField
{
    MarketCap,
    EnterpriseValue,
    TotalDebt,
    CashAndEquivalents,
    RevenueTtm,
    NetIncomeTtm,
    EbitdaTtm,
    OperatingIncomeTtm,
    FreeCashFlowTtm,
    TotalAssets,
    TotalLiabilities,
    PeRatio,
    ForwardPeRatio,
    PbRatio,
    DividendYield
}

/// <summary>
/// Internal (non-DTO) metadata produced by the Yahoo fundamentals parser and
/// consumed by <see cref="FundamentalsService"/> when merging a refresh into an
/// existing snapshot. It is intentionally not exposed through the HTTP API.
/// </summary>
public sealed class FundamentalsSnapshotUpdateMetadata
{
    private readonly IReadOnlyDictionary<FundamentalsSnapshotField, FundamentalsFieldUpdateState> _fieldStates;

    public FundamentalsSnapshotUpdateMetadata(
        IReadOnlyDictionary<FundamentalsSnapshotField, FundamentalsFieldUpdateState> fieldStates)
    {
        _fieldStates = fieldStates;
    }

    public static FundamentalsSnapshotUpdateMetadata Empty { get; } =
        new(new Dictionary<FundamentalsSnapshotField, FundamentalsFieldUpdateState>());

    public FundamentalsFieldUpdateState GetState(FundamentalsSnapshotField field) =>
        _fieldStates.TryGetValue(field, out var state)
            ? state
            : FundamentalsFieldUpdateState.Absent;
}
