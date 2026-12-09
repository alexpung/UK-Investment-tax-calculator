using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;

using NSubstitute;

namespace UnitTest.Test.Model;

public class TaxEventListsTests
{
    [Fact]
    public void GetTotalNumberOfEvents_ReturnsCorrectTotalNumberOfEvents()
    {
        // Arrange
        var taxEventLists = new TaxEventLists
        {
            Trades =
            [
                Substitute.For<Trade>(),
                Substitute.For<Trade>()
            ],
            CorporateActions =
            [
                Substitute.For<StockSplit>()
            ],
            Dividends =
            [
                Substitute.For<Dividend>()
            ]
        };

        // Act
        int totalNumberOfEvents = taxEventLists.GetTotalNumberOfEvents();

        // Assert
        totalNumberOfEvents.ShouldBe(4);
    }

    [Fact]
    public void AddData_AddsTaxEventLists_CombinesAllLists()
    {
        // Arrange
        var sourceTaxEventLists = new TaxEventLists
        {
            Trades =
            [
                Substitute.For<Trade>(),
            ],
            CorporateActions =
            [
                Substitute.For<StockSplit>(),
                Substitute.For<StockSplit>()
            ],
            Dividends =
            [
                Substitute.For<Dividend>(),
                Substitute.For<Dividend>(),
                Substitute.For<Dividend>(),
            ]
        };

        var targetTaxEventLists = new TaxEventLists();

        // Act
        targetTaxEventLists.AddData(sourceTaxEventLists);

        // Assert
        targetTaxEventLists.Trades.ShouldBe(sourceTaxEventLists.Trades);
        targetTaxEventLists.CorporateActions.ShouldBe(sourceTaxEventLists.CorporateActions);
        targetTaxEventLists.Dividends.ShouldBe(sourceTaxEventLists.Dividends);
    }

    [Fact]
    public void AddData_AddsTaxEvents_CombinesAllLists()
    {
        // Arrange
        var taxEvents = new List<TaxEvent>
        {
            Substitute.For<Trade>(),
            Substitute.For<StockSplit>(),
            Substitute.For<StockSplit>(),
            Substitute.For<Dividend>(),
            Substitute.For<Dividend>(),
            Substitute.For<Dividend>(),
            Substitute.For<FutureContractTrade>(),
            Substitute.For<OptionTrade>(),
        };

        var taxEventLists = new TaxEventLists();

        // Act
        taxEventLists.AddData(taxEvents);

        // Assert
        taxEventLists.Trades.Count.ShouldBe(1);
        taxEventLists.CorporateActions.ShouldBe(taxEvents.OfType<CorporateAction>());
        taxEventLists.Dividends.ShouldBe(taxEvents.OfType<Dividend>());
        taxEventLists.OptionTrades.ShouldBe(taxEvents.OfType<OptionTrade>());
        taxEventLists.FutureContractTrades.ShouldBe(taxEvents.OfType<FutureContractTrade>());
    }
    [Fact]
    public void GetDuplicates_WithRealRecords_IdentifiesExactMatches()
    {
        // Arrange
        var date = new DateTime(2023, 1, 1);
        var trade1 = new Trade 
        { 
            AssetName = "Asset", Date = date, Quantity = 10, AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.ACQUISITION, 
            GrossProceed = new DescribedMoney(100, "GBP", 1),
            Expenses = System.Collections.Immutable.ImmutableList<DescribedMoney>.Empty
        };
        
        // trade2 is identical to trade1 (Value equality)
        var trade2 = new Trade 
        { 
            AssetName = "Asset", Date = date, Quantity = 10, AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.ACQUISITION, 
            GrossProceed = new DescribedMoney(100, "GBP", 1),
            Expenses = System.Collections.Immutable.ImmutableList<DescribedMoney>.Empty
        };
        
        // trade3 differs by quantity
        var trade3 = new Trade 
        { 
            AssetName = "Asset", Date = date, Quantity = 20, AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.ACQUISITION, 
            GrossProceed = new DescribedMoney(100, "GBP", 1),
            Expenses = System.Collections.Immutable.ImmutableList<DescribedMoney>.Empty
        };

        var list1 = new TaxEventLists { Trades = [trade1] };
        var list2 = new TaxEventLists { Trades = [trade2, trade3] }; // trade2 duplicates trade1

        // Act
        var duplicates = list1.GetDuplicates(list2);

        // Assert
        // Intersection should coincide with trade1/trade2
        duplicates.Trades.Count.ShouldBe(1);
        duplicates.Trades[0].GetDuplicateSignature().ShouldBe(trade1.GetDuplicateSignature());
    }

    [Fact]
    public void AddData_WithSkipDuplicates_DoesNotAddExistingItems()
    {
        // Arrange
        var date = new DateTime(2023, 1, 1);
        var trade1 = new Trade 
        { 
            AssetName = "Asset", Date = date, Quantity = 10, AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.ACQUISITION, 
            GrossProceed = new DescribedMoney(100, "GBP", 1),
            Expenses = System.Collections.Immutable.ImmutableList<DescribedMoney>.Empty
        };
        
        var trade2 = new Trade 
        { 
            AssetName = "Asset", Date = date, Quantity = 10, AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.ACQUISITION, 
            GrossProceed = new DescribedMoney(100, "GBP", 1),
            Expenses = System.Collections.Immutable.ImmutableList<DescribedMoney>.Empty
        };
        
        var trade3 = new Trade 
        { 
            AssetName = "Asset", Date = date, Quantity = 20, AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.ACQUISITION, 
            GrossProceed = new DescribedMoney(100, "GBP", 1),
            Expenses = System.Collections.Immutable.ImmutableList<DescribedMoney>.Empty
        };

        var list1 = new TaxEventLists { Trades = [trade1] };
        var list2 = new TaxEventLists { Trades = [trade2, trade3] }; // trade2 matches trade1

        // Act
        list1.AddData(list2, skipDuplicates: true);

        // Assert
        list1.Trades.Count.ShouldBe(2); // trade1 and trade3
        list1.Trades.ShouldContain(t => t.Quantity == 20);
        list1.Trades.Count(t => t.Quantity == 10).ShouldBe(1);
    }

    [Theory]
    [InlineData("RCY", "", "RCY", "GB00RCYOLD01", true)]            // ISIN filled in after the first import
    [InlineData("RCY", "GB00RCYOLD01", "RCY", "GB00RCYNEW02", false)] // two funds under one ticker, alike trades
    [InlineData("DIS", "US2546871060", "DISm", "US2546871060", true)] // one share reported on two exchanges
    [InlineData("DIS", "", "DISm", "", true)]                         // the same without ISINs
    [InlineData("FB", "US30303M1027", "META", "US30303M1027", true)]  // renamed, same ISIN
    [InlineData("ABC", "", "XYZ", "", false)]                         // different tickers, no ISIN
    public void GetDuplicates_ComparesTheShareAsRecorded(string ticker, string isin, string importedTicker, string importedIsin, bool isDuplicate)
    {
        TaxEventLists existing = new() { Trades = [CreateTrade(ticker, isin)] };
        TaxEventLists imported = new() { Trades = [CreateTrade(importedTicker, importedIsin)] };

        existing.GetDuplicates(imported).Trades.Count.ShouldBe(isDuplicate ? 1 : 0);
        existing.AddData(imported, skipDuplicates: true);
        existing.Trades.Count.ShouldBe(isDuplicate ? 1 : 2);
    }

    [Fact]
    public void GetDuplicates_KeepsAlikeOptionTradesOnDifferentUnderlyings()
    {
        // A broker puts the underlying's ISIN on an option row, so alike contracts on different underlyings differ by ISIN.
        OptionTrade CreateOption(string isin) => new()
        {
            AssetName = "OPT", Isin = isin, Underlying = "U", Date = new DateTime(2023, 1, 1), Quantity = 1, Multiplier = 100,
            AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.ACQUISITION,
            GrossProceed = new DescribedMoney(100, "GBP", 1), StrikePrice = new WrappedMoney(100, "GBP"),
            ExpiryDate = new DateTime(2023, 6, 1), PUTCALL = PUTCALL.CALL,
        };
        TaxEventLists existing = new() { OptionTrades = [CreateOption("US0000000001")] };

        existing.GetDuplicates(new TaxEventLists { OptionTrades = [CreateOption("US0000000002")] }).OptionTrades.ShouldBeEmpty();
        existing.GetDuplicates(new TaxEventLists { OptionTrades = [CreateOption("US0000000001")] }).OptionTrades.Count.ShouldBe(1);
    }

    private static Trade CreateTrade(string ticker, string isin) => new()
    {
        AssetName = ticker, Isin = isin, Date = new DateTime(2023, 1, 1), Quantity = 10,
        AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.ACQUISITION,
        GrossProceed = new DescribedMoney(100, "GBP", 1),
    };
}

