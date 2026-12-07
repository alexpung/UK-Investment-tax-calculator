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
    /// The single name all ticker variations of this share resolve to, used for grouping and duplicate detection.
    /// Unique per share identity, so two unrelated companies that shared a recycled ticker do not group together.
    /// Falls back to <see cref="AssetName"/> when no identity is attached or the asset name was changed after
    /// registration.
    /// </summary>
    [JsonIgnore]
    public string CanonicalAssetName =>
        ShareIdentity is not null && ShareIdentity.MatchesTicker(AssetName) ? ShareIdentity.UniqueTicker : AssetName;

    /// <summary>
    /// Whether the given ticker refers to the same asset as this event, matching any recorded ticker variation of
    /// the share identity. Without an identity only the exact asset name matches.
    /// </summary>
    public bool IsSameAsset(string assetName)
    {
        if (ShareIdentity is not null && ShareIdentity.MatchesTicker(AssetName))
        {
            return ShareIdentity.MatchesTicker(assetName);
        }
        return string.Equals(AssetName, assetName, StringComparison.Ordinal);
    }

    protected TaxEvent()
    {
        Id = Interlocked.Increment(ref _nextId);
    }

    /// <summary>
    /// Hand-written to exclude <see cref="ShareIdentity"/> from record equality: it is a mutable reference set by
    /// the registry after construction, so including it (as the compiler-generated equality would) makes two
    /// otherwise-identical events compare unequal depending on registration state/timing.
    /// <see cref="Isin"/> is excluded for the same reason: the user can fill in a missing ISIN after import.
    /// </summary>
    public virtual bool Equals(TaxEvent? other) =>
        other is not null &&
        EqualityContract == other.EqualityContract &&
        Id == other.Id &&
        AssetName == other.AssetName &&
        Date == other.Date;

    public override int GetHashCode() => HashCode.Combine(EqualityContract, Id, AssetName, Date);

    /// <summary>
    /// Identifies the same event imported twice, by the pool name (<see cref="CanonicalAssetName"/>), so that one
    /// trade reported as "DIS" in one statement and "DISm" in another is matched. The import page registers the
    /// events already loaded together with the new file's for this. See <see cref="GetDuplicateSignatures"/>.
    /// </summary>
    public string GetDuplicateSignature() => GetDuplicateSignature(CanonicalAssetName);

    /// <summary>
    /// The signatures that identify this event: by pool name and by the ticker as recorded. An imported event is a
    /// duplicate if either matches. The ticker as recorded catches an event whose ISIN the user chose for a ticker
    /// shared by two shares: its ISIN-less copy in an older file is attached to one of those shares by import order,
    /// which may not be the chosen one, so its pool name can differ.
    /// </summary>
    public IEnumerable<string> GetDuplicateSignatures() =>
        CanonicalAssetName == AssetName
            ? [GetDuplicateSignature(AssetName)]
            : [GetDuplicateSignature(CanonicalAssetName), GetDuplicateSignature(AssetName)];

    /// <summary>
    /// The event's signature under <paramref name="assetName"/>. Leaves out <see cref="Isin"/>: an event saved
    /// without one (by an older version, or entered by hand) and given one later is still the same event as its
    /// ISIN-less copy in an older file.
    /// </summary>
    public virtual string GetDuplicateSignature(string assetName)
    {
        return $"{assetName}|{Date.Ticks}";
    }

    public abstract string ToSummaryString();
}
