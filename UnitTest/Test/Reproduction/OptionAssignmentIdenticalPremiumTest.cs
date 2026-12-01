using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;

using System.Globalization;

using UnitTest.Helper;

namespace UnitTest.Test.Reproduction;

/// <summary>
/// Two puts written on different days for the same premium and both assigned. Each written put rolls an identical premium
/// adjustment into the assigned stock purchase; both must be applied, not deduplicated as if they were the same adjustment.
/// </summary>
public class OptionAssignmentIdenticalPremiumTest
{
    private static OptionTrade WritePut(string date) => new()
    {
        AssetName = "ABC230317P00050000",
        Date = DateTime.Parse(date, CultureInfo.InvariantCulture),
        Underlying = "ABC",
        StrikePrice = new WrappedMoney(50),
        ExpiryDate = DateTime.Parse("17-Mar-23 16:00:00", CultureInfo.InvariantCulture),
        PUTCALL = PUTCALL.PUT,
        Multiplier = 100,
        TradeReason = TradeReason.OrderedTrade,
        Quantity = 1,
        GrossProceed = new DescribedMoney(200, "GBP", 1),
        AcquisitionDisposal = TradeType.DISPOSAL,
        Description = "Write ABC put"
    };

    [Fact]
    public void BothIdenticalPremiumsReduceAssignedStockCost()
    {
        OptionTrade assignment = new()
        {
            AssetName = "ABC230317P00050000",
            Date = DateTime.Parse("17-Mar-23 16:00:00", CultureInfo.InvariantCulture),
            Underlying = "ABC",
            StrikePrice = new WrappedMoney(50),
            ExpiryDate = DateTime.Parse("17-Mar-23 16:00:00", CultureInfo.InvariantCulture),
            PUTCALL = PUTCALL.PUT,
            Multiplier = 100,
            TradeReason = TradeReason.OptionAssigned,
            Quantity = 2,
            GrossProceed = new DescribedMoney(0, "GBP", 1),
            AcquisitionDisposal = TradeType.ACQUISITION,
            Description = "ABC put assigned"
        };
        Trade buyStock = new()
        {
            AssetName = "ABC",
            Date = DateTime.Parse("17-Mar-23 16:00:00", CultureInfo.InvariantCulture),
            Quantity = 200,
            GrossProceed = new DescribedMoney(10000, "GBP", 1),
            AcquisitionDisposal = TradeType.ACQUISITION,
            Description = "Assigned put to buy 200 ABC",
            TradeReason = TradeReason.OptionAssigned
        };
        Trade sellStock = new()
        {
            AssetName = "ABC",
            Date = DateTime.Parse("20-Mar-23 10:00:00", CultureInfo.InvariantCulture),
            Quantity = 200,
            GrossProceed = new DescribedMoney(11000, "GBP", 1),
            AcquisitionDisposal = TradeType.DISPOSAL,
            Description = "Sell 200 ABC"
        };

        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(
            [WritePut("01-Feb-23 10:00:00"), WritePut("08-Feb-23 10:00:00"), assignment, buyStock, sellStock], out _);

        ITradeTaxCalculation stockDisposal = result.Single(t => t is TradeTaxCalculation { AssetName: "ABC", AcquisitionDisposal: TradeType.DISPOSAL });
        stockDisposal.TotalAllowableCost.ShouldBe(new WrappedMoney(9600)); // 10000 - 200 - 200
        stockDisposal.Gain.ShouldBe(new WrappedMoney(1400));
        buyStock.TradeEvents.Count.ShouldBe(2);
    }

    private static OptionTrade BuyCall(string date) => new()
    {
        AssetName = "ABC230317C00050000",
        Date = DateTime.Parse(date, CultureInfo.InvariantCulture),
        Underlying = "ABC",
        StrikePrice = new WrappedMoney(50),
        ExpiryDate = DateTime.Parse("17-Mar-23 16:00:00", CultureInfo.InvariantCulture),
        PUTCALL = PUTCALL.CALL,
        Multiplier = 100,
        TradeReason = TradeReason.OrderedTrade,
        Quantity = 1,
        GrossProceed = new DescribedMoney(200, "GBP", 1),
        AcquisitionDisposal = TradeType.ACQUISITION,
        Description = "Buy ABC call"
    };

    [Fact]
    public void BothIdenticalPremiumsAddToExercisedStockCost()
    {
        OptionTrade exercise = new()
        {
            AssetName = "ABC230317C00050000",
            Date = DateTime.Parse("17-Mar-23 16:00:00", CultureInfo.InvariantCulture),
            Underlying = "ABC",
            StrikePrice = new WrappedMoney(50),
            ExpiryDate = DateTime.Parse("17-Mar-23 16:00:00", CultureInfo.InvariantCulture),
            PUTCALL = PUTCALL.CALL,
            Multiplier = 100,
            TradeReason = TradeReason.OwnerExerciseOption,
            Quantity = 2,
            GrossProceed = new DescribedMoney(0, "GBP", 1),
            AcquisitionDisposal = TradeType.DISPOSAL,
            Description = "ABC call exercised"
        };
        Trade buyStock = new()
        {
            AssetName = "ABC",
            Date = DateTime.Parse("17-Mar-23 16:00:00", CultureInfo.InvariantCulture),
            Quantity = 200,
            GrossProceed = new DescribedMoney(10000, "GBP", 1),
            AcquisitionDisposal = TradeType.ACQUISITION,
            Description = "Exercised call to buy 200 ABC",
            TradeReason = TradeReason.OwnerExerciseOption
        };
        Trade sellStock = new()
        {
            AssetName = "ABC",
            Date = DateTime.Parse("20-Mar-23 10:00:00", CultureInfo.InvariantCulture),
            Quantity = 200,
            GrossProceed = new DescribedMoney(11000, "GBP", 1),
            AcquisitionDisposal = TradeType.DISPOSAL,
            Description = "Sell 200 ABC"
        };

        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(
            [BuyCall("01-Feb-23 10:00:00"), BuyCall("08-Feb-23 10:00:00"), exercise, buyStock, sellStock], out _);

        ITradeTaxCalculation stockDisposal = result.Single(t => t is TradeTaxCalculation { AssetName: "ABC", AcquisitionDisposal: TradeType.DISPOSAL });
        stockDisposal.TotalAllowableCost.ShouldBe(new WrappedMoney(10400)); // 10000 + 200 + 200
        stockDisposal.Gain.ShouldBe(new WrappedMoney(600));
    }
}
