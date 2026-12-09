using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;

namespace InvestmentTaxCalculator.Services;

/// <summary>
/// Builds and holds the <see cref="ShareIdentity"/> of every imported share, so tax events are matched by share
/// instead of by exact ticker string. The shares are worked out from the events in one pass, so the result does not
/// depend on the order the events were imported in:
/// <list type="number">
/// <item>Every ISIN is a share. All tickers recorded with that ISIN (renames, exchange suffixes) belong to it.</item>
/// <item>A ticker only ever recorded without an ISIN is a share of its own.</item>
/// <item>Manual links (<see cref="LinkShares"/>) join shares, e.g. the old and new ISIN of a Newco insertion. The
/// same ticker with a new ISIN is never joined automatically: it is produced both by a re-issue of the same share and
/// by an unrelated company being given a recycled ticker, and the data cannot tell the two apart.</item>
/// <item>An event without an ISIN belongs to the share whose ISIN events used its ticker (the exact ticker, else the
/// same ticker without an exchange suffix). When that is more than one share nothing is guessed: the event is listed
/// in <see cref="UnresolvedEvents"/> until the user chooses its share, which fills in its ISIN.</item>
/// </list>
/// The name a share is shown and pooled under (<see cref="ShareIdentity.UniqueTicker"/>) is derived from the data
/// and changes with it, so it is only used for display and lookups, never stored on an event.
/// </summary>
public class ShareIdentityRegistry
{
    private readonly List<ShareIdentity> _identities = [];
    private readonly Dictionary<string, ShareIdentity> _identityByIsin = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ShareIdentity> _identityByName = new(StringComparer.Ordinal);
    private readonly List<ShareIdentityLink> _manualLinks = [];
    private readonly List<UnresolvedShareEvent> _unresolvedEvents = [];
    private List<TaxEvent> _events = [];

    public IReadOnlyList<ShareIdentity> Identities => _identities;

    /// <summary>
    /// User declared links between share references (ticker or ISIN), kept so they can be exported and re-imported.
    /// </summary>
    public IReadOnlyList<ShareIdentityLink> ManualLinks => _manualLinks;

    /// <summary>
    /// Events without an ISIN whose ticker was used by more than one share. They have no share identity until the
    /// user chooses one with <see cref="ChooseShares"/>, and the tax calculation refuses to run while any remain.
    /// </summary>
    public IReadOnlyList<UnresolvedShareEvent> UnresolvedEvents => _unresolvedEvents;

    public event Action? OnChange;

    /// <summary>
    /// Rebuild the share identities from the given tax events and attach the resolved identity to each event.
    /// Call whenever the set of imported tax events changes. Manual links are kept and re-applied.
    /// </summary>
    public void RegisterEvents(IEnumerable<TaxEvent> taxEvents)
    {
        _events = [.. taxEvents];
        Build();
        OnChange?.Invoke();
    }

    /// <summary>
    /// Whether the event describes a share whose identity should be tracked. Derivatives are excluded:
    /// share identity models renames, Newco insertions and exchange suffix variations, none of which apply to a
    /// contract, and in broker exports an option's ISIN identifies the UNDERLYING share rather than the contract.
    /// Registering them merges every option series on a share with each other and with the share itself into a
    /// single identity, so they report under one name and share one Section 104 pool. Futures are excluded for the
    /// same reason; their long and short positions are kept apart by position type, not by name.
    /// Without an identity these events fall back to exact asset name matching, the correct rule for a contract.
    /// </summary>
    private static bool IsShareEvent(TaxEvent taxEvent) =>
        taxEvent is not (OptionTrade or FutureContractTrade or CashSettlement);

    private static bool HasIsin(TaxEvent taxEvent) => !string.IsNullOrEmpty(taxEvent.Isin);

    private void Build()
    {
        _identities.Clear();
        _identityByIsin.Clear();
        _identityByName.Clear();
        _unresolvedEvents.Clear();
        List<TaxEvent> shareEvents = [];
        foreach (TaxEvent taxEvent in _events)
        {
            // Cleared rather than left alone, so no identity from an earlier registration survives.
            taxEvent.ShareIdentity = null;
            if (IsShareEvent(taxEvent) && !string.IsNullOrEmpty(taxEvent.AssetName)) shareEvents.Add(taxEvent);
        }

        // 1. Every ISIN is a share. Remember which ISINs each ticker was recorded with.
        Dictionary<string, HashSet<string>> isinsByTicker = new(StringComparer.Ordinal);
        foreach (TaxEvent taxEvent in shareEvents.Where(HasIsin))
        {
            if (!_identityByIsin.ContainsKey(taxEvent.Isin))
            {
                ShareIdentity identity = CreateIdentity(taxEvent.AssetName);
                identity.AddIsin(taxEvent.Isin);
                _identityByIsin[taxEvent.Isin] = identity;
            }
            if (!isinsByTicker.TryGetValue(taxEvent.AssetName, out HashSet<string>? isins))
            {
                isins = new(StringComparer.Ordinal);
                isinsByTicker[taxEvent.AssetName] = isins;
            }
            isins.Add(taxEvent.Isin);
        }

        // 2. A ticker never recorded with an ISIN is a share of its own.
        Dictionary<string, ShareIdentity> identityByTickerOnly = new(StringComparer.Ordinal);
        foreach (TaxEvent taxEvent in shareEvents.Where(taxEvent => !HasIsin(taxEvent)))
        {
            if (FindIsins(taxEvent.AssetName, isinsByTicker).Count == 0 && !identityByTickerOnly.ContainsKey(taxEvent.AssetName))
            {
                identityByTickerOnly[taxEvent.AssetName] = CreateIdentity(taxEvent.AssetName);
            }
        }

        // 3. Manual links join shares.
        foreach (ShareIdentityLink link in _manualLinks)
        {
            ShareIdentity? identity = ResolveLinkReference(link.Reference, isinsByTicker, identityByTickerOnly);
            ShareIdentity? linkedIdentity = ResolveLinkReference(link.LinkedReference, isinsByTicker, identityByTickerOnly);
            if (identity is null || linkedIdentity is null || ReferenceEquals(identity, linkedIdentity)) continue;
            Merge(identity, linkedIdentity, identityByTickerOnly);
        }

        // 4. Attach each event to its share.
        foreach (TaxEvent taxEvent in shareEvents)
        {
            ShareIdentity? identity;
            if (HasIsin(taxEvent))
            {
                identity = _identityByIsin[taxEvent.Isin];
            }
            else
            {
                List<ShareIdentity> candidates = [.. FindIsins(taxEvent.AssetName, isinsByTicker)
                    .Select(isin => _identityByIsin[isin])
                    .Distinct()];
                identity = candidates.Count switch
                {
                    0 => identityByTickerOnly[taxEvent.AssetName],
                    1 => candidates[0],
                    _ => null
                };
                if (identity is null)
                {
                    _unresolvedEvents.Add(new UnresolvedShareEvent(taxEvent, candidates));
                    continue;
                }
            }
            taxEvent.ShareIdentity = identity;
            identity.RecordObservation(taxEvent.AssetName, taxEvent.Isin, taxEvent.Date);
            if (taxEvent is Trade { AssetType: AssetCategoryType.STOCK or AssetCategoryType.FUND } trade)
            {
                identity.AddFullName(GetFullName(trade), taxEvent.Date);
            }
        }

        IndexNames();
    }

    /// <summary>
    /// The ISINs recorded with the ticker, or else with the same ticker without its exchange suffix (IBKR reports one
    /// share bought on two exchanges as e.g. "VWRLl" and "VWRLm", and other brokers or a manual entry as "VWRL").
    /// </summary>
    private static HashSet<string> FindIsins(string ticker, Dictionary<string, HashSet<string>> isinsByTicker)
    {
        if (isinsByTicker.TryGetValue(ticker, out HashSet<string>? isins)) return isins;
        string baseSymbol = ShareIdentity.StripExchangeSuffix(ticker);
        if (string.IsNullOrEmpty(baseSymbol)) return [];
        return [.. isinsByTicker
            .Where(pair => ShareIdentity.StripExchangeSuffix(pair.Key) == baseSymbol)
            .SelectMany(pair => pair.Value)];
    }

    /// <summary>
    /// A link reference is an ISIN, or a ticker of exactly one share (as recorded or without exchange suffix).
    /// </summary>
    private ShareIdentity? ResolveLinkReference(string reference, Dictionary<string, HashSet<string>> isinsByTicker,
        Dictionary<string, ShareIdentity> identityByTickerOnly)
    {
        if (_identityByIsin.TryGetValue(reference, out ShareIdentity? byIsin)) return byIsin;
        if (identityByTickerOnly.TryGetValue(reference, out ShareIdentity? byTicker)) return byTicker;
        List<ShareIdentity> matches = [.. FindIsins(reference, isinsByTicker).Select(isin => _identityByIsin[isin]).Distinct()];
        return matches.Count == 1 ? matches[0] : null;
    }

    private ShareIdentity CreateIdentity(string ticker)
    {
        ShareIdentity identity = new(ticker);
        _identities.Add(identity);
        return identity;
    }

    private void Merge(ShareIdentity keep, ShareIdentity absorbed, Dictionary<string, ShareIdentity> identityByTickerOnly)
    {
        keep.MergeFrom(absorbed);
        _identities.Remove(absorbed);
        foreach (string isin in absorbed.Isins) _identityByIsin[isin] = keep;
        foreach (string ticker in identityByTickerOnly.Where(pair => ReferenceEquals(pair.Value, absorbed)).Select(pair => pair.Key).ToList())
        {
            identityByTickerOnly[ticker] = keep;
        }
    }

    /// <summary>
    /// Give every identity a name that is unique across the registry, then index the names for lookups.
    ///
    /// Two identities share a primary ticker whenever a ticker was recycled by an unrelated company. Everything
    /// downstream (Section 104 pool keys, trade grouping) keys on that name, so leaving it ambiguous would pool two
    /// unrelated shares. Clashing identities are therefore told apart by their current ISIN, e.g. "RCY (GB00RCYNEW02)".
    ///
    /// Lookups by name find a share by that unique name, by a ticker only one share used, or by its primary ticker
    /// (which can be a base symbol never traded, e.g. "CWR" for "CWRl" + "CWRm") unless that is another share's ticker.
    /// A ticker used by more than one share finds none.
    /// </summary>
    private void IndexNames()
    {
        foreach (ShareIdentity identity in _identities)
        {
            identity.SetUniqueSuffix(string.Empty);
        }
        foreach (IGrouping<string, ShareIdentity> clashingIdentities in _identities.GroupBy(identity => identity.PrimaryTicker)
                                                                                  .Where(group => group.Count() > 1))
        {
            int ordinal = 0;
            foreach (ShareIdentity identity in clashingIdentities)
            {
                ordinal++;
                identity.SetUniqueSuffix(GetCurrentIsin(identity) ?? $"#{ordinal}");
            }
        }
        foreach (ShareIdentity identity in _identities)
        {
            _identityByName[identity.UniqueTicker] = identity;
        }
        foreach (IGrouping<string, ShareIdentity> tickerOwners in _identities
                     .SelectMany(identity => identity.Tickers.Select(ticker => (Ticker: ticker, Identity: identity)))
                     .GroupBy(pair => pair.Ticker, pair => pair.Identity))
        {
            if (tickerOwners.Distinct().Count() == 1) _identityByName.TryAdd(tickerOwners.Key, tickerOwners.First());
        }
        HashSet<string> allTickers = [.. _identities.SelectMany(identity => identity.Tickers)];
        foreach (ShareIdentity identity in _identities.Where(identity => !allTickers.Contains(identity.PrimaryTicker)))
        {
            _identityByName.TryAdd(identity.PrimaryTicker, identity);
        }
    }

    /// <summary>
    /// The identity found by the given ticker or name, or null if unknown or ambiguous.
    /// </summary>
    public ShareIdentity? ResolveByTicker(string ticker)
    {
        if (string.IsNullOrEmpty(ticker)) return null;
        return _identityByName.GetValueOrDefault(ticker);
    }

    /// <summary>
    /// The identity holding the given ticker, name or ISIN, or null if unknown. A reference no identity holds
    /// directly falls back to an exchange suffix insensitive match: users refer to a share by its base symbol (e.g.
    /// "SDLF") while the imported data may only carry a suffixed variation (e.g. "SDLFl"). Only an unambiguous match
    /// counts.
    /// </summary>
    public ShareIdentity? Resolve(string tickerOrIsin)
    {
        if (string.IsNullOrEmpty(tickerOrIsin)) return null;
        return ResolveByTicker(tickerOrIsin)
            ?? _identityByIsin.GetValueOrDefault(tickerOrIsin)
            ?? ResolveByBaseSymbol(tickerOrIsin);
    }

    private ShareIdentity? ResolveByBaseSymbol(string baseSymbol)
    {
        List<ShareIdentity> matches = [.. _identities
            .Where(identity => identity.Tickers.Any(ticker => ShareIdentity.StripExchangeSuffix(ticker) == baseSymbol))];
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>
    /// The single name all variations of a ticker resolve to, used as grouping key and display name.
    /// Unique across shares, so a ticker recycled by an unrelated company does not resolve to the same name as the
    /// original holder of that ticker. An unknown or ambiguous ticker resolves to itself.
    /// </summary>
    public string GetCanonicalTicker(string ticker) => ResolveByTicker(ticker)?.UniqueTicker ?? ticker;

    /// <summary>
    /// Whether two tickers refer to the same share. Tickers unknown to the registry only match themselves.
    /// </summary>
    public bool IsSameShare(string ticker1, string ticker2)
    {
        ShareIdentity? identity1 = ResolveByTicker(ticker1);
        ShareIdentity? identity2 = ResolveByTicker(ticker2);
        if (identity1 is not null && identity2 is not null) return ReferenceEquals(identity1, identity2);
        if (identity1 is not null) return identity1.MatchesTicker(ticker2);
        if (identity2 is not null) return identity2.MatchesTicker(ticker1);
        return string.Equals(ticker1, ticker2, StringComparison.Ordinal);
    }

    /// <summary>
    /// The ticker and ISIN the share was recorded with at the given date, to store on a new entry for that share:
    /// the latest event with an ISIN on or before the date, else the share's earliest event with an ISIN, else (a
    /// share only ever recorded without an ISIN) its latest ticker on or before the date with no ISIN.
    /// </summary>
    public ShareReference GetReferenceAt(ShareIdentity identity, DateTime date)
    {
        List<TaxEvent> events = [.. _events.Where(taxEvent => ReferenceEquals(taxEvent.ShareIdentity, identity)).OrderBy(taxEvent => taxEvent.Date)];
        TaxEvent? withIsin = events.LastOrDefault(taxEvent => HasIsin(taxEvent) && taxEvent.Date <= date) ?? events.FirstOrDefault(HasIsin);
        if (withIsin is not null) return new ShareReference(withIsin.AssetName, withIsin.Isin);
        TaxEvent? latest = events.LastOrDefault(taxEvent => taxEvent.Date <= date) ?? events.FirstOrDefault();
        return new ShareReference(latest?.AssetName ?? identity.PrimaryTicker, string.Empty);
    }

    /// <summary>
    /// The share to offer first for an unresolved event: of the shares whose ISIN events used its ticker, the one
    /// that most recently started using it on or before the event's date. Null when none had started by then.
    /// </summary>
    public ShareIdentity? SuggestShare(UnresolvedShareEvent unresolvedEvent)
    {
        string baseSymbol = ShareIdentity.StripExchangeSuffix(unresolvedEvent.Event.AssetName);
        DateTime date = unresolvedEvent.Event.Date;
        return unresolvedEvent.Candidates
            .Select(candidate => (Candidate: candidate, FirstSeen: _events
                .Where(taxEvent => ReferenceEquals(taxEvent.ShareIdentity, candidate) && HasIsin(taxEvent) &&
                                   ShareIdentity.StripExchangeSuffix(taxEvent.AssetName) == baseSymbol)
                .Select(taxEvent => (DateTime?)taxEvent.Date)
                .Min()))
            .Where(pair => pair.FirstSeen <= date)
            .OrderByDescending(pair => pair.FirstSeen)
            .Select(pair => pair.Candidate)
            .FirstOrDefault();
    }

    /// <summary>
    /// Record the user's choice of share for events without an ISIN, by filling in the ISIN the chosen share was
    /// recorded with at the event's date, then rebuild the identities.
    /// </summary>
    public void ChooseShares(IEnumerable<(TaxEvent Event, ShareIdentity Share)> choices)
    {
        foreach ((TaxEvent taxEvent, ShareIdentity share) in choices)
        {
            taxEvent.Isin = GetReferenceAt(share, taxEvent.Date).Isin;
        }
        Build();
        OnChange?.Invoke();
    }

    /// <summary>
    /// Record that two share references (each a ticker or an ISIN) refer to the same share, e.g. the old and the
    /// new company of a Newco insertion where both ticker and ISIN changed. The link is persisted with exported
    /// data and applied on every registration.
    /// </summary>
    public void LinkShares(string reference, string linkedReference)
    {
        if (string.IsNullOrWhiteSpace(reference) || string.IsNullOrWhiteSpace(linkedReference)) return;
        reference = reference.Trim();
        linkedReference = linkedReference.Trim();
        if (reference == linkedReference) return;
        if (_manualLinks.Exists(link => IsSameLink(link, reference, linkedReference))) return;
        _manualLinks.Add(new ShareIdentityLink(reference, linkedReference));
        Build();
        OnChange?.Invoke();
    }

    /// <summary>
    /// A reference to store in a manual link for the share: its current ISIN, or for a share without an ISIN its
    /// primary ticker. Never the display name, which changes with the data.
    /// </summary>
    public static string GetLinkReference(ShareIdentity identity) => GetCurrentIsin(identity) ?? identity.PrimaryTicker;

    public void RemoveLink(ShareIdentityLink linkToRemove)
    {
        _manualLinks.Remove(linkToRemove);
        Build();
        OnChange?.Invoke();
    }

    /// <summary>
    /// Load persisted manual links (e.g. from an imported data file) without discarding existing ones.
    /// </summary>
    public void ImportManualLinks(IEnumerable<ShareIdentityLink> links)
    {
        foreach (ShareIdentityLink link in links)
        {
            if (string.IsNullOrWhiteSpace(link.Reference) || string.IsNullOrWhiteSpace(link.LinkedReference)) continue;
            if (_manualLinks.Exists(existing => IsSameLink(existing, link.Reference, link.LinkedReference))) continue;
            _manualLinks.Add(link);
        }
    }

    public void Clear()
    {
        _events = [];
        _manualLinks.Clear();
        Build();
        OnChange?.Invoke();
    }

    private static bool IsSameLink(ShareIdentityLink link, string reference, string linkedReference) =>
        (link.Reference == reference && link.LinkedReference == linkedReference) ||
        (link.Reference == linkedReference && link.LinkedReference == reference);

    /// <summary>
    /// The most recently seen ISIN of the identity, i.e. the one in force after any Newco insertion, or null when
    /// the identity has no ISIN at all.
    /// </summary>
    private static string? GetCurrentIsin(ShareIdentity identity) =>
        identity.Isins.OrderByDescending(isin => identity.GetIsinLastSeen(isin) ?? DateTime.MinValue).FirstOrDefault();

    /// <summary>
    /// The description of a stock/fund trade holds the full company name in broker exports (e.g. IBKR).
    /// Trade descriptions can gain appended trade event lines after calculation, only the first line is the name.
    /// </summary>
    private static string GetFullName(Trade trade)
    {
        string description = trade.Description;
        if (string.IsNullOrWhiteSpace(description)) return string.Empty;
        int lineBreak = description.IndexOfAny(['\r', '\n']);
        return (lineBreak >= 0 ? description[..lineBreak] : description).Trim();
    }
}

/// <summary>
/// An event without an ISIN whose ticker was used by more than one share, and the shares it may belong to.
/// </summary>
public record UnresolvedShareEvent(TaxEvent Event, IReadOnlyList<ShareIdentity> Candidates);

/// <summary>
/// A ticker and ISIN (empty when unknown) as recorded on a tax event.
/// </summary>
public record ShareReference(string Ticker, string Isin);
