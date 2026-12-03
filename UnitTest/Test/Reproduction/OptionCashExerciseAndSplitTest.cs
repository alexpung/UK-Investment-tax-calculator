using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel.Options;
using InvestmentTaxCalculator.Parser.InteractiveBrokersXml;

using UnitTest.Helper;

namespace UnitTest.Test.Reproduction;

public class OptionCashExerciseAndSplitTest
{
    private static string Order(string symbol, string underlying, string strike, string expiry, string putCall, string dateTime, int qty, decimal proceeds, string notes = "") =>
        $"""<Order currency="GBP" fxRateToBase="1" assetCategory="OPT" symbol="{symbol}" description="{symbol}" underlyingSymbol="{underlying}" multiplier="100" strike="{strike}" expiry="{expiry}" putCall="{putCall}" dateTime="{dateTime}" quantity="{qty}" proceeds="{proceeds}" taxes="0" ibCommission="0" ibCommissionCurrency="GBP" notes="{notes}" buySell="{(qty > 0 ? "BUY" : "SELL")}" isin="" levelOfDetail="ORDER" />""";

    private static List<ITradeTaxCalculation> Calculate(string orders, string funds = "")
    {
        string xml = $"""
            <FlexQueryResponse queryName="Tax" type="AF"><FlexStatements count="1">
            <FlexStatement accountId="Test" fromDate="01-Jan-23" toDate="31-Dec-23" period="X" whenGenerated="01-Jan-24 00:00:00">
            <StmtFunds>{funds}</StmtFunds>
            <Trades>{orders}</Trades>
            </FlexStatement></FlexStatements></FlexQueryResponse>
            """;
        TaxEventLists taxEventLists = new IBParseController(new AssetTypeToLoadSetting()).ParseFile(xml);
        return TradeCalculationHelper.CalculateTrades([.. taxEventLists.Trades, .. taxEventLists.OptionTrades, .. taxEventLists.CashSettlements], out _);
    }

    /// <summary>
    /// A cash-settled exercise is a disposal for the cash received (TCGA 1992 s144A(3)), so unlike a delivery-settled exercise it is
    /// matched with a purchase of the same option in the next 30 days. 2 calls bought for £400; 1 exercised for £300 cash on 1 Aug;
    /// 1 bought again for £250 on 10 Aug; 2 expire. Exercise: £300 - £250 = £50 gain. Expiry: the 2 pool calls, £400 loss.
    /// </summary>
    [Fact]
    public void CashSettledExerciseIsMatchedWithPurchaseWithin30Days()
    {
        const string symbol = "IDX   231215C04000000";
        string Call(string dateTime, int qty, decimal proceeds, string notes = "") => Order(symbol, "IDX", "4000", "15-Dec-23", "C", dateTime, qty, proceeds, notes);
        string funds = $"""<StatementOfFundsLine currency="GBP" fxRateToBase="1" date="01-Aug-23" reportDate="01-Aug-23" assetCategory="OPT" symbol="{symbol}" activityDescription="Option Cash Settlement for: Exercise ( IDX 15DEC23 4000 C )" amount="300" activityCode="ADJ" levelOfDetail="Currency" />""";

        List<ITradeTaxCalculation> result = Calculate(
            Call("01-Jun-23 10:00:00", 2, -400) + Call("01-Aug-23 16:20:00", -1, 0, "Ex;C") + Call("10-Aug-23 10:00:00", 1, -250) + Call("15-Dec-23 16:20:00", -2, 0, "Ep;C"),
            funds);

        List<OptionTradeTaxCalculation> disposals = [.. result.OfType<OptionTradeTaxCalculation>().Where(trade => trade.AcquisitionDisposal == TradeType.DISPOSAL).OrderBy(trade => trade.Date)];
        disposals[0].MatchHistory.ShouldHaveSingleItem().TradeMatchType.ShouldBe(TaxMatchType.BED_AND_BREAKFAST);
        disposals[0].Gain.ShouldBe(new WrappedMoney(50));
        disposals[1].Gain.ShouldBe(new WrappedMoney(-400));
    }

    /// <summary>
    /// A closing trade of 3 contracts (1 sold, 1 expired, 1 exercised) matched with a same-day purchase of 2 is split into thirds.
    /// The parts must add up to exactly 2. Otherwise the parts overshoot by 0.0000000000000000000000000001 and the trades get a
    /// spurious match of a negative quantity, with the Section 104 match short by the same amount.
    /// </summary>
    [Fact]
    public void SplitIntoThirdsAddsUpExactly()
    {
        const string symbol = "XYZ  15-Sep-23C50";
        string Call(string dateTime, int qty, decimal proceeds, string notes = "") => Order(symbol, "XYZ", "50", "15-Sep-23", "C", dateTime, qty, proceeds, notes);
        const string shares = """<Order currency="GBP" fxRateToBase="1" assetCategory="STK" symbol="XYZ" description="XYZ" dateTime="15-Sep-23 16:20:00" quantity="100" proceeds="-5000" taxes="0" ibCommission="0" ibCommissionCurrency="GBP" notes="Ex;O" buySell="BUY" isin="" levelOfDetail="ORDER" />""";

        List<ITradeTaxCalculation> result = Calculate(
            Call("01-Jun-23 10:00:00", 1, -100) + Call("15-Sep-23 09:30:00", 2, -100) + Call("15-Sep-23 11:00:00", -1, 120)
            + Call("15-Sep-23 16:20:00", -1, 0, "Ep;C") + Call("15-Sep-23 16:20:00", -1, 0, "Ex;C") + shares);

        foreach (OptionTradeTaxCalculation trade in result.OfType<OptionTradeTaxCalculation>())
        {
            trade.UnmatchedQty.ShouldBe(0m);
            trade.MatchHistory.ShouldAllBe(match => match.MatchDisposalQty > 0);
            trade.MatchHistory.Sum(match => match.MatchDisposalQty).ShouldBe(trade.TotalQty);
            Should.NotThrow(trade.PrintToTextFile);
        }
    }

    /// <summary>
    /// A cash-settled put written for £1 with £2 commission (net premium -£1) and assigned in a later tax year with £100 paid.
    /// The settlement disposal must keep the £1 premium and £2 costs separately (a trade's gross proceeds cannot be negative)
    /// and give a £101 loss.
    /// </summary>
    [Fact]
    public void CashSettledAssignmentWithCostsAbovePremium()
    {
        const string symbol = "IDX   240419P04000000";
        string orders =
            $"""<Order currency="GBP" fxRateToBase="1" assetCategory="OPT" symbol="{symbol}" description="{symbol}" underlyingSymbol="IDX" multiplier="100" strike="4000" expiry="19-Apr-24" putCall="P" dateTime="01-Mar-24 10:00:00" quantity="-1" proceeds="1" taxes="0" ibCommission="-2" ibCommissionCurrency="GBP" notes="" buySell="SELL" isin="" levelOfDetail="ORDER" />""" +
            $"""<Order currency="GBP" fxRateToBase="1" assetCategory="OPT" symbol="{symbol}" description="{symbol}" underlyingSymbol="IDX" multiplier="100" strike="4000" expiry="19-Apr-24" putCall="P" dateTime="19-Apr-24 16:20:00" quantity="1" proceeds="0" taxes="0" ibCommission="0" ibCommissionCurrency="GBP" notes="A;C" buySell="BUY" isin="" levelOfDetail="ORDER" />""";
        string funds = $"""<StatementOfFundsLine currency="GBP" fxRateToBase="1" date="19-Apr-24" reportDate="19-Apr-24" assetCategory="OPT" symbol="{symbol}" activityDescription="Option Cash Settlement for: Assignment ( IDX 19APR24 4000 P )" amount="-100" activityCode="ADJ" levelOfDetail="Currency" />""";

        List<ITradeTaxCalculation> result = Calculate(orders, funds);

        OptionTradeTaxCalculation settlement = result.OfType<OptionTradeTaxCalculation>()
            .Where(trade => trade.AcquisitionDisposal == TradeType.DISPOSAL).OrderBy(trade => trade.Date).Last();
        settlement.Date.Year.ShouldBe(2024);
        settlement.Date.Month.ShouldBe(4);
        Trade settlementTrade = settlement.TradeList.ShouldHaveSingleItem();
        settlementTrade.GrossProceed.BaseCurrencyAmount.ShouldBe(new WrappedMoney(1));
        settlementTrade.Expenses.Sum(expense => expense.BaseCurrencyAmount.Amount).ShouldBe(2);
        settlement.TotalProceeds.ShouldBe(new WrappedMoney(-1));
        settlement.TotalAllowableCost.ShouldBe(new WrappedMoney(100));
        settlement.Gain.ShouldBe(new WrappedMoney(-101));
    }
}
