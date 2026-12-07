using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model.Interfaces;

using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace InvestmentTaxCalculator.Model.TaxEvents;

public record FutureContractTrade : Trade, ISplittableToLongAndShort<FutureContractTrade>
{
    public required DescribedMoney ContractValue { get; set; }
    public override AssetCategoryType AssetType { get; set; } = AssetCategoryType.FUTURE;
    /// <summary>
    /// Prefix shown in front of the contract name for a short position, which HMRC treats as a separate asset from the long position.
    /// </summary>
    public const string ShortPositionPrefix = "Short ";

    /// <summary>
    /// A contract name starting with <see cref="ShortPositionPrefix"/> (in any letter case) is not allowed: it would be shown the same
    /// as, and share a Section 104 pool with, the short position of the contract named without the prefix.
    /// </summary>
    public static bool HasReservedShortPositionPrefix(string contractName) =>
        contractName.Trim().StartsWith(ShortPositionPrefix, StringComparison.OrdinalIgnoreCase);

    public static string ReservedShortPositionPrefixMessage(string contractName) =>
        $"Future contract name \"{contractName.Trim()}\" cannot start with \"{ShortPositionPrefix.Trim()}\". " +
        $"Short positions are worked out from your buys and sells: enter the contract name and choose Sell (short) instead.";

    /// <summary>
    /// Whether the trade opens or closes a long or short position. Set by the calculation (on its own copy of the trade)
    /// from the running position, so a trade as imported or entered by hand does not have a meaningful value here.
    /// </summary>
    public PositionType PositionType { get; set; }

    /// <summary>
    /// Whether this trade belongs to a short position. Kept apart from <see cref="TaxEvent.AssetName"/>, which always holds the contract name.
    /// </summary>
    [JsonIgnore]
    public bool IsShortPosition => PositionType is PositionType.OPENSHORT or PositionType.CLOSESHORT;

    /// <summary>
    /// Name of the position this trade belongs to: the contract name, with <see cref="ShortPositionPrefix"/> in front for a short position.
    /// Used to show the position and to keep the long and short positions of a contract apart when matching.
    /// </summary>
    [JsonIgnore]
    public string PositionAssetName => IsShortPosition ? ShortPositionPrefix + CanonicalAssetName : CanonicalAssetName;

    /// <summary>
    /// Create a copy of the trade with quantity that is part of the whole trade
    /// e.g. You buy 5 contract of a future. You can split it by using SplitTrade(2m) and SplitTrade(3m)
    /// </summary>
    /// <param name="qty"></param>
    /// <returns></returns>
    /// <exception cref="ArgumentException"></exception>
    public FutureContractTrade SplitTrade(decimal qty)
    {
        if (qty > Quantity) throw new ArgumentException($"Proportioned trade quantity {qty} must be less than total quantity {Quantity}");
        // Multiply before dividing: a rounded ratio such as 2/3 would leave a residue (e.g. 816000 * 0.666...7 = 544000.00...03),
        // which the yearly totals, rounded to whole pounds, can turn into a £1 difference.
        return this with
        {
            Quantity = qty,
            Description = $"Part of a trade with quantity {Quantity}",
            GrossProceed = GrossProceed with { Amount = GrossProceed.Amount * qty / Quantity },
            ContractValue = ContractValue with { Amount = ContractValue.Amount * qty / Quantity },
            Expenses = Expenses.Select(expense => expense with { Amount = expense.Amount * qty / Quantity }).ToImmutableList()
        };
    }

    public FutureContractTrade CopyTrade() => this with { };

    public override string PrintToTextFile()
    {
        string action = AcquisitionDisposal switch
        {
            TradeType.ACQUISITION => "Bought",
            TradeType.DISPOSAL => "Sold",
            _ => throw new NotImplementedException()
        };
        return $"{action} {Quantity} unit(s) of {PositionAssetName} on {Date:dd-MMM-yyyy HH:mm} with contract value {ContractValue.Amount} " +
            $"with total expense {Expenses.Sum(expenses => expenses.BaseCurrencyAmount)}"
            + GetExpensesExplanation();
    }
    public override string GetDuplicateSignature(string assetName)
    {
        // PositionType is left out: it depends on the other trades of the contract, not on the trade itself.
        return $"FUTURE|{base.GetDuplicateSignature(assetName)}|{ContractValue.Amount.Amount}|{ContractValue.Amount.Currency}";
    }

    public override string ToSummaryString() => $"Future: {AssetName} ({Date.ToShortDateString()}) - {Quantity} {AcquisitionDisposal}";
}
