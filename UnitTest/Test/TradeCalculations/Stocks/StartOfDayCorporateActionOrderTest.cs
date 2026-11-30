using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;

using UnitTest.Helper;

namespace UnitTest.Test.TradeCalculations.Stocks;

/// <summary>
/// Trades from manual entry and many broker exports have no time, so they are dated midnight and tie with a corporate
/// action on the same date. Actions that take effect at the start of the trading session must be processed first.
/// </summary>
public class StartOfDayCorporateActionOrderTest
{
    private static readonly DateTime ActionDate = new(2024, 6, 10);

    private static Trade Trade(string asset, DateTime date, TradeType type, decimal quantity, decimal amount) => new()
    {
        AssetName = asset,
        Date = date,
        AcquisitionDisposal = type,
        Quantity = quantity,
        GrossProceed = new() { Amount = new(amount) }
    };

    private static (List<ITradeTaxCalculation> Results, UkSection104Pools Pools) Calculate(params TaxEvent[] events)
    {
        UkSection104Pools pools = new(new UKTaxYear(), new ResidencyStatusRecord());
        TaxEventLists taxEventLists = new();
        taxEventLists.AddData(events);
        List<ITradeTaxCalculation> results = TradeCalculationHelper.CreateUkTradeCalculator(pools, taxEventLists).CalculateTax();
        return (results, pools);
    }

    private static StockSplit ReverseSplit(bool withCash) => new()
    {
        AssetName = "REV",
        Date = ActionDate,
        SplitFrom = 3,
        SplitTo = 1,
        CashInLieu = withCash ? new DescribedMoney(10m, "GBP", 1, "Cash-in-lieu") : null,
        ElectTaxDeferral = false
    };

    private static Trade InitialPurchase() => Trade("REV", new DateTime(2024, 1, 2), TradeType.ACQUISITION, 100, 1000m);

    [Fact]
    public void ReverseSplitWithCash_MidnightSaleOfMoreThanHolding_ClosesLongAndLeavesShort()
    {
        var (results, pools) = Calculate(InitialPurchase(), ReverseSplit(withCash: true), Trade("REV", ActionDate, TradeType.DISPOSAL, 100, 2000m));

        TradeTaxCalculation sale = results.OfType<TradeTaxCalculation>().Single(t => t.AcquisitionDisposal == TradeType.DISPOSAL);
        sale.MatchHistory.Single(m => m.TradeMatchType == TaxMatchType.SECTION_104).MatchDisposalQty.ShouldBe(33m);
        sale.UnmatchedQty.ShouldBe(67m);
        results.OfType<CorporateActionTaxCalculation>().Single().TotalQty.ShouldBe(1m / 3m, 0.0000001m);
        pools.GetExistingOrInitialise("REV").Quantity.ShouldBe(0m);
    }

    [Fact]
    public void ReverseSplitWithoutCash_MidnightSaleOfMoreThanHolding_ClosesLongAndLeavesShort()
    {
        var (results, _) = Calculate(InitialPurchase(), ReverseSplit(withCash: false), Trade("REV", ActionDate, TradeType.DISPOSAL, 100, 2000m));

        TradeTaxCalculation sale = results.OfType<TradeTaxCalculation>().Single(t => t.AcquisitionDisposal == TradeType.DISPOSAL);
        sale.MatchHistory.Single(m => m.TradeMatchType == TaxMatchType.SECTION_104).MatchDisposalQty.ShouldBe(100m / 3m, 0.0000001m);
        sale.UnmatchedQty.ShouldBe(200m / 3m, 0.0000001m);
    }

    [Fact]
    public void ReverseSplitWithCash_MidnightSaleOfWholeHolding_EmptiesPool()
    {
        var (results, pools) = Calculate(InitialPurchase(), ReverseSplit(withCash: true), Trade("REV", ActionDate, TradeType.DISPOSAL, 33, 660m));

        TradeTaxCalculation sale = results.OfType<TradeTaxCalculation>().Single(t => t.AcquisitionDisposal == TradeType.DISPOSAL);
        sale.UnmatchedQty.ShouldBe(0m);
        pools.GetExistingOrInitialise("REV").Quantity.ShouldBe(0m);
        results.OfType<CorporateActionTaxCalculation>().ShouldHaveSingleItem();
    }

    [Fact]
    public void ForwardSplit_MidnightPurchaseOnEffectiveDate_IsNotMultiplied()
    {
        StockSplit split = new() { AssetName = "FWD", Date = ActionDate, SplitFrom = 1, SplitTo = 10 };
        var (_, pools) = Calculate(Trade("FWD", new DateTime(2024, 1, 2), TradeType.ACQUISITION, 10, 1000m), Trade("FWD", ActionDate, TradeType.ACQUISITION, 100, 1200m), split);

        pools.GetExistingOrInitialise("FWD").Quantity.ShouldBe(200m);
    }

    [Fact]
    public void Takeover_MidnightSaleOfNewSharesOnCompletionDate_IsMatched()
    {
        TakeoverCorporateAction takeover = new() { AssetName = "OLDCO", Date = ActionDate, AcquiringCompanyTicker = "NEWCO", OldToNewRatio = 2.0m };
        var (results, pools) = Calculate(Trade("OLDCO", new DateTime(2024, 1, 2), TradeType.ACQUISITION, 100, 1000m), Trade("NEWCO", ActionDate, TradeType.DISPOSAL, 100, 700m), takeover);

        TradeTaxCalculation sale = results.OfType<TradeTaxCalculation>().Single(t => t.AssetName == "NEWCO" && t.AcquisitionDisposal == TradeType.DISPOSAL);
        sale.UnmatchedQty.ShouldBe(0m);
        sale.TotalAllowableCost.Amount.ShouldBe(500m, 0.01m);
        pools.GetExistingOrInitialise("NEWCO").Quantity.ShouldBe(100m);
    }

    [Fact]
    public void ReturnOfCapital_MidnightSaleOfWholeHoldingOnSameDate_ReducesCostBeforeSale()
    {
        ReturnOfCapitalCorporateAction roc = new() { AssetName = "ROC", Date = ActionDate, Amount = new DescribedMoney(50m, "GBP", 1, "Return of capital") };
        var (results, pools) = Calculate(Trade("ROC", new DateTime(2024, 1, 2), TradeType.ACQUISITION, 100, 1000m), Trade("ROC", ActionDate, TradeType.DISPOSAL, 100, 1500m), roc);

        TradeTaxCalculation sale = results.OfType<TradeTaxCalculation>().Single(t => t.AcquisitionDisposal == TradeType.DISPOSAL);
        sale.TotalAllowableCost.Amount.ShouldBe(950m, 0.01m);
        pools.GetExistingOrInitialise("ROC").AcquisitionCostInBaseCurrency.Amount.ShouldBe(0m, 0.01m);
    }

    [Fact]
    public void PartnerGift_SameDayAsMidnightPurchase_StillProcessedAfterPurchase()
    {
        PartnerTransferCorporateAction gift = new() { AssetName = "GIFT", Date = ActionDate, Direction = PartnerTransferDirection.GiftToPartner, Quantity = 20m };
        var (_, pools) = Calculate(Trade("GIFT", ActionDate, TradeType.ACQUISITION, 20, 200m), gift);

        pools.GetExistingOrInitialise("GIFT").Quantity.ShouldBe(0m);
    }
}
