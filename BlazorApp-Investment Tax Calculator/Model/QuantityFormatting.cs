namespace InvestmentTaxCalculator.Model;

/// <summary>
/// Keeps share quantities readable. A decimal carries a scale (number of decimal places) as well as its value, and
/// arithmetic keeps the larger scale: a split's 3.3333... (28 places) minus its 0.3333... fraction is exactly 3 but is
/// stored as 3.0000000000000000000000000000, and every later pool change inherits those zeros.
/// </summary>
public static class QuantityFormatting
{
    /// <summary>
    /// Display format for share quantities: up to 8 decimal places and no trailing zeros (3 -> "3", 1/3 -> "0.33333333").
    /// </summary>
    public const string DisplayFormat = "0.########";

    /// <summary>
    /// Composite format string for grid columns, e.g. Radzen's FormatString.
    /// </summary>
    public const string GridFormatString = "{0:" + DisplayFormat + "}";

    /// <summary>
    /// Returns the same value with trailing zeros removed from its scale (3.000...0 -> 3). The value is unchanged.
    /// </summary>
    public static decimal TrimTrailingZeros(this decimal value) => value / 1.0000000000000000000000000000m;

    public static string ToQuantityString(this decimal value) => value.ToString(DisplayFormat);
}
