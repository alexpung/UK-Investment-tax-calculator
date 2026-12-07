using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Services.PdfExport.Sections;

using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;

using UnitTest.Helper;

namespace UnitTest.Test.Services;

/// <summary>
/// The PDF's disposal details for a disposal during temporary non-residence that is partly taxable.
/// </summary>
public class DisposalDetailSectionTest
{
    /// <summary>
    /// 200 shares bought while resident (£2,000), 300 bought during temporary non-residence (£3,000), and 400 sold for
    /// £6,000 before return. 300 shares come from the same period of non-residence and are not taxable (£1,500 gain); the
    /// other 100 are taxable in the year of return, 2023/24 (£500 gain).
    /// </summary>
    private static List<string[]> WriteSplitSection104Disposal()
    {
        ResidencyStatusRecord residency = new();
        residency.SetResidencyStatus(new DateOnly(2020, 6, 15), new DateOnly(2023, 6, 15), ResidencyStatus.TemporaryNonResident);
        List<ITradeTaxCalculation> calculations = TradeCalculationHelper.CalculateTrades(
            [MockTrade.CreateMockTrade("DEF", new DateTime(2020, 1, 1), TradeType.ACQUISITION, 200, 2000m),
             MockTrade.CreateMockTrade("DEF", new DateTime(2022, 1, 1), TradeType.ACQUISITION, 300, 3000m),
             MockTrade.CreateMockTrade("DEF", new DateTime(2023, 1, 1), TradeType.DISPOSAL, 400, 6000m)], out _, residency);
        TradeCalculationResult result = new(new UKTaxYear(), residency);
        result.SetResult(calculations);
        Section section = new Document().AddSection();
        new DisposalDetailSection(result).WriteSection(section, 2023);
        return [.. section.Elements.OfType<Table>().SelectMany(table => table.Rows.Cast<Row>()
            .Select(row => Enumerable.Range(0, table.Columns.Count).Select(i => CellText(row.Cells[i])).ToArray()))];
    }

    private static string CellText(Cell cell) => string.Concat(cell.Elements.OfType<Paragraph>()
        .SelectMany(paragraph => paragraph.Elements.OfType<Text>()).Select(text => text.Content));

    [Fact]
    public void SplitSection104Disposal_ShowsEachPoolChange()
    {
        List<string[]> rows = WriteSplitSection104Disposal();

        rows.Select(row => row[0]).ShouldContain("Section 104 Pool Change (Non-Taxable, 300 units)");
        rows.Select(row => row[0]).ShouldContain("Section 104 Pool Change (Taxable, 100 units)");
        rows.Where(row => row[0] == "New Value").Select(row => row[1]).ShouldBe(["200", "100"]);
    }

    [Fact]
    public void SplitSection104Disposal_ShowsTaxableTotalAndExcludedNonTaxableGain()
    {
        List<string[]> rows = WriteSplitSection104Disposal();

        rows.Single(row => row[0] == "Total Taxable Gain (Loss)")[6].ShouldBe("£500.00");
        rows.Single(row => row[0] == "Non-Taxable Gain (Loss), not included above")[6].ShouldBe("£1,500.00");
    }
}
