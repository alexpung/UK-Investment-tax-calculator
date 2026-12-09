using InvestmentTaxCalculator.Model.Interfaces;

using System.Text.Json.Serialization;

namespace InvestmentTaxCalculator.Model.TaxEvents;

public abstract record TaxEvent : IAssetDatedEvent
{
    private static int _nextId = 0;
    [JsonIgnore]
    public int Id { get; private init; }
    public virtual required string AssetName { get; set; }
    public virtual required DateTime Date { get; set; }
    public string Isin { get; set; } = string.Empty;

    /// <summary>
    /// The share identity resolved for <see cref="AssetName"/> by the ShareIdentityRegistry, holding every known
    /// ticker variation and ISIN of the share. Null until the event is registered or when the asset is not a share.
    /// </summary>
    [JsonIgnore]
    public ShareIdentity? ShareIdentity { get; set; }

    /// <summary>
    /// The name this event's share is grouped and reported under: the unique name of its share identity, unique per
    /// share, so two unrelated companies that shared a recycled ticker do not group together. Falls back to
    /// <see cref="AssetName"/> when the event has no share identity (a derivative, or not registered yet).
    /// </summary>
    [JsonIgnore]
    public string CanonicalAssetName => ShareIdentity?.UniqueTicker ?? AssetName;

    /// <summary>
    /// Whether the given ticker or name refers to this event's share, matching any recorded ticker variation of the
    /// share identity. Without an identity only the exact asset name matches.
    /// </summary>
    public bool IsSameAsset(string assetName) =>
        ShareIdentity is not null ? ShareIdentity.MatchesTicker(assetName) : string.Equals(AssetName, assetName, StringComparison.Ordinal);

    protected TaxEvent()
    {
        Id = Interlocked.Increment(ref _nextId);
    }

    /// <summary>
    /// Hand-written to exclude <see cref="ShareIdentity"/> from record equality: it is a mutable reference set by
    /// the registry after construction, so including it (as the compiler-generated equality would) makes two
    /// otherwise-identical events compare unequal depending on registration state/timing.
    /// </summary>
    public virtual bool Equals(TaxEvent? other) =>
        other is not null &&
        EqualityContract == other.EqualityContract &&
        Id == other.Id &&
        AssetName == other.AssetName &&
        Date == other.Date &&
        Isin == other.Isin;

    public override int GetHashCode() => HashCode.Combine(EqualityContract, Id, AssetName, Date, Isin);

    /// <summary>
    /// The fields an imported event must share with an existing one to be a duplicate of it, apart from the share:
    /// whether both refer to the same share is decided by <see cref="IsSameShareByRecord"/>, from the ticker and
    /// ISIN as recorded, so an ISIN filled in after import still matches the copy without one in an older file.
    /// </summary>
    public virtual string GetDuplicateSignature()
    {
        return $"{Date.Ticks}";
    }

    /// <summary>
    /// Whether two events were recorded for the same share: both have the same ISIN, or their tickers are the same
    /// apart from an exchange suffix ("DIS" and "DISm") and their ISINs do not conflict (equal, or one missing).
    /// Uses only what is recorded on the events, so it does not depend on the share identities.
    /// </summary>
    public bool IsSameShareByRecord(TaxEvent other)
    {
        bool bothHaveIsin = !string.IsNullOrEmpty(Isin) && !string.IsNullOrEmpty(other.Isin);
        if (bothHaveIsin) return string.Equals(Isin, other.Isin, StringComparison.OrdinalIgnoreCase);
        return string.Equals(AssetName, other.AssetName, StringComparison.Ordinal) ||
               string.Equals(ShareIdentity.StripExchangeSuffix(AssetName), ShareIdentity.StripExchangeSuffix(other.AssetName), StringComparison.Ordinal);
    }

    public abstract string ToSummaryString();
}
