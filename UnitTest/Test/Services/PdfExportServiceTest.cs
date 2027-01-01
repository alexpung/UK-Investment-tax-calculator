using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Services;
using InvestmentTaxCalculator.Services.PdfExport;

using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;

using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

using System.Net;
using System.Net.Http;

namespace UnitTest.Test.Services;

public class PdfExportServiceTest
{
    // A4, in points
    private const double LongSide = 841.9;
    private const double ShortSide = 595.3;
    private const double OneInch = 72;

    /// <summary>
    /// MigraDoc 6.2 changed what the page width and height mean on a landscape page, which turned the report
    /// portrait and cut off the right side of its tables.
    /// </summary>
    [Fact]
    public async Task CreatePdf_EveryPageIsLandscapeA4()
    {
        await UseReportFonts();

        using MemoryStream stream = CreateService().CreatePdf(2023);
        stream.Position = 0;
        using PdfDocument pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);

        pdf.PageCount.ShouldBeGreaterThan(0);
        foreach (PdfPage page in pdf.Pages)
        {
            page.Width.Point.ShouldBe(LongSide, 1);
            page.Height.Point.ShouldBe(ShortSide, 1);
        }
    }

    [Fact]
    public void Tables_FillTheWidthBetweenTheMargins()
    {
        Section section = new Document().AddSection();
        section.PageSetup.PageWidth = Unit.FromPoint(LongSide);
        section.PageSetup.PageHeight = Unit.FromPoint(ShortSide);
        section.PageSetup.Orientation = Orientation.Landscape;
        section.PageSetup.LeftMargin = Unit.FromPoint(OneInch);
        section.PageSetup.RightMargin = Unit.FromPoint(OneInch);

        Table table = InvestmentTaxCalculator.Services.PdfExport.Style.CreateTableWithProportionedWidth(section, [1, 2, 3]);

        table.Columns.Cast<Column>().Sum(column => column.Width.Point).ShouldBe(LongSide - 2 * OneInch, 0.1);
    }

    private static PdfExportService CreateService()
    {
        UKTaxYear taxYear = new();
        ResidencyStatusRecord residencyStatusRecord = new();
        TradeCalculationResult tradeCalculationResult = new(taxYear, residencyStatusRecord);
        return new PdfExportService(new TaxYearReportService(tradeCalculationResult), tradeCalculationResult,
            new UkSection104Pools(taxYear, residencyStatusRecord), new DividendCalculationResult(), new ShareIdentityRegistry(),
            new TaxEventLists(), taxYear);
    }

    private static async Task UseReportFonts()
    {
        CustomFontResolver fontResolver = new(new HttpClient(new FontFileHandler()) { BaseAddress = new Uri("http://localhost/") });
        await fontResolver.InitializeFontsAsync();
        GlobalFontSettings.FontResolver = fontResolver;
    }

    private sealed class FontFileHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "fonts", Path.GetFileName(request.RequestUri!.LocalPath));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(await File.ReadAllBytesAsync(path, cancellationToken)) };
        }
    }
}
