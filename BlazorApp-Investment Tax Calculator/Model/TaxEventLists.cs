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
            Trades.AddRange(WithoutDuplicates(Trades, taxEventLists.Trades));
            Dividends.AddRange(WithoutDuplicates(Dividends, taxEventLists.Dividends));
            InterestIncomes.AddRange(WithoutDuplicates(InterestIncomes, taxEventLists.InterestIncomes));
            CorporateActions.AddRange(WithoutDuplicates(CorporateActions, taxEventLists.CorporateActions));
            OptionTrades.AddRange(WithoutDuplicates(OptionTrades, taxEventLists.OptionTrades));
            FutureContractTrades.AddRange(WithoutDuplicates(FutureContractTrades, taxEventLists.FutureContractTrades));
            CashSettlements.AddRange(WithoutDuplicates(CashSettlements, taxEventLists.CashSettlements));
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
            Trades = Duplicates(Trades, other.Trades),
            Dividends = Duplicates(Dividends, other.Dividends),
            InterestIncomes = Duplicates(InterestIncomes, other.InterestIncomes),
            CorporateActions = Duplicates(CorporateActions, other.CorporateActions),
            OptionTrades = Duplicates(OptionTrades, other.OptionTrades),
            FutureContractTrades = Duplicates(FutureContractTrades, other.FutureContractTrades),
            CashSettlements = Duplicates(CashSettlements, other.CashSettlements)
        };
    }

    /// <summary>
    /// An imported event is a duplicate of an existing one if any of their signatures match (see
    /// <see cref="TaxEvent.GetDuplicateSignatures"/>).
    /// </summary>
    private static List<T> Duplicates<T>(IEnumerable<T> existing, IEnumerable<T> imported) where T : TaxEvent
    {
        HashSet<string> existingSignatures = [.. existing.SelectMany(taxEvent => taxEvent.GetDuplicateSignatures())];
        return [.. imported.Where(taxEvent => taxEvent.GetDuplicateSignatures().Any(existingSignatures.Contains))];
    }

    private static List<T> WithoutDuplicates<T>(IEnumerable<T> existing, IEnumerable<T> imported) where T : TaxEvent
    {
        HashSet<T> duplicates = new(Duplicates(existing, imported), ReferenceEqualityComparer.Instance);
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
