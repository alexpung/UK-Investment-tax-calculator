using InvestmentTaxCalculator.Model;

using System.Globalization;
using System.Text.Json;

namespace InvestmentTaxCalculator.Services;

public class ExportTaxEventService(TaxEventLists taxEventLists, ResidencyStatusRecord residencyStatusRecord, ShareIdentityRegistry shareIdentityRegistry)
{
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true };

    /// <summary>
    /// File name for an export made at <paramref name="exportTime"/>. Year first, so sorting by name also sorts by time.
    /// </summary>
    public static string GetFileName(DateTime exportTime) =>
        $"data {exportTime.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture)}.json";

    public string SerialiseTaxEvents()
    {
        ExportImportData exportData = new()
        {
            Trades = taxEventLists.Trades,
            CorporateActions = taxEventLists.CorporateActions,
            Dividends = taxEventLists.Dividends,
            OptionTrades = taxEventLists.OptionTrades,
            FutureContractTrades = taxEventLists.FutureContractTrades,
            CashSettlements = taxEventLists.CashSettlements,
            InterestIncomes = taxEventLists.InterestIncomes,
            ResidencyStatusRanges = residencyStatusRecord.Ranges,
            ShareIdentityLinks = [.. shareIdentityRegistry.ManualLinks]
        };
        return JsonSerializer.Serialize(exportData, _options);
    }
}
