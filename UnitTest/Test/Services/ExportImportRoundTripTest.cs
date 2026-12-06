using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Futures;
using InvestmentTaxCalculator.Model.UkTaxModel.Options;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.Parser;
using InvestmentTaxCalculator.Parser.FreeTradeCsv;
using InvestmentTaxCalculator.Parser.InteractiveBrokersXml;
using InvestmentTaxCalculator.Parser.InteractiveInvestorCsv;
using InvestmentTaxCalculator.Parser.Json;
using InvestmentTaxCalculator.Parser.Trading212Csv;
using InvestmentTaxCalculator.Services;

using Microsoft.Extensions.DependencyInjection;

using System.Collections.Immutable;

using ResidencyEnum = InvestmentTaxCalculator.Enumerations.ResidencyStatus;

namespace UnitTest.Test.Services;

/// <summary>
/// End to end check of "Export data for future import": a session is built from broker files and manual entries, calculated, exported to
/// JSON, then the JSON is imported into a fresh session (as after reloading the app) and calculated again. Both sessions must give the same
/// tax results, and exporting the imported session must give the same file again.
/// Not run in parallel: the reports show calculation IDs, which come from a static counter other tests also use.
/// </summary>
[Collection("NonParallelTests")]
public class ExportImportRoundTripTest
{
    /// <summary>A copy of the app's DI setup (Program.cs) without the browser-only parts.</summary>
    private sealed class AppSession
    {
        public ServiceProvider Services { get; }
        public List<string> Errors { get; } = [];
        public TaxEventLists Events => Services.GetRequiredService<TaxEventLists>();

        public AppSession()
        {
            ServiceCollection services = new();
            services.AddLogging();
            services.AddSingleton<DividendExportService>();
            services.AddSingleton<YearOptions>();
            services.AddSingleton<ToastService>();
            services.AddSingleton<ExportTaxEventService>();
            services.AddSingleton<TaxYearReportService>();
            services.AddSingleton<TaxYearCgtByTypeReportService>();
            services.AddSingleton<TaxCalculationService>();
            services.AddSingleton<ShareIdentityRegistry>();
            services.AddSingleton<UkCalculationResultExportService>();
            services.AddSingleton<UkSection104ExportService>();
            services.AddSingleton<IDividendCalculator, UkDividendCalculator>();
            services.AddSingleton<ITradeCalculator, UkOptionTradeCalculator>();
            services.AddSingleton<ITradeCalculator, UkTradeCalculator>();
            services.AddSingleton<ITradeCalculator, UkFutureTradeCalculator>();
            services.AddSingleton<JsonParseController>();
            TaxEventLists taxEventLists = new();
            services.AddSingleton<IDividendLists>(taxEventLists);
            services.AddSingleton<ITradeAndCorporateActionList>(taxEventLists);
            services.AddSingleton(taxEventLists);
            services.AddSingleton<AssetTypeToLoadSetting>();
            services.AddSingleton<OptionCalculationSetting>();
            services.AddSingleton<UkSection104Pools>();
            services.AddSingleton<TradeCalculationResult>();
            services.AddSingleton<DividendCalculationResult>();
            services.AddSingleton<ITaxYear, UKTaxYear>();
            services.AddSingleton<ResidencyStatusRecord>();
            services.AddSingleton<TradeTaxCalculationFactory>();
            Services = services.BuildServiceProvider();
            Services.GetRequiredService<ToastService>().ShowToastTrigger += toast =>
            {
                if (toast.Title.Contains("Error", StringComparison.OrdinalIgnoreCase)) Errors.Add($"{toast.Title}: {toast.Content}");
            };
        }

        /// <summary>The same steps as ImportFile.razor.cs once a parser has read the file.</summary>
        public void Import(TaxEventLists parsed)
        {
            ShareIdentityRegistry registry = Services.GetRequiredService<ShareIdentityRegistry>();
            registry.RegisterEvents(Events.AllEvents.Concat(parsed.AllEvents));
            Events.AddData(parsed, true);
            OptionHelper.CheckOptions(Events);
        }

        public void ImportJson(string json) => Import(Services.GetRequiredService<JsonParseController>().ParseFile(json));

        public string Export() => Services.GetRequiredService<ExportTaxEventService>().SerialiseTaxEvents();

        public string CalculateAndReport()
        {
            Services.GetRequiredService<TaxCalculationService>().CalculateAsync().GetAwaiter().GetResult();
            Errors.ShouldBeEmpty();
            IEnumerable<int> years = Services.GetRequiredService<YearOptions>().Options.Select(o => o.Years);
            return Services.GetRequiredService<UkCalculationResultExportService>().PrintToTextFile()
                + "\n=== S104 ===\n" + Services.GetRequiredService<UkSection104ExportService>().PrintToTextFile()
                + "\n=== Dividends ===\n" + Services.GetRequiredService<DividendExportService>().Export(years);
        }
    }

    private static string Fixture(params string[] parts) =>
        File.ReadAllText(Path.Combine([AppContext.BaseDirectory, "RoundTripFixtures", .. parts]));

    public static TheoryData<string> BrokerFiles => new()
    {
        "AllAssetTypesExample.xml",
        "AllAssetTypesExample.json",
        "Stocks/InteractiveBrokersStockTradesExample.xml",
        "Stocks/InteractiveBrokersStockTradesCountryCodeExample.xml",
        "Stocks/InteractiveBrokersShareIdentityExample.xml",
        "Options/AssignmentOptionExample.xml",
        "Options/CashSettledOptionExample.xml",
        "Options/mockFOPShortOptionCrossYearBuyback.xml",
        "Options/mockFOPShortOptionSameYearBuyback.xml",
        "Options/mockFOPShortOptionSingleLeg.xml",
        "Future Contract/InteractiveBrokersFutureContractExample.xml",
        "Future Contract/InteractiveBrokersFutureContractComplexExample.xml",
        "InteractiveInvestor/TransactionHistoryExample.csv",
        "FreeTrade",
        "Trading212",
    };

    private const string FreeTradeCsv =
        "Type,Timestamp,Ticker,Title,ISIN,Quantity,Price per share,Total Amount,Currency,Buy / Sell,Dividend Pay Date,Dividend Amount Per Share,Dividend Withheld Tax Amount\n" +
        "ORDER,2023-01-15 10:30:00,AAPL,Apple Inc.,US0378331005,10,150.00,1500.00,USD,BUY,,,\n" +
        "ORDER,2023-06-15 10:30:00,AAPL,Apple Inc.,US0378331005,4,180.00,720.00,USD,SELL,,,";

    private const string Trading212Csv =
        "Action,Time,ISIN,Ticker,Name,No. of shares,Price / share,Currency (Price / share),Exchange rate,Result (GBP),Total (GBP),Withholding tax,Currency (Withholding tax),Stamp duty reserve tax,Currency conversion fee,French transaction tax,Notes,ID,Currency conversion from,Currency conversion to,Currency conversion fee (GBP)\n" +
        "Market buy,2024-01-15 10:30:00,US0378331005,AAPL,Apple Inc.,10,150.00,USD,1.27,-1500.00,-1181.10,,,5.91,2.36,,,T123456789,,,\n" +
        "Market sell,2024-02-20 14:45:00,US0378331005,AAPL,Apple Inc.,5,160.00,USD,1.25,800.00,640.00,,,,,,,T987654321,,,\n" +
        "Dividend (Ordinary),2024-03-10 09:00:00,US0378331005,AAPL,Apple Inc.,10,0.85,USD,Not available,,6.80,1.50,USD,,,,,,,,";

    private static TaxEventLists ParseBrokerFile(AppSession session, string file) => file switch
    {
        "FreeTrade" => new FreeTradeCsvParseController().ParseFile(FreeTradeCsv),
        "Trading212" => new Trading212CsvParseController().ParseFile(Trading212Csv),
        _ when file.EndsWith(".json") => session.Services.GetRequiredService<JsonParseController>().ParseFile(Fixture(file.Split('/'))),
        _ when file.EndsWith(".csv") => new InteractiveInvestorCsvParseController().ParseFile(Fixture(file.Split('/'))),
        _ => new IBParseController(new AssetTypeToLoadSetting()).ParseFile(Fixture(file.Split('/'))),
    };

    private static void AssertRoundTrip(AppSession original)
    {
        string reportBefore = original.CalculateAndReport();
        // Export after calculating, as a user would after checking the results.
        string json = original.Export();

        AppSession reloaded = new();
        reloaded.ImportJson(json);
        reloaded.Events.GetTotalNumberOfEvents().ShouldBe(original.Events.GetTotalNumberOfEvents());
        string reportAfter = reloaded.CalculateAndReport();
        reportAfter.ShouldBe(reportBefore);
        reloaded.Events.AllEvents.Select(e => e.GetType().Name).Order()
            .ShouldBe(original.Events.AllEvents.Select(e => e.GetType().Name).Order());

        // Further export/import cycles must give the same file (import groups the trades by asset type, so the order of the trades can
        // change on the first cycle).
        string json2 = reloaded.Export();
        AppSession reloadedAgain = new();
        reloadedAgain.ImportJson(json2);
        reloadedAgain.CalculateAndReport().ShouldBe(reportBefore);
        reloadedAgain.Export().ShouldBe(json2);
    }

    [Theory]
    [MemberData(nameof(BrokerFiles))]
    public void BrokerImport_RoundTripsThroughExportedJson(string file)
    {
        AppSession session = new();
        session.Import(ParseBrokerFile(session, file));
        session.Events.GetTotalNumberOfEvents().ShouldBeGreaterThan(0);
        AssertRoundTrip(session);
    }

    private static DescribedMoney Gbp(decimal amount) => new(amount, "GBP", 1m);
    private static DescribedMoney Usd(decimal amount) => new(amount, "USD", 0.8m) { Description = "manual" };

    private static Trade StockTrade(string asset, string date, TradeType type, decimal qty, decimal amount) => new()
    {
        AssetName = asset,
        Date = DateTime.Parse(date),
        AcquisitionDisposal = type,
        Quantity = qty,
        GrossProceed = Gbp(amount),
        Description = $"manual {asset}",
        Expenses = [Gbp(5m) with { Description = "Commission" }],
    };

    /// <summary>Every kind of entry the user can add by hand: the manual entry forms, corporate actions, residency and share links.</summary>
    private static AppSession SessionWithAllManualEntries()
    {
        AppSession session = new();
        TaxEventLists events = session.Events;
        events.Trades.AddRange([
            StockTrade("AAA", "2022-05-01", TradeType.ACQUISITION, 1001, 10000m),
            StockTrade("AAA", "2023-07-01", TradeType.DISPOSAL, 300, 6000m),
            StockTrade("OLDCO", "2022-05-01", TradeType.ACQUISITION, 100, 1000m),
            StockTrade("NEWCO", "2023-09-01", TradeType.DISPOSAL, 100, 3000m),
            StockTrade("PARENT", "2022-05-01", TradeType.ACQUISITION, 100, 2000m),
            StockTrade("SPUN", "2023-10-01", TradeType.DISPOSAL, 50, 700m),
            StockTrade("FUND", "2022-05-01", TradeType.ACQUISITION, 100, 5000m) with { AssetType = AssetCategoryType.FUND, Isin = "IE00B4L5Y983" },
            StockTrade("FUND", "2024-01-10", TradeType.DISPOSAL, 100, 6000m) with { AssetType = AssetCategoryType.FUND, Isin = "IE00B4L5Y983" },
            StockTrade("ROC", "2022-05-01", TradeType.ACQUISITION, 100, 2000m),
            StockTrade("ROC", "2024-02-01", TradeType.DISPOSAL, 100, 2500m),
            StockTrade("PT", "2022-05-01", TradeType.ACQUISITION, 100, 2000m),
            StockTrade("PT", "2024-03-01", TradeType.DISPOSAL, 150, 4000m),
            new FxTrade
            {
                AssetName = "USD", Date = new DateTime(2022, 6, 1), AcquisitionDisposal = TradeType.ACQUISITION, Quantity = 5000m,
                GrossProceed = Gbp(4000m), Description = "manual fx buy",
            },
            new FxTrade
            {
                AssetName = "USD", Date = new DateTime(2023, 6, 1), AcquisitionDisposal = TradeType.DISPOSAL, Quantity = 5000m,
                GrossProceed = Gbp(4200m), Description = "manual fx sell",
            },
            // Underlying of the assigned put below.
            StockTrade("XYZ", "2023-08-18", TradeType.ACQUISITION, 100, 5000m) with { TradeReason = TradeReason.OptionAssigned },
            StockTrade("XYZ", "2023-12-01", TradeType.DISPOSAL, 100, 5200m),
        ]);
        events.OptionTrades.AddRange([
            new OptionTrade
            {
                AssetName = "XYZ 230818P50", Date = new DateTime(2023, 7, 1), AcquisitionDisposal = TradeType.DISPOSAL, Quantity = 1,
                GrossProceed = Gbp(300m), Underlying = "XYZ", StrikePrice = new WrappedMoney(50m, "GBP"), ExpiryDate = new DateTime(2023, 8, 18),
                PUTCALL = PUTCALL.PUT, Multiplier = 100, Description = "manual written put",
            },
            new OptionTrade
            {
                AssetName = "XYZ 230818P50", Date = new DateTime(2023, 8, 18), AcquisitionDisposal = TradeType.ACQUISITION, Quantity = 1,
                GrossProceed = Gbp(0m), Underlying = "XYZ", StrikePrice = new WrappedMoney(50m, "GBP"), ExpiryDate = new DateTime(2023, 8, 18),
                PUTCALL = PUTCALL.PUT, Multiplier = 100, TradeReason = TradeReason.OptionAssigned, Description = "manual assignment",
            },
        ]);
        events.FutureContractTrades.AddRange([
            new FutureContractTrade
            {
                AssetName = "ESZ3", Date = new DateTime(2023, 9, 1), AcquisitionDisposal = TradeType.ACQUISITION, Quantity = 1,
                GrossProceed = Gbp(0m), ContractValue = Usd(220000m), Expenses = [Usd(2m)],
            },
            new FutureContractTrade
            {
                AssetName = "ESZ3", Date = new DateTime(2023, 10, 1), AcquisitionDisposal = TradeType.DISPOSAL, Quantity = 1,
                GrossProceed = Gbp(0m), ContractValue = Usd(225000m), Expenses = [Usd(2m)],
            },
        ]);
        events.Dividends.AddRange([
            new Dividend { AssetName = "AAA", Date = new DateTime(2023, 6, 1), DividendType = DividendType.DIVIDEND, Proceed = Usd(100m), CompanyLocation = CountryCode.GetRegionByTwoDigitCode("US") },
            new Dividend { AssetName = "AAA", Date = new DateTime(2023, 6, 1), DividendType = DividendType.WITHHOLDING, Proceed = Usd(15m), CompanyLocation = CountryCode.GetRegionByTwoDigitCode("US") },
        ]);
        events.InterestIncomes.AddRange([
            new InterestIncome { AssetName = "Cash", Date = new DateTime(2023, 7, 1), Amount = Gbp(50m), InterestType = InterestType.SAVINGS, IncomeLocation = CountryCode.GetRegionByTwoDigitCode("GB") },
            new InterestIncome { AssetName = "BOND", Date = new DateTime(2023, 7, 2), Amount = Gbp(-10m), InterestType = InterestType.ACCURREDINCOMELOSS, IsNextPaymentInSameTaxYear = false },
        ]);
        events.CorporateActions.AddRange([
            new StockSplit { AssetName = "AAA", Date = new DateTime(2023, 1, 10), SplitFrom = 2, SplitTo = 3, CashInLieu = Gbp(12m), ElectTaxDeferral = false },
            new TakeoverCorporateAction
            {
                AssetName = "OLDCO", Date = new DateTime(2023, 3, 1), AcquiringCompanyTicker = "NEWCO", OldToNewRatio = 1m,
                CashComponent = Gbp(100m), NewSharesMarketValue = Gbp(2000m),
            },
            new SpinoffCorporateAction
            {
                AssetName = "PARENT", Date = new DateTime(2023, 4, 1), SpinoffCompanyTicker = "SPUN", SpinoffSharesPerParentShare = 0.5m,
                ParentMarketValue = Gbp(1800m), SpinoffMarketValue = Gbp(600m),
            },
            new ExcessReportableIncome
            {
                AssetName = "FUND", Date = new DateTime(2023, 6, 30), Amount = Gbp(1.5m), IncomeType = ExcessReportableIncomeType.DIVIDEND,
                ReportingPeriodEndDate = new DateTime(2022, 12, 31), IncomeLocation = CountryCode.GetRegionByTwoDigitCode("IE"),
            },
            new FundEqualisation { AssetName = "FUND", Date = new DateTime(2023, 6, 30), Amount = Gbp(0.2m), RelatedEventDescription = "eq" },
            new ReturnOfCapitalCorporateAction { AssetName = "ROC", Date = new DateTime(2023, 5, 1), Amount = Gbp(100m) },
            new PartnerTransferCorporateAction
            {
                AssetName = "PT", Date = new DateTime(2023, 5, 2), Direction = PartnerTransferDirection.ReceiveFromPartner, Quantity = 50, TransferredCost = Gbp(1100m),
            },
        ]);
        OptionHelper.CheckOptions(events);
        session.Services.GetRequiredService<ResidencyStatusRecord>()
            .SetResidencyStatus(new DateOnly(2020, 4, 6), new DateOnly(2021, 4, 5), ResidencyEnum.NonResident);
        session.Services.GetRequiredService<ShareIdentityRegistry>().LinkShares("OLDCO", "OLDCO.L");
        return session;
    }

    [Fact]
    public void AllManualEntries_RoundTripThroughExportedJson()
    {
        AssertRoundTrip(SessionWithAllManualEntries());
    }

    [Fact]
    public void ManualFxTrade_KeepsItsTypeAfterImport()
    {
        AppSession reloaded = new();
        reloaded.ImportJson(SessionWithAllManualEntries().Export());
        reloaded.Events.Trades.OfType<FxTrade>().Count().ShouldBe(2);
    }

    [Fact]
    public void ExercisedOption_StillPointsAtTheImportedUnderlyingTrade()
    {
        AppSession reloaded = new();
        reloaded.ImportJson(SessionWithAllManualEntries().Export());
        OptionTrade assignment = reloaded.Events.OptionTrades.Single(o => o.TradeReason == TradeReason.OptionAssigned);
        assignment.ExerciseOrExercisedTrade.ShouldNotBeNull();
        reloaded.Events.Trades.ShouldContain(t => ReferenceEquals(t, assignment.ExerciseOrExercisedTrade));
    }

    [Fact]
    public void TradeDescription_DoesNotPickUpCalculationNotesAfterRoundTrip()
    {
        AppSession session = SessionWithAllManualEntries();
        session.CalculateAndReport();
        AppSession reloaded = new();
        reloaded.ImportJson(session.Export());
        Trade underlying = reloaded.Events.Trades.Single(t => t.AssetName == "XYZ" && t.TradeReason == TradeReason.OptionAssigned);
        underlying.Description.ShouldBe("manual XYZ");
    }

    /// <summary>
    /// TaxExamples/AllAssetTypesExample.json was saved by an earlier version: its FX trades are plain trades, its exercised option holds a
    /// copy of the underlying trade, and the underlying trade's description holds two copies of the calculation note.
    /// </summary>
    [Fact]
    public void FileSavedByEarlierVersion_IsRepairedOnImport()
    {
        AppSession session = new();
        session.ImportJson(Fixture("AllAssetTypesExample.json"));

        session.Events.Trades.Where(t => t.AssetType == AssetCategoryType.FX).ShouldAllBe(t => t is FxTrade);
        session.Events.Trades.OfType<FxTrade>().Count().ShouldBe(3);
        OptionTrade exercise = session.Events.OptionTrades.Single(o => o.TradeReason == TradeReason.OwnerExerciseOption);
        session.Events.Trades.ShouldContain(t => ReferenceEquals(t, exercise.ExerciseOrExercisedTrade));
        session.Events.Trades.ShouldAllBe(t => !t.Description.Contains("Option premium adjustment"));

        session.CalculateAndReport();
        Trade underlying = exercise.ExerciseOrExercisedTrade!;
        underlying.Description.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Count(line => line.StartsWith("Option premium adjustment")).ShouldBe(1);
    }
}
