using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;

using System.Text.Json.Serialization;

namespace InvestmentTaxCalculator.Model;

public record TaxEventLists : IDividendLists, ITradeAndCorporateActionList
{
    public List<Trade> Trades { get; set; } = [];
    public List<CorporateAction> CorporateActions { get; set; } = [];
    public List<Dividend> Dividends { get; set; } = [];
    public List<OptionTrade> OptionTrades { get; set; } = [];
    public List<FutureContractTrade> FutureContractTrades { get; set; } = [];
    public List<CashSettlement> CashSettlements { get; set; } = [];
    public List<InterestIncome> InterestIncomes { get; set; } = [];
    [JsonIgnore]
    public IEnumerable<TaxEvent> AllEvents => Trades.Cast<TaxEvent>()
        .Concat(CorporateActions.Cast<TaxEvent>())
        .Concat(Dividends.Cast<TaxEvent>())
        .Concat(OptionTrades.Cast<TaxEvent>())
        .Concat(FutureContractTrades.Cast<TaxEvent>())
        .Concat(CashSettlements.Cast<TaxEvent>())
        .Concat(InterestIncomes.Cast<TaxEvent>());

    public void AddData(TaxEventLists taxEventLists)
    {
        AddData(taxEventLists, false);
    }

    public void AddData(TaxEventLists taxEventLists, bool skipDuplicates)
    {
        if (skipDuplicates)
        {
            Trades.AddRange(NotIn(Trades, taxEventLists.Trades));
            Dividends.AddRange(NotIn(Dividends, taxEventLists.Dividends));
            InterestIncomes.AddRange(NotIn(InterestIncomes, taxEventLists.InterestIncomes));
            CorporateActions.AddRange(NotIn(CorporateActions, taxEventLists.CorporateActions));
            OptionTrades.AddRange(NotIn(OptionTrades, taxEventLists.OptionTrades));
            FutureContractTrades.AddRange(NotIn(FutureContractTrades, taxEventLists.FutureContractTrades));
            CashSettlements.AddRange(NotIn(CashSettlements, taxEventLists.CashSettlements));
        }
        else
        {
            Trades.AddRange(taxEventLists.Trades);
            CorporateActions.AddRange(taxEventLists.CorporateActions);
            Dividends.AddRange(taxEventLists.Dividends);
            OptionTrades.AddRange(taxEventLists.OptionTrades);
            FutureContractTrades.AddRange(taxEventLists.FutureContractTrades);
            CashSettlements.AddRange(taxEventLists.CashSettlements);
            InterestIncomes.AddRange(taxEventLists.InterestIncomes);
        }
    }

    public TaxEventLists GetDuplicates(TaxEventLists other)
    {
        return new TaxEventLists
        {
            Trades = In(Trades, other.Trades),
            Dividends = In(Dividends, other.Dividends),
            InterestIncomes = In(InterestIncomes, other.InterestIncomes),
            CorporateActions = In(CorporateActions, other.CorporateActions),
            OptionTrades = In(OptionTrades, other.OptionTrades),
            FutureContractTrades = In(FutureContractTrades, other.FutureContractTrades),
            CashSettlements = In(CashSettlements, other.CashSettlements)
        };
    }

    /// <summary>
    /// The imported events that duplicate an existing one: the same signature, recorded for the same share.
    /// </summary>
    private static List<T> In<T>(IEnumerable<T> existing, IEnumerable<T> imported) where T : TaxEvent
    {
        ILookup<string, T> existingBySignature = existing.ToLookup(taxEvent => taxEvent.GetDuplicateSignature());
        return [.. imported.Where(taxEvent => existingBySignature[taxEvent.GetDuplicateSignature()].Any(taxEvent.IsSameShareByRecord))];
    }

    private static List<T> NotIn<T>(IEnumerable<T> existing, IEnumerable<T> imported) where T : TaxEvent
    {
        HashSet<T> duplicates = [.. In(existing, imported)];
        return [.. imported.Where(taxEvent => !duplicates.Contains(taxEvent))];
    }

    public void AddData(IEnumerable<TaxEvent> taxEvents)
    {
        foreach (TaxEvent taxEvent in taxEvents)
        {
            if (taxEvent is Trade and not OptionTrade and not FutureContractTrade) Trades.Add((Trade)taxEvent);
            if (taxEvent is CorporateAction corporateAction) CorporateActions.Add(corporateAction);
            if (taxEvent is Dividend dividend) Dividends.Add(dividend);
            if (taxEvent is OptionTrade optionTrade) OptionTrades.Add(optionTrade);
            if (taxEvent is FutureContractTrade futureContractTrade) FutureContractTrades.Add(futureContractTrade);
            if (taxEvent is CashSettlement cashSettlements) CashSettlements.Add(cashSettlements);
            if (taxEvent is InterestIncome interestIncome) InterestIncomes.Add(interestIncome);
        }
    }

    public int GetTotalNumberOfEvents()
    {
        return Trades.Count + CorporateActions.Count + Dividends.Count + OptionTrades.Count + FutureContractTrades.Count + CashSettlements.Count + InterestIncomes.Count;
    }
}
