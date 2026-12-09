using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Services;

namespace UnitTest.Test.Services;

/// <summary>
/// An event without an ISIN belongs to the share whose ISIN events used its ticker. When more than one did, nothing is
/// guessed: the event is unresolved until the user chooses its share.
/// </summary>
public class ShareIdentityRegistryUnresolvedTest
{
    private const string OldIsin = "GB00RCYOLD01";
    private const string NewIsin = "GB00RCYNEW02";
    private const string FergusonJersey = "JE00BJVNSS43";
    private const string FergusonUs = "US31488V1070";

    [Fact]
    public void TestTickerOfOneShareResolvesAnEventWithoutIsin()
    {
        Trade buy = CreateTrade("XYZ", "US0000XYZ001", new DateTime(2022, 1, 5));
        Trade sale = CreateTrade("XYZ", string.Empty, new DateTime(2022, 2, 5), TradeType.DISPOSAL);
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents([buy, sale]);

        registry.UnresolvedEvents.ShouldBeEmpty();
        sale.ShareIdentity.ShouldBeSameAs(buy.ShareIdentity);
    }

    [Fact]
    public void TestTickerOfTwoSharesLeavesAnEventWithoutIsinUnresolved()
    {
        Trade oldBuy = CreateTrade("RCY", OldIsin, new DateTime(2021, 1, 12));
        Trade newBuy = CreateTrade("RCY", NewIsin, new DateTime(2023, 3, 5));
        Trade sale = CreateTrade("RCY", string.Empty, new DateTime(2022, 6, 1), TradeType.DISPOSAL);
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents([oldBuy, newBuy, sale]);

        UnresolvedShareEvent unresolved = registry.UnresolvedEvents.ShouldHaveSingleItem();
        unresolved.Event.ShouldBeSameAs(sale);
        unresolved.Candidates.ShouldBe([oldBuy.ShareIdentity!, newBuy.ShareIdentity!], ignoreOrder: true);
        sale.ShareIdentity.ShouldBeNull();
        // The bare ticker is ambiguous too, so it finds neither share; each is found by its own name.
        registry.ResolveByTicker("RCY").ShouldBeNull();
        registry.ResolveByTicker($"RCY ({OldIsin})").ShouldBeSameAs(oldBuy.ShareIdentity);
    }

    [Fact]
    public void TestTheResultDoesNotDependOnTheOrderOfEvents()
    {
        // Before, an event without an ISIN joined whichever share last claimed its ticker in import order.
        List<TaxEvent> events =
        [
            CreateTrade("RCY", OldIsin, new DateTime(2021, 1, 12)),
            CreateTrade("RCY", string.Empty, new DateTime(2022, 6, 1), TradeType.DISPOSAL),
            CreateTrade("RCY", NewIsin, new DateTime(2023, 3, 5)),
            CreateTrade("XYZ", string.Empty, new DateTime(2022, 2, 5)),
            CreateTrade("XYZ", "US0000XYZ001", new DateTime(2022, 1, 5)),
        ];
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents(events);
        List<string> names = [.. events.Select(taxEvent => taxEvent.CanonicalAssetName)];

        events.Reverse();
        registry.RegisterEvents(events);
        events.Reverse();

        events.Select(taxEvent => taxEvent.CanonicalAssetName).ShouldBe(names);
        registry.UnresolvedEvents.ShouldHaveSingleItem().Event.ShouldBeSameAs(events[1]);
    }

    [Fact]
    public void TestLinkedSharesCountAsOne()
    {
        // Ferguson put a new holding company on top in 2024: same ticker, new ISIN. Once linked, an ISIN-less entry
        // under FERG belongs to that one share.
        Trade oldBuy = CreateTrade("FERG", FergusonJersey, new DateTime(2024, 1, 10));
        Trade newSale = CreateTrade("FERG", FergusonUs, new DateTime(2024, 10, 10), TradeType.DISPOSAL);
        Trade buyWithoutIsin = CreateTrade("FERG", string.Empty, new DateTime(2024, 11, 1));
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents([oldBuy, newSale, buyWithoutIsin]);
        registry.UnresolvedEvents.ShouldHaveSingleItem();

        // The share identity page offers each share by its shown name and stores an ISIN, never that name.
        ShareIdentity jersey = registry.ResolveByTicker($"FERG ({FergusonJersey})")!;
        ShareIdentity us = registry.ResolveByTicker($"FERG ({FergusonUs})")!;
        registry.LinkShares(ShareIdentityRegistry.GetLinkReference(jersey), ShareIdentityRegistry.GetLinkReference(us));
        registry.ManualLinks.ShouldBe([new ShareIdentityLink(FergusonJersey, FergusonUs)]);

        registry.UnresolvedEvents.ShouldBeEmpty();
        buyWithoutIsin.ShareIdentity.ShouldBeSameAs(oldBuy.ShareIdentity);
        newSale.ShareIdentity.ShouldBeSameAs(oldBuy.ShareIdentity);

        // The link holds when the identities are rebuilt, e.g. for the next calculation.
        registry.RegisterEvents([oldBuy, newSale, buyWithoutIsin]);
        newSale.ShareIdentity.ShouldBeSameAs(oldBuy.ShareIdentity);
        oldBuy.CanonicalAssetName.ShouldBe("FERG");
    }

    [Fact]
    public void TestTickerWithoutExchangeSuffixOfTwoSharesIsUnresolved()
    {
        // Two different funds traded as "VWRLl" and "VWRLm" are both shown under the base symbol "VWRL". An entry
        // recorded as "VWRL" without an ISIN could belong to either.
        Trade london = CreateTrade("VWRLl", "IE00B3RBWM25", new DateTime(2023, 1, 10));
        Trade milan = CreateTrade("VWRLm", "IE00OTHER001", new DateTime(2023, 2, 10));
        FundEqualisation equalisation = new()
        {
            AssetName = "VWRL",
            Date = new DateTime(2023, 6, 1),
            Amount = new DescribedMoney(30m, "GBP", 1m, "Equalisation"),
        };
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents([london, milan, equalisation]);

        registry.UnresolvedEvents.ShouldHaveSingleItem().Candidates.Count.ShouldBe(2);
    }

    [Fact]
    public void TestEveryShareThatUsedTheTickerWithAnIsinIsACandidate()
    {
        // The fund with ISIN A was bought as OLDX; ERIs were recorded as RCY with ISIN A and with ISIN B. Both shares
        // used RCY with an ISIN, so an ISIN-less RCY buy could belong to either.
        Trade buyA = CreateTrade("OLDX", "GB00FUNDA001", new DateTime(2022, 1, 5));
        Trade buyWithoutIsin = CreateTrade("RCY", string.Empty, new DateTime(2022, 2, 5));
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents([buyA, buyWithoutIsin, CreateEri("RCY", "GB00FUNDA001"), CreateEri("RCY", "GB00FUNDB002")]);

        registry.UnresolvedEvents.ShouldHaveSingleItem().Candidates.Count.ShouldBe(2);
    }

    [Fact]
    public void TestDerivativesAreNeverUnresolved()
    {
        Trade oldBuy = CreateTrade("RCY", OldIsin, new DateTime(2021, 1, 12));
        Trade newBuy = CreateTrade("RCY", NewIsin, new DateTime(2023, 3, 5));
        FutureContractTrade future = new()
        {
            AssetName = "RCY",
            Date = new DateTime(2022, 1, 5),
            AssetType = AssetCategoryType.FUTURE,
            Quantity = 1,
            GrossProceed = new DescribedMoney(0m, "GBP", 1m),
            ContractValue = new DescribedMoney(1000m, "GBP", 1m),
            AcquisitionDisposal = TradeType.ACQUISITION,
        };
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents([oldBuy, newBuy, future]);

        registry.UnresolvedEvents.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("2018-06-01", null)]
    [InlineData("2020-06-01", FergusonJersey)]
    [InlineData("2024-11-01", FergusonUs)]
    public void TestTheShareTradedUnderTheTickerAtTheDateIsSuggested(string date, string? expectedIsin)
    {
        Trade oldBuy = CreateTrade("FERG", FergusonJersey, new DateTime(2019, 5, 10));
        Trade newSale = CreateTrade("FERG", FergusonUs, new DateTime(2024, 8, 10), TradeType.DISPOSAL);
        Trade entry = CreateTrade("FERG", string.Empty, DateTime.Parse(date));
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents([oldBuy, newSale, entry]);

        ShareIdentity? suggestion = registry.SuggestShare(registry.UnresolvedEvents.ShouldHaveSingleItem());

        if (expectedIsin is null) suggestion.ShouldBeNull();
        else suggestion!.Isins.ShouldBe([expectedIsin]);
    }

    [Fact]
    public void TestChoosingAShareFillsInItsIsin()
    {
        Trade oldBuy = CreateTrade("RCY", OldIsin, new DateTime(2021, 1, 12));
        Trade newBuy = CreateTrade("RCY", NewIsin, new DateTime(2023, 3, 5));
        Trade sale = CreateTrade("RCY", string.Empty, new DateTime(2022, 6, 1), TradeType.DISPOSAL);
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents([oldBuy, newBuy, sale]);

        registry.ChooseShares([(sale, oldBuy.ShareIdentity!)]);

        sale.Isin.ShouldBe(OldIsin);
        sale.AssetName.ShouldBe("RCY");
        registry.UnresolvedEvents.ShouldBeEmpty();
        sale.ShareIdentity.ShouldBeSameAs(oldBuy.ShareIdentity);
    }

    [Fact]
    public void TestReferenceIsTheTickerAndIsinRecordedAtTheDate()
    {
        // The ERI page and the trade form store these instead of the shown name ("VWRL").
        Trade london = CreateTrade("VWRLl", "IE00B3RBWM25", new DateTime(2023, 1, 10));
        Trade milan = CreateTrade("VWRLm", "IE00B3RBWM25", new DateTime(2023, 6, 1));
        ShareIdentityRegistry registry = new();
        registry.RegisterEvents([london, milan]);
        ShareIdentity vwrl = registry.ResolveByTicker("VWRL")!;

        registry.GetReferenceAt(vwrl, new DateTime(2024, 6, 30)).ShouldBe(new ShareReference("VWRLm", "IE00B3RBWM25"));
        registry.GetReferenceAt(vwrl, new DateTime(2023, 3, 1)).ShouldBe(new ShareReference("VWRLl", "IE00B3RBWM25"));
        registry.GetReferenceAt(vwrl, new DateTime(2020, 1, 1)).ShouldBe(new ShareReference("VWRLl", "IE00B3RBWM25"));
    }

    private static Trade CreateTrade(string assetName, string isin, DateTime date, TradeType tradeType = TradeType.ACQUISITION) => new()
    {
        AssetName = assetName,
        Isin = isin,
        Date = date,
        Quantity = 10,
        GrossProceed = new DescribedMoney(100m, "GBP", 1m),
        AcquisitionDisposal = tradeType,
    };

    private static ExcessReportableIncome CreateEri(string assetName, string isin) => new()
    {
        AssetName = assetName,
        Isin = isin,
        Date = new DateTime(2022, 6, 30),
        ReportingPeriodEndDate = new DateTime(2021, 12, 31),
        IncomeType = ExcessReportableIncomeType.DIVIDEND,
        Amount = new DescribedMoney(10m, "GBP", 1m, "ERI"),
    };
}
