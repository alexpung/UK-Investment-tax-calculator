using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;

namespace InvestmentTaxCalculator.Services;

/// <summary>
/// A share a tax event without an ISIN may belong to: the ISIN the share was seen with under the event's ticker.
/// </summary>
public record IsinChoice(string Isin, string Details);

/// <summary>
/// A tax event without an ISIN whose ticker was used by more than one share, and the shares it may belong to.
/// </summary>
public class AmbiguousIsinEntry(TaxEvent taxEvent, IReadOnlyList<IsinChoice> choices)
{
    public TaxEvent TaxEvent { get; } = taxEvent;
    public IReadOnlyList<IsinChoice> Choices { get; } = choices;

    /// <summary>
    /// The ISIN chosen by the user, saved to the event by <see cref="AmbiguousIsinResolver.ApplySelections"/>.
    /// </summary>
    public string? SelectedIsin { get; set; }

    public string Description => AmbiguousIsinResolver.Describe(TaxEvent);

    /// <summary>
    /// The description the broker or user recorded with the entry (e.g. the company name), which can tell apart
    /// entries that are otherwise alike. Empty when none was recorded.
    /// </summary>
    public string RecordedDescription => AmbiguousIsinResolver.GetRecordedDescription(TaxEvent);

    /// <summary>
    /// The date, with the time when one was recorded: alike entries on the same day may differ only by it.
    /// </summary>
    public string DateText => TaxEvent.Date.TimeOfDay == TimeSpan.Zero ? TaxEvent.Date.ToString("d") : TaxEvent.Date.ToString("g");
}

/// <summary>
/// A tax event without an ISIN is taken to belong to the share known under its ticker. That is safe while one share
/// at most traded under the ticker. When two shares with different ISINs did (a ticker recycled by an unrelated
/// company), nothing in the event says which it belongs to, and the registry would assign it by import order. Such
/// events are found here so the user can choose the share before calculating; the chosen ISIN is saved to the event.
/// </summary>
public static class AmbiguousIsinResolver
{
    /// <summary>
    /// The events without an ISIN whose ticker more than one share traded under. <paramref name="shareIdentityRegistry"/>
    /// must have registered <paramref name="taxEvents"/>.
    /// </summary>
    public static List<AmbiguousIsinEntry> FindAmbiguousEntries(IEnumerable<TaxEvent> taxEvents, ShareIdentityRegistry shareIdentityRegistry)
    {
        Dictionary<string, IReadOnlyList<IsinChoice>> choicesByTicker = [];
        List<AmbiguousIsinEntry> entries = [];
        // Derivatives have no share identity: they are matched by their own asset name, so no ISIN is needed.
        foreach (TaxEvent taxEvent in taxEvents.Where(taxEvent => string.IsNullOrEmpty(taxEvent.Isin) && ShareIdentityRegistry.IsShareEvent(taxEvent)))
        {
            if (!choicesByTicker.TryGetValue(taxEvent.AssetName, out IReadOnlyList<IsinChoice>? choices))
            {
                choices = GetChoices(taxEvent.AssetName, shareIdentityRegistry);
                choicesByTicker[taxEvent.AssetName] = choices;
            }
            if (choices.Count > 1) entries.Add(new AmbiguousIsinEntry(taxEvent, choices));
        }
        return [.. entries.OrderBy(entry => entry.TaxEvent.AssetName, StringComparer.Ordinal).ThenBy(entry => entry.TaxEvent.Date)];
    }

    /// <summary>
    /// Save the chosen ISIN to each event. The events must be registered again afterwards to join their shares.
    /// </summary>
    public static void ApplySelections(IEnumerable<AmbiguousIsinEntry> entries)
    {
        foreach (AmbiguousIsinEntry entry in entries)
        {
            if (string.IsNullOrEmpty(entry.SelectedIsin)) throw new InvalidOperationException($"No share chosen for {entry.Description}.");
            entry.TaxEvent.Isin = entry.SelectedIsin;
        }
    }

    /// <summary>
    /// One choice per share that traded under <paramref name="ticker"/> with an ISIN, the share last seen first.
    /// </summary>
    private static List<IsinChoice> GetChoices(string ticker, ShareIdentityRegistry shareIdentityRegistry)
    {
        List<(IsinChoice Choice, DateTime LastSeen)> choices = [];
        foreach (ShareIdentity share in shareIdentityRegistry.GetSharesTradedAs(ticker))
        {
            // The ISIN the share had under this ticker; a share renamed into the ticker may have had others before.
            ShareIdentityObservation? observation = share.Observations
                .Where(observation => observation.Ticker == ticker && !string.IsNullOrEmpty(observation.Isin))
                .MaxBy(observation => observation.LastSeen);
            if (observation is null) continue;
            string? fullName = share.FullNames.MaxBy(name => share.GetFullNameLastSeen(name) ?? DateTime.MinValue);
            string details = string.IsNullOrEmpty(fullName)
                ? $"Last seen as {ticker} on {observation.LastSeen:d}"
                : $"{fullName} · last seen as {ticker} on {observation.LastSeen:d}";
            choices.Add((new IsinChoice(observation.Isin, details), observation.LastSeen));
        }
        return [.. choices.OrderByDescending(choice => choice.LastSeen).Select(choice => choice.Choice)];
    }

    /// <summary>
    /// The description recorded with a trade (without the notes the calculation adds), or with an income entry's
    /// amount. Some brokers record a trade's description with its amount instead (Interactive Investor's "META
    /// PLATFORMS : 20 @ 150.00"); the manual trade form labels the amount "Gross proceed", which says nothing.
    /// </summary>
    public static string GetRecordedDescription(TaxEvent taxEvent) => (taxEvent switch
    {
        Trade trade when !string.IsNullOrWhiteSpace(trade.SavedDescription) => trade.SavedDescription,
        Trade trade when trade.GrossProceed.Description != ManualTradeAmountLabel => trade.GrossProceed.Description,
        Dividend dividend => dividend.Proceed.Description,
        InterestIncome interest => interest.Amount.Description,
        _ => string.Empty,
    }).Trim();

    private const string ManualTradeAmountLabel = "Gross proceed";

    /// <summary>
    /// What the entry is, for the user to recognise it; the dialog shows its date and ticker separately.
    /// </summary>
    public static string Describe(TaxEvent taxEvent) => taxEvent switch
    {
        Trade trade => $"{(trade.AcquisitionDisposal == TradeType.ACQUISITION ? "Buy" : "Sell")} {trade.Quantity} for {trade.GrossProceed.Amount}",
        // An ERI is entered as two events, its cost uplift and its taxable income: told apart by what each does.
        Dividend { DividendType: DividendType.EXCESS_REPORTABLE_INCOME } dividend => $"Excess reportable income of {dividend.Proceed.Amount}, taxed as dividend income",
        InterestIncome { InterestType: InterestType.EXCESSREPORTABLEINCOME } interest => $"Excess reportable income of {interest.Amount.Amount}, taxed as interest income",
        ExcessReportableIncome eri => $"Excess reportable income of {eri.Amount.Amount}, added to the cost",
        Dividend dividend => $"{dividend.DividendType.GetDescription()} of {dividend.Proceed.Amount}",
        InterestIncome interest => $"{interest.InterestType.GetDescription()} of {interest.Amount.Amount}",
        FundEqualisation equalisation => $"Equalisation of {equalisation.Amount.Amount}",
        ReturnOfCapitalCorporateAction returnOfCapital => $"Return of capital of {returnOfCapital.Amount.Amount}",
        // The pool name in a reason is the share the entry is attached to for now, by import order: not shown,
        // as it would suggest an answer.
        CorporateAction action => action.CanonicalAssetName == action.AssetName
            ? action.Reason
            : action.Reason.Replace(action.CanonicalAssetName, action.AssetName, StringComparison.Ordinal),
        _ => taxEvent.ToSummaryString(),
    };
}
