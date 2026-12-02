using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.UkTaxModel.Options;

using System.Collections.Concurrent;
namespace InvestmentTaxCalculator.Model;


/// <summary>
/// Calculate tax results per year. Tax numbers are only rounded per year to the benefit of the tax payer to the nearest pound.
/// Calculations are not rounded.
/// https://www.gov.uk/hmrc-internal-manuals/self-assessment-manual/sam121370
/// </summary>
/// <param name="taxYear"></param>
public class TradeCalculationResult(ITaxYear taxYear, ResidencyStatusRecord residencyStatusRecord)
{
    private readonly ConcurrentBag<ITradeTaxCalculation> _calculatedTrade = [];
    public ConcurrentBag<ITradeTaxCalculation> CalculatedTrade => _calculatedTrade;
    public ConcurrentDictionary<(int, AssetCategoryType), List<ITradeTaxCalculation>> TradeByYear { get; } = new();
    public ConcurrentDictionary<(int, AssetCategoryType), List<ITradeTaxCalculation>> DisposalByYear { get; } = new();
    public ConcurrentDictionary<(int, AssetCategoryType), List<ITradeTaxCalculation>> DisposalByYearIncludeNonTaxable { get; } = new();
    public ConcurrentDictionary<(int, AssetCategoryType), int> NumberOfDisposals => _numberOfDisposals;
    public ConcurrentDictionary<(int, AssetCategoryType), WrappedMoney> DisposalProceeds => _disposalProceeds;
    public ConcurrentDictionary<(int, AssetCategoryType), WrappedMoney> AllowableCosts => _allowableCosts;
    public ConcurrentDictionary<(int, AssetCategoryType), WrappedMoney> TotalGain => _totalGain;
    public ConcurrentDictionary<(int, AssetCategoryType), WrappedMoney> TotalLoss => _totalLoss;

    private readonly ConcurrentDictionary<(int, AssetCategoryType), int> _numberOfDisposals = new();
    private readonly ConcurrentDictionary<(int, AssetCategoryType), WrappedMoney> _disposalProceeds = new();
    private readonly ConcurrentDictionary<(int, AssetCategoryType), WrappedMoney> _allowableCosts = new();
    private readonly ConcurrentDictionary<(int, AssetCategoryType), WrappedMoney> _totalGain = new();
    private readonly ConcurrentDictionary<(int, AssetCategoryType), WrappedMoney> _totalLoss = new();

    public void Clear()
    {
        _calculatedTrade.Clear();
        DisposalByYear.Clear();
        DisposalByYearIncludeNonTaxable.Clear();
        TradeByYear.Clear();
        _numberOfDisposals.Clear();
        _disposalProceeds.Clear();
        _allowableCosts.Clear();
        _totalGain.Clear();
        _totalLoss.Clear();
    }

    /// <summary>
    /// Whether a trade counts as a disposal in the yearly totals and number of disposals: it has a taxable match that is a disposal,
    /// or it is an option whose premium is taxed in this year (e.g. a written option still open, or one closed in a later tax year
    /// whose closing cost is listed as a refund). An option exercised or assigned with delivery of shares is not a disposal, because
    /// its premium is part of the share trade (TCGA 1992 s144(2) and (3)).
    /// </summary>
    private static bool IsReportedDisposal(ITradeTaxCalculation trade) =>
        trade.AcquisitionDisposal == TradeType.DISPOSAL &&
        (trade.MatchHistory.Exists(match => match.IsTaxable is TaxableStatus.TAXABLE && match.IsDisposal) ||
         (trade is OptionTradeTaxCalculation && trade.ResidencyStatusAtTrade != ResidencyStatus.NonResident && trade.TotalProceeds.Amount != 0));

    public void SetResult(List<ITradeTaxCalculation> tradeTaxCalculations)
    {
        foreach (var trade in tradeTaxCalculations)
        {
            if (trade.ResidencyStatusAtTrade == ResidencyStatus.TemporaryNonResident)
            {
                trade.TaxableDate = residencyStatusRecord.GetTemporaryNonResidentTaxableDate(trade.Date);
            }
            _calculatedTrade.Add(trade);
        }

        IEnumerable<IGrouping<(int, AssetCategoryType), ITradeTaxCalculation>> groupedTradeByYear = _calculatedTrade
            .GroupBy(trade =>
            {
                var taxableDate = trade.ResidencyStatusAtTrade == ResidencyStatus.TemporaryNonResident
                    ? trade.TaxableDate
                    : trade.Date;
                return (taxYear.ToTaxYear(taxableDate), trade.AssetCategoryType);
            });

        foreach (var group in groupedTradeByYear)
        {
            TradeByYear[group.Key] = [.. group];
            DisposalByYear[group.Key] = [.. group.Where(IsReportedDisposal)];
            DisposalByYearIncludeNonTaxable[group.Key] = [.. group.Where(trade => trade.AcquisitionDisposal == TradeType.DISPOSAL)];
            _numberOfDisposals[group.Key] = DisposalByYear[group.Key].Count;
            _disposalProceeds[group.Key] = DisposalByYear[group.Key].Sum(trade => trade.TotalProceeds).Floor();
            _allowableCosts[group.Key] = DisposalByYear[group.Key].Sum(trade => trade.TotalAllowableCost).Ceiling();
            _totalGain[group.Key] = DisposalByYear[group.Key].Where(trade => trade.Gain.Amount > 0).Sum(trade => trade.Gain).Floor();
            _totalLoss[group.Key] = DisposalByYear[group.Key].Where(trade => trade.Gain.Amount < 0).Sum(trade => trade.Gain).Floor();
        }
    }

    /// <summary>
    /// Tax years that have trades, by the year each trade is taxable in. A disposal made while temporarily
    /// non-resident is taxable in the year of return, not the year it was made.
    /// </summary>
    public IEnumerable<int> GetTaxYearsWithTrades() => TradeByYear.Keys.Select(key => key.Item1).Distinct().Order();

    /// <summary>
    /// Tax years that have disposals, by the year each disposal is taxable in.
    /// </summary>
    public IEnumerable<int> GetTaxYearsWithDisposals() => DisposalByYearIncludeNonTaxable
        .Where(group => group.Value.Count > 0)
        .Select(group => group.Key.Item1)
        .Distinct()
        .Order();

    public int GetNumberOfDisposals(IEnumerable<int> taxYearsFilter, AssetGroupType assetGroupType = AssetGroupType.ALL)
    {
        if (assetGroupType == AssetGroupType.ALL)
        {
            return DisposalByYear.Where(group => taxYearsFilter.Contains(group.Key.Item1))
                                 .Sum(group => group.Value.Count);
        }
        else
        {
            return DisposalByYear.Where(group => taxYearsFilter.Contains(group.Key.Item1) && group.Key.Item2.GetHmrcAssetCategoryType() == assetGroupType)
                                 .Sum(group => group.Value.Count);
        }
    }

    public WrappedMoney GetDisposalProceeds(IEnumerable<int> taxYearsFilter, AssetGroupType assetGroupType = AssetGroupType.ALL)
    {
        return GetStats(taxYearsFilter, assetGroupType, _disposalProceeds);
    }

    public WrappedMoney GetAllowableCosts(IEnumerable<int> taxYearsFilter, AssetGroupType assetGroupType = AssetGroupType.ALL)
    {
        return GetStats(taxYearsFilter, assetGroupType, _allowableCosts);
    }

    public WrappedMoney GetTotalGain(IEnumerable<int> taxYearsFilter, AssetGroupType assetGroupType = AssetGroupType.ALL)
    {
        return GetStats(taxYearsFilter, assetGroupType, _totalGain);
    }

    public WrappedMoney GetTotalLoss(IEnumerable<int> taxYearsFilter, AssetGroupType assetGroupType = AssetGroupType.ALL)
    {
        return GetStats(taxYearsFilter, assetGroupType, _totalLoss);
    }

    private static WrappedMoney GetStats(IEnumerable<int> taxYearsFilter, AssetGroupType assetGroupType, ConcurrentDictionary<(int, AssetCategoryType), WrappedMoney> data)
    {
        WrappedMoney result = WrappedMoney.GetBaseCurrencyZero();
        foreach (int year in taxYearsFilter)
        {
            if (assetGroupType == AssetGroupType.ALL)
            {
                foreach (var group in data)
                {
                    if (group.Key.Item1 == year)
                    {
                        result += group.Value;
                    }
                }
            }
            else
            {
                foreach (var group in data)
                {
                    if (group.Key.Item1 == year && group.Key.Item2.GetHmrcAssetCategoryType() == assetGroupType)
                    {
                        result += group.Value;
                    }
                }
            }
        }
        return result;
    }
}
