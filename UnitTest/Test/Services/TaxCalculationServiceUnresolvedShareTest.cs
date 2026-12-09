using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.Services;

using Microsoft.Extensions.Logging.Abstractions;

namespace UnitTest.Test.Services;

/// <summary>
/// The calculation does not run while an entry without an ISIN could belong to more than one share, and drops the
/// previous results so nothing stale is shown meanwhile.
/// </summary>
public class TaxCalculationServiceUnresolvedShareTest
{
    private const string OldIsin = "GB00RCYOLD01";
    private const string NewIsin = "GB00RCYNEW02";

    private readonly TaxEventLists _lists = new();
    private readonly ShareIdentityRegistry _registry = new();
    private readonly UkSection104Pools _pools;
    private readonly TradeCalculationResult _tradeResult;
    private readonly DividendCalculationResult _dividendResult = new();
    private readonly YearOptions _years = new();
    private readonly TaxCalculationService _service;

    public TaxCalculationServiceUnresolvedShareTest()
    {
        ResidencyStatusRecord residencyStatusRecord = new();
        UKTaxYear taxYear = new();
        ToastService toastService = new(NullLogger<ToastService>.Instance);
        _pools = new UkSection104Pools(taxYear, residencyStatusRecord, _registry);
        _tradeResult = new TradeCalculationResult(taxYear, residencyStatusRecord);
        UkTradeCalculator tradeCalculator = new(_pools, _lists, new TradeTaxCalculationFactory(residencyStatusRecord), _registry);
        IDividendCalculator dividendCalculator = new UkDividendCalculator(_lists, taxYear, toastService, residencyStatusRecord);
        _service = new TaxCalculationService(_pools, dividendCalculator, _dividendResult, _tradeResult, [tradeCalculator], _years,
            toastService, _lists, _registry);

        _lists.AddData([
            CreateTrade(OldIsin, new DateTime(2021, 1, 12), TradeType.ACQUISITION, 400, 4000m),
            CreateTrade(NewIsin, new DateTime(2023, 3, 5), TradeType.ACQUISITION, 300, 15000m),
            new Dividend
            {
                AssetName = "RCY", Isin = OldIsin, Date = new DateTime(2022, 3, 1), DividendType = DividendType.DIVIDEND,
                CompanyLocation = CountryCode.GetRegionByTwoDigitCode("GB"), Proceed = new DescribedMoney(20m, "GBP", 1m),
            },
        ]);
    }

    [Fact]
    public async Task TestAnEntryNeedingAShareStopsTheCalculationAndClearsPreviousResults()
    {
        await _service.CalculateAsync();
        _service.HasCompletedCalculation.ShouldBeTrue();
        _dividendResult.DividendSummary.ShouldNotBeEmpty();

        Trade sale = CreateTrade(string.Empty, new DateTime(2022, 6, 1), TradeType.DISPOSAL, 100, 1500m);
        _lists.Trades.Add(sale);
        await _service.CalculateAsync();

        _service.HasCompletedCalculation.ShouldBeFalse();
        _service.LastCalculationFailed.ShouldBeTrue();
        _pools.GetSection104s().ShouldBeEmpty();
        _tradeResult.CalculatedTrade.ShouldBeEmpty();
        _dividendResult.DividendSummary.ShouldBeEmpty();
        _registry.UnresolvedEvents.ShouldHaveSingleItem().Event.ShouldBeSameAs(sale);

        // Once the share is chosen the calculation runs, with the sale in the chosen fund.
        _registry.ChooseShares([(sale, _registry.ResolveByTicker($"RCY ({OldIsin})")!)]);
        await _service.CalculateAsync();

        _service.HasCompletedCalculation.ShouldBeTrue();
        sale.Isin.ShouldBe(OldIsin);
        _pools.GetExistingOrInitialise($"RCY ({OldIsin})").Quantity.ShouldBe(300m);
        _pools.GetExistingOrInitialise($"RCY ({NewIsin})").Quantity.ShouldBe(300m);
    }

    private static Trade CreateTrade(string isin, DateTime date, TradeType tradeType, decimal quantity, decimal amount) => new()
    {
        AssetName = "RCY",
        Isin = isin,
        Date = date,
        AcquisitionDisposal = tradeType,
        Quantity = quantity,
        GrossProceed = new DescribedMoney(amount, "GBP", 1m),
    };
}
