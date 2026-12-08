using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Services;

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

    [Fact]
    public void GetDuplicates_IgnoresIsin()
    {
        // An entry saved without an ISIN, then given one (e.g. chosen by the user for a ticker shared by two
        // shares), is still found as a duplicate of its ISIN-less copy in an older file.
        DateTime date = new(2022, 6, 1);
        Trade withChosenIsin = new()
        {
            AssetName = "RCY", Isin = "GB00RCYOLD01", Date = date, Quantity = 100,
            AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.DISPOSAL, GrossProceed = new DescribedMoney(1500, "GBP", 1),
        };
        Trade isinlessCopy = withChosenIsin with { Isin = string.Empty };
        Dividend dividendWithChosenIsin = new()
        {
            AssetName = "RCY", Isin = "GB00RCYOLD01", Date = date,
            DividendType = InvestmentTaxCalculator.Enumerations.DividendType.DIVIDEND, Proceed = new DescribedMoney(20, "GBP", 1),
        };
        Dividend dividendCopy = dividendWithChosenIsin with { Isin = string.Empty };
        TaxEventLists existing = new() { Trades = [withChosenIsin], Dividends = [dividendWithChosenIsin] };
        TaxEventLists imported = new() { Trades = [isinlessCopy], Dividends = [dividendCopy] };

        existing.GetDuplicates(imported).GetTotalNumberOfEvents().ShouldBe(2);
        existing.AddData(imported, skipDuplicates: true);
        existing.GetTotalNumberOfEvents().ShouldBe(2);
    }

    [Fact]
    public void GetDuplicates_KeepsAlikeTradesOfSharesWithDifferentIsins()
    {
        // Two unrelated funds traded as RCY, with the same trade on the same day: not duplicates of each other.
        Trade oldFund = new()
        {
            AssetName = "RCY", Isin = "GB00RCYOLD01", Date = new DateTime(2023, 3, 5), Quantity = 100,
            AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.ACQUISITION, GrossProceed = new DescribedMoney(1500, "GBP", 1),
        };
        Trade newFund = oldFund with { Isin = "GB00RCYNEW02" };
        ShareIdentityRegistry registry = new();
        TaxEventLists existing = new() { Trades = [oldFund] };
        TaxEventLists imported = new() { Trades = [newFund] };
        registry.RegisterEvents(existing.AllEvents.Concat(imported.AllEvents));

        existing.GetDuplicates(imported).GetTotalNumberOfEvents().ShouldBe(0);
        existing.AddData(imported, skipDuplicates: true);
        existing.Trades.Count.ShouldBe(2);
    }

    [Fact]
    public void GetDuplicates_ComparesIsinsOfDerivatives()
    {
        // Derivatives have no share identity, so their pool name is their recorded name: alike option trades with
        // different ISINs are not duplicates, while the same trade with the same or no ISIN is.
        OptionTrade option = new()
        {
            AssetName = "ABC 240119C00010000", Isin = "US0000ABC001", Date = new DateTime(2023, 6, 1), Quantity = 1,
            AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.ACQUISITION, GrossProceed = new DescribedMoney(100, "GBP", 1),
            Underlying = "ABC", StrikePrice = new WrappedMoney(10m), ExpiryDate = new DateTime(2024, 1, 19),
            PUTCALL = PUTCALL.CALL, Multiplier = 100,
        };
        TaxEventLists existing = new() { OptionTrades = [option] };
        TaxEventLists otherIsin = new() { OptionTrades = [option with { Isin = "US0000XYZ002" }] };
        TaxEventLists sameIsin = new() { OptionTrades = [option with { }] };
        TaxEventLists noIsin = new() { OptionTrades = [option with { Isin = string.Empty }] };
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents(existing.AllEvents.Concat(otherIsin.AllEvents).Concat(sameIsin.AllEvents).Concat(noIsin.AllEvents));

        existing.GetDuplicates(otherIsin).GetTotalNumberOfEvents().ShouldBe(0);
        existing.GetDuplicates(sameIsin).GetTotalNumberOfEvents().ShouldBe(1);
        existing.GetDuplicates(noIsin).GetTotalNumberOfEvents().ShouldBe(1);
    }

    [Fact]
    public void Equality_IgnoresIsinSoFillingItInKeepsTheHashCode()
    {
        Trade trade = new()
        {
            AssetName = "RCY", Date = new DateTime(2022, 6, 1), Quantity = 100,
            AcquisitionDisposal = InvestmentTaxCalculator.Enumerations.TradeType.DISPOSAL, GrossProceed = new DescribedMoney(1500, "GBP", 1),
        };
        HashSet<TaxEvent> events = [trade];

        trade.Isin = "GB00RCYOLD01";

        events.ShouldContain(trade);
    }
}
