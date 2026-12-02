using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model.Interfaces;

using System.Text;

namespace InvestmentTaxCalculator.Model.UkTaxModel.Stocks;

/// <summary>
/// Data class to provide sufficient information to describe a matching of a trade pair and calculate taxable gain/loss
/// </summary>
public record TradeMatch : ITextFilePrintable
{
    public Guid PersistedId { get; init; } = Guid.NewGuid();
    public required TaxMatchType TradeMatchType { get; init; }
    public ITradeTaxCalculation? MatchedBuyTrade { get; init; }
    public ITradeTaxCalculation? MatchedSellTrade { get; init; }
    public decimal MatchAcquisitionQty { get; set; } = 0m;
    public decimal MatchDisposalQty { get; set; } = 0m;
    public virtual WrappedMoney BaseCurrencyMatchDisposalProceed { get; set; } = WrappedMoney.GetBaseCurrencyZero();
    public virtual WrappedMoney BaseCurrencyMatchAllowableCost { get; set; } = WrappedMoney.GetBaseCurrencyZero();
    public virtual WrappedMoney MatchGain => BaseCurrencyMatchDisposalProceed - BaseCurrencyMatchAllowableCost;
    public string AdditionalInformation { get; set; } = string.Empty;
    public Section104History? Section104HistorySnapshot { get; init; }
    public required DateOnly Date { get; init; }
    public required string AssetName { get; init; }
    public AssetCategoryType? AssetCategoryType => MatchedSellTrade?.AssetCategoryType ?? MatchedBuyTrade?.AssetCategoryType;
    public TaxableStatus IsTaxable { get; init; }
    /// <summary>
    /// False if this match is not a disposal for capital gains tax, so it does not count towards the number of disposals.
    /// For example an option exercised or assigned with delivery of shares (TCGA 1992 s144(2) and (3)), whose premium is moved to the share trade.
    /// </summary>
    public bool IsDisposal { get; init; } = true;

    // Friendly text projections used for display and check-box list filtering in the matching details grid.
    public string AssetTypeDescription => AssetCategoryType?.GetDescription() ?? string.Empty;
    public string TradeMatchTypeDescription => TradeMatchType.GetDescription();

    public virtual string PrintToTextFile()
    {
        StringBuilder output = new();
        output.AppendLine($"Tax status: {IsTaxable.GetDescription()}");
        if (TradeMatchType == TaxMatchType.SECTION_104)
        {
            output.AppendLine($"At time of disposal, section 104 contains {Section104HistorySnapshot!.OldQuantity} units with value {Section104HistorySnapshot.OldValue}");
            output.AppendLine($"Section 104: Matched {MatchDisposalQty} units of the disposal trade against the section 104 pool. " +
                $"Acquisition cost is {BaseCurrencyMatchAllowableCost}");
            output.AppendLine($"Gain for this match is {BaseCurrencyMatchDisposalProceed} - {BaseCurrencyMatchAllowableCost} " +
                                $"= {BaseCurrencyMatchDisposalProceed - BaseCurrencyMatchAllowableCost}");
            if (!string.IsNullOrEmpty(AdditionalInformation)) output.AppendLine(AdditionalInformation);
        }
        else if (TradeMatchType == TaxMatchType.CORPORATE_ACTION)
        {
            output.AppendLine($"Corporate Action Matching: {MatchedSellTrade?.AssetName ?? AssetName}");
            output.AppendLine($"Gain for this match is {BaseCurrencyMatchDisposalProceed} - {BaseCurrencyMatchAllowableCost} " +
                                $"= {BaseCurrencyMatchDisposalProceed - BaseCurrencyMatchAllowableCost}");
            if (!string.IsNullOrEmpty(AdditionalInformation)) output.AppendLine(AdditionalInformation);
        }
        else
        {
            output.AppendLine($"{ToPrintedString(TradeMatchType)}: {MatchAcquisitionQty} units of the acquisition trade against {MatchDisposalQty} units of the disposal trade. " +
                $"Acquisition cost is {BaseCurrencyMatchAllowableCost}");
            output.AppendLine($"Matched trade: {string.Join("\n", MatchedBuyTrade!.TradeList.Select(trade => trade.PrintToTextFile()))}");
            output.AppendLine($"Gain for this match is {BaseCurrencyMatchDisposalProceed} - {BaseCurrencyMatchAllowableCost} " +
                                $"= {BaseCurrencyMatchDisposalProceed - BaseCurrencyMatchAllowableCost}");
            if (!string.IsNullOrEmpty(AdditionalInformation)) output.AppendLine(AdditionalInformation);
        }
        return output.ToString();
    }

    protected static string ToPrintedString(TaxMatchType TaxMatchType) => TaxMatchType switch
    {
        TaxMatchType.SAME_DAY => "Same day",
        TaxMatchType.BED_AND_BREAKFAST => "Bed and breakfast",
        TaxMatchType.SHORTCOVER => "Cover unmatched disposal",
        TaxMatchType.SECTION_104 => "Section 104",
        TaxMatchType.CORPORATE_ACTION => "Corporate Action",
        _ => throw new NotImplementedException()
    };
}
