using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;

namespace InvestmentTaxCalculator.Services;

public enum CalculationTrigger
{
    Manual,
    NavigationRefresh
}

public class TaxCalculationService(
    UkSection104Pools section104Pools,
    IDividendCalculator dividendCalculator,
    DividendCalculationResult dividendCalculationResult,
    TradeCalculationResult tradeCalculationResult,
    IEnumerable<ITradeCalculator> tradeCalculators,
    YearOptions years,
    ToastService toastService,
    TaxEventLists taxEventLists,
    ShareIdentityRegistry shareIdentityRegistry)
{
    private bool _isCalculating = false;
    public bool IsCalculating => _isCalculating;

    /// <summary>
    /// True once a calculation has completed successfully. Results can legitimately be empty (e.g. no trades and
    /// only non-resident income), so "has this been calculated" must not be inferred from the result collections.
    /// </summary>
    public bool HasCompletedCalculation { get; private set; }

    /// <summary>
    /// True when the most recent calculation threw. Results are then empty and the Section 104 pools only hold what was
    /// processed before the failure, but corporate action forms stay usable so the event that caused it can be corrected.
    /// </summary>
    public bool LastCalculationFailed { get; private set; }
    public CalculationTrigger CurrentTrigger { get; private set; } = CalculationTrigger.Manual;
    public event Action? OnStateChanged;

    public async Task CalculateAsync(CalculationTrigger trigger = CalculationTrigger.Manual)
    {
        if (_isCalculating) return;

        try
        {
            CurrentTrigger = trigger;
            _isCalculating = true;
            SafeInvokeOnStateChanged();
            section104Pools.Clear();
            tradeCalculationResult.Clear();
            ITradeTaxCalculation.ResetID();
            // Refresh share identities so events added since import (e.g. manual entries and corporate actions
            // entered in the UI) are matched by share identity during the calculation.
            shareIdentityRegistry.RegisterEvents(taxEventLists.AllEvents);
            // A trade, return of capital, ERI or equalisation without an ISIN cannot tell apart two shares with different ISINs that traded
            // under the same ticker (typically an entry added by hand, or saved before the second share's data was imported).
            // Applying it to whichever share was registered first or last could change the wrong holding, so it is removed
            // and the user is asked to add it again.
            List<string> removedEntryMessages = AmbiguousTickerEntryRemover.RemoveAmbiguousEntries(taxEventLists, shareIdentityRegistry);
            if (removedEntryMessages.Count > 0)
            {
                shareIdentityRegistry.RegisterEvents(taxEventLists.AllEvents);
                foreach (string message in removedEntryMessages)
                {
                    toastService.ShowWarning(message, persistent: true);
                }
            }

            foreach (ITradeCalculator tradeCalculator in tradeCalculators)
            {
                tradeCalculationResult.SetResult(await Task.Run(tradeCalculator.CalculateTax));
            }

            dividendCalculationResult.SetResult(await Task.Run(dividendCalculator.CalculateTax));
            years.SetYears(GetSelectableYears());
            HasCompletedCalculation = true;
            LastCalculationFailed = false;

            toastService.ShowInformation("Calculation completed.");
        }
        catch (Exception ex)
        {
            LastCalculationFailed = true;
            toastService.ShowException(ex);
        }
        finally
        {
            _isCalculating = false;
            CurrentTrigger = CalculationTrigger.Manual;
            SafeInvokeOnStateChanged();
        }
    }

    private void SafeInvokeOnStateChanged()
    {
        try
        {
            OnStateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"TaxCalculationService.OnStateChanged subscriber failed: {ex}");
        }
    }

    private IEnumerable<int> GetSelectableYears()
    {
        // Use the year each disposal is taxable in, so the year of return from temporary non-residence is offered.
        IEnumerable<int> taxYearsWithDisposal = tradeCalculationResult.GetTaxYearsWithDisposals();

        IEnumerable<int> taxYearsWithDividend = dividendCalculationResult.DividendSummary
            .Select(dividend => dividend.TaxYear)
            .Distinct();

        return taxYearsWithDisposal.Union(taxYearsWithDividend).OrderByDescending(i => i);
    }
}
