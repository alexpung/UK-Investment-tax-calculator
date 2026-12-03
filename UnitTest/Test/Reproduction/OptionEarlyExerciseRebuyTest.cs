using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel.Options;
using InvestmentTaxCalculator.Parser.InteractiveBrokersXml;

using UnitTest.Helper;

namespace UnitTest.Test.Reproduction;

/// <summary>
/// Two calls bought for £400. On 1 Aug some are sold and/or one is exercised early, then the same option is bought again
/// within 30 days and the rest expire. An exercise is not a disposal, so the exercised contract must not be matched with the
/// repurchase: its £200 average cost rolls into the shares, and only the sold contract is matched under the 30-day rule.
/// </summary>
public class OptionEarlyExerciseRebuyTest
{
    private static string Option(string dateTime, int qty, decimal proceeds, string notes = "") =>
        $"""<Order currency="GBP" fxRateToBase="1" assetCategory="OPT" symbol="XYZ  15-Sep-23C50" description="XYZ 15SEP23 50 C" underlyingSymbol="XYZ" multiplier="100" strike="50" expiry="15-Sep-23" putCall="C" dateTime="{dateTime}" quantity="{qty}" proceeds="{proceeds}" taxes="0" ibCommission="0" ibCommissionCurrency="GBP" notes="{notes}" buySell="{(qty > 0 ? "BUY" : "SELL")}" isin="" levelOfDetail="ORDER" />""";

    private const string ExercisedStock =
        """<Order currency="GBP" fxRateToBase="1" assetCategory="STK" symbol="XYZ" description="XYZ" dateTime="01-Aug-23 16:20:00" quantity="100" proceeds="-5000" taxes="0" ibCommission="0" ibCommissionCurrency="GBP" notes="Ex;O" buySell="BUY" isin="" levelOfDetail="ORDER" />""";

    public static TheoryData<string, decimal, decimal, decimal> Scenarios => new()
    {
        // sell 1 + exercise 1, rebuy 1 for 220, 1 expires: sale +30 (250 - 220), expiry -200 (pool)
        { Option("01-Aug-23 10:00:00", -1, 250) + Option("10-Aug-23 10:00:00", 1, -220) + Option("15-Sep-23 16:20:00", -1, 0, "Ep;C"), 30, -200, 200 },
        // sell 1 + exercise 1, rebuy 2 for 440, 2 expire: sale +30, expiry -420 (200 left in pool + 220 unmatched rebuy)
        { Option("01-Aug-23 10:00:00", -1, 250) + Option("10-Aug-23 10:00:00", 2, -440) + Option("15-Sep-23 16:20:00", -2, 0, "Ep;C"), 30, -420, 200 },
        // exercise 1 only, rebuy 1 for 220, 2 expire: exercise has no gain, expiry -420
        { Option("10-Aug-23 10:00:00", 1, -220) + Option("15-Sep-23 16:20:00", -2, 0, "Ep;C"), 0, -420, 200 },
    };

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void ExercisedContractIsNotMatchedWithRepurchase(string otherOrders, decimal augustGain, decimal expiryGain, decimal rolledIntoStock)
    {
        string xml = $"""
            <FlexQueryResponse queryName="Tax" type="AF"><FlexStatements count="1">
            <FlexStatement accountId="Test" fromDate="01-Jan-23" toDate="31-Dec-23" period="X" whenGenerated="01-Jan-24 00:00:00">
            <Trades>
            {Option("01-Jun-23 10:00:00", 2, -400)}
            {Option("01-Aug-23 16:20:00", -1, 0, "Ex;C")}
            {ExercisedStock}
            {otherOrders}
            </Trades>
            </FlexStatement></FlexStatements></FlexQueryResponse>
            """;
        TaxEventLists taxEventLists = new IBParseController(new AssetTypeToLoadSetting()).ParseFile(xml);

        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades([.. taxEventLists.Trades, .. taxEventLists.OptionTrades], out _);

        List<OptionTradeTaxCalculation> optionDisposals = [.. result.OfType<OptionTradeTaxCalculation>()
            .Where(calc => calc.AcquisitionDisposal == TradeType.DISPOSAL).OrderBy(calc => calc.Date)];
        optionDisposals.Count.ShouldBe(2);
        OptionTradeTaxCalculation august = optionDisposals[0];
        august.Gain.Amount.ShouldBe(augustGain);
        august.MatchHistory.Sum(match => match.BaseCurrencyMatchDisposalProceed).ShouldBe(august.TotalProceeds);
        optionDisposals[1].Gain.Amount.ShouldBe(expiryGain);
        Trade exercisedStock = taxEventLists.Trades.Single(trade => trade.TradeReason == TradeReason.OwnerExerciseOption);
        exercisedStock.NetProceed.Amount.ShouldBe(5000 + rolledIntoStock);
    }
}
