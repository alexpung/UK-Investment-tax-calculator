using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.UkTaxModel.Futures;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;

namespace InvestmentTaxCalculator.ViewModel;

public class TradeTaxCalculationViewModel(ITradeTaxCalculation TradeTaxCalculation, ITaxYear? taxYear = null)
{
    /// <summary>
    /// Tax year the trade counts in, e.g. "2024/25". A trade made during temporary non-residence counts in the year of return,
    /// so this can differ from the tax year of <see cref="Date"/>. Empty if no tax year converter is given.
    /// </summary>
    public string TaxYear { get; } = taxYear is null ? string.Empty : FormatTaxYear(taxYear.ToTaxYear(TradeTaxCalculation.TaxableDate));
    private static string FormatTaxYear(int year) => $"{year}/{(year + 1) % 100:D2}";
    public int TradeId { get; } = TradeTaxCalculation.Id;
    public string AssetType { get; } = TradeTaxCalculation.AssetCategoryType.GetDescription();
    public DateTime Date { get; } = TradeTaxCalculation.Date;
    public string AssetName { get; } = TradeTaxCalculation.AssetName;
    public string AcquisitionOrDisposal { get; } = TradeTaxCalculation.AcquisitionDisposal.GetDescription();
    public decimal Qty { get; } = TradeTaxCalculation.TotalQty;
    public decimal SameDayMatchQty => GetMatchQty(TaxMatchType.SAME_DAY);
    public decimal BedAndBreakfastMatchQty => GetMatchQty(TaxMatchType.BED_AND_BREAKFAST);
    public decimal Section104MatchQty => GetMatchQty(TaxMatchType.SECTION_104);
    public decimal CoveredShortMatchQty => GetMatchQty(TaxMatchType.SHORTCOVER);
    public decimal UnmatchedQty { get; } = TradeTaxCalculation.UnmatchedQty;
    public WrappedMoney TotalProceed { get; } = TradeTaxCalculation.TotalProceeds;
    public WrappedMoney TotalAllowableCost { get; } = TradeTaxCalculation.TotalAllowableCost;
    public WrappedMoney? ContractValue => GetContractValue();
    public WrappedMoney Gain { get; } = TradeTaxCalculation.Gain;
    public string ResidencyStatusAtTrade { get; } = TradeTaxCalculation.ResidencyStatusAtTrade.GetDescription();
    private WrappedMoney? GetContractValue()
    {
        if (TradeTaxCalculation is not FutureTradeTaxCalculation) return null;
        return ((FutureTradeTaxCalculation)TradeTaxCalculation).TotalContractValue;
    }

    private decimal GetMatchQty(TaxMatchType taxMatchType)
    {
        IEnumerable<TradeMatch> tradeMatches = TradeTaxCalculation.MatchHistory.Where(tradeMatch => tradeMatch.TradeMatchType == taxMatchType);
        if (TradeTaxCalculation.AcquisitionDisposal == TradeType.ACQUISITION)
        {
            return tradeMatches.Sum(tradeMatches => tradeMatches.MatchAcquisitionQty);
        }
        else if (TradeTaxCalculation.AcquisitionDisposal == TradeType.DISPOSAL)
        {
            return tradeMatches.Sum(tradeMatches => tradeMatches.MatchDisposalQty);
        }
        else throw new NotImplementedException($"Unexpected ENUM {TradeTaxCalculation.AcquisitionDisposal}"); // Should not reach here
    }

}
