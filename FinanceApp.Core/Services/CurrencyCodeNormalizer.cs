namespace FinanceApp.Core.Services;

/// <summary>
/// Deterministic normalization of currency identifiers used by fundamentals data.
/// Trims surrounding whitespace, converts ordinary codes to uppercase and maps blank
/// values to <c>null</c>. Does not substitute default currencies, convert currency
/// units or perform FX conversion. The pence unit codes <c>GBp</c> and <c>GBX</c>
/// are never converted to <c>GBP</c>.
/// </summary>
public static class CurrencyCodeNormalizer
{
    private const string PenceSterlingCode = "GBp";

    /// <summary>
    /// Normalizes a raw currency identifier. Returns <c>null</c> for <c>null</c> or
    /// whitespace-only input. The canonical <c>GBp</c> code keeps its exact casing so
    /// it is not mistaken for <c>GBP</c>; <c>GBX</c> remains <c>GBX</c>.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (string.Equals(trimmed, PenceSterlingCode, StringComparison.Ordinal))
        {
            return PenceSterlingCode;
        }

        return trimmed.ToUpperInvariant();
    }
}
