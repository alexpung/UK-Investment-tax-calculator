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
}
