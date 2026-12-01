using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel.Options;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;

using System.Globalization;

using UnitTest.Helper;

namespace UnitTest.Test.Reproduction;

/// <summary>
/// Long calls bought on two days. At expiry one is sold, two are exercised and one expires.
/// The Section 104 match line must show the actual sale proceeds, not the proceeds spread over the exercised contracts as well,
/// so that the match lines add up to the disposal's total.
/// </summary>
public class OptionMixedDisposalMatchLinesTest
{
    private const string Option = "ABC230317C00050000";
    private static readonly DateTime Expiry = DateTime.Parse("17-Mar-23 16:00:00", CultureInfo.InvariantCulture);

    private static OptionTrade CallTrade(string date, TradeReason reason, TradeType type, decimal qty, decimal proceeds, decimal expense = 0) => new()
    {
        AssetName = Option,
        Date = DateTime.Parse(date, CultureInfo.InvariantCulture),
        Underlying = "ABC",
        StrikePrice = new WrappedMoney(50),
        ExpiryDate = Expiry,
        PUTCALL = PUTCALL.CALL,
        Multiplier = 100,
        TradeReason = reason,
        Quantity = qty,
        GrossProceed = new DescribedMoney(proceeds, "GBP", 1),
        Expenses = expense == 0 ? [] : [new DescribedMoney(expense, "GBP", 1)],
        AcquisitionDisposal = type,
        Description = $"{reason} {type}"
    };

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Section104MatchLinesAddUpToDisposalTotal(decimal exerciseFee)
    {
        Trade buyStock = new()
        {
            AssetName = "ABC",
            Date = Expiry,
            Quantity = 200,
            GrossProceed = new DescribedMoney(10000, "GBP", 1),
            AcquisitionDisposal = TradeType.ACQUISITION,
            Description = "Exercised calls to buy 200 ABC",
            TradeReason = TradeReason.OwnerExerciseOption
        };
        List<TaxEvent> events =
        [
            CallTrade("01-Feb-23 10:00:00", TradeReason.OrderedTrade, TradeType.ACQUISITION, 2, 500),
            CallTrade("08-Feb-23 10:00:00", TradeReason.OrderedTrade, TradeType.ACQUISITION, 2, 504),
            CallTrade("17-Mar-23 10:00:00", TradeReason.OrderedTrade, TradeType.DISPOSAL, 1, 149),
            CallTrade("17-Mar-23 16:00:00", TradeReason.OwnerExerciseOption, TradeType.DISPOSAL, 2, 0, exerciseFee),
            CallTrade("17-Mar-23 16:00:00", TradeReason.Expired, TradeType.DISPOSAL, 1, 0),
            buyStock,
        ];

        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(events, out _);

        OptionTradeTaxCalculation optionDisposal = result.OfType<OptionTradeTaxCalculation>().Single(t => t.AcquisitionDisposal == TradeType.DISPOSAL);
        optionDisposal.TotalProceeds.ShouldBe(new WrappedMoney(149));
        optionDisposal.TotalAllowableCost.ShouldBe(new WrappedMoney(502)); // 2 x 251 average cost (1 sold, 1 expired)
        optionDisposal.Gain.ShouldBe(new WrappedMoney(-353));
        optionDisposal.MatchHistory.Sum(m => m.BaseCurrencyMatchDisposalProceed).ShouldBe(new WrappedMoney(149));
        optionDisposal.MatchHistory.Sum(m => m.BaseCurrencyMatchAllowableCost).ShouldBe(new WrappedMoney(502));
        optionDisposal.MatchHistory.Sum(m => m.MatchGain).ShouldBe(new WrappedMoney(-353));
        buyStock.NetProceed.ShouldBe(new WrappedMoney(10502 + exerciseFee));
    }

    /// <summary>
    /// S6: a third call bought on the expiry morning, then one sold and two exercised. Totals must reconcile whatever the exercise fee.
    /// </summary>
    [Theory]
    [InlineData(0, "17-Mar-23 09:30:00")]
    [InlineData(3, "17-Mar-23 09:30:00")]
    [InlineData(0, "17-Mar-23 11:00:00")] // same-day purchase after the sale
    [InlineData(3, "17-Mar-23 11:00:00")]
    public void SameDayPurchaseWithExerciseReconciles(decimal exerciseFee, string sameDayBuyTime)
    {
        Trade buyStock = new()
        {
            AssetName = "ABC",
            Date = Expiry,
            Quantity = 200,
            GrossProceed = new DescribedMoney(10000, "GBP", 1),
            AcquisitionDisposal = TradeType.ACQUISITION,
            Description = "Exercised calls to buy 200 ABC",
            TradeReason = TradeReason.OwnerExerciseOption
        };
        List<TaxEvent> events =
        [
            CallTrade("01-Feb-23 10:00:00", TradeReason.OrderedTrade, TradeType.ACQUISITION, 2, 402),
            CallTrade(sameDayBuyTime, TradeReason.OrderedTrade, TradeType.ACQUISITION, 1, 101),
            CallTrade("17-Mar-23 10:00:00", TradeReason.OrderedTrade, TradeType.DISPOSAL, 1, 149),
            CallTrade("17-Mar-23 16:00:00", TradeReason.OwnerExerciseOption, TradeType.DISPOSAL, 2, 0, exerciseFee),
            buyStock,
        ];

        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(events, out _);

        OptionTradeTaxCalculation optionDisposal = result.OfType<OptionTradeTaxCalculation>().Single(t => t.AcquisitionDisposal == TradeType.DISPOSAL);
        // Premiums paid 503 + fee = option loss/gain + amount rolled into the stock; the sale proceeds 149 are the only cash back.
        WrappedMoney rolledIntoStock = buyStock.NetProceed - new WrappedMoney(10000);
        (rolledIntoStock - optionDisposal.Gain).Amount.ShouldBe(503 + exerciseFee - 149, 0.01m);
        optionDisposal.MatchHistory.Sum(m => m.BaseCurrencyMatchDisposalProceed).Amount.ShouldBe(optionDisposal.TotalProceeds.Amount, 0.01m);
        optionDisposal.MatchHistory.Sum(m => m.BaseCurrencyMatchAllowableCost).Amount.ShouldBe(optionDisposal.TotalAllowableCost.Amount, 0.01m);
        optionDisposal.TotalProceeds.Amount.ShouldBe(149, 0.01m);
        // Pro-rata treatment: exercise is spread over the same-day match and the pool, whatever time the same-day purchase was made.
        optionDisposal.Gain.Amount.ShouldBe(-18.67m, 0.01m);
        rolledIntoStock.Amount.ShouldBe(335.33m + exerciseFee, 0.01m);
    }
}
