using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.Parser.Json;
using InvestmentTaxCalculator.Services;

namespace UnitTest.Test.Parser;

/// <summary>
/// Sessions saved by older versions hold entries without an ISIN (the field missing, null or empty), and entries and
/// links saved under the name a share was shown under, e.g. "RCY (GB00RCYOLD01)".
/// </summary>
public class LegacySessionShareTest
{
    private const string OldIsin = "GB00RCYOLD01";
    private const string NewIsin = "GB00RCYNEW02";

    // Two unrelated funds were traded as RCY. ABC is only ever traded without an ISIN, and XYZ with one ISIN plus an
    // ISIN-less entry: neither needs a choice.
    private const string LegacySession = """
    {
      "Trades": [
        { "AssetType": 0, "AcquisitionDisposal": 0, "Quantity": 400, "GrossProceed": { "Description": "", "Amount": { "Amount": 4000, "Currency": "GBP" }, "FxRate": 1 },
          "Description": "", "Expenses": [], "AssetName": "RCY", "Date": "2021-01-12T09:00:00", "Isin": "GB00RCYOLD01" },
        { "AssetType": 0, "AcquisitionDisposal": 0, "Quantity": 300, "GrossProceed": { "Description": "", "Amount": { "Amount": 15000, "Currency": "GBP" }, "FxRate": 1 },
          "Description": "", "Expenses": [], "AssetName": "RCY", "Date": "2023-03-05T09:00:00", "Isin": "GB00RCYNEW02" },
        { "AssetType": 0, "AcquisitionDisposal": 1, "Quantity": 100, "GrossProceed": { "Description": "", "Amount": { "Amount": 1500, "Currency": "GBP" }, "FxRate": 1 },
          "Description": "", "Expenses": [], "AssetName": "RCY", "Date": "2022-06-01T09:00:00" },
        { "AssetType": 0, "AcquisitionDisposal": 0, "Quantity": 10, "GrossProceed": { "Description": "", "Amount": { "Amount": 100, "Currency": "GBP" }, "FxRate": 1 },
          "Description": "", "Expenses": [], "AssetName": "ABC", "Date": "2022-01-05T09:00:00", "Isin": "" },
        { "AssetType": 0, "AcquisitionDisposal": 0, "Quantity": 10, "GrossProceed": { "Description": "", "Amount": { "Amount": 100, "Currency": "GBP" }, "FxRate": 1 },
          "Description": "", "Expenses": [], "AssetName": "XYZ", "Date": "2022-01-05T09:00:00", "Isin": "US0000XYZ001" },
        { "AssetType": 0, "AcquisitionDisposal": 0, "Quantity": 5, "GrossProceed": { "Description": "", "Amount": { "Amount": 60, "Currency": "GBP" }, "FxRate": 1 },
          "Description": "", "Expenses": [], "AssetName": "XYZ", "Date": "2022-02-05T09:00:00", "Isin": null }
      ],
      "CorporateActions": [
        { "$type": "eri", "AssetName": "RCY", "Date": "2022-06-30T00:00:00", "ReportingPeriodEndDate": "2021-12-31T00:00:00", "IncomeType": 0,
          "Amount": { "Description": "ERI", "Amount": { "Amount": 200, "Currency": "GBP" }, "FxRate": 1 }, "Isin": "" },
        { "$type": "roc", "AssetName": "RCY", "Date": "2022-07-01T00:00:00",
          "Amount": { "Description": "Return of capital", "Amount": { "Amount": 50, "Currency": "GBP" }, "FxRate": 1 } }
      ],
      "Dividends": [
        { "DividendType": 4, "Proceed": { "Description": "Excess Reportable Income (Dividend) from RCY", "Amount": { "Amount": 200, "Currency": "GBP" }, "FxRate": 1 },
          "AssetName": "RCY", "Date": "2022-06-30T00:00:00", "Isin": null },
        { "DividendType": 1, "Proceed": { "Description": "Dividend", "Amount": { "Amount": 20, "Currency": "GBP" }, "FxRate": 1 },
          "AssetName": "RCY", "Date": "2022-03-01T00:00:00" }
      ],
      "OptionTrades": [],
      "FutureContractTrades": [],
      "CashSettlements": [],
      "InterestIncomes": []
    }
    """;

    [Fact]
    public void TestEntriesWithMissingNullOrEmptyIsinNeedAShare()
    {
        (TaxEventLists _, ShareIdentityRegistry registry) = Load(LegacySession);

        // The sale (field missing), the ERI (empty), its income entry (null), the dividend (missing), the return of capital (missing).
        registry.UnresolvedEvents.Count.ShouldBe(5);
        registry.UnresolvedEvents.ShouldAllBe(entry => entry.Event.AssetName == "RCY" && entry.Candidates.Count == 2);
        registry.UnresolvedEvents.Select(entry => entry.Event.GetType()).Distinct()
            .ShouldBe([typeof(Trade), typeof(ExcessReportableIncome), typeof(ReturnOfCapitalCorporateAction), typeof(Dividend)], ignoreOrder: true);
        // Each is dated before the new fund was first traded as RCY, so the old fund is offered first.
        registry.UnresolvedEvents.ShouldAllBe(entry => registry.SuggestShare(entry)!.Isins.Contains(OldIsin));
    }

    [Fact]
    public void TestChosenSharesAreUsedAndKeptInTheSavedSession()
    {
        (TaxEventLists lists, ShareIdentityRegistry registry) = Load(LegacySession);
        ShareIdentity oldFund = registry.ResolveByTicker($"RCY ({OldIsin})")!;
        registry.ChooseShares([.. registry.UnresolvedEvents.Select(entry => (entry.Event, oldFund))]);

        registry.UnresolvedEvents.ShouldBeEmpty();
        UkSection104Pools pools = Calculate(lists, registry);
        UkSection104 oldPool = pools.GetExistingOrInitialise($"RCY ({OldIsin})");
        oldPool.Quantity.ShouldBe(300m);
        oldPool.AcquisitionCostInBaseCurrency.Amount.ShouldBe(3100m); // 4000 - 1000 sold + 150 ERI (50 to the units sold in the gap period) - 50 return of capital
        pools.GetExistingOrInitialise($"RCY ({NewIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(15000m);
        pools.GetExistingOrInitialise("ABC").Quantity.ShouldBe(10m);
        pools.GetExistingOrInitialise("XYZ").Quantity.ShouldBe(15m);

        // The saved session keeps the chosen ISINs, so loading it again needs no choice.
        string saved = new ExportTaxEventService(lists, new ResidencyStatusRecord(), registry).SerialiseTaxEvents();
        (TaxEventLists reloaded, ShareIdentityRegistry reloadedRegistry) = Load(saved);
        reloadedRegistry.UnresolvedEvents.ShouldBeEmpty();
        reloaded.AllEvents.Count().ShouldBe(lists.AllEvents.Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestImportingTheLegacySessionAgainFindsEveryEntryAsDuplicate(bool chooseSharesFirst)
    {
        (TaxEventLists lists, ShareIdentityRegistry registry) = Load(LegacySession);
        if (chooseSharesFirst)
        {
            ShareIdentity oldFund = registry.ResolveByTicker($"RCY ({OldIsin})")!;
            registry.ChooseShares([.. registry.UnresolvedEvents.Select(entry => (entry.Event, oldFund))]);
        }
        int count = lists.AllEvents.Count();

        // As the import page does: parse, warn about duplicates, and skip them.
        TaxEventLists again = Parse(LegacySession, registry);
        lists.GetDuplicates(again).GetTotalNumberOfEvents().ShouldBe(count);
        lists.AddData(again, skipDuplicates: true);

        lists.AllEvents.Count().ShouldBe(count);
    }

    [Fact]
    public void TestEntriesAndLinksSavedUnderAShownNameAreSplitIntoTickerAndIsin()
    {
        // Older versions saved ERI (with the ISIN) and equalisation (without) under the name the pool was shown under,
        // and a manual link under the names the share identity page offered.
        const string session = """
        {
          "Trades": [
            { "AssetType": 0, "AcquisitionDisposal": 0, "Quantity": 400, "GrossProceed": { "Description": "", "Amount": { "Amount": 4000, "Currency": "GBP" }, "FxRate": 1 },
              "Description": "", "Expenses": [], "AssetName": "RCY", "Date": "2021-01-12T09:00:00", "Isin": "GB00RCYOLD01" },
            { "AssetType": 0, "AcquisitionDisposal": 0, "Quantity": 300, "GrossProceed": { "Description": "", "Amount": { "Amount": 15000, "Currency": "GBP" }, "FxRate": 1 },
              "Description": "", "Expenses": [], "AssetName": "RCY", "Date": "2023-03-05T09:00:00", "Isin": "GB00RCYNEW02" },
            { "AssetType": 0, "AcquisitionDisposal": 0, "Quantity": 10, "GrossProceed": { "Description": "", "Amount": { "Amount": 1000, "Currency": "GBP" }, "FxRate": 1 },
              "Description": "", "Expenses": [], "AssetName": "FERG", "Date": "2024-01-10T09:00:00", "Isin": "JE00BJVNSS43" },
            { "AssetType": 0, "AcquisitionDisposal": 1, "Quantity": 10, "GrossProceed": { "Description": "", "Amount": { "Amount": 1500, "Currency": "GBP" }, "FxRate": 1 },
              "Description": "", "Expenses": [], "AssetName": "FERG", "Date": "2024-10-10T09:00:00", "Isin": "US31488V1070" }
          ],
          "CorporateActions": [
            { "$type": "eri", "AssetName": "RCY (GB00RCYOLD01)", "Date": "2022-06-30T00:00:00", "ReportingPeriodEndDate": "2021-12-31T00:00:00", "IncomeType": 0,
              "Amount": { "Description": "ERI", "Amount": { "Amount": 200, "Currency": "GBP" }, "FxRate": 1 }, "Isin": "GB00RCYOLD01" },
            { "$type": "fundEqualisation", "AssetName": "RCY (GB00RCYNEW02)", "Date": "2023-09-01T00:00:00",
              "Amount": { "Description": "Equalisation", "Amount": { "Amount": 60, "Currency": "GBP" }, "FxRate": 1 } }
          ],
          "Dividends": [], "OptionTrades": [], "FutureContractTrades": [], "CashSettlements": [], "InterestIncomes": [],
          "ShareIdentityLinks": [ { "Reference": "FERG (JE00BJVNSS43)", "LinkedReference": "FERG (US31488V1070)" } ]
        }
        """;

        (TaxEventLists lists, ShareIdentityRegistry registry) = Load(session);

        lists.CorporateActions.ShouldAllBe(action => action.AssetName == "RCY");
        lists.CorporateActions.OfType<ExcessReportableIncome>().Single().Isin.ShouldBe(OldIsin);
        lists.CorporateActions.OfType<FundEqualisation>().Single().Isin.ShouldBe(NewIsin);
        registry.ManualLinks.ShouldBe([new ShareIdentityLink("JE00BJVNSS43", "US31488V1070")]);
        registry.UnresolvedEvents.ShouldBeEmpty();

        UkSection104Pools pools = Calculate(lists, registry);
        pools.GetExistingOrInitialise($"RCY ({OldIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(4200m);
        pools.GetExistingOrInitialise($"RCY ({NewIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(14940m);
        // The link joins the two Ferguson ISINs, so the sale under the new one is matched with the buy under the old.
        pools.GetExistingOrInitialise("FERG").Quantity.ShouldBe(0m);
        registry.ResolveByTicker("FERG")!.Isins.ShouldBe(["JE00BJVNSS43", "US31488V1070"], ignoreOrder: true);
    }

    private static TaxEventLists Parse(string json, ShareIdentityRegistry registry) =>
        new JsonParseController(new AssetTypeToLoadSetting(), new ResidencyStatusRecord(), registry).ParseFile(json);

    private static (TaxEventLists Lists, ShareIdentityRegistry Registry) Load(string json)
    {
        ShareIdentityRegistry registry = new();
        TaxEventLists lists = new();
        lists.AddData(Parse(json, registry));
        registry.RegisterEvents(lists.AllEvents);
        return (lists, registry);
    }

    private static UkSection104Pools Calculate(TaxEventLists lists, ShareIdentityRegistry registry)
    {
        registry.RegisterEvents(lists.AllEvents);
        ResidencyStatusRecord residencyStatusRecord = new();
        UkSection104Pools pools = new(new UKTaxYear(), residencyStatusRecord, registry);
        new UkTradeCalculator(pools, lists, new TradeTaxCalculationFactory(residencyStatusRecord), registry).CalculateTax();
        return pools;
    }
}
