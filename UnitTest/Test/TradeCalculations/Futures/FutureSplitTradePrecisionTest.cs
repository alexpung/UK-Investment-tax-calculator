using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;

using System.Globalization;

using UnitTest.Helper;

namespace UnitTest.Test.TradeCalculations.Futures;

/// <summary>
/// A single order that closes a short position and opens a long one is split in proportion to its quantity.
/// Splitting 3 contracts into 1 and 2 must not leave a rounding residue from the 2/3 ratio, which the yearly totals
/// (rounded to whole pounds) would turn into a £1 difference.
/// </summary>
public class FutureSplitTradePrecisionTest
{
    private static FutureContractTrade CreateTrade(string date, TradeType tradeType, decimal quantity, decimal contractValue, decimal commission, decimal fxRate) => new()
    {
        AssetName = "ESU4",
        AcquisitionDisposal = tradeType,
        Date = DateTime.Parse(date, CultureInfo.InvariantCulture),
        Description = "ES 20SEP24",
        Quantity = quantity,
        Expenses = [new DescribedMoney() { Description = "Commission", Amount = new(commission, "USD"), FxRate = fxRate }],
        GrossProceed = new() { Amount = WrappedMoney.GetBaseCurrencyZero() },
        ContractValue = new() { Amount = new WrappedMoney(contractValue, "USD"), FxRate = fxRate }
    };

    [Fact]
    public void SplitTrade_TwoThirds_KeepsExactContractValueAndExpenses()
    {
        FutureContractTrade trade = CreateTrade("20-Jun-24 10:00:00", TradeType.ACQUISITION, 3, 816000m, 7.5m, 0.78m);

        FutureContractTrade split = trade.SplitTrade(2);

        split.ContractValue.Amount.Amount.ShouldBe(544000m);
        split.Expenses[0].Amount.Amount.ShouldBe(5m);
    }

    [Fact]
    public void PositionFlip_YearlyProceedsAreNotRoundedDown()
    {
        List<Trade> trades =
        [
            CreateTrade("03-Jun-24 10:00:00", TradeType.DISPOSAL, 1, 270000m, 2.5m, 0.79m),   // open short 1
            CreateTrade("20-Jun-24 10:00:00", TradeType.ACQUISITION, 3, 816000m, 7.5m, 0.78m), // close short 1 and open long 2
            CreateTrade("15-Jul-24 10:00:00", TradeType.DISPOSAL, 2, 550000m, 5m, 0.77m),     // close long 2
        ];
        List<ITradeTaxCalculation> calculations = TradeCalculationHelper.CalculateTrades(trades, out _);
        TradeCalculationResult result = new(new UKTaxYear(), new ResidencyStatusRecord());
        result.SetResult(calculations);

        // Long: (550000 - 544000) * 0.77 = 4620, less dealing costs 5 * 0.78 + 5 * 0.77 = 7.75
        ITradeTaxCalculation closeLong = calculations.Single(trade => trade.AssetName == "ESU4" && trade.AcquisitionDisposal == TradeType.DISPOSAL);
        closeLong.TotalProceeds.ShouldBe(new WrappedMoney(4620m));
        closeLong.Gain.ShouldBe(new WrappedMoney(4612.25m));
        result.GetDisposalProceeds([2024]).ShouldBe(new WrappedMoney(4620m));
    }
}
