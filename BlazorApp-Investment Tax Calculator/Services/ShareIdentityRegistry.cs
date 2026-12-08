using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;

using System.Text.RegularExpressions;

namespace InvestmentTaxCalculator.Services;

/// <summary>
/// Builds and holds the <see cref="ShareIdentity"/> of every imported share so that tax events can be matched by
/// share identity instead of by exact ticker string. Events sharing an ISIN are recognised as the same share even
/// when the ticker differs (rename, exchange suffix). A ticker match alone only joins two shares automatically when
/// there is no conflicting ISIN evidence (e.g. one of the events carries no ISIN, such as a stock split). A ticker
/// carrying a genuinely new ISIN is NOT auto-joined to whatever currently owns that ticker: the same ticker/new-ISIN
/// pattern is produced both by a legitimate re-issue (same company, new ISIN) and by an unrelated company later
/// being assigned a ticker recycled from a delisted one, and the two cannot be told apart from the data alone. Such
/// cases, like a Newco insertion where both ticker and ISIN change, require a manual link via <see cref="LinkShares"/>.
/// </summary>
public class ShareIdentityRegistry
{
    private readonly List<ShareIdentity> _identities = [];
    private readonly Dictionary<string, ShareIdentity> _identityByTicker = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ShareIdentity> _identityByIsin = new(StringComparer.Ordinal);
    private readonly List<ShareIdentityLink> _manualLinks = [];

    public IReadOnlyList<ShareIdentity> Identities => _identities;

    /// <summary>
    /// User declared links between share references (ticker or ISIN), kept so they can be exported and re-imported.
    /// </summary>
    public IReadOnlyList<ShareIdentityLink> ManualLinks => _manualLinks;

    public event Action? OnChange;

    /// <summary>
    /// Increases whenever the identities are rebuilt or the manual links change. Identity objects are replaced on
    /// each rebuild, so anything holding on to them can tell when to look them up again.
    /// </summary>
    public int Version { get; private set; }

    private void Changed()
    {
        Version++;
        OnChange?.Invoke();
    }

    /// <summary>
    /// Rebuild the share identities from the given tax events and attach the resolved identity to each event.
    /// Call whenever the set of imported tax events changes. Manual links are kept and re-applied.
    /// </summary>
    public void RegisterEvents(IEnumerable<TaxEvent> taxEvents)
    {
        List<TaxEvent> taxEventList = taxEvents as List<TaxEvent> ?? [.. taxEvents];
        _identities.Clear();
        _identityByTicker.Clear();
        _identityByIsin.Clear();
        List<TaxEvent> referenceEvents = [];
        foreach (TaxEvent taxEvent in taxEventList.Where(IsShareEvent))
        {
            if (IsReferenceToShare(taxEvent))
            {
                referenceEvents.Add(taxEvent);
                continue;
            }
            RegisterSingleEvent(taxEvent);
        }
        ApplyManualLinks();
        IndexUniqueTickers();
        if (referenceEvents.Count > 0)
        {
            foreach (TaxEvent taxEvent in referenceEvents)
            {
                RegisterReferenceEvent(taxEvent);
            }
            // A reference that matched no share created an identity of its own, which can clash with an existing
            // name or be the target of a manual link.
            ApplyManualLinks();
            IndexUniqueTickers();
        }
        foreach (TaxEvent taxEvent in taxEventList)
        {
            // Derivatives are explicitly cleared rather than left alone: resolving one would find the underlying
            // share by ISIN, and a stale identity from an earlier registration must not survive.
            taxEvent.ShareIdentity = IsShareEvent(taxEvent) ? ResolveForEvent(taxEvent) : null;
        }
        Changed();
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
    public static bool IsShareEvent(TaxEvent taxEvent) =>
        taxEvent is not (OptionTrade or FutureContractTrade or CashSettlement);

    /// <summary>
    /// Resolve the identity for a specific event, preferring its own ISIN (a reliable unique identifier) over the
    /// ticker when both are known and point to different identities, e.g. when the ticker has been reused by an
    /// unrelated share and only a ticker lookup would otherwise pick the wrong one.
    /// </summary>
    private ShareIdentity? ResolveForEvent(TaxEvent taxEvent)
    {
        if (!string.IsNullOrEmpty(taxEvent.Isin) && _identityByIsin.TryGetValue(taxEvent.Isin, out ShareIdentity? byIsin))
        {
            return byIsin;
        }
        return ResolveByTicker(taxEvent.AssetName);
    }

    /// <summary>
    /// The identity holding the given ticker (any recorded variation or the primary ticker), or null if unknown.
    /// </summary>
    public ShareIdentity? ResolveByTicker(string ticker)
    {
        if (string.IsNullOrEmpty(ticker)) return null;
        return _identityByTicker.GetValueOrDefault(ticker);
    }

    /// <summary>
    /// The identity holding the given ticker or ISIN, or null if unknown. A reference no identity holds directly
    /// falls back to an exchange suffix insensitive match: users refer to a share by its base symbol (e.g. "SDLF")
    /// while the imported data may only ever carry a suffixed variation (e.g. "SDLFl"), and a manual link typed
    /// with the base symbol must still find that share. Only an unambiguous match counts - null when the base
    /// symbol belongs to more than one share. A name discriminated by ISIN, e.g. "RCY (GB00RCYNEW02)", is also
    /// found by its ISIN (see <see cref="ResolveByUniqueName"/>).
    /// </summary>
    public ShareIdentity? Resolve(string tickerOrIsin)
    {
        if (string.IsNullOrEmpty(tickerOrIsin)) return null;
        return _identityByTicker.GetValueOrDefault(tickerOrIsin)
            ?? _identityByIsin.GetValueOrDefault(tickerOrIsin)
            ?? ResolveByUniqueName(tickerOrIsin)
            ?? ResolveByBaseSymbol(tickerOrIsin);
    }

    private static readonly Regex UniqueNamePattern = new(@"^(?<ticker>.+) \((?<isin>[^()]+)\)$", RegexOptions.Compiled);

    /// <summary>
    /// The share a name like "FERG (JE00BJVNSS43)" refers to: the share with that ISIN, if it traded under that
    /// ticker or under an exchange suffixed variation of it ("ABC (I)" for a share seen as "ABCl" and "ABCm", even
    /// after a later trade under another ticker changed the name it is shown under). The share identity page offers
    /// such names when two shares clash on a ticker, e.g. for the very case a manual link is for, a new ISIN under
    /// the same ticker. The names are only indexed after manual links are applied, so when the identities are
    /// rebuilt, a link saved under them must be resolved by the ISIN.
    /// </summary>
    private ShareIdentity? ResolveByUniqueName(string name)
    {
        Match match = UniqueNamePattern.Match(name);
        if (!match.Success) return null;
        ShareIdentity? identity = _identityByIsin.GetValueOrDefault(match.Groups["isin"].Value);
        string ticker = match.Groups["ticker"].Value;
        bool tradedUnderTicker = identity is not null && (identity.MatchesTicker(ticker) ||
            identity.Tickers.Any(observed => ShareIdentity.StripExchangeSuffix(observed) == ticker));
        return tradedUnderTicker ? identity : null;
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
    /// original holder of that ticker. An unknown ticker resolves to itself.
    /// </summary>
    public string GetCanonicalTicker(string ticker) => ResolveByTicker(ticker)?.UniqueTicker ?? ticker;

    /// <summary>
    /// Every share seen trading under <paramref name="ticker"/>. More than one when an unrelated company was later
    /// assigned a recycled ticker: the ticker alone then cannot tell which share an event refers to.
    /// Display names (synthetic base symbols, discriminated names) and aliases are not tickers and match nothing.
    /// </summary>
    public IReadOnlyList<ShareIdentity> GetSharesTradedAs(string ticker) =>
        string.IsNullOrEmpty(ticker) ? [] : [.. _identities.Where(identity => identity.Tickers.Contains(ticker))];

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
    /// Record that two share references (each a ticker or an ISIN) refer to the same share, e.g. the old and the
    /// new company of a Newco insertion where both ticker and ISIN changed. The link is persisted with exported
    /// data and re-applied on every registration.
    /// </summary>
    public void LinkShares(string reference, string linkedReference)
    {
        if (string.IsNullOrWhiteSpace(reference) || string.IsNullOrWhiteSpace(linkedReference)) return;
        reference = reference.Trim();
        linkedReference = linkedReference.Trim();
        if (reference == linkedReference) return;
        if (_manualLinks.Exists(link => IsSameLink(link, reference, linkedReference))) return;
        _manualLinks.Add(new ShareIdentityLink(reference, linkedReference));
        ApplyManualLinks();
        IndexUniqueTickers();
        Changed();
    }

    /// <summary>
    /// Remove a previously added manual link. Takes effect for matching after the next <see cref="RegisterEvents"/>.
    /// </summary>
    public void RemoveLink(ShareIdentityLink linkToRemove)
    {
        _manualLinks.Remove(linkToRemove);
        Changed();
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
        _identities.Clear();
        _identityByTicker.Clear();
        _identityByIsin.Clear();
        _manualLinks.Clear();
        Changed();
    }

    private static bool IsSameLink(ShareIdentityLink link, string reference, string linkedReference) =>
        (link.Reference == reference && link.LinkedReference == linkedReference) ||
        (link.Reference == linkedReference && link.LinkedReference == reference);

    /// <summary>
    /// Whether the event only refers to a share held elsewhere in the data rather than being evidence of the ticker
    /// and ISIN the share traded under on that date. Such events are resolved once every observation is registered:
    /// <list type="bullet">
    /// <item>Excess reportable income, its income entry and fund equalisation are entered by the user against a
    /// holding, under the name the app shows the pool by. That name may be a synthetic base symbol ("VWRL" for
    /// "VWRLl" + "VWRLm") or a discriminated recycled ticker ("RCY (GB00RCYNEW02)") that never traded, and the date
    /// is the fund distribution date: recording them as observations would rename the pool (an ERI under a fund's
    /// old ticker making the old ticker current again) or, without an ISIN, create a separate empty identity that
    /// takes the adjustment away from the real pool.</item>
    /// <item>Any other event without an ISIN whose ticker has not been seen yet, e.g. a manually entered stock split
    /// recorded under the displayed pool name.</item>
    /// </list>
    /// A trade is never a reference: its ticker is what the share traded under. A synthetic display name can be the
    /// real ticker of an unrelated company (an ISIN-less trade in "ABC" while another share trades as "ABCl" and
    /// "ABCm"), and resolving the trade through that name would pool the two companies together.
    /// </summary>
    private bool IsReferenceToShare(TaxEvent taxEvent) =>
        IsUserEnteredFundIncomeEvent(taxEvent) ||
        (taxEvent is not Trade && string.IsNullOrEmpty(taxEvent.Isin) && !_identityByTicker.ContainsKey(taxEvent.AssetName));

    /// <summary>
    /// The ticker and ISIN the share was held under on <paramref name="date"/>, taken from the broker data, for
    /// recording a user entered event (ERI, equalisation) against the share rather than against the name its pool is
    /// shown under. That name can be a synthetic base symbol ("VWRL" for "VWRLl" + "VWRLm") or a discriminated
    /// recycled ticker ("RCY (GB00RCYNEW02)"), and can change when more data is imported; the ISIN does not.
    /// The most recent trade or income event on or before the date is used, preferring events carrying an ISIN; when
    /// none is that early (e.g. a reporting period ending before the first purchase recorded), the earliest event.
    /// When that event has no ISIN, the ISIN is taken from the share's earliest event after the date that has one,
    /// so the entry still identifies the share if another share traded under the ticker.
    /// Membership is decided by the event data rather than by object identity, so it still holds after the registry
    /// has re-registered the events and replaced the identity objects. Null when no event belongs to the share.
    /// </summary>
    public static ShareReference? FindShareReferenceAt(ShareIdentity shareIdentity, IEnumerable<TaxEvent> taxEvents, DateTime date)
    {
        List<TaxEvent> shareEvents = [.. taxEvents
            .Where(taxEvent => (taxEvent is Trade or Dividend or InterestIncome) && IsShareEvent(taxEvent) && !IsUserEnteredFundIncomeEvent(taxEvent))
            .Where(taxEvent => string.IsNullOrEmpty(taxEvent.Isin)
                ? shareIdentity.Tickers.Contains(taxEvent.AssetName)
                : shareIdentity.MatchesIsin(taxEvent.Isin))];
        TaxEvent? reference = MostRecentOnOrBefore(shareEvents, date);
        if (reference is null) return null;
        string isin = string.IsNullOrEmpty(reference.Isin)
            ? shareEvents.Where(taxEvent => !string.IsNullOrEmpty(taxEvent.Isin)).MinBy(taxEvent => taxEvent.Date)?.Isin ?? string.Empty
            : reference.Isin;
        return new ShareReference(reference.AssetName, isin);
    }

    /// <summary>
    /// The latest event on or before <paramref name="date"/>, preferring events with an ISIN; when none is that
    /// early, the earliest event, again preferring events with an ISIN.
    /// </summary>
    private static TaxEvent? MostRecentOnOrBefore(List<TaxEvent> events, DateTime date)
    {
        List<TaxEvent> onOrBefore = [.. events.Where(taxEvent => taxEvent.Date <= date)];
        List<TaxEvent> withIsin = [.. events.Where(taxEvent => !string.IsNullOrEmpty(taxEvent.Isin))];
        return onOrBefore.Where(taxEvent => !string.IsNullOrEmpty(taxEvent.Isin)).MaxBy(taxEvent => taxEvent.Date)
            ?? onOrBefore.MaxBy(taxEvent => taxEvent.Date)
            ?? (withIsin.Count > 0 ? withIsin : events).MinBy(taxEvent => taxEvent.Date);
    }

    /// <summary>
    /// The ticker and ISIN to record a fund equalisation under, in order of preference:
    /// <list type="number">
    /// <item>The income event it reduces, when that event carries an ISIN: broker data for the very payment the
    /// equalisation is part of.</item>
    /// <item>Otherwise the ticker and ISIN the selected share was held under on the income event date
    /// (<see cref="FindShareReferenceAt"/>).</item>
    /// <item>Failing both, <paramref name="poolName"/> with no ISIN, which resolves by name only.</item>
    /// </list>
    /// </summary>
    public static ShareReference FindEqualisationShareReference(TaxEvent incomeEvent, ShareIdentity? selectedShare, IEnumerable<TaxEvent> taxEvents, string poolName)
    {
        if (!string.IsNullOrEmpty(incomeEvent.Isin) && !string.IsNullOrEmpty(incomeEvent.AssetName))
        {
            return new ShareReference(incomeEvent.AssetName, incomeEvent.Isin);
        }
        return (selectedShare is null ? null : FindShareReferenceAt(selectedShare, taxEvents, incomeEvent.Date))
            ?? new ShareReference(poolName, string.Empty);
    }

    private static bool IsUserEnteredFundIncomeEvent(TaxEvent taxEvent) => taxEvent is ExcessReportableIncome
        or FundEqualisation
        or Dividend { DividendType: DividendType.EXCESS_REPORTABLE_INCOME }
        or InterestIncome { InterestType: InterestType.EXCESSREPORTABLEINCOME };

    /// <summary>
    /// Attach an event deferred by <see cref="IsReferenceToShare"/> to the share it refers to, by its ISIN if known,
    /// otherwise by its ticker or any name the share is shown under. A name that is not one of the share's own
    /// tickers is kept as an alias so the event matches the share's pool. An event that refers to no known share,
    /// or that is an ordinary event naming a real ticker, is registered as an observation as usual.
    /// </summary>
    private void RegisterReferenceEvent(TaxEvent taxEvent)
    {
        string ticker = taxEvent.AssetName;
        if (string.IsNullOrEmpty(ticker)) return;
        ShareIdentity? identity = string.IsNullOrEmpty(taxEvent.Isin)
            ? Resolve(ticker)
            : _identityByIsin.GetValueOrDefault(taxEvent.Isin);
        if (identity is null || (!IsUserEnteredFundIncomeEvent(taxEvent) && identity.Tickers.Contains(ticker)))
        {
            RegisterSingleEvent(taxEvent);
            return;
        }
        // As for an observation, an ISIN carried under a ticker is evidence that a share known only by that ticker (no
        // ISIN recorded, e.g. ISIN-less manual trades) is the share with that ISIN. A share confirmed to a different
        // ISIN stays separate. Only a real ticker counts: a display name is not evidence of anything.
        if (!string.IsNullOrEmpty(taxEvent.Isin) &&
            _identityByTicker.TryGetValue(ticker, out ShareIdentity? tickerIdentity) &&
            !ReferenceEquals(tickerIdentity, identity) &&
            tickerIdentity.Tickers.Contains(ticker) &&
            CanJoinOnTickerAlone(tickerIdentity, taxEvent.Isin))
        {
            Merge(identity, tickerIdentity);
        }
        identity.AddAlias(ticker);
        _identityByTicker.TryAdd(ticker, identity);
    }

    private void RegisterSingleEvent(TaxEvent taxEvent)
    {
        string ticker = taxEvent.AssetName;
        if (string.IsNullOrEmpty(ticker)) return;
        string isin = taxEvent.Isin;
        ShareIdentity? tickerIdentity = _identityByTicker.GetValueOrDefault(ticker);
        ShareIdentity? isinIdentity = string.IsNullOrEmpty(isin) ? null : _identityByIsin.GetValueOrDefault(isin);
        ShareIdentity identity;
        if (isinIdentity is not null)
        {
            // The ISIN has been seen before: trust it over the ticker, even when the ticker currently belongs to a
            // different identity (e.g. a reused ticker), since ISINs reliably identify a single instrument.
            identity = isinIdentity;
            if (tickerIdentity is not null && !ReferenceEquals(tickerIdentity, isinIdentity) && CanJoinOnTickerAlone(tickerIdentity, isin))
            {
                Merge(isinIdentity, tickerIdentity);
            }
        }
        else if (tickerIdentity is not null && CanJoinOnTickerAlone(tickerIdentity, isin))
        {
            // Ticker matches and there is no conflicting ISIN evidence (no ISIN on this event, or the ticker's
            // identity has none recorded yet): safe to treat as the same share.
            identity = tickerIdentity;
        }
        else
        {
            // Either an unknown ticker, or a ticker whose identity already carries a different, confirmed ISIN:
            // don't assume it's the same share (it may be an unrelated company assigned a recycled ticker).
            // Kept as a separate identity unless the user links them explicitly via LinkShares.
            identity = CreateIdentity(ticker, taxEvent.Date);
        }
        identity.RecordObservation(ticker, isin, taxEvent.Date);
        // Only a best-effort fallback for events without an ISIN to key off: reflects whichever identity most
        // recently claimed this ticker, which can be ambiguous when the ticker is shared by two identities.
        _identityByTicker[ticker] = identity;
        if (!string.IsNullOrEmpty(isin))
        {
            _identityByIsin[isin] = identity;
        }
        if (taxEvent is Trade { AssetType: AssetCategoryType.STOCK or AssetCategoryType.FUND } trade)
        {
            identity.AddFullName(GetFullName(trade), taxEvent.Date);
        }
    }

    /// <summary>
    /// Whether it is safe to treat <paramref name="candidateIdentity"/> as the share for a ticker match alone: true
    /// when the event carries no ISIN, the identity has no ISIN recorded yet, or the ISIN already belongs to it.
    /// False means the identity is already confirmed to a different ISIN, so a ticker match alone is not enough
    /// evidence (it may be a re-issue, or it may be an unrelated share that reused the ticker).
    /// </summary>
    private static bool CanJoinOnTickerAlone(ShareIdentity candidateIdentity, string isin) =>
        string.IsNullOrEmpty(isin) || candidateIdentity.Isins.Count == 0 || candidateIdentity.Isins.Contains(isin);

    private ShareIdentity CreateIdentity(string ticker, DateTime lastSeen)
    {
        ShareIdentity identity = new(ticker, lastSeen);
        _identities.Add(identity);
        return identity;
    }

    private void Merge(ShareIdentity keep, ShareIdentity absorbed)
    {
        keep.MergeFrom(absorbed);
        _identities.Remove(absorbed);
        foreach (string ticker in absorbed.Tickers) _identityByTicker[ticker] = keep;
        foreach (string alias in absorbed.Aliases)
        {
            // An alias can be another share's real ticker (an ERI recorded under it with this share's ISIN); that
            // share keeps it.
            if (!_identityByTicker.TryGetValue(alias, out ShareIdentity? owner) || ReferenceEquals(owner, absorbed))
            {
                _identityByTicker[alias] = keep;
            }
        }
        foreach (string isin in absorbed.Isins) _identityByIsin[isin] = keep;
    }

    private void ApplyManualLinks()
    {
        foreach (ShareIdentityLink link in _manualLinks)
        {
            ShareIdentity? identity = Resolve(link.Reference);
            ShareIdentity? linkedIdentity = Resolve(link.LinkedReference);
            if (identity is null || linkedIdentity is null || ReferenceEquals(identity, linkedIdentity)) continue;
            Merge(identity, linkedIdentity);
        }
    }

    /// <summary>
    /// Give every identity a grouping name that is unique across the registry, then index it.
    ///
    /// Two identities can share a primary ticker whenever a ticker was recycled by an unrelated company: each keeps
    /// its own identity here, but both would report as e.g. "RCY". Everything downstream (Section 104 pool keys,
    /// trade grouping, duplicate detection) keys on that string, so leaving it ambiguous silently pools two
    /// unrelated shares and lets one take the other's acquisition cost. Clashing identities are therefore
    /// discriminated by their current ISIN, e.g. "RCY (GB00RCYNEW02)".
    ///
    /// The primary ticker can also be a base symbol that never occurred in the data (e.g. "CWR" for "CWRl" +
    /// "CWRm"), so index it too and lookups by the displayed name find the identity. A real ticker of another
    /// identity wins.
    /// </summary>
    private void IndexUniqueTickers()
    {
        // A merge after an earlier indexing pass leaves the absorbed identity's display names pointing at it; drop
        // them so the names are indexed again for the identity that now holds the share.
        HashSet<ShareIdentity> liveIdentities = new(_identities, ReferenceEqualityComparer.Instance);
        foreach (string staleKey in _identityByTicker.Where(entry => !liveIdentities.Contains(entry.Value)).Select(entry => entry.Key).ToList())
        {
            _identityByTicker.Remove(staleKey);
        }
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
            _identityByTicker.TryAdd(identity.PrimaryTicker, identity);
            _identityByTicker.TryAdd(identity.UniqueTicker, identity);
        }
    }

    /// <summary>
    /// The most recently seen ISIN of the identity, i.e. the one in force after any Newco insertion, or null when
    /// the identity has no ISIN at all (only events without one, such as stock splits).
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
