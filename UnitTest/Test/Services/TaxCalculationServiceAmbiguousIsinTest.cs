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
/// The calculation asks which share an entry without an ISIN belongs to when two shares traded under its ticker.
/// Cancelling clears the previous results: the share identities were already rebuilt for the current data, so the
/// old results would no longer match them.
/// </summary>
public class TaxCalculationServiceAmbiguousIsinTest
{
    private const string OldIsin = "GB00RCYOLD01";
    private const string NewIsin = "GB00RCYNEW02";

    private readonly TaxEventLists _lists = new();
    private readonly ShareIdentityRegistry _registry = new();
    private readonly AmbiguousIsinPromptService _prompt = new();
    private readonly UkSection104Pools _pools;
    private readonly TradeCalculationResult _tradeResult;
    private readonly DividendCalculationResult _dividendResult = new();
    private readonly YearOptions _years = new();
    private readonly TaxCalculationService _service;

    public TaxCalculationServiceAmbiguousIsinTest()
    {
        ResidencyStatusRecord residencyStatusRecord = new();
        UKTaxYear taxYear = new();
        ToastService toastService = new(NullLogger<ToastService>.Instance);
        _pools = new UkSection104Pools(taxYear, residencyStatusRecord, _registry);
        _tradeResult = new TradeCalculationResult(taxYear, residencyStatusRecord);
        UkTradeCalculator tradeCalculator = new(_pools, _lists, new TradeTaxCalculationFactory(residencyStatusRecord), _registry);
        IDividendCalculator dividendCalculator = new UkDividendCalculator(_lists, taxYear, toastService, residencyStatusRecord);
        _service = new TaxCalculationService(_pools, dividendCalculator, _dividendResult, _tradeResult, [tradeCalculator], _years,
            toastService, _prompt, _lists, _registry);

        _lists.AddData([
            CreateTrade(OldIsin, new DateTime(2021, 1, 12), TradeType.ACQUISITION, 400, 4000m),
            CreateTrade(NewIsin, new DateTime(2023, 3, 5), TradeType.ACQUISITION, 300, 15000m),
            CreateTrade(string.Empty, new DateTime(2022, 6, 1), TradeType.DISPOSAL, 100, 1500m),
            new Dividend
            {
                AssetName = "RCY", Isin = OldIsin, Date = new DateTime(2022, 3, 1), DividendType = DividendType.DIVIDEND,
                CompanyLocation = CountryCode.GetRegionByTwoDigitCode("GB"), Proceed = new DescribedMoney(20m, "GBP", 1m),
            },
        ]);
    }

    [Fact]
    public async Task TestChoosingSavesTheIsinAndCalculates()
    {
        int asked = 0;
        _prompt.Handler = entries => { asked++; Choose(entries, OldIsin); return Task.FromResult(true); };

        await _service.CalculateAsync();

        asked.ShouldBe(1);
        _service.HasCompletedCalculation.ShouldBeTrue();
        _lists.Trades.ShouldAllBe(trade => trade.Isin != string.Empty);
        _pools.GetExistingOrInitialise($"RCY ({OldIsin})").Quantity.ShouldBe(300m);
        _tradeResult.CalculatedTrade.ShouldNotBeEmpty();
        _dividendResult.DividendSummary.ShouldNotBeEmpty();

        // The choice was saved: calculating again does not ask.
        await _service.CalculateAsync();
        asked.ShouldBe(1);
    }

    [Fact]
    public async Task TestCancellingClearsThePreviousResults()
    {
        _prompt.Handler = entries => { Choose(entries, OldIsin); return Task.FromResult(true); };
        await _service.CalculateAsync();
        _years.Options.ShouldNotBeEmpty();

        // Another ISIN-less entry under RCY, and the user cancels the question about it.
        _lists.AddData([CreateTrade(string.Empty, new DateTime(2022, 8, 1), TradeType.DISPOSAL, 50, 800m)]);
        _prompt.Handler = _ => Task.FromResult(false);
        await _service.CalculateAsync();

        _service.HasCompletedCalculation.ShouldBeFalse();
        _service.IsCalculating.ShouldBeFalse();
        _service.IsWaitingForUser.ShouldBeFalse();
        _pools.GetSection104s().ShouldBeEmpty();
        _tradeResult.CalculatedTrade.ShouldBeEmpty();
        _dividendResult.DividendSummary.ShouldBeEmpty();
        _years.Options.ShouldBeEmpty();
        // The earlier choice is kept; only the new entry still has no ISIN.
        _lists.Trades.Count(trade => trade.Isin == string.Empty).ShouldBe(1);
    }

    [Fact]
    public async Task TestDialogFailingClearsThePreviousResults()
    {
        _prompt.Handler = entries => { Choose(entries, OldIsin); return Task.FromResult(true); };
        await _service.CalculateAsync();
        _years.Options.ShouldNotBeEmpty();

        _lists.AddData([CreateTrade(string.Empty, new DateTime(2022, 8, 1), TradeType.DISPOSAL, 50, 800m)]);
        _prompt.Handler = _ => throw new InvalidOperationException("The dialog could not be shown.");
        await _service.CalculateAsync();

        _service.LastCalculationFailed.ShouldBeTrue();
        _service.HasCompletedCalculation.ShouldBeFalse();
        _service.IsWaitingForUser.ShouldBeFalse();
        _pools.GetSection104s().ShouldBeEmpty();
        _tradeResult.CalculatedTrade.ShouldBeEmpty();
        _dividendResult.DividendSummary.ShouldBeEmpty();
        _years.Options.ShouldBeEmpty();
    }

    private static void Choose(IReadOnlyList<AmbiguousIsinEntry> entries, string isin)
    {
        foreach (AmbiguousIsinEntry entry in entries) entry.SelectedIsin = isin;
    }

    private static Trade CreateTrade(string isin, DateTime date, TradeType tradeType, decimal quantity, decimal amount) => new()
    {
        AssetName = "RCY",
        Isin = isin,
        AcquisitionDisposal = tradeType,
        Date = date,
        Quantity = quantity,
        GrossProceed = new DescribedMoney(amount, "GBP", 1m),
    };
}
