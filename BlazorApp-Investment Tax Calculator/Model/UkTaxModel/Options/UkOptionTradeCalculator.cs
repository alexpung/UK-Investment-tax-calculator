using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel.Stocks;
using InvestmentTaxCalculator.Parser;
using InvestmentTaxCalculator.Services;

namespace InvestmentTaxCalculator.Model.UkTaxModel.Options;

public class UkOptionTradeCalculator(UkSection104Pools section104Pools, ITradeAndCorporateActionList tradeList, ITaxYear taxYear, TradeTaxCalculationFactory tradeTaxCalculationFactory,
    ShareIdentityRegistry? shareIdentityRegistry = null, OptionCalculationSetting? optionCalculationSetting = null) : ITradeCalculator
{
    /// <summary>
    /// Corporate actions filtered to only those applicable to option trading.
    /// This ensures each calculator processes only its relevant corporate actions, preventing duplicate application.
    /// </summary>
    private List<CorporateAction> OptionRelevantCorporateActions => [.. tradeList.CorporateActions.Where(ca => ca.AppliesToAssetCategoryType is AssetCategoryType.OPTION)];

    /// <summary>
    /// Disposals created when a written cash-settled option is assigned in a different tax year from the one it was written in,
    /// or with a different residency status (see <see cref="MatchAssignedOption"/>).
    /// </summary>
    private readonly List<OptionTradeTaxCalculation> _cashSettlementDisposals = [];

    public List<ITradeTaxCalculation> CalculateTax()
    {
        ClearPreviousRollovers();
        _cashSettlementDisposals.Clear();
        List<OptionTradeTaxCalculation> tradeTaxCalculations = [.. tradeTaxCalculationFactory.GroupOptionTrade(tradeList.OptionTrades)];
        GroupedTradeContainer<OptionTradeTaxCalculation> _tradeContainer = new(tradeTaxCalculations, OptionRelevantCorporateActions, shareIdentityRegistry);
        UkMatchingRules.ApplyUkTaxRuleSequence(MatchTrade, _tradeContainer, section104Pools);
        return [.. tradeTaxCalculations.Cast<ITradeTaxCalculation>(), .. _cashSettlementDisposals];
    }

    /// <summary>
    /// Premium rollovers from a previous calculation run are still attached to the underlying trades.
    /// Remove them so a recalculation starts clean and every rollover added during this run is applied,
    /// even when two rollovers have the same amount and description (e.g. two options written for the same premium).
    /// </summary>
    private void ClearPreviousRollovers()
    {
        foreach (Trade underlyingTrade in tradeList.OptionTrades
            .Select(trade => trade.ExerciseOrExercisedTrade)
            .OfType<Trade>()
            .Distinct())
        {
            underlyingTrade.TradeEvents.RemoveAll(tradeEvent => tradeEvent is ExerciseOrAssignmentRollover);
        }
    }

    public void MatchTrade(OptionTradeTaxCalculation trade1, OptionTradeTaxCalculation trade2, TaxMatchType taxMatchType, TaxableStatus taxableStatus)
    {
        TradePairSorter<OptionTradeTaxCalculation> tradePairSorter = new(trade1, trade2);
        if (trade1.CalculationCompleted || trade2.CalculationCompleted) return;
        if (trade1.UnmatchedQty == 0 || trade2.UnmatchedQty == 0) return;

        // The trade holding the expiry, assignment or exercise is the closing trade.
        if (tradePairSorter.EarlierTrade.HasUnmatchedSettlement && !tradePairSorter.LatterTrade.HasUnmatchedSettlement)
        {
            // Same-day trades are grouped and a group takes the time of its first trade, so on expiry day a purchase made after the sale
            // can look like the later trade. Treat the closing trade as the later one.
            if (taxMatchType == TaxMatchType.SAME_DAY)
            {
                tradePairSorter = tradePairSorter with { EarlierTrade = tradePairSorter.LatterTrade, LatterTrade = tradePairSorter.EarlierTrade };
            }
            // Otherwise the closing trade is matched with a later purchase (30-day rule after an early exercise).
            else
            {
                MatchDisposalsWithLaterPurchase(tradePairSorter, taxMatchType, taxableStatus);
                return;
            }
        }

        // The closing trade's unmatched contracts are spread over its matches in proportion,
        // e.g. a same-day match with part of the closing trade takes that part of its sales, expiries and exercises.
        OptionTradeTaxCalculation closingTrade = tradePairSorter.LatterTrade;
        Dictionary<TradeReason, decimal> parts = closingTrade.SplitUnmatchedQty(tradePairSorter.DisposalMatchQuantity,
            TradeReason.Expired, TradeReason.OwnerExerciseOption, TradeReason.OptionAssigned, TradeReason.OrderedTrade);
        decimal assignmentQty = parts[TradeReason.OptionAssigned];
        decimal expiredQty = parts[TradeReason.Expired];
        decimal exercisedQty = parts[TradeReason.OwnerExerciseOption];
        decimal orderedTradeQty = parts[TradeReason.OrderedTrade];
        if (assignmentQty > 0 && exercisedQty > 0) throw new ParseException($"{closingTrade} has both assignment and exercise which is impossible");
        if (expiredQty > 0)
        {
            MatchExpiredOption(tradePairSorter, taxMatchType, expiredQty, taxableStatus);
            UseUnmatchedQty(tradePairSorter, TradeReason.Expired, expiredQty);
        }
        if (exercisedQty > 0)
        {
            MatchExercisedOption(tradePairSorter, taxMatchType, exercisedQty, taxableStatus);
            UseUnmatchedQty(tradePairSorter, TradeReason.OwnerExerciseOption, exercisedQty);
        }
        if (assignmentQty > 0)
        {
            MatchAssignedOption(tradePairSorter, taxMatchType, assignmentQty, taxableStatus);
            UseUnmatchedQty(tradePairSorter, TradeReason.OptionAssigned, assignmentQty);
        }
        if (orderedTradeQty > 0) MatchNormalTrade(tradePairSorter, taxMatchType, taxableStatus, orderedTradeQty);
    }

    /// <summary>
    /// Match a disposal of bought options with a purchase of the same option within the next 30 days.
    /// Exercising an option settled by delivery is not a disposal (TCGA 1992 s144(3)), so those contracts are not matched here and
    /// come from that day's purchases or the Section 104 pool instead. Contracts sold, and cash-settled exercises, which are a disposal
    /// for the cash received (s144A(3)), are matched in proportion.
    /// </summary>
    private void MatchDisposalsWithLaterPurchase(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, TaxMatchType taxMatchType, TaxableStatus taxableStatus)
    {
        OptionTradeTaxCalculation disposal = tradePairSorter.EarlierTrade;
        TradeReason[] disposalReasons = disposal.SettlementMethod is SettlementMethods.CASH
            ? [TradeReason.OrderedTrade, TradeReason.OwnerExerciseOption]
            : [TradeReason.OrderedTrade];
        decimal matchQty = Math.Min(tradePairSorter.DisposalMatchQuantity, disposalReasons.Sum(disposal.GetUnmatchedQty));
        Dictionary<TradeReason, decimal> parts = disposal.SplitUnmatchedQty(matchQty, disposalReasons);
        decimal cashExercisedQty = parts.GetValueOrDefault(TradeReason.OwnerExerciseOption);
        if (cashExercisedQty > 0)
        {
            MatchExercisedOption(tradePairSorter, taxMatchType, cashExercisedQty, taxableStatus);
            disposal.UseUnmatchedQty(TradeReason.OwnerExerciseOption, cashExercisedQty);
            tradePairSorter.LatterTrade.UseUnmatchedQty(TradeReason.OrderedTrade, cashExercisedQty);
        }
        if (parts[TradeReason.OrderedTrade] > 0) MatchNormalTrade(tradePairSorter, taxMatchType, taxableStatus, parts[TradeReason.OrderedTrade]);
    }

    /// <summary>
    /// Record a match of <paramref name="qty"/> closing contracts of the given trade reason with the same number of opening contracts.
    /// </summary>
    private static void UseUnmatchedQty(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, TradeReason closingTradeReason, decimal qty)
    {
        tradePairSorter.LatterTrade.UseUnmatchedQty(closingTradeReason, qty);
        tradePairSorter.EarlierTrade.UseUnmatchedQty(TradeReason.OrderedTrade, qty);
    }

    private void MatchNormalTrade(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, TaxMatchType taxMatchType, TaxableStatus taxableStatus, decimal matchQty)
    {
        WrappedMoney allowableCost = tradePairSorter.AcquisitionTrade.GetProportionedCostOrProceedForTradeReason(TradeReason.OrderedTrade, matchQty);
        WrappedMoney disposalProceed = tradePairSorter.DisposalTrade.GetProportionedCostOrProceedForTradeReason(TradeReason.OrderedTrade, matchQty);
        // If written an option and the position is held to next tax year, full disposal proceed is taxed and allowable cost can only be reclaimed when the trade is closed.
        if (tradePairSorter.EarlierTrade.AcquisitionDisposal == TradeType.DISPOSAL && RefundIfNotInSameYear(tradePairSorter, allowableCost, "position closed", taxableStatus))
        {
            allowableCost = WrappedMoney.GetBaseCurrencyZero();
        }
        TradeMatch disposalTradeMatch = CreateTradeMatch(tradePairSorter, matchQty,
            allowableCost, disposalProceed, string.Empty, taxMatchType, taxableStatus);
        TradeMatch AcquisitionTradeMatch = disposalTradeMatch with
        {
            BaseCurrencyMatchAllowableCost = WrappedMoney.GetBaseCurrencyZero(),
            BaseCurrencyMatchDisposalProceed = WrappedMoney.GetBaseCurrencyZero(),
        };
        AssignTradeMatch(tradePairSorter, matchQty, AcquisitionTradeMatch, disposalTradeMatch);
        tradePairSorter.EarlierTrade.UseUnmatchedQty(TradeReason.OrderedTrade, matchQty);
        tradePairSorter.LatterTrade.UseUnmatchedQty(TradeReason.OrderedTrade, matchQty);
    }

    /// <summary>
    /// An option expires.
    /// If you are the writer no allowable cost can be deducted as you earn the full premium.
    /// If you are the buyer full premium is counted as allowable cost.
    /// </summary>
    private static void MatchExpiredOption(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, TaxMatchType taxMatchType, decimal expiredQty, TaxableStatus taxableStatus)
    {
        TradeMatch disposalTradeMatch;
        // You sold an option and it expires
        if (tradePairSorter.EarlierTrade.AcquisitionDisposal == TradeType.DISPOSAL)
        {
            disposalTradeMatch = CreateTradeMatch(tradePairSorter, expiredQty, WrappedMoney.GetBaseCurrencyZero(),
            tradePairSorter.DisposalTrade.GetProportionedCostOrProceed(expiredQty), "The granted option expired. No allowable cost is added.", taxMatchType, taxableStatus);
        }
        // You bought an option and it expires
        else
        {
            disposalTradeMatch = CreateTradeMatch(tradePairSorter, expiredQty, tradePairSorter.AcquisitionTrade.GetProportionedCostOrProceed(expiredQty),
            tradePairSorter.DisposalTrade.GetProportionedCostOrProceedForTradeReason(TradeReason.Expired, expiredQty), "The bought option expired. Full premium is added to allowable cost.", taxMatchType, taxableStatus);
        }
        TradeMatch acquisitionTradeMatch = disposalTradeMatch with
        {
            BaseCurrencyMatchAllowableCost = WrappedMoney.GetBaseCurrencyZero(),
            BaseCurrencyMatchDisposalProceed = WrappedMoney.GetBaseCurrencyZero(),
        };
        AssignTradeMatch(tradePairSorter, expiredQty, acquisitionTradeMatch, disposalTradeMatch);
    }

    /// <summary>
    /// You bought an option and you exercise it.
    /// The option trade get rolled up to the exercised acquisition and disposal of the underlying and the option trade have no tax effect.
    /// Call option: allowable cost = allowable cost for buying the underlying + premium paid
    /// Put option: sale proceed = sale proceed for the underlying - premium paid
    /// </summary>
    private static void MatchExercisedOption(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, TaxMatchType taxMatchType, decimal exercisedQty, TaxableStatus taxableStatus)
    {
        TradeMatch tradeMatch;
        if (tradePairSorter.LatterTrade.SettlementMethod is SettlementMethods.CASH)
        {
            WrappedMoney allowableCost = tradePairSorter.AcquisitionTrade.GetProportionedCostOrProceedForTradeReason(TradeReason.OrderedTrade, exercisedQty);
            WrappedMoney disposalProceed = tradePairSorter.DisposalTrade.GetProportionedCostOrProceedForTradeReason(TradeReason.OwnerExerciseOption, exercisedQty);
            tradeMatch = CreateTradeMatch(tradePairSorter, exercisedQty, allowableCost, disposalProceed, $"{exercisedQty:F2} option cash settled.", taxMatchType, taxableStatus);
        }
        else if (tradePairSorter.LatterTrade.SettlementMethod is SettlementMethods.DELIVERY)
        {
            WrappedMoney premiumCost = tradePairSorter.EarlierTrade.GetProportionedCostOrProceed(exercisedQty);
            WrappedMoney exerciseCost = tradePairSorter.LatterTrade.GetSettlementTransactionCost(exercisedQty);
            // If there is multiple exercise trades it doesn't matter which trade to roll up, as all trades are the same ticker and same day are treated as a single trade.
            tradePairSorter.LatterTrade.AttachTradeToUnderlying(premiumCost + exerciseCost, $"Option premium adjustment due to exercising option", TradeReason.OwnerExerciseOption);
            tradePairSorter.LatterTrade.ExcludeExerciseCostFromProceeds(exercisedQty);
            tradeMatch = CreateTradeMatch(tradePairSorter, exercisedQty, WrappedMoney.GetBaseCurrencyZero(), WrappedMoney.GetBaseCurrencyZero(), $"{exercisedQty:0.##} option exercised.", taxMatchType, taxableStatus)
                with { IsDisposal = false };
        }
        else throw new InvalidDataException($"Unexpected settlement method {tradePairSorter.LatterTrade.SettlementMethod}");
        AssignTradeMatch(tradePairSorter, exercisedQty, tradeMatch, tradeMatch);
    }

    /// <summary>
    /// You sold an option and get an assignment.
    /// The option trade get rolled up to the assignment acquisition and disposal of the underlying and the option trade have no tax effect.
    /// Call option: sale proceed = sale proceed for the underlying + premium already received
    /// Put option: allowable cost = allowable cost for buying the underlying - premium already received
    /// </summary>
    private void MatchAssignedOption(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, TaxMatchType taxMatchType, decimal assignmentQty, TaxableStatus taxableStatus)
    {
        TradeMatch tradeMatch;
        if (tradePairSorter.LatterTrade.SettlementMethod is SettlementMethods.CASH)
        {
            tradeMatch = MatchCashSettledAssignment(tradePairSorter, taxMatchType, assignmentQty, taxableStatus);
        }
        else if (tradePairSorter.LatterTrade.SettlementMethod is SettlementMethods.DELIVERY)
        {
            WrappedMoney premiumReceived = tradePairSorter.EarlierTrade.GetProportionedCostOrProceed(assignmentQty);
            WrappedMoney assignmentCost = tradePairSorter.LatterTrade.GetSettlementTransactionCost(assignmentQty);
            WrappedMoney netPremiumReceived = premiumReceived + assignmentCost;
            // If there is multiple exercise trades it doesn't matter which trade to roll up, as all trades are the same ticker and same day are treated as a single trade.
            tradePairSorter.LatterTrade.AttachTradeToUnderlying(netPremiumReceived, $"Option premium adjustment due to option assignment. " +
                $"Premium received {premiumReceived}, assignment cost {assignmentCost}", TradeReason.OptionAssigned);
            // The trade is as if not happened when an option is assigned, so in previous year you are assessed premiumReceived, so that is refunded,
            // but netPremiumReceived is added to the underlying trade
            if (!RefundIfNotInSameYear(tradePairSorter, premiumReceived, "it get assigned", taxableStatus))
            {
                tradePairSorter.EarlierTrade.RefundDisposalQty(assignmentQty);
            }
            tradeMatch = CreateTradeMatch(tradePairSorter, assignmentQty, WrappedMoney.GetBaseCurrencyZero(), WrappedMoney.GetBaseCurrencyZero(),
                $"{assignmentQty:0.##} option assigned. Option premium is carried over to trade of the underlying asset and no tax is assessed for this match", taxMatchType, taxableStatus)
                with { IsDisposal = false };
        }
        else throw new InvalidDataException($"Unexpected settlement method {tradePairSorter.LatterTrade.SettlementMethod}");
        AssignTradeMatch(tradePairSorter, assignmentQty, tradeMatch, tradeMatch);
    }

    /// <summary>
    /// A written cash-settled option is assigned. Under TCGA 1992 s144A(2) the grant and the cash payment are a single disposal made when
    /// the option is exercised: the premium is the consideration and the cash paid is an incidental cost (HMRC CG12321).
    /// If that falls in the same tax year as the grant, with the same taxability, the result is recorded on the written option as before.
    /// Otherwise the premium is taken out of the year written (listed as a refund if it was taxed there, or removed directly when
    /// "deduct closing cost in the tax year written" is selected), and a separate disposal on the assignment date records the premium
    /// less the cash paid, so a loss is not carried back to the year written.
    /// </summary>
    private TradeMatch MatchCashSettledAssignment(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, TaxMatchType taxMatchType, decimal assignmentQty,
        TaxableStatus taxableStatus)
    {
        OptionTradeTaxCalculation written = tradePairSorter.DisposalTrade;
        OptionTradeTaxCalculation assignment = tradePairSorter.AcquisitionTrade;
        WrappedMoney cashPaid = assignment.GetProportionedCostOrProceedForTradeReason(TradeReason.OptionAssigned, assignmentQty);
        WrappedMoney premium = written.GetProportionedCostOrProceedForTradeReason(TradeReason.OrderedTrade, assignmentQty);
        int writtenTaxYear = taxYear.ToTaxYear(written.TaxableDate);
        int assignedTaxYear = taxYear.ToTaxYear(assignment.TaxableDate);
        TaxableStatus assignedTaxableStatus = assignment.ResidencyStatusAtTrade switch
        {
            ResidencyStatus.NonResident => TaxableStatus.NON_TAXABLE,
            ResidencyStatus.TemporaryNonResident when written.ResidencyStatusAtTrade is ResidencyStatus.TemporaryNonResident => TaxableStatus.NON_TAXABLE,
            _ => TaxableStatus.TAXABLE,
        };
        if (writtenTaxYear == assignedTaxYear && taxableStatus == assignedTaxableStatus)
        {
            return CreateTradeMatch(tradePairSorter, assignmentQty, cashPaid, premium, $"{assignmentQty:F2} option is cash settled.", taxMatchType, taxableStatus);
        }

        if (taxableStatus == TaxableStatus.TAXABLE && writtenTaxYear != assignedTaxYear && optionCalculationSetting?.DeductClosingCostInWrittenTaxYear is not true)
        {
            written.TaxRepayList.Add(new TaxRepay(
                WrittenTaxYear: writtenTaxYear,
                ClosingTaxYear: assignedTaxYear,
                RefundAmount: premium,
                Reason: $"Sold option {written.AssetName} with ID:{written.Id} on {written.Date:d} and it was cash settled in a later tax year with trade ID:{assignment.Id}. " +
                    $"The premium is taxed with the cash settlement instead (TCGA 1992 s144A(2))"));
        }
        else
        {
            written.RefundDisposalQty(assignmentQty);
        }
        _cashSettlementDisposals.Add(CreateCashSettlementDisposal(tradePairSorter, taxMatchType, assignmentQty, premium, cashPaid, assignedTaxableStatus));
        return CreateTradeMatch(tradePairSorter, assignmentQty, WrappedMoney.GetBaseCurrencyZero(), WrappedMoney.GetBaseCurrencyZero(),
            $"{assignmentQty:F2} option is cash settled on {assignment.Date:d}. The premium and the cash paid are taxed on that date as a separate disposal.",
            taxMatchType, taxableStatus) with { IsDisposal = false };
    }

    /// <summary>
    /// The disposal made when a written cash-settled option is assigned: the premium is the consideration and the cash paid is the cost.
    /// </summary>
    private static OptionTradeTaxCalculation CreateCashSettlementDisposal(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, TaxMatchType taxMatchType,
        decimal assignmentQty, WrappedMoney premium, WrappedMoney cashPaid, TaxableStatus taxableStatus)
    {
        OptionTradeTaxCalculation written = tradePairSorter.DisposalTrade;
        OptionTradeTaxCalculation assignment = tradePairSorter.AcquisitionTrade;
        OptionTrade assignmentTrade = assignment.TradeList.OfType<OptionTrade>().First(trade => trade.TradeReason == TradeReason.OptionAssigned);
        // Keep the premium and the costs of writing the option separate: a trade's gross proceeds cannot be negative,
        // but the net premium can be if the costs were more than the premium.
        List<Trade> writeTrades = [.. written.TradeList.Where(trade => trade.TradeReason == TradeReason.OrderedTrade)];
        decimal proportion = written.OrderedTradeQty == 0 ? 0 : assignmentQty / written.OrderedTradeQty;
        decimal grossPremium = writeTrades.Sum(trade => trade.GrossProceed.BaseCurrencyAmount.Amount) * proportion;
        decimal writingCosts = writeTrades.SelectMany(trade => trade.Expenses).Sum(expense => expense.BaseCurrencyAmount.Amount) * proportion;
        OptionTrade settlementTrade = new()
        {
            AssetName = assignmentTrade.AssetName,
            Date = assignmentTrade.Date,
            Underlying = assignmentTrade.Underlying,
            StrikePrice = assignmentTrade.StrikePrice,
            ExpiryDate = assignmentTrade.ExpiryDate,
            PUTCALL = assignmentTrade.PUTCALL,
            Multiplier = assignmentTrade.Multiplier,
            SettlementMethod = SettlementMethods.CASH,
            AcquisitionDisposal = TradeType.DISPOSAL,
            TradeReason = TradeReason.OptionAssigned,
            Quantity = assignmentQty,
            GrossProceed = new DescribedMoney(grossPremium, WrappedMoney.BaseCurrency, 1, "Premium received"),
            Expenses = writingCosts == 0 ? [] : [new DescribedMoney(writingCosts, WrappedMoney.BaseCurrency, 1, "Costs of writing the option")],
            Description = $"Cash settlement of {assignmentQty:0.##} option(s) written on {written.Date:d}: the premium is the consideration and the " +
                $"{cashPaid} paid is an incidental cost (TCGA 1992 s144A(2))",
        };
        OptionTradeTaxCalculation disposal = new([settlementTrade])
        {
            ResidencyStatusAtTrade = assignment.ResidencyStatusAtTrade,
            TaxableDate = assignment.TaxableDate,
        };
        disposal.MatchHistory.Add(new TradeMatch
        {
            Date = DateOnly.FromDateTime(settlementTrade.Date),
            AssetName = settlementTrade.AssetName,
            TradeMatchType = taxMatchType,
            MatchAcquisitionQty = assignmentQty,
            MatchDisposalQty = assignmentQty,
            BaseCurrencyMatchAllowableCost = cashPaid,
            BaseCurrencyMatchDisposalProceed = premium,
            MatchedBuyTrade = assignment,
            MatchedSellTrade = disposal,
            AdditionalInformation = $"Option written on {written.Date:d} (ID:{written.Id}) and cash settled. Premium {premium}, cash paid {cashPaid}.",
            IsTaxable = taxableStatus
        });
        disposal.MatchQty(assignmentQty);
        return disposal;
    }

    /// <summary>
    /// If a written option is closed in a later tax year, list the closing cost as a tax refund for the tax year the option was written.
    /// Returns false if the option is closed in the same tax year, the user chose to deduct the closing cost in the tax year the option was written,
    /// or the match is not taxable, in which case the closing cost should be deducted normally.
    /// Tax years are based on the taxable date, so trades during temporary non-residence count in the year of return.
    /// </summary>
    private bool RefundIfNotInSameYear(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, WrappedMoney refundAmount, string closingDescription,
        TaxableStatus taxableStatus)
    {
        // A premium that was never taxed, e.g. an option written while non-resident, has nothing to refund.
        if (taxableStatus == TaxableStatus.NON_TAXABLE) return false;
        if (optionCalculationSetting?.DeductClosingCostInWrittenTaxYear is true) return false;
        int writtenTaxYear = taxYear.ToTaxYear(tradePairSorter.EarlierTrade.TaxableDate);
        int closingTaxYear = taxYear.ToTaxYear(tradePairSorter.LatterTrade.TaxableDate);
        if (writtenTaxYear == closingTaxYear) return false;
        tradePairSorter.DisposalTrade.TaxRepayList.Add(
            new TaxRepay(
            WrittenTaxYear: writtenTaxYear,
            ClosingTaxYear: closingTaxYear,
            RefundAmount: refundAmount,
            Reason: $"Sold option {tradePairSorter.EarlierTrade.AssetName} " +
            $"with ID:{tradePairSorter.EarlierTrade.Id} on {tradePairSorter.EarlierTrade.Date:d} " +
            $"and {closingDescription} in later tax year with trade ID:{tradePairSorter.LatterTrade.Id}"
            ));
        return true;
    }

    private static TradeMatch CreateTradeMatch(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, decimal matchQty, WrappedMoney allowableCost,
        WrappedMoney disposalProceed, string additionalInfo, TaxMatchType taxMatchType, TaxableStatus taxableStatus)
    {
        return new TradeMatch
        {
            Date = DateOnly.FromDateTime(tradePairSorter.DisposalTrade.Date),
            AssetName = tradePairSorter.DisposalTrade.AssetName,
            TradeMatchType = taxMatchType,
            MatchAcquisitionQty = matchQty,
            MatchDisposalQty = matchQty,
            BaseCurrencyMatchAllowableCost = allowableCost,
            BaseCurrencyMatchDisposalProceed = disposalProceed,
            MatchedBuyTrade = tradePairSorter.AcquisitionTrade,
            MatchedSellTrade = tradePairSorter.DisposalTrade,
            AdditionalInformation = additionalInfo,
            IsTaxable = taxableStatus
        };
    }

    private static void AssignTradeMatch(TradePairSorter<OptionTradeTaxCalculation> tradePairSorter, decimal quantity, TradeMatch acquisitionTradeMatch, TradeMatch disposalTradeMatch)
    {
        if (tradePairSorter.DisposalMatchQuantity == 0 && tradePairSorter.AcquisitionMatchQuantity == 0) return;
        tradePairSorter.AcquisitionTrade.MatchQty(quantity);
        tradePairSorter.AcquisitionTrade.MatchHistory.Add(acquisitionTradeMatch);
        tradePairSorter.DisposalTrade.MatchQty(quantity);
        tradePairSorter.DisposalTrade.MatchHistory.Add(disposalTradeMatch);
        tradePairSorter.UpdateQuantity();
    }
}
