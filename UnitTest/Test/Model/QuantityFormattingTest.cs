using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.ViewModel;

using System.Globalization;

using UnitTest.Helper;

namespace UnitTest.Test.Model;

public class QuantityFormattingTest
{
    public static TheoryData<decimal, string> TrimCases => new()
    {
        { 3.0000000000000000000000000000m, "3" },
        { -33.000000000000000000000000000m, "-33" },
        { 0.000000000000000000000000000m, "0" },
        { 1234.5600m, "1234.56" },
        { 10m / 3m, "3.3333333333333333333333333333" },
        { decimal.MaxValue, "79228162514264337593543950335" },
    };

    [Theory]
    [MemberData(nameof(TrimCases))]
    public void TrimTrailingZeros_KeepsValueAndDropsZeros(decimal value, string expected)
    {
        decimal trimmed = value.TrimTrailingZeros();

        trimmed.ShouldBe(value);
        trimmed.ToString(CultureInfo.InvariantCulture).ShouldBe(expected);
    }

    [Theory]
    [InlineData("3.0000000000000000000000000000", "3")]
    [InlineData("0.3333333333333333333333333333", "0.33333333")]
    [InlineData("1234.5", "1234.5")]
    public void ToQuantityString_ShowsUpToEightPlacesWithoutTrailingZeros(string value, string expected)
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            decimal.Parse(value, CultureInfo.InvariantCulture).ToQuantityString().ShouldBe(expected);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void ReverseSplitWithCashInLieu_StoresQuantitiesWithoutTrailingZeros()
    {
        DateTime splitDate = new(2024, 6, 10);
        Trade buy = new() { AssetName = "REV", Date = new DateTime(2024, 1, 2, 10, 0, 0), AcquisitionDisposal = TradeType.ACQUISITION, Quantity = 100, GrossProceed = new() { Amount = new(1000m) } };
        StockSplit split = new() { AssetName = "REV", Date = splitDate, SplitFrom = 3, SplitTo = 1, CashInLieu = new DescribedMoney(10m, "GBP", 1, "Cash-in-lieu"), ElectTaxDeferral = false };
        Trade sell = new() { AssetName = "REV", Date = splitDate.AddHours(15), AcquisitionDisposal = TradeType.DISPOSAL, Quantity = 100, GrossProceed = new() { Amount = new(3000m) } };

        UkSection104Pools pools = new(new UKTaxYear(), new ResidencyStatusRecord());
        TaxEventLists taxEventLists = new();
        taxEventLists.AddData([buy, split, sell]);
        List<ITradeTaxCalculation> results = TradeCalculationHelper.CreateUkTradeCalculator(pools, taxEventLists).CalculateTax();

        UkSection104 pool = pools.GetExistingOrInitialise("REV");
        Section104History afterCashInLieu = pool.Section104HistoryList.Single(h => h.QuantityChange == -(1m / 3m) || h.Explanation.Contains("Fractional shares"));
        afterCashInLieu.NewQuantity.ToString(CultureInfo.InvariantCulture).ShouldBe("33");
        new Section104HistoryViewModel(afterCashInLieu, "REV").NewQuantity.ToString(CultureInfo.InvariantCulture).ShouldBe("33");

        TradeTaxCalculation sale = results.OfType<TradeTaxCalculation>().Single(t => t.AcquisitionDisposal == TradeType.DISPOSAL);
        TradeMatch section104Match = sale.MatchHistory.Single(m => m.TradeMatchType == TaxMatchType.SECTION_104);
        section104Match.MatchDisposalQty.ToString(CultureInfo.InvariantCulture).ShouldBe("33");
        section104Match.Section104HistorySnapshot!.OldQuantity.ToString(CultureInfo.InvariantCulture).ShouldBe("33");
        section104Match.Section104HistorySnapshot.NewQuantity.ToString(CultureInfo.InvariantCulture).ShouldBe("0");
        sale.UnmatchedQty.ToString(CultureInfo.InvariantCulture).ShouldBe("67");
        pool.Quantity.ToString(CultureInfo.InvariantCulture).ShouldBe("0");
        section104Match.PrintToTextFile().ShouldContain("Matched 33 units");
    }
}
