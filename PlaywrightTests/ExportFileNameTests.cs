using Microsoft.Playwright;
using NUnit.Framework;
using System.Globalization;

namespace PlaywrightTests;

/// <summary>
/// Verifies the exported session file is named with the user's local date and time.
/// </summary>
[TestFixture]
public class ExportFileNameTests : PlaywrightTestBase
{
    public override BrowserNewContextOptions ContextOptions()
    {
        // A zone with no daylight saving, far from UTC, so a UTC timestamp would fail the test.
        return new BrowserNewContextOptions(base.ContextOptions()) { TimezoneId = "Asia/Tokyo" };
    }

    [Test]
    public async Task ExportedDataFileNameContainsLocalExportTime()
    {
        await NavigateAndWaitForBlazorAsync("/PdfReportPage");

        var download = await Page.RunAndWaitForDownloadAsync(() =>
            Page.GetByRole(AriaRole.Button, new() { Name = "Export data for future import" }).ClickAsync());

        TestContext.WriteLine($"File name: {download.SuggestedFilename}");
        DateTime exportTime = DateTime.ParseExact(download.SuggestedFilename, "'data 'yyyy-MM-dd HH-mm-ss'.json'", CultureInfo.InvariantCulture);
        Assert.That(exportTime, Is.EqualTo(DateTime.UtcNow.AddHours(9)).Within(TimeSpan.FromMinutes(2)));
    }
}
