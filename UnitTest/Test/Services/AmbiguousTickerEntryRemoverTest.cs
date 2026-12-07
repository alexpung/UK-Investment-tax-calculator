using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.Services;

namespace UnitTest.Test.Services;

/// <summary>
/// Two unrelated funds traded as RCY (a recycled ticker). A trade, return of capital, ERI or equalisation recorded under the bare ticker
/// RCY without an ISIN cannot be assigned to either, so it is removed and the user told to add it again.
/// </summary>
public class AmbiguousTickerEntryRemoverTest
{
    private const string OldIsin = "GB00RCYOLD01";
    private const string NewIsin = "GB00RCYNEW02";

    private static Trade OldFundBuy() => CreateTrade("RCY", OldIsin, new DateTime(2021, 1, 12), 400, 4000m);
    private static Trade NewFundBuy() => CreateTrade("RCY", NewIsin, new DateTime(2023, 3, 5), 300, 15000m);

    [Fact]
    public void TestTradeWithoutIsinUnderRecycledTickerIsRemoved()
    {
        Trade manualSell = CreateTrade("RCY", string.Empty, new DateTime(2022, 6, 1), 100, 1500m) with { AcquisitionDisposal = TradeType.DISPOSAL };
        Trade oldFundBuy = OldFundBuy();
        Trade newFundBuy = NewFundBuy();
        TaxEventLists lists = CreateLists(oldFundBuy, newFundBuy, manualSell);

        List<string> messages = Remove(lists, out _);

        lists.Trades.ShouldBe([oldFundBuy, newFundBuy], ignoreOrder: true);
        string message = messages.ShouldHaveSingleItem();
        message.ShouldStartWith($"Removed the trade selling 100 RCY on {manualSell.Date:d} for £1,500.00.");
        message.ShouldContain("ticker of two different shares");
        message.ShouldContain(OldIsin);
        message.ShouldContain(NewIsin);
        message.ShouldEndWith("Add it again on the Add Manual Entries page, with the ISIN of the share it was for.");
    }

    [Fact]
    public void TestRemovedTradeChangesNeitherFund()
    {
        // Before removal the 2022 sale was matched against whichever fund the ISIN-less trade joined, even one
        // bought only in 2023. After removal each pool holds only its own fund's trades.
        Trade manualSell = CreateTrade("RCY", string.Empty, new DateTime(2022, 6, 1), 100, 1500m) with { AcquisitionDisposal = TradeType.DISPOSAL };
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), manualSell);

        Remove(lists, out ShareIdentityRegistry registry);
        UkSection104Pools pools = Calculate(lists, registry);

        pools.GetExistingOrInitialise($"RCY ({OldIsin})").Quantity.ShouldBe(400m);
        pools.GetExistingOrInitialise($"RCY ({NewIsin})").Quantity.ShouldBe(300m);
    }

    [Fact]
    public void TestTradeAddedAgainWithItsIsinJoinsThatFund()
    {
        Trade manualSell = CreateTrade("RCY", OldIsin, new DateTime(2022, 6, 1), 100, 1500m) with { AcquisitionDisposal = TradeType.DISPOSAL };
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), manualSell);

        Remove(lists, out ShareIdentityRegistry registry).ShouldBeEmpty();
        UkSection104Pools pools = Calculate(lists, registry);

        pools.GetExistingOrInitialise($"RCY ({OldIsin})").Quantity.ShouldBe(300m);
        pools.GetExistingOrInitialise($"RCY ({NewIsin})").Quantity.ShouldBe(300m);
    }

    [Fact]
    public void TestReturnOfCapitalWithoutIsinUnderRecycledTickerIsRemoved()
    {
        ReturnOfCapitalCorporateAction returnOfCapital = CreateReturnOfCapital(string.Empty);
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), returnOfCapital);

        List<string> messages = Remove(lists, out ShareIdentityRegistry registry);

        lists.CorporateActions.ShouldBeEmpty();
        string message = messages.ShouldHaveSingleItem();
        message.ShouldStartWith($"Removed the return of capital of £50.00 for RCY on {returnOfCapital.Date:d}.");
        message.ShouldContain("ticker of two different shares");
        message.ShouldEndWith("Import it again from a broker statement that records the share's ISIN.");
        UkSection104Pools pools = Calculate(lists, registry);
        pools.GetExistingOrInitialise($"RCY ({OldIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(4000m);
        pools.GetExistingOrInitialise($"RCY ({NewIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(15000m);
    }

    [Fact]
    public void TestReturnOfCapitalWithIsinIsKeptAndReducesOnlyItsFund()
    {
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), CreateReturnOfCapital(OldIsin));

        Remove(lists, out ShareIdentityRegistry registry).ShouldBeEmpty();

        UkSection104Pools pools = Calculate(lists, registry);
        pools.GetExistingOrInitialise($"RCY ({OldIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(3950m);
        pools.GetExistingOrInitialise($"RCY ({NewIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(15000m);
    }

    [Fact]
    public void TestReturnOfCapitalWithoutIsinIsKeptWhenTheTickerNamesOneShare()
    {
        TaxEventLists lists = CreateLists(OldFundBuy(), CreateReturnOfCapital(string.Empty));

        Remove(lists, out ShareIdentityRegistry registry).ShouldBeEmpty();

        Calculate(lists, registry).GetSection104s().ShouldHaveSingleItem().AcquisitionCostInBaseCurrency.Amount.ShouldBe(3950m);
    }

    [Fact]
    public void TestEriWithoutIsinUnderRecycledTickerIsRemovedWithItsIncomeEntry()
    {
        ExcessReportableIncome eri = CreateEri("RCY", string.Empty, ExcessReportableIncomeType.DIVIDEND);
        Dividend eriIncome = CreateEriDividend(eri);
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), eri, eriIncome);

        List<string> messages = Remove(lists, out _);

        lists.CorporateActions.ShouldBeEmpty();
        lists.Dividends.ShouldBeEmpty();
        string message = messages.ShouldHaveSingleItem();
        message.ShouldStartWith("Removed the ERI of £200.00 for RCY");
        message.ShouldContain("and its income entry");
        message.ShouldContain("ticker of two different shares");
        message.ShouldContain(OldIsin);
        message.ShouldContain(NewIsin);
        message.ShouldEndWith("Add it again on the ERI and Equalisation page.");
    }

    [Fact]
    public void TestInterestTypeEriIsRemovedWithItsInterestEntry()
    {
        ExcessReportableIncome eri = CreateEri("RCY", string.Empty, ExcessReportableIncomeType.INTEREST);
        InterestIncome eriIncome = new()
        {
            AssetName = eri.AssetName,
            Date = eri.Date,
            InterestType = InterestType.EXCESSREPORTABLEINCOME,
            Amount = eri.Amount,
        };
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), eri, eriIncome);

        Remove(lists, out _).Count.ShouldBe(1);

        lists.CorporateActions.ShouldBeEmpty();
        lists.InterestIncomes.ShouldBeEmpty();
    }

    [Fact]
    public void TestEqualisationWithoutIsinIsRemovedAndDividendRestored()
    {
        // The equalisation page deducted £20 from a USD 100 dividend at 0.8 (£80): 25 USD, leaving USD 75.
        Dividend dividend = CreateDividend("RCY", NewIsin, new DateTime(2024, 3, 1), 100m, "USD", 0.8m);
        FundEqualisation equalisation = CreateEqualisation("RCY", dividend.Date, 20m);
        dividend.Proceed = ReduceAsEqualisationPageDoes(dividend.Proceed, equalisation);
        dividend.Proceed.Amount.Amount.ShouldBe(75m);
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), dividend, equalisation);

        string message = Remove(lists, out _).ShouldHaveSingleItem();

        lists.CorporateActions.ShouldBeEmpty();
        Dividend restored = lists.Dividends.ShouldHaveSingleItem();
        restored.Proceed.Amount.Amount.ShouldBe(100m);
        restored.Proceed.Amount.Currency.ShouldBe("USD");
        restored.Proceed.Description.ShouldBe("Dividend");
        message.ShouldStartWith("Removed the equalisation of £20.00 for RCY");
        message.ShouldContain("has been added back");
    }

    [Fact]
    public void TestEqualisationWithoutIsinIsRemovedAndInterestRestored()
    {
        InterestIncome interest = new()
        {
            AssetName = "RCY",
            Isin = NewIsin,
            Date = new DateTime(2024, 3, 1),
            InterestType = InterestType.SAVINGS,
            Amount = new DescribedMoney(50m, "GBP", 1m, "Interest"),
        };
        FundEqualisation equalisation = CreateEqualisation("RCY", interest.Date, 10m);
        interest = interest with { Amount = ReduceAsEqualisationPageDoes(interest.Amount, equalisation) };
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), interest, equalisation);

        Remove(lists, out _).Count.ShouldBe(1);

        InterestIncome restored = lists.InterestIncomes.ShouldHaveSingleItem();
        restored.Amount.Amount.Amount.ShouldBe(50m);
        restored.Amount.Description.ShouldBe("Interest");
    }

    [Fact]
    public void TestEqualisationOfRemovedEriIncomeIsRemovedWithoutRestoringAnything()
    {
        ExcessReportableIncome eri = CreateEri("RCY", string.Empty, ExcessReportableIncomeType.DIVIDEND);
        Dividend eriIncome = CreateEriDividend(eri);
        FundEqualisation equalisation = CreateEqualisation("RCY", eri.Date, 30m);
        eriIncome.Proceed = ReduceAsEqualisationPageDoes(eriIncome.Proceed, equalisation);
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), eri, eriIncome, equalisation);

        List<string> messages = Remove(lists, out _);

        messages.Count.ShouldBe(2);
        lists.CorporateActions.ShouldBeEmpty();
        lists.Dividends.ShouldBeEmpty();
        messages[1].ShouldContain("could not be found");
    }

    [Fact]
    public void TestEntriesThatIdentifyTheirShareAreKept()
    {
        // With an ISIN; under an unambiguous ticker; under the unique pool name: each points at one share.
        ExcessReportableIncome eriWithIsin = CreateEri("RCY", OldIsin, ExcessReportableIncomeType.DIVIDEND);
        FundEqualisation underUniqueName = CreateEqualisation($"RCY ({NewIsin})", new DateTime(2024, 3, 1), 10m);
        Trade otherFund = CreateTrade("VWRLl", "IE00B3RBWM25", new DateTime(2023, 1, 10), 100, 1000m);
        FundEqualisation underUnambiguousTicker = CreateEqualisation("VWRLl", new DateTime(2024, 3, 1), 5m);
        FundEqualisation underDisplayName = CreateEqualisation("VWRL", new DateTime(2024, 3, 1), 5m);
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), otherFund, eriWithIsin, underUniqueName, underUnambiguousTicker, underDisplayName);

        Remove(lists, out _).ShouldBeEmpty();

        lists.CorporateActions.Count.ShouldBe(4);
    }

    [Fact]
    public void TestEntriesForFundTradedOnlyWithoutIsinAreKeptAndApplied()
    {
        // Manual trades without an ISIN: the ERI and equalisation pages save the ticker and no ISIN for this fund.
        // The ticker belongs to this one share only, so the entries are kept and adjust its pool.
        Trade manualBuy = CreateTrade("MANUAL", string.Empty, new DateTime(2021, 1, 12), 100, 1000m);
        ExcessReportableIncome eri = CreateEri("MANUAL", string.Empty, ExcessReportableIncomeType.DIVIDEND);
        Dividend dividend = CreateDividend("MANUAL", string.Empty, new DateTime(2022, 9, 1), 50m, "GBP", 1m);
        FundEqualisation equalisation = CreateEqualisation("MANUAL", dividend.Date, 10m);
        dividend.Proceed = ReduceAsEqualisationPageDoes(dividend.Proceed, equalisation);
        TaxEventLists lists = CreateLists(manualBuy, eri, CreateEriDividend(eri), dividend, equalisation);

        Remove(lists, out ShareIdentityRegistry registry).ShouldBeEmpty();

        lists.CorporateActions.Count.ShouldBe(2);
        Calculate(lists, registry).GetExistingOrInitialise("MANUAL").AcquisitionCostInBaseCurrency.Amount.ShouldBe(1190m); // 1000 + 200 - 10
    }

    [Fact]
    public void TestEntryWithoutIsinIsKeptWhenIsinLessTradesJoinedTheOnlyFundWithThatTicker()
    {
        // ISIN-less trades in RCY join the one fund known under RCY, so RCY still names a single share.
        Trade manualBuy = CreateTrade("RCY", string.Empty, new DateTime(2022, 1, 5), 100, 1000m);
        ExcessReportableIncome eri = CreateEri("RCY", string.Empty, ExcessReportableIncomeType.DIVIDEND);
        TaxEventLists lists = CreateLists(manualBuy, OldFundBuy(), eri, CreateEriDividend(eri));

        Remove(lists, out ShareIdentityRegistry registry).ShouldBeEmpty();

        lists.Trades.Count.ShouldBe(2);
        UkSection104 pool = Calculate(lists, registry).GetSection104s().ShouldHaveSingleItem();
        pool.Quantity.ShouldBe(500m);
        pool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(5200m); // 1000 + 4000 + 200
    }

    [Fact]
    public void TestRemovedEntryAdjustsNeitherFund()
    {
        // Before removal the uplift went to whichever fund was registered last (here the new one, which did not even
        // exist at the 2021 period end). After removal and re-registration neither pool is adjusted.
        ExcessReportableIncome eri = CreateEri("RCY", string.Empty, ExcessReportableIncomeType.DIVIDEND);
        TaxEventLists lists = CreateLists(OldFundBuy(), NewFundBuy(), eri, CreateEriDividend(eri));

        Remove(lists, out ShareIdentityRegistry registry);
        UkSection104Pools pools = Calculate(lists, registry);

        pools.GetExistingOrInitialise($"RCY ({OldIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(4000m);
        pools.GetExistingOrInitialise($"RCY ({NewIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(15000m);
    }

    private static List<string> Remove(TaxEventLists lists, out ShareIdentityRegistry registry)
    {
        registry = new ShareIdentityRegistry();
        registry.RegisterEvents(lists.AllEvents);
        return AmbiguousTickerEntryRemover.RemoveAmbiguousEntries(lists, registry);
    }

    /// <summary>
    /// What the calculation does after removing entries: register the remaining events again and calculate.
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

    /// <summary>
    /// The deduction the equalisation page makes from the income event it reduces.
    /// </summary>
    private static DescribedMoney ReduceAsEqualisationPageDoes(DescribedMoney income, FundEqualisation equalisation)
    {
        WrappedMoney reductionBase = equalisation.Amount.BaseCurrencyAmount;
        return new DescribedMoney
        {
            Amount = income.Amount - new WrappedMoney(reductionBase.Amount / income.FxRate, income.Amount.Currency),
            FxRate = income.FxRate,
            Description = income.Description + $" (Reduced by equalisation of {reductionBase})",
        };
    }

    private static Trade CreateTrade(string assetName, string isin, DateTime date, decimal quantity, decimal amount) => new()
    {
        AssetName = assetName,
        Isin = isin,
        AcquisitionDisposal = TradeType.ACQUISITION,
        Date = date,
        Quantity = quantity,
        GrossProceed = new DescribedMoney(amount, "GBP", 1m),
    };

    private static ExcessReportableIncome CreateEri(string assetName, string isin, ExcessReportableIncomeType incomeType) => new()
    {
        AssetName = assetName,
        Isin = isin,
        Date = new DateTime(2022, 6, 30),
        ReportingPeriodEndDate = new DateTime(2021, 12, 31),
        IncomeType = incomeType,
        Amount = new DescribedMoney(200m, "GBP", 1m, "ERI"),
    };

    private static ReturnOfCapitalCorporateAction CreateReturnOfCapital(string isin) => new()
    {
        AssetName = "RCY",
        Isin = isin,
        Date = new DateTime(2022, 6, 1),
        Amount = new DescribedMoney(50m, "GBP", 1m, "Return of capital"),
    };

    private static Dividend CreateEriDividend(ExcessReportableIncome eri) => new()
    {
        AssetName = eri.AssetName,
        Isin = eri.Isin,
        Date = eri.Date,
        DividendType = DividendType.EXCESS_REPORTABLE_INCOME,
        Proceed = eri.Amount,
    };

    private static Dividend CreateDividend(string assetName, string isin, DateTime date, decimal amount, string currency, decimal fxRate) => new()
    {
        AssetName = assetName,
        Isin = isin,
        Date = date,
        DividendType = DividendType.DIVIDEND,
        Proceed = new DescribedMoney(amount, currency, fxRate, "Dividend"),
    };

    private static FundEqualisation CreateEqualisation(string assetName, DateTime date, decimal amount) => new()
    {
        AssetName = assetName,
        Date = date,
        Amount = new DescribedMoney(amount, "GBP", 1m, "Equalisation"),
        RelatedEventDescription = "Equalisation",
    };
}
