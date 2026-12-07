using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;

namespace InvestmentTaxCalculator.Parser;

public static class OptionHelper
{
    public static void CheckOptions(TaxEventLists taxEventLists)
    {
        // 0. Validate multiplier consistency across all trades for the same option
        var multiplierGroups = taxEventLists.OptionTrades
            .GroupBy(o => o.CanonicalAssetName)
            .Where(g => g.Select(o => o.Multiplier).Distinct().Count() > 1);

        if (multiplierGroups.Any())
        {
            string failedTickers = string.Join(", ", multiplierGroups.Select(g => g.Key));
            throw new InvalidOperationException($"Inconsistent multipliers found for the same option asset {failedTickers}");
        }

        // Besides options not checked yet, relink delivery settled options that lost the link to their underlying trade: the link is
        // not saved in an exported file, so options imported from one come back as delivery settled without it.
        List<OptionTrade> tradesToCheck = [.. taxEventLists.OptionTrades.Where(trade =>
            trade.TradeReason is TradeReason.OwnerExerciseOption or TradeReason.OptionAssigned &&
            (trade.SettlementMethod is SettlementMethods.UNKNOWN ||
             trade.SettlementMethod is SettlementMethods.DELIVERY && trade.ExerciseOrExercisedTrade is null))];

        // Create candidates pools. A trade already delivered by another option cannot be the underlying of a second one.
        HashSet<Trade> linkedTrades = new(taxEventLists.OptionTrades
            .Select(trade => trade.ExerciseOrExercisedTrade)
            .OfType<Trade>(), ReferenceEqualityComparer.Instance);
        var availableTrades = taxEventLists.Trades.Where(trade => !linkedTrades.Contains(trade)).ToList();
        var availableCashSettlements = new List<CashSettlement>(taxEventLists.CashSettlements);

        foreach (var optionTrade in tradesToCheck)
        {
            bool isSettled = CheckIfOptionIsDeliverySettled(optionTrade, availableTrades, taxEventLists.OptionTrades) ||
                             CheckIfOptionIsCashSettled(optionTrade, availableCashSettlements, taxEventLists.OptionTrades);
            if (!isSettled)
            {
                throw new InvalidOperationException($"No corresponding {optionTrade.TradeReason} trade found for option (Underlying: {optionTrade.Underlying}, " +
                $"Quantity: {optionTrade.Quantity * optionTrade.Multiplier}, date: {optionTrade.Date.Date}, there is likely an omission of trade(s) in the input)");
            }
        }
    }

    private static bool CheckIfOptionIsDeliverySettled(OptionTrade optionTrade, List<Trade> availableTrades, List<OptionTrade> allOptions)
    {
        var underlyingTrade = availableTrades.Find(trade =>
                                                        trade.IsSameAsset(optionTrade.Underlying) &&
                                                        trade.TradeReason == optionTrade.TradeReason &&
                                                        Math.Abs(trade.Quantity) == Math.Abs(optionTrade.Quantity * optionTrade.Multiplier) &&
                                                        trade.Date.Date == optionTrade.Date.Date);
        if (underlyingTrade is not null)
        {
            availableTrades.Remove(underlyingTrade); // Consume the trade
            optionTrade.ExerciseOrExercisedTrade = underlyingTrade;

            foreach (var item in allOptions.Where(trade => trade.IsSameAsset(optionTrade.AssetName)))
            {
                item.SettlementMethod = SettlementMethods.DELIVERY;
            }

            return true;
        }
        return false;
    }

    private static bool CheckIfOptionIsCashSettled(OptionTrade optionTrade, List<CashSettlement> availableSettlements, List<OptionTrade> allOptions)
    {
        var matchingCashSettlement = availableSettlements.Find(trade => trade.IsSameAsset(optionTrade.AssetName) &&
                                                                                     trade.Date.Date == optionTrade.Date.Date &&
                                                                                     trade.TradeReason == optionTrade.TradeReason);
        if (matchingCashSettlement is not null)
        {
            availableSettlements.Remove(matchingCashSettlement); // Consume the settlement

            foreach (var item in allOptions.Where(i => i.IsSameAsset(optionTrade.AssetName)))
            {
                item.SettlementMethod = SettlementMethods.CASH;
            }

            DescribedMoney tradeValue;
            if (matchingCashSettlement.TradeReason == TradeReason.OptionAssigned) tradeValue = matchingCashSettlement.Amount with { Amount = -matchingCashSettlement.Amount.Amount };
            else tradeValue = matchingCashSettlement.Amount;
            optionTrade.GrossProceed = tradeValue;
            return true;
        }
        return false;
    }
}
