using InvestmentTaxCalculator.Model;

namespace InvestmentTaxCalculator.ViewModel;

/// <summary>
/// An entry of the asset selector: the name a Section 104 pool is shown under, linked to the share identity the pool
/// tracks so that a selection refers to the share itself rather than to a display name.
/// </summary>
public record AssetNameOption(string Name, ShareIdentity? ShareIdentity)
{
    /// <summary>
    /// What tells the share apart beyond its name: its current ISIN and company/fund name, when known.
    /// </summary>
    public string Details
    {
        get
        {
            if (ShareIdentity is null) return string.Empty;
            string? isin = ShareIdentity.Isins.MaxBy(isin => ShareIdentity.GetIsinLastSeen(isin) ?? DateTime.MinValue);
            string? fullName = ShareIdentity.FullNames.MaxBy(name => ShareIdentity.GetFullNameLastSeen(name) ?? DateTime.MinValue);
            return string.Join(" · ", new[] { isin, fullName }.Where(part => !string.IsNullOrWhiteSpace(part)));
        }
    }
}
