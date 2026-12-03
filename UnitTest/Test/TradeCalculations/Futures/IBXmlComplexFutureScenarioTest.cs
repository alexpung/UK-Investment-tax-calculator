using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Futures;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.Parser.InteractiveBrokersXml;
using InvestmentTaxCalculator.Parser.Json;
using InvestmentTaxCalculator.Services;
using InvestmentTaxCalculator.Services.PdfExport.Sections;

using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;


using UnitTest.Helper;

namespace UnitTest.Test.TradeCalculations.Futures;

/// <summary>
/// End to end future contract scenarios: parse TaxExamples/Future Contract/InteractiveBrokersFutureContractComplexExample.xml
/// and check the gains against figures worked out by hand. Each scenario uses its own symbol, see the comments in the XML.
/// All contract value gains are converted with the FX rate of the closing trade, dealing costs with the FX rate of their own trade.
/// </summary>
public class IBXmlComplexFutureScenarioTest
{
    private const decimal Tolerance = 0.000001m;
    private static readonly string _xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Test", "resource", "Futures",
        "InteractiveBrokersFutureContractComplexExample.xml"));

    private static List<FutureContractTrade> ParseFutures() =>
        new IBParseController(new AssetTypeToLoadSetting()).ParseFile(_xml).FutureContractTrades;

    private static List<FutureTradeTaxCalculation> Calculate(out UkSection104Pools section104Pools) =>
        Calculate(ParseFutures(), out section104Pools);

    private static List<FutureTradeTaxCalculation> Calculate(List<FutureContractTrade> trades, out UkSection104Pools section104Pools) =>
        [.. TradeCalculationHelper.CalculateTrades(trades, out section104Pools).OfType<FutureTradeTaxCalculation>()];

    private static FutureTradeTaxCalculation Find(List<FutureTradeTaxCalculation> results, string assetName, PositionType positionType, string date) =>
        results.Single(calc => calc.AssetName == assetName && calc.PositionType == positionType && calc.Date.Date == DateTime.Parse(date));

    private static void ShouldHaveResult(ITradeTaxCalculation calc, decimal proceeds, decimal allowableCost, decimal gain)
    {
        calc.TotalProceeds.Amount.ShouldBe(proceeds, Tolerance);
        calc.TotalAllowableCost.Amount.ShouldBe(allowableCost, Tolerance);
        calc.Gain.Amount.ShouldBe(gain, Tolerance);
    }

    [Fact]
    public void ParserReadsOnlyOrderLevelFutureRows()
    {
        List<FutureContractTrade> trades = ParseFutures();

        trades.Count.ShouldBe(22); // the EXECUTION row repeating the first ZH4 order is ignored
        trades.ShouldAllBe(trade => trade.AssetType == AssetCategoryType.FUTURE);
        trades.ShouldAllBe(trade => trade.GrossProceed.Amount.Amount == 0m);
        trades.ShouldAllBe(trade => trade.ContractValue.Amount.Amount > 0m);
        FutureContractTrade flip = trades.Single(trade => trade.AssetName == "ESZ4" && trade.Quantity == 5);
        flip.AcquisitionDisposal.ShouldBe(TradeType.DISPOSAL);
        flip.ContractValue.Amount.ShouldBe(new WrappedMoney(1300000m, "USD"));
        flip.ContractValue.FxRate.ShouldBe(0.78m);
        flip.Expenses.Single().BaseCurrencyAmount.Amount.ShouldBe(7.8m, Tolerance); // 10 USD * 0.78
    }

    [Fact]
    public void Scenario1_SingleOrderFlipsLongToShort()
    {
        List<FutureTradeTaxCalculation> results = Calculate(out UkSection104Pools pools);

        // The 5 lot sell is split into a 3 lot long close and a 2 lot short open, each with its share of contract value and commission.
        FutureTradeTaxCalculation closeLong = Find(results, "ESZ4", PositionType.CLOSELONG, "2024-01-15");
        FutureTradeTaxCalculation openShort = Find(results, "Short ESZ4", PositionType.OPENSHORT, "2024-01-15");
        closeLong.TotalQty.ShouldBe(3);
        closeLong.TotalContractValue.Amount.ShouldBe(780000m);
        openShort.TotalQty.ShouldBe(2);
        openShort.TotalContractValue.Amount.ShouldBe(520000m);
        openShort.AcquisitionDisposal.ShouldBe(TradeType.ACQUISITION);

        // (780,000 - 750,000) * 0.78 = 23,400. Cost: 6 USD * 0.80 + 6 USD * 0.78 = 9.48
        closeLong.MatchHistory.Count.ShouldBe(1);
        closeLong.MatchHistory[0].TradeMatchType.ShouldBe(TaxMatchType.SECTION_104);
        ShouldHaveResult(closeLong, 23400m, 9.48m, 23390.52m);

        // Closed more than 30 days later, so matched with the short Section 104 pool.
        // (520,000 - 500,000) * 0.79 = 15,800. Cost: 4 USD * 0.78 + 4 USD * 0.79 = 6.28
        FutureTradeTaxCalculation closeShort = Find(results, "Short ESZ4", PositionType.CLOSESHORT, "2024-03-05");
        closeShort.MatchHistory.Count.ShouldBe(1);
        closeShort.MatchHistory[0].TradeMatchType.ShouldBe(TaxMatchType.SECTION_104);
        FutureTradeMatch match = (FutureTradeMatch)closeShort.MatchHistory[0];
        match.MatchBuyContractValue.Amount.ShouldBe(500000m);
        match.MatchSellContractValue.Amount.ShouldBe(520000m);
        ShouldHaveResult(closeShort, 15800m, 6.28m, 15793.72m);

        pools.GetExistingOrInitialise("ESZ4").Quantity.ShouldBe(0);
        pools.GetExistingOrInitialise("Short ESZ4").Quantity.ShouldBe(0);
    }

    [Fact]
    public void Scenario2_ShortPositionBedAndBreakfast()
    {
        List<FutureTradeTaxCalculation> results = Calculate(out UkSection104Pools pools);

        // The 10-Feb close is matched with the short reopened on 20-Feb, not with the short opened on 01-Feb.
        // (20,600,000 - 21,000,000) * 0.0053 = -2,120, a payment added to cost. Cost: 1000 JPY * 0.0052 + 1000 JPY * 0.0053 + 2120
        FutureTradeTaxCalculation bedAndBreakfast = Find(results, "Short NKZ4", PositionType.CLOSESHORT, "2024-02-10");
        bedAndBreakfast.MatchHistory.Count.ShouldBe(1);
        bedAndBreakfast.MatchHistory[0].TradeMatchType.ShouldBe(TaxMatchType.BED_AND_BREAKFAST);
        bedAndBreakfast.MatchHistory[0].MatchedBuyTrade!.Date.ShouldBe(DateTime.Parse("2024-02-20 09:00:00"));
        ShouldHaveResult(bedAndBreakfast, 0m, 2130.5m, -2130.5m);

        // The 01-May close takes the 01-Feb short from the pool.
        // (20,000,000 - 19,000,000) * 0.0050 = 5,000. Cost: 1000 JPY * 0.0054 + 1000 JPY * 0.0050 = 10.4
        FutureTradeTaxCalculation section104 = Find(results, "Short NKZ4", PositionType.CLOSESHORT, "2024-05-01");
        section104.MatchHistory.Count.ShouldBe(1);
        section104.MatchHistory[0].TradeMatchType.ShouldBe(TaxMatchType.SECTION_104);
        ShouldHaveResult(section104, 5000m, 10.4m, 4989.6m);

        // In JPY the matches add up to the overall result of the trades: -400,000 + 1,000,000 = 20,000,000 - 21,000,000 + 20,600,000 - 19,000,000
        UkSection104 pool = pools.GetExistingOrInitialise("Short NKZ4");
        pool.Quantity.ShouldBe(0);
        pool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(0m, Tolerance);
        results.ShouldNotContain(calc => calc.AssetName == "NKZ4");
    }

    [Fact]
    public void Scenario3_PositionFlipsTwiceOnTheSameDay()
    {
        List<FutureTradeTaxCalculation> results = Calculate(out UkSection104Pools pools);

        FutureTradeTaxCalculation closeLong = Find(results, "FDAXH4", PositionType.CLOSELONG, "2024-03-11");
        closeLong.TotalQty.ShouldBe(4);
        closeLong.MatchHistory.Count.ShouldBe(2);

        // Same day: 1 lot reopened long at 104,000 against 1/4 of the close at 420,000.
        // (105,000 - 104,000) * 0.85 = 850. Cost: 2 EUR * 0.85 + 8 EUR * 0.85 / 4 = 3.4
        TradeMatch sameDay = closeLong.MatchHistory[0];
        sameDay.TradeMatchType.ShouldBe(TaxMatchType.SAME_DAY);
        sameDay.MatchDisposalQty.ShouldBe(1);
        sameDay.MatchGain.Amount.ShouldBe(846.6m, Tolerance);

        // Section 104: the other 3 lots against 3/4 of the 04-Mar purchase.
        // (315,000 - 300,000) * 0.85 = 12,750. Cost: 8 EUR * 0.86 * 3/4 + 8 EUR * 0.85 * 3/4 = 10.26
        TradeMatch section104 = closeLong.MatchHistory[1];
        section104.TradeMatchType.ShouldBe(TaxMatchType.SECTION_104);
        section104.MatchDisposalQty.ShouldBe(3);
        section104.MatchGain.Amount.ShouldBe(12739.74m, Tolerance);
        ShouldHaveResult(closeLong, 13600m, 13.66m, 13586.34m);

        // The short lot opened at 10:00 and closed at 15:00 the same day: (105,000 - 104,000) * 0.85 = 850. Cost: 1.7 + 1.7
        FutureTradeTaxCalculation closeShort = Find(results, "Short FDAXH4", PositionType.CLOSESHORT, "2024-03-11");
        closeShort.MatchHistory.Count.ShouldBe(1);
        closeShort.MatchHistory[0].TradeMatchType.ShouldBe(TaxMatchType.SAME_DAY);
        ShouldHaveResult(closeShort, 850m, 3.4m, 846.6m);

        // The lot reopened long on 11-Mar was used up by same day matching, so the 25-Apr sale takes the last 04-Mar lot.
        // (98,000 - 100,000) * 0.84 = -1,680, added to cost. Cost: 8 EUR * 0.86 / 4 + 2 EUR * 0.84 + 1680 = 1683.4
        FutureTradeTaxCalculation lastClose = Find(results, "FDAXH4", PositionType.CLOSELONG, "2024-04-25");
        lastClose.MatchHistory.Single().TradeMatchType.ShouldBe(TaxMatchType.SECTION_104);
        ShouldHaveResult(lastClose, 0m, 1683.4m, -1683.4m);

        // In EUR the matches add up to the overall result of 15,000: 1,000 + 15,000 + 1,000 - 2,000
        pools.GetExistingOrInitialise("FDAXH4").Quantity.ShouldBe(0);
        pools.GetExistingOrInitialise("Short FDAXH4").Quantity.ShouldBe(0);
    }

    [Fact]
    public void Scenario4_SameDayOrdersCombinedWithBedAndBreakfastAndSection104()
    {
        List<FutureTradeTaxCalculation> results = Calculate(out UkSection104Pools pools);

        // The two 08-Jan buys are a single acquisition of 3 lots.
        FutureTradeTaxCalculation combined = Find(results, "ZH4", PositionType.OPENLONG, "2024-01-08");
        combined.TradeList.Count.ShouldBe(2);
        combined.TotalQty.ShouldBe(3);
        combined.TotalContractValue.Amount.ShouldBe(226500m);
        combined.TotalCostOrProceed.Amount.ShouldBe(4.5m);

        // 12-Feb sale is matched with the 15-Feb repurchase: 77,000 - 76,000 = 1,000. Cost: 1.5 + 1.5
        FutureTradeTaxCalculation bedAndBreakfast = Find(results, "ZH4", PositionType.CLOSELONG, "2024-02-12");
        bedAndBreakfast.MatchHistory.Single().TradeMatchType.ShouldBe(TaxMatchType.BED_AND_BREAKFAST);
        ShouldHaveResult(bedAndBreakfast, 1000m, 3m, 997m);

        // 20-Mar sale takes the whole 08-Jan pool: 228,000 - 226,500 = 1,500. Cost: 4.5 + 4.5
        FutureTradeTaxCalculation section104 = Find(results, "ZH4", PositionType.CLOSELONG, "2024-03-20");
        section104.MatchHistory.Single().TradeMatchType.ShouldBe(TaxMatchType.SECTION_104);
        ShouldHaveResult(section104, 1500m, 9m, 1491m);

        UkSection104 pool = pools.GetExistingOrInitialise("ZH4");
        pool.Quantity.ShouldBe(0);
        pool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(0m, Tolerance);
        pool.TotalContractValue.Amount.ShouldBe(0m, Tolerance);
    }

    [Fact]
    public void Scenario5_PooledPositionClosedInPartsAcrossTaxYears()
    {
        List<FutureTradeTaxCalculation> results = Calculate(out UkSection104Pools pools);
        UKTaxYear taxYear = new();
        // Pool after 10-Jan and 20-Feb buys: 5 lots, contract value 1,020,000 USD, cost 7.5 * 0.79 + 5 * 0.78 = 9.825 GBP

        // 03-Apr (2023/24): 1 lot matched with the 25-Apr repurchase, as it is the earliest disposal in the 30 day window.
        // (215,000 - 198,000) * 0.80 = 13,600. Cost: 2.5 * 0.81 + 2.5 * 0.80 = 4.025
        // 1 lot from the pool: (215,000 - 204,000) * 0.80 = 8,800. Cost: 9.825 / 5 + 2.5 * 0.80 = 3.965
        FutureTradeTaxCalculation firstClose = Find(results, "GCJ4", PositionType.CLOSELONG, "2024-04-03");
        taxYear.ToTaxYear(firstClose.Date).ShouldBe(2023);
        firstClose.MatchHistory.Count.ShouldBe(2);
        firstClose.MatchHistory[0].TradeMatchType.ShouldBe(TaxMatchType.BED_AND_BREAKFAST);
        firstClose.MatchHistory[0].MatchGain.Amount.ShouldBe(13595.975m, Tolerance);
        firstClose.MatchHistory[1].TradeMatchType.ShouldBe(TaxMatchType.SECTION_104);
        firstClose.MatchHistory[1].MatchGain.Amount.ShouldBe(8796.035m, Tolerance);
        ShouldHaveResult(firstClose, 22400m, 7.99m, 22392.01m);

        // 10-Apr (2024/25): the repurchase is used up, so 2 of the 4 pooled lots. (400,000 - 408,000) * 0.80 = -6,400 added to cost.
        // Cost: 7.86 * 2/4 + 5 * 0.80 + 6400 = 6407.93
        FutureTradeTaxCalculation secondClose = Find(results, "GCJ4", PositionType.CLOSELONG, "2024-04-10");
        taxYear.ToTaxYear(secondClose.Date).ShouldBe(2024);
        secondClose.MatchHistory.Single().TradeMatchType.ShouldBe(TaxMatchType.SECTION_104);
        ShouldHaveResult(secondClose, 0m, 6407.93m, -6407.93m);

        // 15-Aug: last 2 lots. (460,000 - 408,000) * 0.78 = 40,560. Cost: 3.93 + 5 * 0.78 = 7.83
        FutureTradeTaxCalculation lastClose = Find(results, "GCJ4", PositionType.CLOSELONG, "2024-08-15");
        ShouldHaveResult(lastClose, 40560m, 7.83m, 40552.17m);

        UkSection104 pool = pools.GetExistingOrInitialise("GCJ4");
        pool.Quantity.ShouldBe(0);
        pool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(0m, Tolerance);
    }

    [Fact]
    public void RecalculatingTheSameTradesGivesTheSameResult()
    {
        // The app keeps the imported trades and recalculates them every time the user presses calculate.
        // Summarise straight away: a result reads its position type from the trades, so it would show any change a later run makes to them.
        static string Summarise(List<FutureTradeTaxCalculation> results) => string.Join(Environment.NewLine, results
            .OrderBy(calc => calc.AssetName).ThenBy(calc => calc.Date)
            .Select(calc => $"{calc.AssetName} {calc.PositionType} {calc.Date:yyyy-MM-dd HH:mm} {calc.TotalQty} {calc.Gain.Amount}"));
        List<FutureContractTrade> trades = ParseFutures();
        string first = Summarise(Calculate(trades, out _));
        string second = Summarise(Calculate(trades, out UkSection104Pools pools));

        second.ShouldBe(first);
        pools.GetExistingOrInitialise("Short ESZ4").Quantity.ShouldBe(0);
        pools.GetExistingOrInitialise("Short NKZ4").Quantity.ShouldBe(0);
    }

    [Fact]
    public void ImportingTheSameFileAfterCalculatingIsDetectedAsDuplicate()
    {
        TaxEventLists taxEventLists = new();
        taxEventLists.AddData(ParseFutures());
        Calculate(taxEventLists.FutureContractTrades, out _);

        taxEventLists.AddData(new TaxEventLists { FutureContractTrades = ParseFutures() }, skipDuplicates: true);

        taxEventLists.FutureContractTrades.Count.ShouldBe(22);
    }

    [Fact]
    public void ShortPositionIsRecordedSeparatelyFromTheContractName()
    {
        List<FutureContractTrade> trades = ParseFutures();
        List<FutureTradeTaxCalculation> results = Calculate(trades, out _);

        // The imported trades are left as they were.
        trades.ShouldAllBe(trade => !trade.AssetName.StartsWith(FutureContractTrade.ShortPositionPrefix));
        trades.ShouldAllBe(trade => !trade.IsShortPosition);

        // The calculation records the short position on its own trades and shows it with the prefix.
        FutureTradeTaxCalculation closeShort = Find(results, "Short ESZ4", PositionType.CLOSESHORT, "2024-03-05");
        closeShort.IsShortPosition.ShouldBeTrue();
        closeShort.ContractName.ShouldBe("ESZ4");
        FutureContractTrade tradeInCalculation = (FutureContractTrade)closeShort.TradeList.Single();
        tradeInCalculation.AssetName.ShouldBe("ESZ4");
        tradeInCalculation.IsShortPosition.ShouldBeTrue();
        tradeInCalculation.PositionAssetName.ShouldBe("Short ESZ4");
        closeShort.PrintToTextFile().ShouldContain("Close short position 2 units of Short ESZ4");
        closeShort.PrintToTextFile().ShouldContain("Bought 2 unit(s) of Short ESZ4");

        FutureTradeTaxCalculation closeLong = Find(results, "ESZ4", PositionType.CLOSELONG, "2024-01-15");
        closeLong.IsShortPosition.ShouldBeFalse();
        closeLong.ContractName.ShouldBe("ESZ4");
    }

    [Fact]
    public void LongAndShortTradesOfOneContractCannotBeGroupedTogether()
    {
        List<FutureContractTrade> trades = ParseFutures();
        FutureContractTrade longTrade = trades.First(trade => trade.AssetName == "ESZ4") with { PositionType = PositionType.OPENLONG };
        FutureContractTrade shortTrade = longTrade with { PositionType = PositionType.CLOSESHORT };

        Should.Throw<ArgumentException>(() => new FutureTradeTaxCalculation([longTrade, shortTrade]));
    }

    [Fact]
    public void DuplicateDetectionDoesNotDependOnPositionType()
    {
        // A sell entered by hand and the same sell imported from a file are the same trade, whatever position it was tagged with.
        FutureContractTrade imported = ParseFutures().First(trade => trade.AssetName == "NKZ4");
        FutureContractTrade tagged = imported with { PositionType = PositionType.OPENSHORT };

        tagged.GetDuplicateSignature().ShouldBe(imported.GetDuplicateSignature());
    }

    [Fact]
    public void SessionSavedWithShortPrefixedNamesByOlderVersionCalculatesTheSame()
    {
        // Earlier versions renamed the imported trades in a short position and exported them with that name. A later
        // recalculation in those versions could then also have tagged such a trade as a long position.
        List<FutureTradeTaxCalculation> expected = Calculate(out _);
        TaxEventLists oldSession = new() { FutureContractTrades = ParseFutures() };
        foreach (FutureContractTrade trade in oldSession.FutureContractTrades.Where(trade => trade.AssetName is "NKZ4" || trade.Date == DateTime.Parse("2024-03-05 15:00:00")))
        {
            trade.AssetName = FutureContractTrade.ShortPositionPrefix + trade.AssetName;
            trade.PositionType = trade.Date.Month == 3 ? PositionType.OPENLONG : PositionType.CLOSESHORT;
        }
        string json = new ExportTaxEventService(oldSession, new ResidencyStatusRecord(), new ShareIdentityRegistry()).SerialiseTaxEvents();
        json.ShouldContain("\"Short NKZ4\"");

        TaxEventLists imported = new JsonParseController(new AssetTypeToLoadSetting(), new ResidencyStatusRecord(), new ShareIdentityRegistry()).ParseFile(json);

        imported.FutureContractTrades.ShouldAllBe(trade => !trade.AssetName.StartsWith(FutureContractTrade.ShortPositionPrefix));
        List<FutureTradeTaxCalculation> results = Calculate(imported.FutureContractTrades, out _);
        Find(results, "Short ESZ4", PositionType.CLOSESHORT, "2024-03-05").Gain.Amount.ShouldBe(15793.72m, Tolerance);
        results.Sum(calc => calc.Gain.Amount).ShouldBe(expected.Sum(calc => calc.Gain.Amount), Tolerance);
    }

    [Fact]
    public void PdfTradeListShowsShortPrefixAndContractValueOfEachGroupedTrade()
    {
        List<FutureTradeTaxCalculation> results = Calculate(out _);
        TradeCalculationResult tradeCalculationResult = new(new UKTaxYear(), new ResidencyStatusRecord());
        tradeCalculationResult.SetResult([.. results]);

        Section section = new Document().AddSection();
        new AllTradesListInYearSection(tradeCalculationResult).WriteSection(section, 2023);

        List<Row> rows = [.. section.Elements.OfType<Table>().Single().Rows.Cast<Row>()];
        rows.ShouldContain(row => GetCellText(row.Cells[2]) == "Short ESZ4");
        // The 08-Jan ZH4 acquisition has two trades, listed in the row below it with their own contract values.
        int combinedRow = rows.FindIndex(row => GetCellText(row.Cells[2]) == "ZH4" && GetCellText(row.Cells[1]) == new DateTime(2024, 1, 8).ToShortDateString());
        Row subRow = rows[combinedRow + 1];
        GetCellText(subRow.Cells[2]).ShouldBe("ZH4ZH4");
        // Shown in the same money format as the contract value of the combined row, one paragraph per trade.
        GetCellText(subRow.Cells[7]).ShouldBe(new WrappedMoney(150000m, "GBP").ToString() + new WrappedMoney(76500m, "GBP").ToString());
    }

    private static string GetCellText(Cell cell) =>
        string.Concat(cell.Elements.OfType<Paragraph>().Select(paragraph => string.Concat(paragraph.Elements.OfType<Text>().Select(text => text.Content))));
}
