using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Services;

namespace UnitTest.Test.Services;

/// <summary>
/// The ERI and equalisation pages record an entry against the share a selected pool tracks, by the ticker and ISIN
/// the share was held under on the relevant date, instead of by the name the pool is shown under.
/// </summary>
public class ShareIdentityRegistryShareReferenceTest
{
    [Fact]
    public void TestExchangeSuffixedShareIsReferencedByARealTickerAndItsIsin()
    {
        // The pool is shown as "VWRL", a name the fund never traded under.
        Trade buyLondon = CreateTrade("VWRLl", "IE00B3RBWM25", new DateTime(2023, 1, 10));
        Trade buyMilan = CreateTrade("VWRLm", "IE00B3RBWM25", new DateTime(2023, 6, 1));
        List<TaxEvent> events = [buyLondon, buyMilan];
        ShareIdentity identity = Register(events, "VWRL");

        ShareReference? reference = ShareIdentityRegistry.FindShareReferenceAt(identity, events, new DateTime(2023, 12, 31));

        reference.ShouldBe(new ShareReference("VWRLm", "IE00B3RBWM25"));
    }

    [Fact]
    public void TestReferenceFollowsTickerAndIsinInForceOnTheDate()
    {
        // A Newco insertion in Feb 2024 changed both ticker and ISIN; the user linked the two.
        Trade buyOld = CreateTrade("OLDCO", "GB00OLDCO001", new DateTime(2023, 3, 1));
        Trade buyNew = CreateTrade("NEWCO", "GB00NEWCO002", new DateTime(2024, 2, 15));
        List<TaxEvent> events = [buyOld, buyNew];
        ShareIdentityRegistry registry = new();
        registry.LinkShares("OLDCO", "NEWCO");
        registry.RegisterEvents(events);
        ShareIdentity identity = registry.Resolve("NEWCO")!;

        ShareIdentityRegistry.FindShareReferenceAt(identity, events, new DateTime(2023, 12, 31))
            .ShouldBe(new ShareReference("OLDCO", "GB00OLDCO001"));
        ShareIdentityRegistry.FindShareReferenceAt(identity, events, new DateTime(2024, 6, 30))
            .ShouldBe(new ShareReference("NEWCO", "GB00NEWCO002"));
    }

    [Fact]
    public void TestDateBeforeFirstEventFallsBackToEarliestEvent()
    {
        Trade firstBuy = CreateTrade("OLDF", "GB00REN00001", new DateTime(2023, 2, 1));
        Trade laterBuy = CreateTrade("NEWF", "GB00REN00001", new DateTime(2024, 2, 1));
        List<TaxEvent> events = [laterBuy, firstBuy];
        ShareIdentity identity = Register(events, "NEWF");

        ShareIdentityRegistry.FindShareReferenceAt(identity, events, new DateTime(2022, 12, 31))
            .ShouldBe(new ShareReference("OLDF", "GB00REN00001"));
    }

    [Fact]
    public void TestEarlierEventWithoutIsinGivesTheTickerOnTheDate()
    {
        // The fund was bought as OLDF in a file without ISINs, and later as NEWF with its ISIN.
        Trade firstBuy = CreateTrade("OLDF", string.Empty, new DateTime(2023, 2, 1));
        Trade laterBuy = CreateTrade("NEWF", "GB00REN00001", new DateTime(2024, 2, 1));
        List<TaxEvent> events = [firstBuy, laterBuy];
        ShareIdentityRegistry registry = new();
        registry.LinkShares("OLDF", "NEWF");
        registry.RegisterEvents(events);
        ShareIdentity identity = registry.Resolve("NEWF")!;

        // The ticker in force on the date, with the share's ISIN so the entry still identifies it.
        ShareIdentityRegistry.FindShareReferenceAt(identity, events, new DateTime(2023, 6, 30))
            .ShouldBe(new ShareReference("OLDF", "GB00REN00001"));
        ShareIdentityRegistry.FindShareReferenceAt(identity, events, new DateTime(2024, 6, 30))
            .ShouldBe(new ShareReference("NEWF", "GB00REN00001"));
    }

    [Fact]
    public void TestRecycledTickerReferencesEachFundByItsOwnIsin()
    {
        Trade oldFundBuy = CreateTrade("RCY", "GB00RCYOLD01", new DateTime(2021, 1, 12));
        Trade newFundBuy = CreateTrade("RCY", "GB00RCYNEW02", new DateTime(2023, 3, 5));
        List<TaxEvent> events = [oldFundBuy, newFundBuy];
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents(events);

        ShareIdentity oldFund = registry.Resolve("RCY (GB00RCYOLD01)")!;
        ShareIdentity newFund = registry.Resolve("RCY (GB00RCYNEW02)")!;

        // The new fund's trade is the latest event under ticker RCY, but it belongs to the other fund.
        ShareIdentityRegistry.FindShareReferenceAt(oldFund, events, new DateTime(2023, 12, 31))
            .ShouldBe(new ShareReference("RCY", "GB00RCYOLD01"));
        ShareIdentityRegistry.FindShareReferenceAt(newFund, events, new DateTime(2023, 12, 31))
            .ShouldBe(new ShareReference("RCY", "GB00RCYNEW02"));
    }

    [Fact]
    public void TestUserEnteredFundIncomeIsNotUsedAsReference()
    {
        // An ERI income entry saved under the pool's display name by an earlier version is not broker data.
        Trade buy = CreateTrade("VWRLl", "IE00B3RBWM25", new DateTime(2023, 1, 10));
        Dividend eriIncome = new()
        {
            AssetName = "VWRL",
            Isin = "IE00B3RBWM25",
            Date = new DateTime(2023, 6, 30),
            DividendType = DividendType.EXCESS_REPORTABLE_INCOME,
            Proceed = new DescribedMoney(10m, "GBP", 1m),
        };
        List<TaxEvent> events = [buy, eriIncome];
        ShareIdentity identity = Register(events, "VWRL");

        ShareIdentityRegistry.FindShareReferenceAt(identity, events, new DateTime(2023, 12, 31))
            .ShouldBe(new ShareReference("VWRLl", "IE00B3RBWM25"));
    }

    [Fact]
    public void TestShareWithoutIsinIsReferencedByItsTicker()
    {
        Trade buy = CreateTrade("MANUAL", string.Empty, new DateTime(2023, 1, 10));
        List<TaxEvent> events = [buy];
        ShareIdentity identity = Register(events, "MANUAL");

        ShareIdentityRegistry.FindShareReferenceAt(identity, events, new DateTime(2023, 12, 31))
            .ShouldBe(new ShareReference("MANUAL", string.Empty));
    }

    [Fact]
    public void TestReferenceStillFoundAfterEventsAreReRegistered()
    {
        // The ERI page re-registers all events after each entry, replacing every identity object, while the selected
        // dropdown entry still holds the identity from the last calculation.
        Trade buy = CreateTrade("VWRLl", "IE00B3RBWM25", new DateTime(2023, 1, 10));
        List<TaxEvent> events = [buy];
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents(events);
        ShareIdentity identityFromLastCalculation = registry.Resolve("VWRLl")!;
        registry.RegisterEvents(events);

        ShareIdentityRegistry.FindShareReferenceAt(identityFromLastCalculation, events, new DateTime(2023, 12, 31))
            .ShouldBe(new ShareReference("VWRLl", "IE00B3RBWM25"));
    }

    [Fact]
    public void TestNoReferenceWhenNoEventBelongsToTheShare()
    {
        Trade buy = CreateTrade("AAA", "GB00AAA00001", new DateTime(2023, 1, 10));
        ShareIdentity unrelated = new("ZZZ");

        ShareIdentityRegistry.FindShareReferenceAt(unrelated, [buy], new DateTime(2023, 12, 31)).ShouldBeNull();
    }

    [Fact]
    public void TestEqualisationUsesTickerAndIsinOfTheIncomeEventItReduces()
    {
        Trade buy = CreateTrade("VWRLl", "IE00B3RBWM25", new DateTime(2023, 1, 10));
        Dividend dividend = CreateDividend("VWRLm", "IE00B3RBWM25", new DateTime(2024, 3, 27));
        List<TaxEvent> events = [buy, dividend];
        ShareIdentity identity = Register(events, "VWRL");

        ShareIdentityRegistry.FindEqualisationShareReference(dividend, identity, events, "VWRL")
            .ShouldBe(new ShareReference("VWRLm", "IE00B3RBWM25"));
    }

    [Fact]
    public void TestEqualisationFallsBackToShareLookupWhenIncomeEventHasNoIsin()
    {
        // A manually entered dividend recorded under the pool name without an ISIN.
        Trade buy = CreateTrade("VWRLl", "IE00B3RBWM25", new DateTime(2023, 1, 10));
        Dividend dividend = CreateDividend("VWRL", string.Empty, new DateTime(2024, 3, 27));
        List<TaxEvent> events = [buy, dividend];
        ShareIdentity identity = Register(events, "VWRL");

        ShareIdentityRegistry.FindEqualisationShareReference(dividend, identity, events, "VWRL")
            .ShouldBe(new ShareReference("VWRLl", "IE00B3RBWM25"));
    }

    [Fact]
    public void TestEqualisationFallsBackToPoolNameWhenNothingElseIsKnown()
    {
        Dividend dividend = CreateDividend("VWRL", string.Empty, new DateTime(2024, 3, 27));

        ShareIdentityRegistry.FindEqualisationShareReference(dividend, null, [dividend], "VWRL")
            .ShouldBe(new ShareReference("VWRL", string.Empty));
    }

    private static Dividend CreateDividend(string assetName, string isin, DateTime date) => new()
    {
        AssetName = assetName,
        Isin = isin,
        Date = date,
        DividendType = DividendType.DIVIDEND,
        Proceed = new DescribedMoney(50m, "GBP", 1m),
    };

    private static ShareIdentity Register(List<TaxEvent> events, string poolName)
    {
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents(events);
        return registry.Resolve(poolName)!;
    }

    private static Trade CreateTrade(string assetName, string isin, DateTime date) => new()
    {
        AssetName = assetName,
        Isin = isin,
        AssetType = AssetCategoryType.FUND,
        AcquisitionDisposal = TradeType.ACQUISITION,
        Date = date,
        Quantity = 100m,
        GrossProceed = new DescribedMoney(1000m, "GBP", 1m),
    };
}
