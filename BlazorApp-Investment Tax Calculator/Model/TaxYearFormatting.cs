namespace InvestmentTaxCalculator.Model;

public static class TaxYearFormatting
{
    /// <summary>Label of the tax year starting in the given year, e.g. "2024/25".</summary>
    public static string ToLabel(int taxYear) => $"{taxYear}/{(taxYear + 1) % 100:D2}";
}
