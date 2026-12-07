using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;

namespace InvestmentTaxCalculator.Services;

/// <summary>
/// Removes entries that cannot be assigned to a holding: they carry no ISIN and are recorded under a ticker that more
/// than one share has traded under (a ticker recycled by an unrelated company). Such an entry would otherwise be
/// applied to whichever of those shares happened to be imported first or last, silently changing the wrong holding.
/// Affected are trades, returns of capital, and the excess reportable income (ERI) and fund equalisation entries the
/// user adds: everything that changes a holding's quantity or cost.
///
/// Only a ticker shared by two shares with different ISINs is ambiguous: an ISIN-less entry always joins the share
/// already known under its ticker, so a share only ever traded without an ISIN has its ticker to itself, and its
/// ISIN-less entries are kept. Broker imports record ISINs, so in practice this affects entries added by hand or saved
/// by older versions before the second share's data was imported. The user is told what was removed so they can add
/// the entry again in a way that identifies the share: a trade with its ISIN, a return of capital (which can only be
/// imported) from a statement that records its ISIN, an ERI or equalisation by choosing the fund from the list.
///
/// Removal undoes everything the entry did when it was added, so adding it again does not double count:
/// an ERI's income entry (added with it) is removed with it, and the amount an equalisation deducted from an income
/// event is added back to that event.
/// </summary>
public static class AmbiguousTickerEntryRemover
{
    /// <summary>
    /// Remove the ambiguous entries from <paramref name="taxEventLists"/>. <paramref name="shareIdentityRegistry"/>
    /// must have registered the current events. Returns one message per removed entry, for the user.
    /// </summary>
    public static List<string> RemoveAmbiguousEntries(TaxEventLists taxEventLists, ShareIdentityRegistry shareIdentityRegistry)
    {
        List<string> messages = [];
        bool IsAmbiguous(TaxEvent entry) =>
            string.IsNullOrEmpty(entry.Isin) && shareIdentityRegistry.GetSharesTradedAs(entry.AssetName).Count > 1;

        // Options and futures are kept in their own lists and named by contract, not by the underlying's ticker.
        foreach (Trade trade in taxEventLists.Trades.Where(IsAmbiguous).OrderBy(trade => trade.Date).ToList())
        {
            taxEventLists.Trades.Remove(trade);
            string action = trade.AcquisitionDisposal == TradeType.ACQUISITION ? "buying" : "selling";
            messages.Add($"Removed the trade {action} {trade.Quantity} {trade.AssetName} on {trade.Date:d} for {trade.GrossProceed.Amount}. " +
                $"{DescribeAmbiguity(trade, shareIdentityRegistry)} Add it again on the Add Manual Entries page, with the ISIN of the share it was for.");
        }

        foreach (ReturnOfCapitalCorporateAction returnOfCapital in taxEventLists.CorporateActions.OfType<ReturnOfCapitalCorporateAction>()
            .Where(IsAmbiguous).OrderBy(action => action.Date).ToList())
        {
            taxEventLists.CorporateActions.Remove(returnOfCapital);
            messages.Add($"Removed the return of capital of {returnOfCapital.Amount.BaseCurrencyAmount} for {returnOfCapital.AssetName} on {returnOfCapital.Date:d}. " +
                $"{DescribeAmbiguity(returnOfCapital, shareIdentityRegistry)} Import it again from a broker statement that records the share's ISIN.");
        }

        List<CorporateAction> ambiguousEntries = [.. taxEventLists.CorporateActions
            .Where(action => action is ExcessReportableIncome or FundEqualisation)
            .Where(IsAmbiguous)];

        // ERI first: an equalisation can reduce the income entry of an ERI removed here, and then has nothing to restore.
        foreach (ExcessReportableIncome eri in ambiguousEntries.OfType<ExcessReportableIncome>())
        {
            taxEventLists.CorporateActions.Remove(eri);
            bool incomeRemoved = RemoveEriIncomeEntry(taxEventLists, eri);
            messages.Add($"Removed the ERI of {eri.Amount.BaseCurrencyAmount} for {eri.AssetName} paid on {eri.Date:d}" +
                $"{(incomeRemoved ? ", and its income entry" : "")}. {DescribeAmbiguity(eri, shareIdentityRegistry)} " +
                AddAgainInstruction);
        }

        foreach (FundEqualisation equalisation in ambiguousEntries.OfType<FundEqualisation>())
        {
            taxEventLists.CorporateActions.Remove(equalisation);
            string incomeOutcome = RestoreReducedIncome(taxEventLists, equalisation) switch
            {
                true => $"The {equalisation.Amount.BaseCurrencyAmount} it took off the income paid on {equalisation.Date:d} has been added back.",
                false => $"The income it was taken off could not be found: check the income paid on {equalisation.Date:d}.",
            };
            messages.Add($"Removed the equalisation of {equalisation.Amount.BaseCurrencyAmount} for {equalisation.AssetName} " +
                $"on {equalisation.Date:d}. {DescribeAmbiguity(equalisation, shareIdentityRegistry)} {incomeOutcome} " +
                AddAgainInstruction);
        }
        return messages;
    }

    private const string AddAgainInstruction = "Add it again on the ERI and Equalisation page.";

    private static string DescribeAmbiguity(TaxEvent entry, ShareIdentityRegistry shareIdentityRegistry)
    {
        IReadOnlyList<ShareIdentity> shares = shareIdentityRegistry.GetSharesTradedAs(entry.AssetName);
        // Told apart by ISIN; a share without one (not normally possible here) by the name it is reported under.
        IEnumerable<string> shareIds = shares.Select(share =>
            share.Isins.MaxBy(isin => share.GetIsinLastSeen(isin) ?? DateTime.MinValue) ?? share.UniqueTicker);
        string count = shares.Count == 2 ? "two" : shares.Count.ToString();
        return $"It has no ISIN, and {entry.AssetName} is the ticker of {count} different shares ({string.Join(", ", shareIds)}), " +
            "so it can't be matched to a holding.";
    }

    /// <summary>
    /// The ERI page adds an income entry with every ERI, under the same name, date and ISIN.
    /// </summary>
    private static bool RemoveEriIncomeEntry(TaxEventLists taxEventLists, ExcessReportableIncome eri)
    {
        if (eri.IncomeType == ExcessReportableIncomeType.DIVIDEND)
        {
            Dividend? dividend = taxEventLists.Dividends.Find(dividend => dividend.DividendType == DividendType.EXCESS_REPORTABLE_INCOME && IsSameEntry(dividend, eri));
            return dividend is not null && taxEventLists.Dividends.Remove(dividend);
        }
        InterestIncome? interest = taxEventLists.InterestIncomes.Find(interest => interest.InterestType == InterestType.EXCESSREPORTABLEINCOME && IsSameEntry(interest, eri));
        return interest is not null && taxEventLists.InterestIncomes.Remove(interest);
    }

    private static bool IsSameEntry(TaxEvent income, ExcessReportableIncome eri) =>
        income.AssetName == eri.AssetName && income.Date == eri.Date && string.IsNullOrEmpty(income.Isin);

    /// <summary>
    /// Add back the amount the equalisation page deducted from the income event when the equalisation was added,
    /// found by the note the page appended to that event's description.
    /// </summary>
    private static bool RestoreReducedIncome(TaxEventLists taxEventLists, FundEqualisation equalisation)
    {
        WrappedMoney reduction = equalisation.Amount.BaseCurrencyAmount;
        string note = $" (Reduced by equalisation of {reduction})";

        Dividend? dividend = taxEventLists.Dividends.Find(dividend => dividend.DividendType != DividendType.WITHHOLDING &&
            IsReducedBy(dividend, dividend.Proceed, equalisation, note));
        if (dividend is not null)
        {
            dividend.Proceed = AddBack(dividend.Proceed, reduction, note);
            return true;
        }
        int interestIndex = taxEventLists.InterestIncomes.FindIndex(interest => IsReducedBy(interest, interest.Amount, equalisation, note));
        if (interestIndex >= 0)
        {
            InterestIncome interest = taxEventLists.InterestIncomes[interestIndex];
            taxEventLists.InterestIncomes[interestIndex] = interest with { Amount = AddBack(interest.Amount, reduction, note) };
            return true;
        }
        return false;
    }

    private static bool IsReducedBy(TaxEvent income, DescribedMoney amount, FundEqualisation equalisation, string note) =>
        income.Date == equalisation.Date &&
        income.AssetName == equalisation.AssetName &&
        amount.Description.Contains(note, StringComparison.Ordinal);

    /// <summary>
    /// The reverse of the equalisation page's reduction: the same base currency amount converted at the event's own rate.
    /// </summary>
    private static DescribedMoney AddBack(DescribedMoney amount, WrappedMoney reduction, string note)
    {
        int noteIndex = amount.Description.LastIndexOf(note, StringComparison.Ordinal);
        return new DescribedMoney
        {
            Amount = amount.Amount + new WrappedMoney(reduction.Amount / amount.FxRate, amount.Amount.Currency),
            FxRate = amount.FxRate,
            Description = amount.Description.Remove(noteIndex, note.Length),
        };
    }
}
