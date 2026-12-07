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
    AmbiguousIsinPromptService ambiguousIsinPromptService,
    TaxEventLists taxEventLists,
    ShareIdentityRegistry shareIdentityRegistry)
{
    private bool _isCalculating = false;
    public bool IsCalculating => _isCalculating;

    /// <summary>
    /// True while the calculation waits for the user to choose the share of entries without an ISIN.
    /// </summary>
    public bool IsWaitingForUser { get; private set; }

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
            // Refresh share identities so events added since import (e.g. manual entries and corporate actions
            // entered in the UI) are matched by share identity during the calculation.
            shareIdentityRegistry.RegisterEvents(taxEventLists.AllEvents);
            if (!await ResolveAmbiguousIsins()) return;

            section104Pools.Clear();
            tradeCalculationResult.Clear();
            ITradeTaxCalculation.ResetID();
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

    /// <summary>
    /// An entry without an ISIN belongs to the share known under its ticker, unless shares with different ISINs traded
    /// under that ticker: the user then chooses the share, and its ISIN is saved to the entry. Returns false, leaving
    /// the previous results cleared, if the user cancels.
    /// </summary>
    private async Task<bool> ResolveAmbiguousIsins()
    {
        List<AmbiguousIsinEntry> entries = AmbiguousIsinResolver.FindAmbiguousEntries(taxEventLists.AllEvents, shareIdentityRegistry);
        if (entries.Count == 0) return true;

        IsWaitingForUser = true;
        SafeInvokeOnStateChanged();
        bool chosen;
        try
        {
            chosen = await ambiguousIsinPromptService.AskAsync(entries);
        }
        catch
        {
            // As for a cancel: the old results no longer match the share identities rebuilt before asking.
            ClearResults();
            throw;
        }
        finally
        {
            IsWaitingForUser = false;
            SafeInvokeOnStateChanged();
        }
        if (!chosen)
        {
            // The share identities were rebuilt for the current data before asking, so results kept from the last
            // calculation would no longer match them (e.g. a pool saved as "RCY" now looked up as "RCY (GB00...)",
            // leaving it out of the exported Section 104 history). They are out of date anyway: clear them.
            ClearResults();
            toastService.ShowWarning($"Calculation cancelled and previous results cleared: {entries.Count} " +
                $"{(entries.Count == 1 ? "entry has" : "entries have")} no ISIN under a ticker used by more than one share. " +
                "Calculate again to choose the share they belong to.");
            return false;
        }
        AmbiguousIsinResolver.ApplySelections(entries);
        shareIdentityRegistry.RegisterEvents(taxEventLists.AllEvents);
        return true;
    }

    private void ClearResults()
    {
        section104Pools.Clear();
        tradeCalculationResult.Clear();
        dividendCalculationResult.SetResult([]);
        years.SetYears([]);
        HasCompletedCalculation = false;
        LastCalculationFailed = false;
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
