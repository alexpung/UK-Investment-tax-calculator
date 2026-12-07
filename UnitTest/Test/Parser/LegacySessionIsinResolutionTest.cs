using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.Parser.Json;
using InvestmentTaxCalculator.Services;

namespace UnitTest.Test.Parser;

/// <summary>
/// Sessions saved by older versions hold entries without an ISIN: the field is missing, null or empty. Loading one
/// where two funds share the ticker RCY must ask about those entries, save the chosen ISIN, and not ask again.
/// </summary>
public class LegacySessionIsinResolutionTest
{
    private const string OldIsin = "GB00RCYOLD01";
    private const string NewIsin = "GB00RCYNEW02";

    // ABC is only ever traded without an ISIN, and XYZ with one ISIN plus an ISIN-less entry: neither is asked about.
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
    public void TestEntriesWithMissingNullOrEmptyIsinAreAskedAbout()
    {
        (TaxEventLists lists, ShareIdentityRegistry registry) = Load(LegacySession);

        List<AmbiguousIsinEntry> entries = AmbiguousIsinResolver.FindAmbiguousEntries(lists.AllEvents, registry);

        // The sale (field missing), the ERI (empty), its income entry (null), the dividend (missing), the return of capital (missing).
        entries.Select(entry => entry.TaxEvent.AssetName).ShouldAllBe(name => name == "RCY");
        entries.Select(entry => entry.Description).ShouldBe([
            "Dividend of £20.00",
            "Sell 100 for £1,500.00",
            "Excess reportable income of £200.00, taxed as dividend income",
            "Excess reportable income of £200.00, added to the cost",
            "Return of capital of £50.00",
        ], ignoreOrder: true);
        entries.ShouldAllBe(entry => entry.Choices.Select(choice => choice.Isin).SequenceEqual(new[] { NewIsin, OldIsin }));
    }

    [Fact]
    public void TestChosenIsinsAreUsedAndKeptInTheSavedSession()
    {
        (TaxEventLists lists, ShareIdentityRegistry registry) = Load(LegacySession);
        List<AmbiguousIsinEntry> entries = AmbiguousIsinResolver.FindAmbiguousEntries(lists.AllEvents, registry);
        entries.ForEach(entry => entry.SelectedIsin = OldIsin);
        AmbiguousIsinResolver.ApplySelections(entries);

        UkSection104Pools pools = Calculate(lists, registry);
        UkSection104 oldFund = pools.GetExistingOrInitialise($"RCY ({OldIsin})");
        oldFund.Quantity.ShouldBe(300m);
        oldFund.AcquisitionCostInBaseCurrency.Amount.ShouldBe(3100m); // 4000 - 1000 sold + 150 ERI (50 to the units sold in the gap period) - 50 return of capital
        pools.GetExistingOrInitialise($"RCY ({NewIsin})").AcquisitionCostInBaseCurrency.Amount.ShouldBe(15000m);
        pools.GetExistingOrInitialise("ABC").Quantity.ShouldBe(10m);
        pools.GetExistingOrInitialise("XYZ").Quantity.ShouldBe(15m);

        // Saving and loading the session again does not ask again.
        string saved = new ExportTaxEventService(lists, new ResidencyStatusRecord(), registry).SerialiseTaxEvents();
        (TaxEventLists reloaded, ShareIdentityRegistry reloadedRegistry) = Load(saved);
        AmbiguousIsinResolver.FindAmbiguousEntries(reloaded.AllEvents, reloadedRegistry).ShouldBeEmpty();
        reloaded.AllEvents.Count().ShouldBe(lists.AllEvents.Count());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TestImportingTheLegacySessionAgainFindsEveryEntryAsDuplicate(bool calculateFirst, bool chooseIsinsFirst)
    {
        // Choosing fills in the ISINs of the RCY entries. Their ISIN-less copies in the file are attached to one of the
        // two funds by import order, maybe not the chosen one, so they are matched by the ticker as recorded.
        ShareIdentityRegistry registry = new();
        TaxEventLists lists = new();
        lists.AddData(new JsonParseController(new AssetTypeToLoadSetting(), new ResidencyStatusRecord(), registry).ParseFile(LegacySession));
        if (calculateFirst) registry.RegisterEvents(lists.AllEvents);
        if (chooseIsinsFirst)
        {
            List<AmbiguousIsinEntry> entries = AmbiguousIsinResolver.FindAmbiguousEntries(lists.AllEvents, registry);
            entries.ForEach(entry => entry.SelectedIsin = OldIsin);
            AmbiguousIsinResolver.ApplySelections(entries);
            registry.RegisterEvents(lists.AllEvents);
        }
        int count = lists.AllEvents.Count();

        // As the import page does: parse, warn about duplicates, and skip them.
        TaxEventLists again = new JsonParseController(new AssetTypeToLoadSetting(), new ResidencyStatusRecord(), registry).ParseFile(LegacySession);
        registry.RegisterEvents(lists.AllEvents.Concat(again.AllEvents));
        lists.GetDuplicates(again).GetTotalNumberOfEvents().ShouldBe(count);
        lists.AddData(again, skipDuplicates: true);

        lists.AllEvents.Count().ShouldBe(count);
    }

    private static (TaxEventLists Lists, ShareIdentityRegistry Registry) Load(string json)
    {
        ShareIdentityRegistry registry = new();
        TaxEventLists lists = new();
        lists.AddData(new JsonParseController(new AssetTypeToLoadSetting(), new ResidencyStatusRecord(), registry).ParseFile(json));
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
