using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Services;

using System.Collections.Immutable;

namespace InvestmentTaxCalculator.Model;

public class GroupedTradeContainer<T>(IEnumerable<T> tradeList, IEnumerable<CorporateAction> corporateActionList, ShareIdentityRegistry? shareIdentityRegistry = null) where T : ITradeTaxCalculation
{
    private readonly Dictionary<string, ImmutableList<T>> _tradeListDict = tradeList
        .GroupBy(trade => trade.AssetName)
        .ToDictionary(
            group => group.Key,
            group => group.OrderBy(trade => trade.Date)
                          .ThenBy(trade => trade.Id)
                          .ToImmutableList()
        );

    private readonly Dictionary<string, ImmutableList<IAssetDatedEvent>> _tradeAndCorporateActionListDict = BuildTaxEventsDictionary(tradeList, corporateActionList, shareIdentityRegistry);

    // Dependency tree: ticker -> set of tickers that must be processed first
    private readonly Dictionary<string, HashSet<string>> _takeoverDependencies = BuildDependencyTree(corporateActionList, shareIdentityRegistry);

    /// <summary>
    /// Builds the dictionary of tax events grouped by asset name.
    /// TakeoverCorporateActions are added to BOTH old company and acquiring company groups.
    /// Corporate actions are processed at the start of their EffectiveDate (midnight).
    /// Corporate action tickers resolve through the share identity registry so an action recorded under any ticker
    /// variation is applied to the group holding the trades of that share.
    /// </summary>
    private static Dictionary<string, ImmutableList<IAssetDatedEvent>> BuildTaxEventsDictionary(
        IEnumerable<T> tradeList,
        IEnumerable<CorporateAction> corporateActionList,
        ShareIdentityRegistry? shareIdentityRegistry)
    {
        var mutableDict = tradeList.Cast<IAssetDatedEvent>()
            .GroupBy(e => e.AssetName)
            .ToDictionary(
                group => group.Key,
                group => group.ToList()
            );

        // Add corporate actions to each relevant ticker list
        foreach (var action in corporateActionList)
        {
            foreach (var ticker in action.CompanyTickersInProcessingOrder.Select(ticker => GetCanonicalTicker(action, ticker, shareIdentityRegistry)).Distinct(StringComparer.Ordinal))
            {
                if (mutableDict.TryGetValue(ticker, out var existingList))
                {
                    existingList.Add(action);
                }
                else
                {
                    mutableDict[ticker] = [action];
                }
            }
        }

        return mutableDict.ToDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value
                .OrderBy(GetProcessingDateTime)
                // Trades are inserted before corporate actions, so without this a midnight-dated trade would be processed
                // before an action taking effect at the start of that day.
                .ThenBy(taxEvent => taxEvent is CorporateAction { TakesEffectAtStartOfDay: true } ? 0 : 1)
                .ToImmutableList()
        );
    }

    private static DateTime GetProcessingDateTime(IAssetDatedEvent taxEvent) => taxEvent switch
    {
        CorporateAction corporateAction =>
            DateTime.SpecifyKind(corporateAction.EffectiveDate.ToDateTime(TimeOnly.MinValue), corporateAction.Date.Kind),
        _ => taxEvent.Date
    };

    /// <summary>
    /// Builds dependency tree for corporate actions.
    /// Later tickers depend on earlier tickers in the processing order list.
    /// </summary>
    private static Dictionary<string, HashSet<string>> BuildDependencyTree(IEnumerable<CorporateAction> corporateActionList, ShareIdentityRegistry? shareIdentityRegistry)
    {

        var deps = new Dictionary<string, HashSet<string>>();

        foreach (var action in corporateActionList)
        {
            // Distinct for the same reason as BuildTaxEventsDictionary: two tickers of one action can canonicalise
            // to the same name (a manual link between the old and new company, or exchange suffix variations).
            // Without this the action would make that name depend on itself, which reads as a circular dependency
            // and aborts the whole calculation.
            IReadOnlyList<string> tickers = [.. action.CompanyTickersInProcessingOrder
                .Select(ticker => GetCanonicalTicker(action, ticker, shareIdentityRegistry))
                .Distinct(StringComparer.Ordinal)];
            for (int i = 0; i < tickers.Count - 1; i++)
            {
                string dependency = tickers[i];
                for (int j = i + 1; j < tickers.Count; j++)
                {
                    string dependent = tickers[j];
                    if (!deps.TryGetValue(dependent, out var set))
                    {
                        set = new HashSet<string>();
                        deps[dependent] = set;
                    }
                    set.Add(dependency);
                }
            }
        }

        return deps;
    }

    /// <summary>
    /// return an ImmutableList of trades sorted by date with the given asset name
    /// </summary>
    /// <param name="AssetName">Ticket name of the trade list you want to access</param>
    /// <returns></returns>
    public ImmutableList<T> this[string AssetName]
    {
        get
        {
            if (_tradeListDict.TryGetValue(GetCanonicalTicker(AssetName, shareIdentityRegistry), out ImmutableList<T>? value))
            {
                return value;
            }
            else return [];
        }
    }

    private static string GetCanonicalTicker(string ticker, ShareIdentityRegistry? shareIdentityRegistry) =>
        shareIdentityRegistry?.GetCanonicalTicker(ticker) ?? ticker;

    /// <summary>
    /// The group a corporate action ticker belongs to. The action's own asset uses the identity the registry resolved
    /// for the action, which prefers the action's ISIN: a ticker recycled by an unrelated company is shared by two
    /// identities and a lookup by ticker alone returns whichever claimed it last, e.g. sending excess reportable
    /// income for the delisted fund to the pool of the fund that later reused its ticker.
    /// </summary>
    private static string GetCanonicalTicker(CorporateAction action, string ticker, ShareIdentityRegistry? shareIdentityRegistry) =>
        shareIdentityRegistry is not null && action.ShareIdentity is not null && ticker == action.AssetName
            ? action.CanonicalAssetName
            : GetCanonicalTicker(ticker, shareIdentityRegistry);

    /// <summary>
    /// return all ImmutableLists of trades sorted by date
    /// </summary>
    public IEnumerable<ImmutableList<T>> GetAllTradesGroupedAndSorted()
    {
        foreach (var key in _tradeListDict.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            yield return _tradeListDict[key];
        }
    }

    /// <summary>
    /// return all ImmutableLists of trades plus corporate actions sorted by date
    /// Processes assets in topological order respecting takeover dependencies
    /// Returns a tuple of (AssetName, Events) because the events themselves might belong to a different asset (e.g. Takeover)
    /// </summary>
    public IEnumerable<(string AssetName, ImmutableList<IAssetDatedEvent> Events)> GetAllTaxEventsGroupedAndSorted()
    {
        // Use a sorted list for deterministic iteration
        var allAssets = _tradeAndCorporateActionListDict.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        var processed = new HashSet<string>();
        var result = new List<string>();

        void ProcessAsset(string asset, HashSet<string> visiting)
        {
            if (processed.Contains(asset)) return;

            if (visiting.Contains(asset))
                throw new InvalidOperationException($"Circular takeover dependency detected for {asset}");

            visiting.Add(asset);

            // Process dependencies first (old companies before new company)
            if (_takeoverDependencies.TryGetValue(asset, out var deps))
            {
                // Sort dependencies for deterministic order
                foreach (var dep in deps.Where(allAssets.Contains).OrderBy(k => k, StringComparer.Ordinal))
                {
                    ProcessAsset(dep, visiting);
                }
            }

            visiting.Remove(asset);
            processed.Add(asset);
            result.Add(asset);
        }

        // Process all assets in topological order
        foreach (var asset in allAssets)
        {
            ProcessAsset(asset, new HashSet<string>());
        }

        // Yield results in dependency-respecting order
        foreach (var asset in result)
        {
            yield return (asset, _tradeAndCorporateActionListDict[asset]);
        }
    }
}
