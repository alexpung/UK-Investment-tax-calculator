using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.Services;

using Microsoft.Extensions.Logging.Abstractions;

namespace UnitTest.Test.Services;

/// <summary>
/// Two unrelated funds were traded as "RCY". An entry without an ISIN under that ticker could belong to either, so
/// the user has to choose before anything is calculated.
/// </summary>
public class UnresolvedShareTest
{
    private const string OldIsin = "GB00RCYOLD01";
    private const string NewIsin = "GB00RCYNEW02";
    private const string OldPool = $"RCY ({OldIsin})";
    private const string NewPool = $"RCY ({NewIsin})";

    private readonly TaxEventLists _lists = new();
    private readonly ShareIdentityRegistry _registry = new();
    private readonly UkSection104Pools _pools;
    private readonly TradeCalculationResult _tradeResult;
    private readonly DividendCalculationResult _dividendResult = new();
    private readonly TaxCalculationService _service;

    public UnresolvedShareTest()
    {
        ResidencyStatusRecord residencyStatusRecord = new();
        UKTaxYear taxYear = new();
        ToastService toastService = new(NullLogger<ToastService>.Instance);
        _pools = new UkSection104Pools(taxYear, residencyStatusRecord, _registry);
        _tradeResult = new TradeCalculationResult(taxYear, residencyStatusRecord);
        UkTradeCalculator tradeCalculator = new(_pools, _lists, new TradeTaxCalculationFactory(residencyStatusRecord), _registry);
        UkDividendCalculator dividendCalculator = new(_lists, taxYear, toastService, residencyStatusRecord);
        _service = new TaxCalculationService(_pools, dividendCalculator, _dividendResult, _tradeResult, [tradeCalculator],
            new YearOptions(), toastService, _lists, _registry);

        _lists.Trades.Add(CreateTrade("RCY", OldIsin, "2021-01-12", 400, 4000m));
        _lists.Trades.Add(CreateTrade("RCY", NewIsin, "2023-03-05", 300, 15000m));
        _lists.Dividends.Add(new Dividend
        {
            AssetName = "RCY", Isin = OldIsin, Date = DateTime.Parse("2021-06-01"), DividendType = DividendType.DIVIDEND,
            CompanyLocation = CountryCode.GetRegionByTwoDigitCode("GB"), Proceed = new DescribedMoney(20m, "GBP", 1m)
        });
    }

    [Fact]
    public async Task TestUnresolvedEntryBlocksCalculationUntilItsShareIsChosen()
    {
        await _service.CalculateAsync();
        _service.HasCompletedCalculation.ShouldBeTrue();
        _dividendResult.DividendSummary.ShouldNotBeEmpty();

        Trade sale = CreateTrade("RCY", "", "2023-06-01", 100, 1500m, TradeType.DISPOSAL);
        _lists.Trades.Add(sale);
        await _service.CalculateAsync();

        _service.HasCompletedCalculation.ShouldBeFalse();
        _tradeResult.CalculatedTrade.ShouldBeEmpty();
        _dividendResult.DividendSummary.ShouldBeEmpty();
        _pools.GetSection104s().ShouldBeEmpty();
        UnresolvedShareEvent unresolved = _registry.UnresolvedEvents.ShouldHaveSingleItem();
        unresolved.Event.ShouldBeSameAs(sale);
        unresolved.CandidateIsins.ShouldBe([OldIsin, NewIsin]);

        sale.ChooseIsin(OldIsin);
        await _service.CalculateAsync();

        _service.HasCompletedCalculation.ShouldBeTrue();
        _registry.UnresolvedEvents.ShouldBeEmpty();
        _pools.GetExistingOrInitialise(OldPool).Quantity.ShouldBe(300m);
        _pools.GetExistingOrInitialise(NewPool).Quantity.ShouldBe(300m);
    }

    [Theory]
    [InlineData(OldIsin, 800, 300)]
    [InlineData(NewIsin, 400, 600)]
    public async Task TestCorporateActionReachesTheChosenShare(string chosenIsin, decimal expectedOld, decimal expectedNew)
    {
        StockSplit split = new() { AssetName = "RCY", Date = DateTime.Parse("2024-01-01"), SplitTo = 2, SplitFrom = 1 };
        _lists.CorporateActions.Add(split);
        _registry.RegisterEvents(_lists.AllEvents);
        _registry.UnresolvedEvents.ShouldHaveSingleItem().Event.ShouldBeSameAs(split);

        split.ChooseIsin(chosenIsin);
        await _service.CalculateAsync();

        _pools.GetExistingOrInitialise(OldPool).Quantity.ShouldBe(expectedOld);
        _pools.GetExistingOrInitialise(NewPool).Quantity.ShouldBe(expectedNew);
    }

    [Fact]
    public async Task TestSplitDoesNotAdjustThirtyDayMatchesOfTheOtherShare()
    {
        // The old fund was renamed, so the new one is reported as plain "RCY", also a former ticker of the old fund.
        _lists.Trades.Add(CreateTrade("NEWT", OldIsin, "2024-02-01", 10, 100m));
        _lists.Trades.Add(CreateTrade("RCY", NewIsin, "2023-12-20", 50, 2500m, TradeType.DISPOSAL));
        _lists.Trades.Add(CreateTrade("RCY", NewIsin, "2024-01-10", 50, 2000m));
        _lists.CorporateActions.Add(new StockSplit
        {
            AssetName = "RCY", Isin = OldIsin, Date = DateTime.Parse("2024-01-01"), SplitTo = 2, SplitFrom = 1
        });
        await _service.CalculateAsync();

        _pools.GetExistingOrInitialise("NEWT").Quantity.ShouldBe(810m);
        _pools.GetExistingOrInitialise("RCY").Quantity.ShouldBe(300m);
        _tradeResult.CalculatedTrade.Single(trade => trade.AcquisitionDisposal == TradeType.DISPOSAL).Gain.Amount.ShouldBe(500m);
    }

    [Fact]
    public async Task TestActionsEnteredUnderReportedNamesReachThosePools()
    {
        // The forms offer "RCY (GB00RCYOLD01)", which no share was ever traded as.
        _lists.CorporateActions.Add(new TakeoverCorporateAction
        {
            AssetName = OldPool, AcquiringCompanyTicker = NewPool, OldToNewRatio = 0.5m, Date = DateTime.Parse("2024-01-01")
        });
        await _service.CalculateAsync();

        _pools.GetSection104s().Select(pool => pool.AssetName).ShouldBe([OldPool, NewPool], ignoreOrder: true);
        _pools.GetExistingOrInitialise(OldPool).Quantity.ShouldBe(0m);
        _pools.GetExistingOrInitialise(NewPool).Quantity.ShouldBe(500m);
        _pools.GetExistingOrInitialise(NewPool).AcquisitionCostInBaseCurrency.Amount.ShouldBe(19000m);
    }

    [Fact]
    public void TestLinkedSharesCountAsOne()
    {
        Trade sale = CreateTrade("RCY", "", "2023-06-01", 100, 1500m, TradeType.DISPOSAL);
        _lists.Trades.Add(sale);
        _registry.RegisterEvents(_lists.AllEvents);

        // The names the share identities card links by.
        _registry.LinkShares(OldPool, NewPool);
        _registry.RegisterEvents(_lists.AllEvents);

        _registry.UnresolvedEvents.ShouldBeEmpty();
        _registry.Identities.ShouldHaveSingleItem();
        sale.ShareIdentity.ShouldBeSameAs(_lists.Trades[0].ShareIdentity);
    }

    [Fact]
    public void TestOnlyTheExactTickerOfSeveralSharesIsUnresolved()
    {
        _lists.Trades.Add(CreateTrade("ONE", "GB00ONEONE01", "2021-01-01", 1, 1m));
        _lists.Trades.Add(CreateTrade("ONE", "", "2022-01-01", 1, 1m));
        _lists.Trades.Add(CreateTrade("NOISIN", "", "2022-01-01", 1, 1m));
        _registry.RegisterEvents(_lists.AllEvents);
        _registry.UnresolvedEvents.ShouldBeEmpty();
        _lists.Trades.Count(trade => trade.CanonicalAssetName == "ONE").ShouldBe(2);
    }

    [Fact]
    public void TestImportingTheFileAgainAfterChoosingFindsTheDuplicate()
    {
        Trade sale = CreateTrade("RCY", "", "2023-06-01", 100, 1500m, TradeType.DISPOSAL);
        _lists.Trades.Add(sale);
        sale.ChooseIsin(OldIsin);

        TaxEventLists importedAgain = new() { Trades = [CreateTrade("RCY", "", "2023-06-01", 100, 1500m, TradeType.DISPOSAL)] };
        _registry.RegisterEvents(_lists.AllEvents.Concat(importedAgain.AllEvents));
        _lists.GetDuplicates(importedAgain).Trades.Count.ShouldBe(1);

        // Also once the shares are linked and reported under a later ticker.
        _lists.Trades.Add(CreateTrade("NEWT", NewIsin, "2024-01-01", 1, 1m));
        _registry.LinkShares(OldIsin, NewIsin);
        _registry.RegisterEvents(_lists.AllEvents.Concat(importedAgain.AllEvents));
        sale.CanonicalAssetName.ShouldBe("NEWT");
        _lists.GetDuplicates(importedAgain).Trades.Count.ShouldBe(1);
    }

    private static Trade CreateTrade(string ticker, string isin, string date, decimal quantity, decimal amount,
        TradeType tradeType = TradeType.ACQUISITION) => new()
    {
        AssetName = ticker,
        Isin = isin,
        Date = DateTime.Parse(date),
        AcquisitionDisposal = tradeType,
        Quantity = quantity,
        GrossProceed = new DescribedMoney(amount, "GBP", 1m)
    };
}
