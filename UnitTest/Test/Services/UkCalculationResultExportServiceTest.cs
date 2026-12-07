using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Services;

using UnitTest.Helper;

namespace UnitTest.Test.Services;

/// <summary>
/// The trades text export lists each disposal under the tax year its gain counts in, so a disposal made during
/// temporary non-residence is listed in the year of return together with the summary that includes it.
/// </summary>
public class UkCalculationResultExportServiceTest
{
    private static string ExportWithTemporaryNonResidence()
    {
        ResidencyStatusRecord residency = new();
        residency.SetResidencyStatus(new DateOnly(2023, 6, 1), new DateOnly(2024, 12, 31), ResidencyStatus.TemporaryNonResident);
        Trade buy = MockTrade.CreateMockTrade("CCC", new DateTime(2023, 5, 1), TradeType.ACQUISITION, 100, 1000m);
        Trade sell = MockTrade.CreateMockTrade("CCC", new DateTime(2023, 8, 1), TradeType.DISPOSAL, 100, 3000m);
        List<ITradeTaxCalculation> calculations = TradeCalculationHelper.CalculateTrades([buy, sell], out _, residency);
        UKTaxYear taxYear = new();
        TradeCalculationResult result = new(taxYear, residency);
        result.SetResult(calculations);
        UkCalculationResultExportService service = new(taxYear, result, new TaxYearCgtByTypeReportService(result), new TaxYearReportService(result));
        return service.PrintToTextFile();
    }

    [Fact]
    public void DisposalDuringTemporaryNonResidence_IsListedUnderYearOfReturn()
    {
        string output = ExportWithTemporaryNonResidence();

        // Years are written latest first: 2024/25 (year of return), then 2023/24 (year of sale, which has only the purchase).
        int yearOfReturn = output.IndexOf("Summary for tax year 2024:", StringComparison.Ordinal);
        int yearOfSale = output.IndexOf("Summary for tax year 2023:", StringComparison.Ordinal);
        int disposal = output.IndexOf("Sold 100 units of CCC", StringComparison.Ordinal);
        yearOfReturn.ShouldBeGreaterThanOrEqualTo(0);
        yearOfSale.ShouldBeGreaterThan(yearOfReturn);
        disposal.ShouldBeGreaterThan(yearOfReturn);
        disposal.ShouldBeLessThan(yearOfSale);
    }

    /// <summary>
    /// 100 shares bought while resident (£1,000), 100 bought (£3,000) and 50 more bought (£750) during temporary
    /// non-residence, and 200 sold for £4,000 on the day of the last purchase. The same day match (£250 gain) and the
    /// 100 shares from the pool acquired during the same period of non-residence are not taxable; only the 50 shares
    /// left from before departure are, for no gain.
    /// </summary>
    [Fact]
    public void DisposalWithNonTaxableMatches_OverallGainLineOnlyAddsTaxableMatches()
    {
        ResidencyStatusRecord residency = new();
        residency.SetResidencyStatus(new DateOnly(2020, 6, 15), new DateOnly(2023, 6, 15), ResidencyStatus.TemporaryNonResident);
        List<ITradeTaxCalculation> calculations = TradeCalculationHelper.CalculateTrades(
            [MockTrade.CreateMockTrade("DEF", new DateTime(2020, 1, 1), TradeType.ACQUISITION, 100, 1000m),
             MockTrade.CreateMockTrade("DEF", new DateTime(2021, 1, 1), TradeType.ACQUISITION, 100, 3000m),
             MockTrade.CreateMockTrade("DEF", new DateTime(2022, 1, 1, 10, 0, 0), TradeType.ACQUISITION, 50, 750m),
             MockTrade.CreateMockTrade("DEF", new DateTime(2022, 1, 1, 11, 0, 0), TradeType.DISPOSAL, 200, 4000m)], out _, residency);
        ITradeTaxCalculation disposal = calculations.Single(trade => trade.AcquisitionDisposal == TradeType.DISPOSAL);

        string output = disposal.PrintToTextFile();

        disposal.Gain.Amount.ShouldBe(0m);
        output.ShouldContain("Total gain (loss): £0.00");
        output.ShouldContain("Resulting overall taxable gain for this disposal: £0.00");
        output.ShouldContain("Gain (loss) of non-taxable matches, not included: £250.00 + £0.00 = £250.00");
        output.ShouldNotContain("Resulting overall gain for this disposal");
    }
}
