using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model.Interfaces;

using System.Collections.Immutable;

namespace InvestmentTaxCalculator.Model.TaxEvents;

public record FutureContractTrade : Trade, ISplittableToLongAndShort<FutureContractTrade>
{
    public required DescribedMoney ContractValue { get; set; }
    public override AssetCategoryType AssetType { get; set; } = AssetCategoryType.FUTURE;
    public PositionType PositionType { get; set; }

    /// <summary>
    /// Create a copy of the trade with quantity that is part of the whole trade
    /// e.g. You buy 5 contract of a future. You can split it by using SplitTrade(2m) and SplitTrade(3m)
    /// </summary>
    /// <param name="qty"></param>
    /// <returns></returns>
    /// <exception cref="ArgumentException"></exception>
    public FutureContractTrade SplitTrade(decimal qty)
    {
        decimal splitRatio = qty / Quantity;
        if (qty > Quantity) throw new ArgumentException($"Proportioned trade quantity {qty} must be less than total quantity {Quantity}");
        return this with
        {
            Quantity = qty,
            Description = $"Part of a trade with quantity {Quantity}",
            GrossProceed = GrossProceed with { Amount = GrossProceed.Amount * splitRatio },
            ContractValue = ContractValue with { Amount = ContractValue.Amount * splitRatio },
            Expenses = Expenses.Select(expense => expense with { Amount = expense.Amount * splitRatio }).ToImmutableList()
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
        return $"{action} {Quantity} unit(s) of {AssetName} on {Date:dd-MMM-yyyy HH:mm} with contract value {ContractValue.Amount} " +
            $"with total expense {Expenses.Sum(expenses => expenses.BaseCurrencyAmount)}"
            + GetExpensesExplanation();
    }
    public override string GetDuplicateSignature()
    {
        return $"FUTURE|{base.GetDuplicateSignature()}|{ContractValue.Amount.Amount}|{ContractValue.Amount.Currency}|{PositionType}";
    }

    public override string ToSummaryString() => $"Future: {AssetName} ({Date.ToShortDateString()}) - {Quantity} {AcquisitionDisposal}";
}
