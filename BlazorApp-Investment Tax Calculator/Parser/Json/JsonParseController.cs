using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Services;

using System.Text.Json;
using System.Text.Json.Serialization;

namespace InvestmentTaxCalculator.Parser.Json;

public class JsonParseController(AssetTypeToLoadSetting assetTypeToLoadSetting, ResidencyStatusRecord residencyStatusRecord,
    ShareIdentityRegistry shareIdentityRegistry) : ITaxEventFileParser
{
    public TaxEventLists ParseFile(string data)
    {
        TaxEventLists resultFiltered = new();
        ExportImportData? result = JsonSerializer.Deserialize(data, MyJsonContext.Default.ExportImportData);
        if (result == null) return resultFiltered;
        RemoveShortPositionPrefixFromFutureNames(result.FutureContractTrades);
        RestoreFxTrades(result.Trades);
        if (result.ResidencyStatusRanges is { Count: > 0 })
        {
            residencyStatusRecord.Ranges = result.ResidencyStatusRanges;
        }
        if (result.ShareIdentityLinks is { Count: > 0 })
        {
            // Restore user declared share links so they apply when the imported events are registered.
            shareIdentityRegistry.ImportManualLinks(result.ShareIdentityLinks);
        }
        resultFiltered = assetTypeToLoadSetting.FilterTaxEvent(result);
        return resultFiltered;
    }

    /// <summary>
    /// Earlier versions renamed a future trade in a short position to "Short &lt;contract&gt;" when calculating, and a session exported
    /// after calculating kept that name, which split the trades of one contract into two assets on the next calculation.
    /// The short position is now worked out on every calculation, so restore the contract name. A contract name cannot start with
    /// the prefix (broker symbols have no space, and the manual entry form and calculation refuse such names), so only names given
    /// by the old calculation are changed.
    /// </summary>
    private static void RemoveShortPositionPrefixFromFutureNames(IEnumerable<FutureContractTrade> trades)
    {
        foreach (FutureContractTrade trade in trades)
        {
            while (trade.AssetName.StartsWith(FutureContractTrade.ShortPositionPrefix, StringComparison.Ordinal))
            {
                trade.AssetName = trade.AssetName[FutureContractTrade.ShortPositionPrefix.Length..];
            }
        }
    }

    /// <summary>
    /// Earlier versions saved FX trades as plain trades with the FX asset type. Restore them as <see cref="FxTrade"/> so they are
    /// shown and edited as FX trades again.
    /// </summary>
    private static void RestoreFxTrades(List<Trade> trades)
    {
        for (int i = 0; i < trades.Count; i++)
        {
            Trade trade = trades[i];
            if (trade.GetType() != typeof(Trade) || trade.AssetType != AssetCategoryType.FX) continue;
            trades[i] = new FxTrade
            {
                AssetName = trade.AssetName,
                Date = trade.Date,
                Isin = trade.Isin,
                AcquisitionDisposal = trade.AcquisitionDisposal,
                Quantity = trade.Quantity,
                GrossProceed = trade.GrossProceed,
                SavedDescription = trade.SavedDescription,
                Expenses = trade.Expenses,
                TradeReason = trade.TradeReason,
            };
        }
    }

    public bool CheckFileValidity(string data, string contentType)
    {
        return contentType == "application/json";
    }
}


/// <summary>
/// Workaround due to trimmer problem https://github.com/dotnet/runtime/issues/62242
/// </summary>
[JsonSerializable(typeof(TaxEventLists))]
[JsonSerializable(typeof(ExportImportData))]
[JsonSerializable(typeof(ExcessReportableIncome))]
[JsonSerializable(typeof(FundEqualisation))]
[JsonSerializable(typeof(ShareIdentityLink))]
internal partial class MyJsonContext : JsonSerializerContext { }
