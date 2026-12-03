using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;

using System.Text;

namespace InvestmentTaxCalculator.Model.UkTaxModel.Options;

public class OptionTradeTaxCalculation : TradeTaxCalculation
{
    /// <summary>
    /// Disposal is always taxed full premium regardless if the trade is matched
    /// </summary>
    public override WrappedMoney TotalProceeds => GetTotalProceed();
    /// <summary>
    /// If an option is written and taxed for the full premium, the tax payers can get back tax refund for the allowable cost that is not deducted from the full premium
    /// when the written option is matched with an acquisition 
    /// </summary>
    public List<TaxRepay> TaxRepayList { get; init; } = [];
    public PUTCALL PUTCALL { get; init; }

    /// <summary>
    /// Denote the quantity of the option that are expired
    /// </summary>
    public decimal ExpiredQty { get; init; }

    /// <summary>
    /// Denote the quantity of the option that are assigned
    /// </summary>
    public decimal AssignedQty { get; init; }
    /// <summary>
    /// Denote the quantity of the option that the owner exercised
    /// </summary>
    public decimal OwnerExercisedQty { get; init; }
    public decimal OrderedTradeQty { get; init; }
    /// <summary>
    /// True if the option is cash settled, false if the option is settled by the underlying asset
    /// </summary>
    public SettlementMethods SettlementMethod => ((OptionTrade)TradeList[0]).SettlementMethod;
    public IEnumerable<OptionTrade> SettlementTradeList => TradeList.Cast<OptionTrade>().Where(trade => trade.TradeReason is TradeReason.OwnerExerciseOption or TradeReason.OptionAssigned);

    /// <summary>
    /// Cost is negative value
    /// </summary>
    /// <param name="qty"></param>
    /// <returns></returns>
    public WrappedMoney GetSettlementTransactionCost(decimal qty)
    {
        decimal totalQty = SettlementTradeList.Sum(trade => trade.Quantity);
        if (totalQty == 0) return WrappedMoney.GetBaseCurrencyZero();
        decimal proportion = qty / totalQty;
        return SettlementTradeList.Sum(trade => trade.NetProceed) * proportion * -1;
    }

    /// <summary>
    /// When short an option, the option get "disappear" and the taxable proceed is reduced when the option is assigned. The premium get rolled to the assigned trade instead.
    /// This number indicate the amount to subtract from the full disposal proceed
    /// </summary>
    private WrappedMoney _refundedDisposalProceed = WrappedMoney.GetBaseCurrencyZero();

    /// <summary>
    /// Get the total cost or proceed for a trade reason
    /// </summary>
    /// <param name="tradeReason"></param>
    /// <param name="qty"></param>
    /// <returns></returns>
    /// <exception cref="ArgumentException"></exception>
    public WrappedMoney GetProportionedCostOrProceedForTradeReason(TradeReason tradeReason, decimal qty)
    {
        WrappedMoney totalValue = TradeList.Where(trade => trade.TradeReason == tradeReason).Select(trade => trade.NetProceed).Sum();
        decimal totalQty = tradeReason switch
        {
            TradeReason.OwnerExerciseOption => OwnerExercisedQty,
            TradeReason.OptionAssigned => AssignedQty,
            TradeReason.Expired => ExpiredQty,
            TradeReason.OrderedTrade => OrderedTradeQty,
            _ => throw new ArgumentException($"Unexpected trade reason {tradeReason}")
        };
        if (totalQty == 0) return WrappedMoney.GetBaseCurrencyZero();
        // Multiply before dividing so that e.g. 1 of 3 contracts sold for £600 gives exactly £200.
        return totalValue * qty / totalQty;
    }

    /// <summary>
    /// Reduce the disposal proceed for short option trade when it is assigned, as the disposal proceed is rolled to the underlying trade
    /// </summary>
    /// <param name="qty"></param>
    /// <exception cref="InvalidOperationException"></exception>
    public void RefundDisposalQty(decimal qty)
    {
        if (AcquisitionDisposal != TradeType.DISPOSAL) throw new InvalidOperationException("Refunding option proceed can only be done in short option trade");
        _refundedDisposalProceed += GetProportionedCostOrProceed(qty);
    }

    /// <summary>
    /// The cost of exercising a long option is rolled into the underlying trade together with the premium,
    /// so take it out of this disposal's proceeds to avoid deducting it twice.
    /// </summary>
    /// <param name="qty">Quantity of options exercised</param>
    public void ExcludeExerciseCostFromProceeds(decimal qty)
    {
        _refundedDisposalProceed -= GetSettlementTransactionCost(qty);
    }

    /// <summary>
    /// Quantity not yet matched, by how the contracts were opened or closed (ordered trade, expiry, assignment, exercise).
    /// Each match uses up its share, so later matches split only what is left. This matters when a match takes only the
    /// ordered contracts, such as a sale matched with a repurchase within 30 days after an early exercise.
    /// </summary>
    private readonly Dictionary<TradeReason, decimal> _unmatchedQtyByReason;

    public decimal GetUnmatchedQty(TradeReason tradeReason) => _unmatchedQtyByReason.GetValueOrDefault(tradeReason);

    /// <summary>
    /// True if some expired, assigned or exercised contracts are not matched yet, i.e. this trade closes a position.
    /// </summary>
    public bool HasUnmatchedSettlement => GetUnmatchedQty(TradeReason.Expired) > 0 || GetUnmatchedQty(TradeReason.OptionAssigned) > 0 ||
        GetUnmatchedQty(TradeReason.OwnerExerciseOption) > 0;

    /// <summary>
    /// Record that <paramref name="qty"/> contracts of the given trade reason have been matched.
    /// </summary>
    public void UseUnmatchedQty(TradeReason tradeReason, decimal qty)
    {
        _unmatchedQtyByReason[tradeReason] = Math.Max(0, GetUnmatchedQty(tradeReason) - qty);
    }

    /// <summary>
    /// Split <paramref name="matchQty"/> contracts over the given trade reasons in proportion to their unmatched quantities.
    /// The parts add up to exactly <paramref name="matchQty"/>: the last reason with unmatched contracts takes what is left,
    /// so rounding (e.g. three thirds) cannot match more contracts than intended.
    /// </summary>
    public Dictionary<TradeReason, decimal> SplitUnmatchedQty(decimal matchQty, params TradeReason[] tradeReasons)
    {
        Dictionary<TradeReason, decimal> parts = tradeReasons.ToDictionary(reason => reason, _ => 0m);
        decimal totalUnmatched = tradeReasons.Sum(GetUnmatchedQty);
        if (totalUnmatched == 0 || matchQty == 0) return parts;
        TradeReason lastReason = tradeReasons.Last(reason => GetUnmatchedQty(reason) > 0);
        decimal allocated = 0;
        foreach (TradeReason reason in tradeReasons.Where(reason => reason != lastReason))
        {
            parts[reason] = GetUnmatchedQty(reason) * matchQty / totalUnmatched;
            allocated += parts[reason];
        }
        parts[lastReason] = matchQty - allocated;
        return parts;
    }

    public OptionTradeTaxCalculation(IEnumerable<OptionTrade> trades) : base(trades)
    {
        if (!trades.Any())
        {
            throw new ArgumentException("Trades list cannot be empty", nameof(trades));
        }
        ExpiredQty = trades.Where(trade => trade.TradeReason == TradeReason.Expired).Sum(trade => trade.Quantity);
        AssignedQty = trades.Where(trade => trade.TradeReason == TradeReason.OptionAssigned).Sum(trade => trade.Quantity);
        OwnerExercisedQty = trades.Where(trade => trade.TradeReason == TradeReason.OwnerExerciseOption).Sum(trade => trade.Quantity);
        OrderedTradeQty = trades.Where(trade => trade.TradeReason == TradeReason.OrderedTrade).Sum(trade => trade.Quantity);
        _unmatchedQtyByReason = new()
        {
            [TradeReason.OrderedTrade] = OrderedTradeQty,
            [TradeReason.Expired] = ExpiredQty,
            [TradeReason.OptionAssigned] = AssignedQty,
            [TradeReason.OwnerExerciseOption] = OwnerExercisedQty,
        };
        PUTCALL = trades.First().PUTCALL;
    }

    protected override TradeMatch BuildSection104DisposalMatch(Section104History history, decimal matchQty, TaxableStatus taxableStatus)
    {
        string additionalInformation = string.Empty;
        WrappedMoney allowableCost = history.ValueChange * -1;
        // This match takes its share of each kind of contract still unmatched (sold, expired, exercised).
        Dictionary<TradeReason, decimal> parts = SplitUnmatchedQty(matchQty, TradeReason.OrderedTrade, TradeReason.Expired, TradeReason.OwnerExerciseOption);
        decimal orderedQty = parts[TradeReason.OrderedTrade];
        decimal expiredQty = parts[TradeReason.Expired];
        decimal exercisedQty = parts[TradeReason.OwnerExerciseOption];
        WrappedMoney disposalProceed = GetProportionedCostOrProceedForTradeReason(TradeReason.OrderedTrade, orderedQty) +
            GetProportionedCostOrProceedForTradeReason(TradeReason.Expired, expiredQty);

        if (expiredQty > 0)
        {
            additionalInformation += $"{expiredQty:0.##} option expired. ";
        }
        if (exercisedQty > 0 && SettlementMethod is SettlementMethods.DELIVERY)
        {
            // Exercised options are rolled into the underlying trade together with their share of the cost and have no proceeds of their own.
            WrappedMoney exerciseAllowableCost = allowableCost * (exercisedQty / matchQty);
            allowableCost -= exerciseAllowableCost;
            additionalInformation += $"{exercisedQty:F2} option exercised. Premium carries over to the underlying trade.";
            AttachTradeToUnderlying(exerciseAllowableCost + GetSettlementTransactionCost(exercisedQty),
                $"Option premium adjustment due to exercising option", TradeReason.OwnerExerciseOption);
            ExcludeExerciseCostFromProceeds(exercisedQty);
        }
        if (exercisedQty > 0 && SettlementMethod is SettlementMethods.CASH)
        {
            disposalProceed += GetProportionedCostOrProceedForTradeReason(TradeReason.OwnerExerciseOption, exercisedQty);
            additionalInformation += $"{exercisedQty:F2} option cash settled.";
        }
        UseUnmatchedQty(TradeReason.OrderedTrade, orderedQty);
        UseUnmatchedQty(TradeReason.Expired, expiredQty);
        UseUnmatchedQty(TradeReason.OwnerExerciseOption, exercisedQty);

        return new TradeMatch()
        {
            Date = DateOnly.FromDateTime(Date),
            AssetName = AssetName,
            TradeMatchType = TaxMatchType.SECTION_104,
            MatchedSellTrade = this,
            MatchAcquisitionQty = matchQty,
            MatchDisposalQty = matchQty,
            BaseCurrencyMatchAllowableCost = allowableCost,
            BaseCurrencyMatchDisposalProceed = disposalProceed,
            Section104HistorySnapshot = history,
            AdditionalInformation = additionalInformation,
            // A match of only delivery-settled exercises is not a disposal: the premium moves to the share trade (TCGA 1992 s144(3)).
            IsDisposal = orderedQty > 0 || expiredQty > 0 || SettlementMethod is not SettlementMethods.DELIVERY,
            IsTaxable = taxableStatus
        };
    }

    /// <summary>
    /// Attach the premium of the option to the underlying trade and add a comment in the trade
    /// </summary>
    /// <param name="attachedPremium"></param>
    /// <param name="comment"></param>
    /// <param name="tradeReason"></param>
    public void AttachTradeToUnderlying(WrappedMoney attachedPremium, string comment, TradeReason tradeReason)
    {
        // if you are assigned a put, you buy the underlying asset and the premium you received when you wrote the put is deducted from the acquisition cost
        // if you are exercising a put, you sell the underlying asset and the premium you pay when you buy the put is deducted from the disposal proceed
        if (PUTCALL == PUTCALL.PUT) attachedPremium = attachedPremium * -1;
        OptionTrade exerciseTrade = SettlementTradeList.First(trade => trade.ExerciseOrExercisedTrade?.TradeReason == tradeReason);
        // Every call is a separate rollover, so equal amounts must not be deduplicated.
        // Rollovers from a previous calculation run are cleared by UkOptionTradeCalculator before matching starts.
        exerciseTrade.ExerciseOrExercisedTrade!.TradeEvents.Add(new ExerciseOrAssignmentRollover(attachedPremium, comment));
    }

    public override string PrintToTextFile()
    {
        StringBuilder output = new();
        output.Append($"{(AcquisitionDisposal == TradeType.DISPOSAL ? "Sold" : "Purchased")} {TotalQty} units of {AssetName} on " +
            $"{Date:d} for {TotalCostOrProceed}.\t");
        output.AppendLine($"Total gain (loss): {Gain}.");
        output.AppendLine(UnmatchedDescription());
        output.AppendLine("Trade details:");
        foreach (var trade in TradeList)
        {
            output.AppendLine($"\t{trade.PrintToTextFile()}");
        }
        output.AppendLine("Trade matching:");
        foreach (var matching in MatchHistory)
        {
            output.AppendLine(matching.PrintToTextFile());
        }
        if (TaxRepayList.Count != 0)
        {
            output.AppendLine("Overpaid tax refund:");
            foreach (var taxRepay in TaxRepayList)
            {
                output.AppendLine($"\tTax Year to Adjust (Option Written): {taxRepay.WrittenTaxYear}, Tax Year Closed: {taxRepay.ClosingTaxYear}, " +
                    $"Refund Amount: {taxRepay.RefundAmount}, Reason: {taxRepay.Reason}");
            }
        }
        if (MatchHistory.Count > 2)
        {
            output.AppendLine($"Resulting overall gain for this disposal: {GetSumFormula(MatchHistory.Select(match => match.MatchGain))}");
        }
        output.AppendLine();
        return output.ToString();
    }

    private WrappedMoney GetTotalProceed()
    {
        if (ResidencyStatusAtTrade == ResidencyStatus.NonResident) return WrappedMoney.GetBaseCurrencyZero();
        if (AcquisitionDisposal == TradeType.DISPOSAL)
        {
            // Use each non-taxable match's own proceeds. Spreading the total over the matched quantity would also take off proceeds that are
            // already excluded, such as the premium of an assigned option (in _refundedDisposalProceed) or proceeds of other matches.
            WrappedMoney nonTaxableMatchProceeds = MatchHistory
                .Where(m => m.IsTaxable == TaxableStatus.NON_TAXABLE)
                .Sum(m => m.BaseCurrencyMatchDisposalProceed);

            return TotalCostOrProceed - _refundedDisposalProceed - nonTaxableMatchProceeds;
        }
        else return WrappedMoney.GetBaseCurrencyZero();
    }
}

/// <summary>
/// Allowable cost of a written option that is closed in a later tax year than it was written.
/// </summary>
/// <param name="WrittenTaxYear">Tax year the option was written, where the full premium was taxed and the gain should be reduced by the refund amount.
/// For an option written during temporary non-residence this is the year of return.</param>
/// <param name="ClosingTaxYear">Tax year the option was closed, assigned or cash settled. For a closing trade during temporary non-residence this is the year of return.</param>
/// <param name="RefundAmount">Allowable cost not deducted from the full premium taxed in the written tax year</param>
/// <param name="Reason">Description of the option and closing trade</param>
public record TaxRepay(int WrittenTaxYear, int ClosingTaxYear, WrappedMoney RefundAmount, string Reason);
