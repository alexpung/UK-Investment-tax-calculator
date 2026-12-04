using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.Services;

namespace UnitTest.Test.TradeCalculations.Stocks;

/// <summary>
/// Excess reportable income (ERI) and fund equalisation adjust the Section 104 pool of a reporting fund. The pool is
/// found through the share identity, so the adjustment must reach the right pool whatever ticker variation the
/// ERI/equalisation was recorded under: an exchange suffixed symbol, the old or new symbol of a rename, either side
/// of a manually linked Newco insertion, or the pool name shown in the UI. It must also not reach the pool of an
/// unrelated fund that later reused the ticker.
/// The registry is run over the events in the same order as TaxCalculationService (trades, corporate actions,
/// dividends, ..., interest), since the order decides which identity a bare ticker resolves to.
/// </summary>
public class UkTradeCalculatorEriShareIdentityTest
{
    private const string VwrlIsin = "IE00B3RBWM25";
    private static readonly DateTime PeriodEnd = new(2023, 12, 31);
    private static readonly DateTime DistributionDate = new(2024, 6, 30);

    [Fact]
    public void TestEriUnderPrimaryTickerAppliesToPoolOfExchangeSuffixedTrades()
    {
        // IBKR reports the same fund traded on two exchanges as "VWRLl" and "VWRLm"; the pool is shown as "VWRL".
        Trade buyLondon = CreateTrade("VWRLl", VwrlIsin, TradeType.ACQUISITION, new DateTime(2023, 1, 10, 10, 0, 0), 600, 6000m);
        Trade buyMilan = CreateTrade("VWRLm", VwrlIsin, TradeType.ACQUISITION, new DateTime(2023, 6, 1, 10, 0, 0), 400, 4400m);
        Trade gapPeriodSell = CreateTrade("VWRLl", VwrlIsin, TradeType.DISPOSAL, new DateTime(2024, 3, 1, 10, 0, 0), 200, 2600m);
        ExcessReportableIncome eri = CreateEri("VWRL", VwrlIsin, 500m); // 0.5 per unit on the 1000 units held at period end

        CalculationResult result = Calculate([buyLondon, buyMilan, gapPeriodSell, eri, CreateEriIncome(eri)]);

        ITradeTaxCalculation disposal = result.Disposals.ShouldHaveSingleItem();
        disposal.TotalAllowableCost.Amount.ShouldBe(2180m, 0.01m); // 10400 * 200/1000 + 200 * 0.5
        UkSection104 pool = result.Pools.ShouldHaveSingleItem();
        pool.AssetName.ShouldBe("VWRL");
        pool.Quantity.ShouldBe(800m);
        pool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(8720m, 0.01m); // 8320 + 800 * 0.5
    }

    [Fact]
    public void TestEriWithoutIsinUnderPrimaryTickerAppliesToPoolOfExchangeSuffixedTrades()
    {
        // ERI saved by an older version of the app, or entered when no ISIN was known, carries no ISIN. The ticker
        // "VWRL" was never traded - it is only the name the pool is shown under - and must still find the pool.
        Trade buyLondon = CreateTrade("VWRLl", VwrlIsin, TradeType.ACQUISITION, new DateTime(2023, 1, 10, 10, 0, 0), 600, 6000m);
        Trade buyMilan = CreateTrade("VWRLm", VwrlIsin, TradeType.ACQUISITION, new DateTime(2023, 6, 1, 10, 0, 0), 400, 4400m);
        ExcessReportableIncome eri = CreateEri("VWRL", string.Empty, 500m);

        CalculationResult result = Calculate([buyLondon, buyMilan, eri]);

        UkSection104 pool = result.Pools.ShouldHaveSingleItem();
        pool.AssetName.ShouldBe("VWRL");
        pool.Quantity.ShouldBe(1000m);
        pool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(10900m, 0.01m); // 10400 + 500
    }

    [Fact]
    public void TestEqualisationUnderPrimaryTickerReducesPoolOfExchangeSuffixedTrades()
    {
        // Equalisation on an ordinary distribution: the UI records it under the pool name with no ISIN.
        Trade buyLondon = CreateTrade("VWRLl", VwrlIsin, TradeType.ACQUISITION, new DateTime(2023, 1, 10, 10, 0, 0), 600, 6000m);
        Trade buyMilan = CreateTrade("VWRLm", VwrlIsin, TradeType.ACQUISITION, new DateTime(2023, 6, 1, 10, 0, 0), 400, 4400m);
        Dividend dividend = CreateDividend("VWRLl", VwrlIsin, new DateTime(2024, 3, 27), 120m);
        FundEqualisation equalisation = CreateEqualisation("VWRL", new DateTime(2024, 3, 27), 30m, reportingPeriodEnd: null);

        CalculationResult result = Calculate([buyLondon, buyMilan, dividend, equalisation]);

        UkSection104 pool = result.Pools.ShouldHaveSingleItem();
        pool.AssetName.ShouldBe("VWRL");
        pool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(10370m, 0.01m); // 10400 - 30
        // The pool name the equalisation was recorded under is not a ticker the fund traded under, so it must not be
        // listed among the fund's tickers in the share identity page and the PDF company information.
        pool.ShareIdentity!.Tickers.ShouldBe(["VWRLl", "VWRLm"], ignoreOrder: true);
    }

    [Fact]
    public void TestEriAndEqualisationRecordedUnderRealTickerAreDescribedByPoolName()
    {
        // The ERI and equalisation pages record entries under the ticker the fund was held under ("VWRLm"); their
        // description, shown in the history grid and the reports, uses the name the pool is reported under.
        Trade buyLondon = CreateTrade("VWRLl", VwrlIsin, TradeType.ACQUISITION, new DateTime(2023, 1, 10, 10, 0, 0), 600, 6000m);
        Trade buyMilan = CreateTrade("VWRLm", VwrlIsin, TradeType.ACQUISITION, new DateTime(2023, 6, 1, 10, 0, 0), 400, 4400m);
        ExcessReportableIncome eri = CreateEri("VWRLm", VwrlIsin, 500m);
        FundEqualisation equalisation = CreateEqualisation("VWRLm", DistributionDate, 50m, PeriodEnd, VwrlIsin);

        Calculate([buyLondon, buyMilan, eri, CreateEriIncome(eri), equalisation]);

        eri.Reason.ShouldStartWith("VWRL excess reportable income");
        equalisation.Reason.ShouldStartWith("VWRL fund equalisation");
    }

    [Fact]
    public void TestEriAndEqualisationAcrossTickerRenameKeepingIsin()
    {
        // The fund is renamed OLDF -> NEWF after the reporting period end, keeping its ISIN. The ERI is recorded under
        // the old ticker, the equalisation and the gap period disposal under the new one: all are one holding.
        const string isin = "GB00REN00001";
        Trade buy = CreateTrade("OLDF", isin, TradeType.ACQUISITION, new DateTime(2023, 2, 1, 10, 0, 0), 1000, 10000m);
        Trade gapPeriodSell = CreateTrade("NEWF", isin, TradeType.DISPOSAL, new DateTime(2024, 3, 1, 10, 0, 0), 400, 5000m);
        ExcessReportableIncome eri = CreateEri("OLDF", isin, 500m); // 0.5 per unit
        FundEqualisation equalisation = CreateEqualisation("NEWF", DistributionDate, 50m, PeriodEnd); // 0.05 per unit

        CalculationResult result = Calculate([buy, gapPeriodSell, eri, CreateEriIncome(eri), equalisation]);

        ITradeTaxCalculation disposal = result.Disposals.ShouldHaveSingleItem();
        disposal.TotalAllowableCost.Amount.ShouldBe(4180m, 0.01m); // 4000 + 400 * 0.5 - 400 * 0.05
        UkSection104 pool = result.Pools.ShouldHaveSingleItem();
        pool.AssetName.ShouldBe("NEWF");
        pool.Quantity.ShouldBe(600m);
        pool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(6270m, 0.01m); // 6000 + 600 * 0.5 - 600 * 0.05
    }

    [Fact]
    public void TestEriAcrossManuallyLinkedNewcoInsertion()
    {
        // A Newco insertion after the reporting period end changed both the ticker and the ISIN; the user links the
        // two by hand. The ERI is recorded under the new ticker/ISIN but relates to a period end at which the units
        // were still held under the old one, so the period end holding must come from the linked pool.
        Trade buyOld = CreateTrade("OLDCO", "GB00OLDCO001", TradeType.ACQUISITION, new DateTime(2023, 3, 1, 10, 0, 0), 1000, 10000m);
        Trade sellNew = CreateTrade("NEWCO", "GB00NEWCO002", TradeType.DISPOSAL, new DateTime(2024, 4, 1, 10, 0, 0), 500, 6000m);
        ExcessReportableIncome eri = CreateEri("NEWCO", "GB00NEWCO002", 1000m); // 1.0 per unit
        FundEqualisation equalisation = CreateEqualisation("OLDCO", DistributionDate, 100m, PeriodEnd); // 0.1 per unit

        ShareIdentityRegistry registry = new();
        registry.LinkShares("OLDCO", "NEWCO");
        CalculationResult result = Calculate([buyOld, sellNew, eri, CreateEriIncome(eri), equalisation], registry);

        ITradeTaxCalculation disposal = result.Disposals.ShouldHaveSingleItem();
        disposal.TotalAllowableCost.Amount.ShouldBe(5450m, 0.01m); // 5000 + 500 * 1.0 - 500 * 0.1
        disposal.Gain.Amount.ShouldBe(550m, 0.01m);
        UkSection104 pool = result.Pools.ShouldHaveSingleItem();
        pool.Quantity.ShouldBe(500m);
        pool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(5450m, 0.01m); // 5000 + 500 * 1.0 - 500 * 0.1
    }

    [Fact]
    public void TestEriUnderUniqueNameOfRecycledTickerOnlyAppliesToThatFund()
    {
        // Two unrelated funds share the ticker RCY; the UI lists their pools as "RCY (<ISIN>)" and the ERI page
        // records the ERI under that name with the fund's own ISIN.
        Trade oldFundBuy = CreateTrade("RCY", RecycledOldIsin, TradeType.ACQUISITION, new DateTime(2021, 1, 12, 9, 0, 0), 400, 4000m);
        Trade newFundBuy = CreateTrade("RCY", RecycledNewIsin, TradeType.ACQUISITION, new DateTime(2023, 3, 5, 9, 0, 0), 300, 15000m);
        ExcessReportableIncome eri = CreateEri($"RCY ({RecycledOldIsin})", RecycledOldIsin, 200m, new DateTime(2022, 12, 31), new DateTime(2023, 6, 30));

        CalculationResult result = Calculate([oldFundBuy, newFundBuy, eri, CreateEriIncome(eri)]);

        result.Pools.Count.ShouldBe(2);
        GetPoolByIsin(result, RecycledOldIsin).AcquisitionCostInBaseCurrency.Amount.ShouldBe(4200m, 0.01m);
        GetPoolByIsin(result, RecycledNewIsin).AcquisitionCostInBaseCurrency.Amount.ShouldBe(15000m, 0.01m);
    }

    [Fact]
    public void TestRecordingEriUnderUniqueNameDoesNotRenameOtherFundsPool()
    {
        // The name the ERI was recorded under is a display name, not a ticker the fund traded under. It must not
        // change the names the two pools are reported under.
        Trade oldFundBuy = CreateTrade("RCY", RecycledOldIsin, TradeType.ACQUISITION, new DateTime(2021, 1, 12, 9, 0, 0), 400, 4000m);
        Trade newFundBuy = CreateTrade("RCY", RecycledNewIsin, TradeType.ACQUISITION, new DateTime(2023, 3, 5, 9, 0, 0), 300, 15000m);
        ExcessReportableIncome eri = CreateEri($"RCY ({RecycledOldIsin})", RecycledOldIsin, 200m, new DateTime(2022, 12, 31), new DateTime(2023, 6, 30));

        CalculationResult result = Calculate([oldFundBuy, newFundBuy, eri, CreateEriIncome(eri)]);

        GetPoolByIsin(result, RecycledOldIsin).AssetName.ShouldBe($"RCY ({RecycledOldIsin})");
        GetPoolByIsin(result, RecycledNewIsin).AssetName.ShouldBe($"RCY ({RecycledNewIsin})");
    }

    [Fact]
    public void TestEqualisationUnderUniqueNameOfRecycledTickerOnlyReducesThatFund()
    {
        // Equalisation carries no ISIN; the unique pool name is all that tells the two funds apart.
        Trade oldFundBuy = CreateTrade("RCY", RecycledOldIsin, TradeType.ACQUISITION, new DateTime(2021, 1, 12, 9, 0, 0), 400, 4000m);
        Trade newFundBuy = CreateTrade("RCY", RecycledNewIsin, TradeType.ACQUISITION, new DateTime(2023, 3, 5, 9, 0, 0), 300, 15000m);
        Dividend newFundDividend = CreateDividend("RCY", RecycledNewIsin, new DateTime(2023, 9, 1), 300m);
        FundEqualisation equalisation = CreateEqualisation($"RCY ({RecycledNewIsin})", new DateTime(2023, 9, 1), 60m, reportingPeriodEnd: null);

        CalculationResult result = Calculate([oldFundBuy, newFundBuy, newFundDividend, equalisation]);

        result.Pools.Count.ShouldBe(2);
        GetPoolByIsin(result, RecycledOldIsin).AcquisitionCostInBaseCurrency.Amount.ShouldBe(4000m, 0.01m);
        GetPoolByIsin(result, RecycledNewIsin).AcquisitionCostInBaseCurrency.Amount.ShouldBe(14940m, 0.01m);
    }

    [Fact]
    public void TestEriUnderBareRecycledTickerFollowsItsIsin()
    {
        // ERI entered under the bare ticker "RCY" while only the old fund was held (so RCY was its pool name), with
        // the old fund's ISIN. The unrelated new fund's data imported later claims the ticker RCY too; its dividend
        // is registered after the ERI. The ISIN on the ERI, not the last claimant of the ticker, decides the pool.
        Trade oldFundBuy = CreateTrade("RCY", RecycledOldIsin, TradeType.ACQUISITION, new DateTime(2021, 1, 12, 9, 0, 0), 400, 4000m);
        Trade newFundBuy = CreateTrade("RCY", RecycledNewIsin, TradeType.ACQUISITION, new DateTime(2023, 3, 5, 9, 0, 0), 300, 15000m);
        ExcessReportableIncome eri = CreateEri("RCY", RecycledOldIsin, 200m, new DateTime(2022, 12, 31), new DateTime(2023, 6, 30));
        Dividend newFundDividend = CreateDividend("RCY", RecycledNewIsin, new DateTime(2023, 9, 1), 300m);

        CalculationResult result = Calculate([oldFundBuy, newFundBuy, eri, newFundDividend]);

        result.Pools.Count.ShouldBe(2);
        GetPoolByIsin(result, RecycledOldIsin).AcquisitionCostInBaseCurrency.Amount.ShouldBe(4200m, 0.01m);
        GetPoolByIsin(result, RecycledNewIsin).AcquisitionCostInBaseCurrency.Amount.ShouldBe(15000m, 0.01m);
    }

    [Fact]
    public void TestEqualisationRecordedWithIsinUnderBareRecycledTickerFollowsItsIsin()
    {
        // The equalisation page records an entry by the ticker and ISIN the fund was held under. Entered while only
        // the old fund was held, it reads "RCY" with the old fund's ISIN. The unrelated fund imported later claims
        // RCY as well, but the ISIN still points the cost reduction at the old fund.
        Trade oldFundBuy = CreateTrade("RCY", RecycledOldIsin, TradeType.ACQUISITION, new DateTime(2021, 1, 12, 9, 0, 0), 400, 4000m);
        Dividend oldFundDividend = CreateDividend("RCY", RecycledOldIsin, new DateTime(2022, 3, 1), 100m);
        FundEqualisation equalisation = CreateEqualisation("RCY", new DateTime(2022, 3, 1), 40m, reportingPeriodEnd: null, RecycledOldIsin);
        Trade newFundBuy = CreateTrade("RCY", RecycledNewIsin, TradeType.ACQUISITION, new DateTime(2023, 3, 5, 9, 0, 0), 300, 15000m);
        Dividend newFundDividend = CreateDividend("RCY", RecycledNewIsin, new DateTime(2023, 9, 1), 300m);

        CalculationResult result = Calculate([oldFundBuy, oldFundDividend, equalisation, newFundBuy, newFundDividend]);

        result.Pools.Count.ShouldBe(2);
        GetPoolByIsin(result, RecycledOldIsin).AcquisitionCostInBaseCurrency.Amount.ShouldBe(3960m, 0.01m);
        GetPoolByIsin(result, RecycledNewIsin).AcquisitionCostInBaseCurrency.Amount.ShouldBe(15000m, 0.01m);
    }

    [Fact]
    public void TestIsinLessTradeUnderSyntheticPoolNameKeepsItsOwnPool()
    {
        // "ABC" is the display name of the fund traded as "ABCl" and "ABCm", but an ISIN-less trade in "ABC" is a
        // trade in whatever traded under that ticker - possibly an unrelated company - and is not pooled with them.
        Trade buyLondon = CreateTrade("ABCl", "IE00ABC00001", TradeType.ACQUISITION, new DateTime(2023, 1, 10, 10, 0, 0), 100, 1000m);
        Trade buyMilan = CreateTrade("ABCm", "IE00ABC00001", TradeType.ACQUISITION, new DateTime(2023, 2, 10, 10, 0, 0), 100, 1200m);
        Trade buyPlain = CreateTrade("ABC", string.Empty, TradeType.ACQUISITION, new DateTime(2023, 3, 10, 10, 0, 0), 50, 5000m);
        Trade sellPlain = CreateTrade("ABC", string.Empty, TradeType.DISPOSAL, new DateTime(2023, 9, 10, 10, 0, 0), 50, 6000m);

        CalculationResult result = Calculate([buyLondon, buyMilan, buyPlain, sellPlain]);

        result.Pools.Count.ShouldBe(2);
        result.Disposals.ShouldHaveSingleItem().TotalAllowableCost.Amount.ShouldBe(5000m, 0.01m);
        GetPoolByIsin(result, "IE00ABC00001").AcquisitionCostInBaseCurrency.Amount.ShouldBe(2200m, 0.01m);
    }

    [Fact]
    public void TestEriWithIsinJoinsTickerOnlyHoldingUnderTheSameTicker()
    {
        // The fund was bought as OLDF in a manual ISIN-less trade, later as NEWF with ISIN. An ERI recorded under OLDF
        // with that ISIN is evidence OLDF is the same fund, exactly as a trade carrying both would be: the holding is
        // one pool and the ERI applies to the units bought as OLDF that were held at the period end.
        const string isin = "GB00TKO00001";
        Trade buyOld = CreateTrade("OLDF", string.Empty, TradeType.ACQUISITION, new DateTime(2023, 2, 1, 10, 0, 0), 1000, 10000m);
        Trade buyNew = CreateTrade("NEWF", isin, TradeType.ACQUISITION, new DateTime(2024, 2, 1, 10, 0, 0), 500, 6000m);
        ExcessReportableIncome eri = CreateEri("OLDF", isin, 1000m); // 1.0 per unit on 1000 units held at 31 Dec 2023

        CalculationResult result = Calculate([buyOld, buyNew, eri, CreateEriIncome(eri)]);

        UkSection104 pool = result.Pools.ShouldHaveSingleItem();
        pool.Quantity.ShouldBe(1500m);
        pool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(17000m, 0.01m); // 10000 + 6000 + 1000
    }

    [Fact]
    public void TestEriWithIsinDoesNotJoinHoldingConfirmedToAnotherIsin()
    {
        // The counterpart: when the ticker's holding already carries a different ISIN it is a different share (e.g. a
        // recycled ticker) and stays separate; only the fund with the ERI's ISIN gets the uplift.
        Trade otherFund = CreateTrade("OLDF", "GB00OTHER0001", TradeType.ACQUISITION, new DateTime(2023, 2, 1, 10, 0, 0), 1000, 10000m);
        Trade eriFund = CreateTrade("NEWF", "GB00TKO00001", TradeType.ACQUISITION, new DateTime(2023, 3, 1, 10, 0, 0), 500, 6000m);
        ExcessReportableIncome eri = CreateEri("OLDF", "GB00TKO00001", 500m);

        CalculationResult result = Calculate([otherFund, eriFund, eri, CreateEriIncome(eri)]);

        result.Pools.Count.ShouldBe(2);
        GetPoolByIsin(result, "GB00OTHER0001").AcquisitionCostInBaseCurrency.Amount.ShouldBe(10000m, 0.01m);
        GetPoolByIsin(result, "GB00TKO00001").AcquisitionCostInBaseCurrency.Amount.ShouldBe(6500m, 0.01m);
    }

    private const string RecycledOldIsin = "GB00RCYOLD01";
    private const string RecycledNewIsin = "GB00RCYNEW02";

    private sealed record CalculationResult(List<ITradeTaxCalculation> Disposals, List<UkSection104> Pools);

    private static CalculationResult Calculate(IEnumerable<TaxEvent> events, ShareIdentityRegistry? registry = null)
    {
        registry ??= new ShareIdentityRegistry();
        TaxEventLists taxEventLists = new();
        taxEventLists.AddData(events);
        registry.RegisterEvents(taxEventLists.AllEvents);
        ResidencyStatusRecord residencyStatusRecord = new();
        UkSection104Pools section104Pools = new(new UKTaxYear(), residencyStatusRecord, registry);
        UkTradeCalculator calculator = new(section104Pools, taxEventLists, new TradeTaxCalculationFactory(residencyStatusRecord), registry);
        List<ITradeTaxCalculation> results = calculator.CalculateTax();
        // Pools that never received a trade or an adjustment are not reported, so leave them out of the count.
        List<UkSection104> pools = [.. section104Pools.GetSection104s().Where(pool => pool.Section104HistoryList.Count > 0)];
        return new([.. results.Where(trade => trade.AcquisitionDisposal == TradeType.DISPOSAL)], pools);
    }

    private static UkSection104 GetPoolByIsin(CalculationResult result, string isin) =>
        result.Pools.Single(pool => pool.ShareIdentity is not null && pool.ShareIdentity.Isins.Contains(isin));

    private static Trade CreateTrade(string assetName, string isin, TradeType tradeType, DateTime date, decimal quantity, decimal grossProceedInGbp) => new()
    {
        AssetName = assetName,
        Isin = isin,
        AcquisitionDisposal = tradeType,
        Date = date,
        Quantity = quantity,
        GrossProceed = new DescribedMoney { Amount = new WrappedMoney(grossProceedInGbp, "GBP"), FxRate = 1 },
    };

    private static ExcessReportableIncome CreateEri(string assetName, string isin, decimal amount, DateTime? periodEnd = null, DateTime? distributionDate = null) => new()
    {
        AssetName = assetName,
        Isin = isin,
        Date = distributionDate ?? DistributionDate,
        ReportingPeriodEndDate = periodEnd ?? PeriodEnd,
        IncomeType = ExcessReportableIncomeType.DIVIDEND,
        Amount = new DescribedMoney(amount, "GBP", 1, "ERI"),
    };

    /// <summary>
    /// The income entry the ERI page adds alongside every ERI, under the same name and ISIN.
    /// </summary>
    private static Dividend CreateEriIncome(ExcessReportableIncome eri) => new()
    {
        AssetName = eri.AssetName,
        Isin = eri.Isin,
        Date = eri.Date,
        DividendType = DividendType.EXCESS_REPORTABLE_INCOME,
        Proceed = eri.Amount,
    };

    private static FundEqualisation CreateEqualisation(string assetName, DateTime date, decimal amount, DateTime? reportingPeriodEnd, string isin = "") => new()
    {
        AssetName = assetName,
        Isin = isin,
        Date = date,
        Amount = new DescribedMoney(amount, "GBP", 1, "Equalisation"),
        RelatedEventDescription = "Equalisation",
        ReportingPeriodEndDate = reportingPeriodEnd,
    };

    private static Dividend CreateDividend(string assetName, string isin, DateTime date, decimal amount) => new()
    {
        AssetName = assetName,
        Isin = isin,
        Date = date,
        DividendType = DividendType.DIVIDEND,
        Proceed = new DescribedMoney(amount, "GBP", 1, "Dividend"),
    };
}
