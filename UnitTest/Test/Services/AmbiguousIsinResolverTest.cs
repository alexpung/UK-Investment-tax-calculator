using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.Services;

namespace UnitTest.Test.Services;

/// <summary>
/// Two unrelated funds traded as RCY (a recycled ticker). An entry recorded under RCY without an ISIN could belong to
/// either, so the user is asked to choose, and the chosen ISIN is saved to the entry.
/// </summary>
public class AmbiguousIsinResolverTest
{
    private const string OldIsin = "GB00RCYOLD01";
    private const string NewIsin = "GB00RCYNEW02";

    private static Trade OldFundBuy() => CreateTrade("RCY", OldIsin, new DateTime(2021, 1, 12), TradeType.ACQUISITION, 400, 4000m);
    private static Trade NewFundBuy() => CreateTrade("RCY", NewIsin, new DateTime(2023, 3, 5), TradeType.ACQUISITION, 300, 15000m);
    private static Trade IsinlessSell() => CreateTrade("RCY", string.Empty, new DateTime(2022, 6, 1), TradeType.DISPOSAL, 100, 1500m);

    [Fact]
    public void TestEveryKindOfEntryWithoutIsinUnderRecycledTickerIsFound()
    {
        Trade sell = IsinlessSell();
        Dividend dividend = new()
        {
            AssetName = "RCY",
            Date = new DateTime(2022, 3, 1),
            DividendType = DividendType.DIVIDEND,
            Proceed = new DescribedMoney(20m, "GBP", 1m),
        };
        InterestIncome interest = new()
        {
            AssetName = "RCY",
            Date = new DateTime(2022, 4, 1),
            InterestType = InterestType.ETFDIVIDEND,
            Amount = new DescribedMoney(5m, "GBP", 1m),
        };
        ReturnOfCapitalCorporateAction returnOfCapital = CreateReturnOfCapital(string.Empty);
        ExcessReportableIncome eri = CreateEri(string.Empty);
        StockSplit split = new() { AssetName = "RCY", Date = new DateTime(2022, 8, 1), SplitFrom = 1, SplitTo = 2 };
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), sell, dividend, interest, returnOfCapital, eri, split);

        List<AmbiguousIsinEntry> entries = Find(lists, out _);

        entries.Select(entry => entry.TaxEvent).ShouldBe([dividend, interest, sell, returnOfCapital, eri, split], ignoreOrder: true);
        entries.Select(entry => entry.TaxEvent.Date).ShouldBeInOrder();
        // Not named after the fund the entry happens to be attached to before the user chose.
        entries.Select(entry => entry.Description).ShouldAllBe(description => !description.Contains("GB00"));
        entries.Single(entry => entry.TaxEvent == eri).Description.ShouldBe("Excess reportable income of £200.00, added to the cost");
        entries.Single(entry => entry.TaxEvent == returnOfCapital).Description.ShouldBe("Return of capital of £50.00");
    }

    [Fact]
    public void TestChoicesAreTheIsinsOfTheSharesTradedUnderTheTicker()
    {
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), IsinlessSell());

        AmbiguousIsinEntry entry = Find(lists, out _).ShouldHaveSingleItem();

        // The share seen most recently first.
        entry.Choices.Select(choice => choice.Isin).ShouldBe([NewIsin, OldIsin]);
        entry.Choices[1].Details.ShouldBe($"Last seen as RCY on {new DateTime(2021, 1, 12):d}");
        entry.Description.ShouldBe("Sell 100 for £1,500.00");
    }

    [Fact]
    public void TestAlikeEntriesAreToldApartByTimeAndRecordedDescription()
    {
        // Two sales alike but for the time and the description the broker recorded.
        Trade morning = CreateTrade("RCY", string.Empty, new DateTime(2022, 6, 1, 9, 30, 0), TradeType.DISPOSAL, 100, 1500m) with { Description = "RECYCLED TICKER OLD CO PLC" };
        Trade afternoon = CreateTrade("RCY", string.Empty, new DateTime(2022, 6, 1, 15, 0, 0), TradeType.DISPOSAL, 100, 1500m) with { Description = "RECYCLED TICKER NEW CO PLC" };
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), morning, afternoon, CreateEri(string.Empty));

        List<AmbiguousIsinEntry> entries = Find(lists, out _);

        AmbiguousIsinEntry first = entries.Single(entry => entry.TaxEvent == morning);
        first.DateText.ShouldBe(new DateTime(2022, 6, 1, 9, 30, 0).ToString("g"));
        first.RecordedDescription.ShouldBe("RECYCLED TICKER OLD CO PLC");
        entries.Single(entry => entry.TaxEvent == afternoon).RecordedDescription.ShouldBe("RECYCLED TICKER NEW CO PLC");
        // Recorded with the amount, as Interactive Investor does; the manual form's label for the amount is not shown.
        Trade ledgerSale = CreateTrade("RCY", string.Empty, new DateTime(2022, 7, 1), TradeType.DISPOSAL, 10, 150m) with
            { GrossProceed = new DescribedMoney(150m, "GBP", 1m, "RECYCLED TICKER : 10 @ 15.00") };
        AmbiguousIsinResolver.GetRecordedDescription(ledgerSale).ShouldBe("RECYCLED TICKER : 10 @ 15.00");
        Trade manualSale = ledgerSale with { GrossProceed = new DescribedMoney(150m, "GBP", 1m, "Gross proceed") };
        AmbiguousIsinResolver.GetRecordedDescription(manualSale).ShouldBeEmpty();
        // No time recorded: the date alone.
        entries.Single(entry => entry.TaxEvent is ExcessReportableIncome).DateText.ShouldBe(new DateTime(2022, 6, 30).ToString("d"));
    }

    [Fact]
    public void TestEntryWithoutIsinIsNotAskedAboutWhenOnlyOneIsinTradedUnderTheTicker()
    {
        // The ISIN-less sale is taken to belong to the one fund known as RCY.
        TaxEventLists lists = CreateLists(OldFundBuy(), IsinlessSell(), CreateEri(string.Empty));

        Find(lists, out _).ShouldBeEmpty();
    }

    [Fact]
    public void TestEntriesThatIdentifyTheirShareAreNotAskedAbout()
    {
        // With an ISIN; under the unique pool name; under a display name no share traded under.
        Trade sellWithIsin = CreateTrade("RCY", OldIsin, new DateTime(2022, 6, 1), TradeType.DISPOSAL, 100, 1500m);
        FundEqualisation underUniqueName = CreateEqualisation($"RCY ({NewIsin})");
        Trade otherFund = CreateTrade("VWRLl", "IE00B3RBWM25", new DateTime(2023, 1, 10), TradeType.ACQUISITION, 100, 1000m);
        FundEqualisation underDisplayName = CreateEqualisation("VWRL");
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), sellWithIsin, CreateEri(OldIsin), underUniqueName, otherFund, underDisplayName);

        Find(lists, out _).ShouldBeEmpty();
    }

    [Fact]
    public void TestDerivativesAreNotAskedAbout()
    {
        // Derivatives are matched by their own asset name, not by share identity: no ISIN is needed.
        OptionTrade option = new()
        {
            AssetName = "RCY", Date = new DateTime(2022, 6, 1), AcquisitionDisposal = TradeType.ACQUISITION, Quantity = 1,
            GrossProceed = new DescribedMoney(100m, "GBP", 1m), Underlying = "RCY", StrikePrice = new WrappedMoney(10m),
            ExpiryDate = new DateTime(2022, 12, 16), PUTCALL = PUTCALL.CALL, Multiplier = 100,
        };
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), option);

        Find(lists, out _).ShouldBeEmpty();
    }

    [Fact]
    public void TestSharesLinkedByTheUserAreOneChoice()
    {
        // The ISIN changed without a ticker change, and the user linked the two ISINs: RCY names one share.
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), IsinlessSell());
        ShareIdentityRegistry registry = new();
        registry.LinkShares(OldIsin, NewIsin);
        registry.RegisterEvents(lists.AllEvents);

        AmbiguousIsinResolver.FindAmbiguousEntries(lists.AllEvents, registry).ShouldBeEmpty();
    }

    [Fact]
    public void TestChosenIsinIsSavedAndTheTradeJoinsThatFund()
    {
        Trade sell = IsinlessSell();
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), sell);
        List<AmbiguousIsinEntry> entries = Find(lists, out ShareIdentityRegistry registry);

        entries.ShouldHaveSingleItem().SelectedIsin = OldIsin;
        AmbiguousIsinResolver.ApplySelections(entries);

        sell.Isin.ShouldBe(OldIsin);
        UkSection104Pools pools = Calculate(lists, registry);
        pools.GetExistingOrInitialise($"RCY ({OldIsin})").Quantity.ShouldBe(300m);
        pools.GetExistingOrInitialise($"RCY ({NewIsin})").Quantity.ShouldBe(300m);
        AmbiguousIsinResolver.FindAmbiguousEntries(lists.AllEvents, registry).ShouldBeEmpty();
    }

    [Fact]
    public void TestChosenIsinSendsCostAdjustmentsToThatFund()
    {
        ExcessReportableIncome eri = CreateEri(string.Empty);
        ReturnOfCapitalCorporateAction returnOfCapital = CreateReturnOfCapital(string.Empty);
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), eri, returnOfCapital);
        List<AmbiguousIsinEntry> entries = Find(lists, out ShareIdentityRegistry registry);

        entries.ForEach(entry => entry.SelectedIsin = OldIsin);
        AmbiguousIsinResolver.ApplySelections(entries);

        UkSection104Pools pools = Calculate(lists, registry);
        pools.GetExistingOrInitialise($"RCY ({OldIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(4150m); // 4000 + 200 - 50
        pools.GetExistingOrInitialise($"RCY ({NewIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(15000m);
    }

    [Fact]
    public void TestApplyingWithoutAChoiceThrows()
    {
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), IsinlessSell());

        Should.Throw<InvalidOperationException>(() => AmbiguousIsinResolver.ApplySelections(Find(lists, out _)));
    }

    [Fact]
    public async Task TestPromptReportsCancelledWhenNoDialogCanBeShown()
    {
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), IsinlessSell());
        List<AmbiguousIsinEntry> entries = Find(lists, out _);
        AmbiguousIsinPromptService prompt = new();

        (await prompt.AskAsync(entries)).ShouldBeFalse();

        // A dialog that closes without a choice for every entry is not an answer either.
        prompt.Handler = _ => Task.FromResult(true);
        (await prompt.AskAsync(entries)).ShouldBeFalse();
        entries[0].SelectedIsin = OldIsin;
        (await prompt.AskAsync(entries)).ShouldBeTrue();
    }

    private static List<AmbiguousIsinEntry> Find(TaxEventLists lists, out ShareIdentityRegistry registry)
    {
        registry = new ShareIdentityRegistry();
        registry.RegisterEvents(lists.AllEvents);
        return AmbiguousIsinResolver.FindAmbiguousEntries(lists.AllEvents, registry);
    }

    /// <summary>
    /// What the calculation does after the user chose: register the events again and calculate.
    /// </summary>
    private static UkSection104Pools Calculate(TaxEventLists lists, ShareIdentityRegistry registry)
    {
        registry.RegisterEvents(lists.AllEvents);
        ResidencyStatusRecord residencyStatusRecord = new();
        UkSection104Pools pools = new(new UKTaxYear(), residencyStatusRecord, registry);
        new UkTradeCalculator(pools, lists, new TradeTaxCalculationFactory(residencyStatusRecord), registry).CalculateTax();
        return pools;
    }

    private static TaxEventLists CreateLists(params TaxEvent[] events)
    {
        TaxEventLists lists = new();
        lists.AddData(events);
        return lists;
    }

    private static Trade CreateTrade(string assetName, string isin, DateTime date, TradeType tradeType, decimal quantity, decimal amount) => new()
    {
        AssetName = assetName,
        Isin = isin,
        AcquisitionDisposal = tradeType,
        Date = date,
        Quantity = quantity,
        GrossProceed = new DescribedMoney(amount, "GBP", 1m),
    };

    private static ExcessReportableIncome CreateEri(string isin) => new()
    {
        AssetName = "RCY",
        Isin = isin,
        Date = new DateTime(2022, 6, 30),
        ReportingPeriodEndDate = new DateTime(2021, 12, 31),
        IncomeType = ExcessReportableIncomeType.DIVIDEND,
        Amount = new DescribedMoney(200m, "GBP", 1m, "ERI"),
    };

    private static ReturnOfCapitalCorporateAction CreateReturnOfCapital(string isin) => new()
    {
        AssetName = "RCY",
        Isin = isin,
        Date = new DateTime(2022, 7, 1),
        Amount = new DescribedMoney(50m, "GBP", 1m, "Return of capital"),
    };

    private static FundEqualisation CreateEqualisation(string assetName) => new()
    {
        AssetName = assetName,
        Date = new DateTime(2024, 3, 1),
        Amount = new DescribedMoney(10m, "GBP", 1m, "Equalisation"),
        RelatedEventDescription = "Equalisation",
    };
}
