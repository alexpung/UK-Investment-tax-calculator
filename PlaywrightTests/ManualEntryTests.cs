using Microsoft.Playwright;
using NUnit.Framework;

namespace PlaywrightTests;

/// <summary>
/// Tests that each manual entry type can be successfully added via the Add Manual Entries page.
/// Each test navigates to /AddTradePage, fills the form, clicks Add, and verifies the entry appears in the grid.
/// </summary>
[TestFixture]
public class ManualEntryTests : PlaywrightTestBase
{
    private const string PagePath = "/AddTradePage";

    [Test]
    public async Task CanAddStockTrade()
    {
        await NavigateAndWaitForBlazorAsync(PagePath);
        await WaitForTextAsync("Add Stock Trade");
        int preCount = await GetCurrentGridRowCount();

        await FillComboBox("Enter ticker or asset name", "TESTSTOCK");
        await FillNumericByLabel("Quantity", "10");
        await FillMoneyAmountByTitle("Gross Proceed", "1000");

        await ClickButtonByText("Add Stock Trade");
        await VerifySuccessToast("added");
        await VerifyGridRowCount(preCount + 1);
        await VerifyGridContainsText("TESTSTOCK");
    }

    [Test]
    public async Task CanAddOptionTrade()
    {
        await NavigateAndWaitForBlazorAsync(PagePath);
        await SelectEntryType("Option Trade");
        await WaitForTextAsync("Add Option Trade");
        int preCount = await GetCurrentGridRowCount();

        await FillFirstComboBox("AAPL C 200 TEST");
        await FillTextByLabel("Underlying Asset", "AAPL");
        await FillNumericByLabel("Quantity (contracts)", "5");
        await FillMoneyAmountByTitle("Premium", "500");

        await ClickButtonByText("Add Option Trade");
        await VerifySuccessToast("added");
        await VerifyGridRowCount(preCount + 1);
        await VerifyGridContainsText("Option Trade");
    }

    [Test]
    public async Task CanAddFutureContract()
    {
        await NavigateAndWaitForBlazorAsync(PagePath);
        await SelectEntryType("Future Contract");
        await WaitForTextAsync("Add Future Contract Trade");
        int preCount = await GetCurrentGridRowCount();

        await FillComboBox("Enter ticker or asset name", "ES-TEST");
        await FillMoneyAmountByTitle("Contract Value", "5000");

        await ClickButtonByText("Add Future Trade");
        await VerifySuccessToast("added");
        await VerifyGridRowCount(preCount + 1);
        await VerifyGridContainsText("Future Contract");
    }

    [Test]
    public async Task CanAddFxTrade()
    {
        await NavigateAndWaitForBlazorAsync(PagePath);
        await SelectEntryType("FX Trade");
        await WaitForTextAsync("Add FX Trade");
        int preCount = await GetCurrentGridRowCount();

        // FX Trade defaults asset name to "USD"
        await FillNumericByLabel("Quantity", "1000");
        await FillMoneyAmountByTitle("Gross Proceed", "800");

        await ClickButtonByText("Add FX Trade");
        await VerifySuccessToast("added");
        await VerifyGridRowCount(preCount + 1);
        await VerifyGridContainsText("FX Trade");
    }

    [Test]
    public async Task CanAddDividend()
    {
        await NavigateAndWaitForBlazorAsync(PagePath);
        await SelectEntryType("Dividend");
        await WaitForTextAsync("Add Dividend");
        int preCount = await GetCurrentGridRowCount();

        await FillComboBox("Enter ticker or asset name", "MSFT-TEST");
        await FillMoneyAmountByTitle("Amount", "50");

        await ClickButtonByText("Add Dividend");
        await VerifySuccessToast("added");
        await VerifyGridRowCount(preCount + 1);
        await VerifyGridContainsText("MSFT-TEST");
    }

    [Test]
    public async Task CanAddInterestIncome()
    {
        await NavigateAndWaitForBlazorAsync(PagePath);
        await SelectEntryType("Interest Income");
        await WaitForTextAsync("Add Interest Income");
        int preCount = await GetCurrentGridRowCount();

        await FillComboBox("Enter ticker or asset name", "SAVINGS-TEST");
        await FillMoneyAmountByTitle("Amount", "100");

        await ClickButtonByText("Add Interest Income");
        await VerifySuccessToast("added");
        await VerifyGridRowCount(preCount + 1);
        await VerifyGridContainsText("SAVINGS-TEST");
    }

    // Radzen numerics snap anything below Min up to Min when the field loses focus. These fields used to have a
    // tiny positive Min, so typing 0 or a negative number silently became 0.00000001 and the entry was saved.
    // With Min 0 the value stays at 0 and the form's own "must be greater than 0" check rejects it.
    [TestCase("0")]
    [TestCase("-5")]
    public async Task StockTradeRejectsNonPositiveQuantity(string quantity)
    {
        await NavigateAndWaitForBlazorAsync(PagePath);
        await WaitForTextAsync("Add Stock Trade");
        int preCount = await GetCurrentGridRowCount();

        await FillComboBox("Enter ticker or asset name", "ZEROQTY");
        await TypeNumericByLabel("Quantity", quantity);
        await FillMoneyAmountByTitle("Gross Proceed", "1000");

        await ClickButtonByText("Add Stock Trade");
        await VerifySuccessToast("Quantity must be greater than 0.");
        await VerifyGridRowCount(preCount);
    }

    [TestCase("Quantity (contracts)", "Quantity must be greater than 0.")]
    [TestCase("Multiplier", "Multiplier must be greater than 0.")]
    [TestCase("Strike Price", "Strike price must be greater than 0.")]
    public async Task OptionTradeRejectsZeroValue(string fieldLabel, string expectedError)
    {
        await NavigateAndWaitForBlazorAsync(PagePath);
        await SelectEntryType("Option Trade");
        await WaitForTextAsync("Add Option Trade");
        int preCount = await GetCurrentGridRowCount();

        await FillFirstComboBox("AAPL C 200 ZERO");
        await FillTextByLabel("Underlying Asset", "AAPL");
        await FillMoneyAmountByTitle("Premium", "500");
        await TypeNumericByLabel(fieldLabel, "0");

        await ClickButtonByText("Add Option Trade");
        await VerifySuccessToast(expectedError);
        await VerifyGridRowCount(preCount);
    }

    // ───────────────────── Helper methods ─────────────────────

    /// <summary>
    /// Types into a Radzen Numeric key by key, as a user would, so Radzen's keypress filter and blur clamping
    /// both run (FillAsync sets the value directly and skips the keypress filter).
    /// </summary>
    private async Task TypeNumericByLabel(string labelText, string value)
    {
        var label = Page.Locator($".manual-entry-form label.form-label:text-is('{labelText}')").First;
        var input = label.Locator("xpath=..").Locator("input").First;

        await input.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
        await input.ClickAsync(new LocatorClickOptions { ClickCount = 3 });
        await input.PressAsync("Backspace");
        await input.PressSequentiallyAsync(value);
        await input.PressAsync("Tab");
    }

    /// <summary>
    /// Selects an entry type from the page-level Radzen DropDown.
    /// </summary>
    private async Task SelectEntryType(string entryTypeName)
    {
        // The entry type dropdown is inside the entry type picker card
        var dropdown = Page.Locator(".entry-type-card .rz-dropdown");
        await dropdown.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
        await dropdown.ClickAsync();

        // Wait for the popup panel (rendered at body level) and click the item
        var listItem = Page.Locator($".rz-dropdown-item:has-text('{entryTypeName}')").First;
        await listItem.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
        await listItem.ClickAsync();
    }

    /// <summary>
    /// Fills the first Radzen AutoComplete on the form card (for asset name).
    /// Works regardless of placeholder text variations across entry types.
    /// </summary>
    private async Task FillFirstComboBox(string value)
    {
        var input = Page.Locator(".manual-entry-form .rz-autocomplete input").First;
        await input.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
        await input.ClickAsync();
        await input.FillAsync(value);
        await input.PressAsync("Tab");
    }

    /// <summary>
    /// Fills a Radzen AutoComplete identified by its placeholder text.
    /// </summary>
    private async Task FillComboBox(string placeholder, string value)
    {
        var input = Page.Locator($"input[placeholder='{placeholder}']").First;
        await input.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
        await input.ClickAsync();
        await input.FillAsync(value);
        await input.PressAsync("Tab");
    }

    /// <summary>
    /// Fills a Radzen Numeric located near a label with the given text.
    /// Finds the label, then locates the sibling numeric input in the same container.
    /// </summary>
    private async Task FillNumericByLabel(string labelText, string value)
    {
        // Find label, go to parent container, find the input
        var label = Page.Locator($".manual-entry-form label.form-label:text-is('{labelText}')").First;
        var container = label.Locator("xpath=..");
        var input = container.Locator("input").First;

        await input.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
        await input.ClickAsync(new LocatorClickOptions { ClickCount = 3 });
        await input.FillAsync(value);
        await input.PressAsync("Tab");
    }

    /// <summary>
    /// Fills the Amount numeric input inside the reusable money row identified by its title.
    /// </summary>
    private async Task FillMoneyAmountByTitle(string rowTitle, string value)
    {
        var rowTitleLocator = Page.Locator($".manual-money-entry-title:text-is('{rowTitle}')").First;
        await rowTitleLocator.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
        var rowContainer = rowTitleLocator.Locator("xpath=..");
        // The amount is the first input in the money row (amount, currency, fx).
        var amountInput = rowContainer.Locator("input").First;

        await amountInput.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
        await amountInput.ClickAsync(new LocatorClickOptions { ClickCount = 3 });
        await amountInput.FillAsync(value);
        await amountInput.PressAsync("Tab");
    }

    /// <summary>
    /// Fills a Radzen TextBox located near a label with the given text.
    /// </summary>
    private async Task FillTextByLabel(string labelText, string value)
    {
        var label = Page.Locator($"label.form-label:has-text('{labelText}')").First;
        var container = label.Locator("xpath=..");
        var input = container.Locator("input.rz-textbox").First;

        await input.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
        await input.ClickAsync();
        await input.FillAsync(value);
        await input.PressAsync("Tab");
    }

    /// <summary>
    /// Clicks a button by its visible text.
    /// </summary>
    private async Task ClickButtonByText(string buttonText)
    {
        var button = Page.Locator($"button:has-text('{buttonText}')").First;
        await button.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
        await button.ScrollIntoViewIfNeededAsync();
        await button.ClickAsync();
    }

    /// <summary>
    /// Verifies a Radzen notification containing expected text appeared.
    /// </summary>
    private async Task VerifySuccessToast(string expectedText)
    {
        var toast = Page.Locator($".rz-notification:has-text('{expectedText}')").First;
        await toast.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible,
            Timeout = 10000
        });
        TestContext.WriteLine($"Success toast appeared containing '{expectedText}'");
    }

    /// <summary>
    /// Verifies the Added Entries grid has the expected number of data rows.
    /// </summary>
    private async Task VerifyGridRowCount(int expectedCount)
    {
        var rows = Page.Locator("tr.rz-data-row");
        await Expect(rows).ToHaveCountAsync(expectedCount, new LocatorAssertionsToHaveCountOptions { Timeout = 10000 });
        var count = await rows.CountAsync();
        TestContext.WriteLine($"Grid row count: {count}");
        Assert.That(count, Is.EqualTo(expectedCount),
            $"Expected {expectedCount} rows in the Added Entries grid, but found {count}");
    }

    /// <summary>
    /// Gets the current number of data rows in the Added Entries grid.
    /// </summary>
    private async Task<int> GetCurrentGridRowCount()
    {
        // The section can render either:
        // 1) an empty-state alert (no grid), or
        // 2) the Radzen grid with rows.
        // Poll until one of the states appears, then return the baseline row count.
        var emptyState = Page.Locator(".alert:has-text('No entries have been added on this page yet.')").First;
        var rows = Page.Locator("tr.rz-data-row");

        for (int i = 0; i < 20; i++)
        {
            if (await emptyState.CountAsync() > 0 && await emptyState.IsVisibleAsync())
            {
                return 0;
            }

            if (await rows.CountAsync() > 0)
            {
                return await rows.CountAsync();
            }

            await Task.Delay(500);
        }

        throw new TimeoutException("Timed out waiting for either empty-state alert or added-entries grid to appear.");
    }

    /// <summary>
    /// Verifies the grid contains a row with the expected text.
    /// </summary>
    private async Task VerifyGridContainsText(string expectedText)
    {
        var cell = Page.Locator($"tr.rz-data-row:has-text('{expectedText}')").First;
        await Expect(cell).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 5000 });
    }
}
