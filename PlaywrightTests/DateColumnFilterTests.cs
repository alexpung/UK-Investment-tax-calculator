using Microsoft.Playwright;
using NUnit.Framework;

using System.Text.RegularExpressions;

namespace PlaywrightTests;

/// <summary>The filter popup of date columns: filter by a tax year or by a date range.</summary>
[TestFixture]
public class DateColumnFilterTests : PlaywrightTestBase
{
    private string TestDataPath => Path.Combine(AppContext.BaseDirectory, "TestData", "TaxExample.xml");
    private ILocator Filter => Page.Locator(".date-column-filter:visible");
    private ILocator Dates => Page.Locator("tr.rz-data-row:visible [data-label*='Date']");

    [Test]
    public async Task ImportedTrades_CanBeFilteredByTaxYearOrDateRange()
    {
        await ImportAsync();
        await NavigateViaSidebarAsync("Imported Trades", "**/ImportedTradesDataPage");
        await Expect(Dates).ToHaveCountAsync(25);

        // Tax year 2021/22: the trade on 01-Apr-2021 is in the year before
        await SelectTaxYearAsync("2021/22");
        await Expect(Filter.GetByLabel("From date")).ToHaveValueAsync("4/6/2021");
        await Expect(Filter.GetByLabel("To date")).ToHaveValueAsync("4/5/2022");
        await ApplyAsync();
        await Expect(Dates).ToHaveTextAsync([
            new Regex("06-Dec-2021"), new Regex("05-May-2021"), new Regex("04-May-2021"), new Regex("03-May-2021"),
            new Regex("03-May-2021"), new Regex("01-May-2021"), new Regex("16-Apr-2021")]);

        // Date range: a trade at 16:00 on the "To" date is included
        await OpenFilterAsync();
        await FillDateAsync("From date", "3/20/2021");
        await FillDateAsync("To date", "4/1/2021");
        await ApplyAsync();
        await Expect(Dates).ToHaveTextAsync([new Regex("01-Apr-2021 16:00"), new Regex("20-Mar-2021"), new Regex("20-Mar-2021")]);

        // Only a "To" date
        await OpenFilterAsync();
        await FillDateAsync("From date", "");
        await FillDateAsync("To date", "1/19/2018");
        await ApplyAsync();
        await Expect(Dates).ToHaveTextAsync([new Regex("19-Jan-2018"), new Regex("19-Jan-2018"), new Regex("19-Aug-2017")]);

        await OpenFilterAsync();
        await Filter.Locator(".rz-clear-filter").ClickAsync();
        await Expect(Dates).ToHaveCountAsync(25);
    }

    [Test]
    public async Task TradeMatches_CanBeFilteredByTaxYear()
    {
        // This column holds a date without a time, unlike the other tables
        await ImportAsync();
        await GoToCalculatePageAsync();
        await Page.Locator("button:has-text('Start Calculation')").ClickAsync();
        await Expect(Page.Locator("text=Calculation completed").First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 60000 });
        await NavigateViaSidebarAsync("Trade Matches", "**/TradeMatchPage");

        await SelectTaxYearAsync("2017/18");
        await ApplyAsync();
        await Expect(Dates).ToHaveTextAsync(["1/19/2018"]);
    }

    private async Task ImportAsync()
    {
        await NavigateAndWaitForBlazorAsync("/MainCalculatorPage");
        await Page.Locator("input[type='file']").First.SetInputFilesAsync(TestDataPath);
        await Expect(Page.Locator(".metric-card:has-text('Total Tax Events') .metric-value")).Not.ToHaveTextAsync("0",
            new LocatorAssertionsToHaveTextOptions { Timeout = 30000 });
    }

    private async Task OpenFilterAsync()
    {
        await Page.Locator("th:visible", new PageLocatorOptions { HasText = "Date" }).First.Locator(".rz-grid-filter-icon").ClickAsync();
        await Expect(Filter).ToBeVisibleAsync();
    }

    private async Task SelectTaxYearAsync(string taxYear)
    {
        await OpenFilterAsync();
        await Filter.Locator(".rz-dropdown[aria-label='Tax year']").ClickAsync();
        await Page.Locator(".rz-dropdown-item:visible", new PageLocatorOptions { HasText = taxYear }).ClickAsync();
    }

    private async Task FillDateAsync(string label, string value)
    {
        await Filter.GetByLabel(label).FillAsync(value);
        await Filter.GetByLabel(label).PressAsync("Tab");
    }

    private async Task ApplyAsync()
    {
        await Filter.Locator(".rz-apply-filter").ClickAsync();
        await Expect(Filter).ToHaveCountAsync(0);
    }
}
