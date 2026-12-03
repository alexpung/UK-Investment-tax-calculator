using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.TaxEvents;

using UnitTest.Helper;

namespace UnitTest.Test.TradeCalculations.Futures;

/// <summary>
/// A short position is shown and pooled as "Short &lt;contract&gt;", so a contract whose own name starts with "Short " would be
/// mixed up with the short position of another contract. Such names are refused.
/// </summary>
public class FutureContractShortPrefixNameTest
{
    [Theory]
    [InlineData("Short Gilt", true)]
    [InlineData("short gilt", true)]
    [InlineData("SHORT GILT", true)]
    [InlineData("  Short Gilt", true)]
    [InlineData("Gilt", false)]
    [InlineData("Short", false)]
    [InlineData("Shortfall", false)]
    [InlineData("ShortGilt", false)]
    [InlineData("Gilt Short", false)]
    public void ContractNameStartingWithShortPrefixIsReserved(string contractName, bool reserved)
    {
        FutureContractTrade.HasReservedShortPositionPrefix(contractName).ShouldBe(reserved);
    }

    [Fact]
    public void CalculationRefusesContractNamedWithShortPrefix()
    {
        // Without the check the long "Short Gilt" contract and the short position of "Gilt" share one asset name and pool.
        FutureContractTrade shortGilt = CreateTrade("Gilt", TradeType.DISPOSAL, new DateTime(2024, 1, 2, 10, 0, 0));
        FutureContractTrade longShortGilt = CreateTrade("Short Gilt", TradeType.ACQUISITION, new DateTime(2024, 1, 3, 10, 0, 0));

        ArgumentException exception = Should.Throw<ArgumentException>(() =>
            TradeCalculationHelper.CalculateTrades([shortGilt, longShortGilt], out _));

        exception.Message.ShouldBe(FutureContractTrade.ReservedShortPositionPrefixMessage("Short Gilt"));
        exception.Message.ShouldContain("Sell (short)");
    }

    private static FutureContractTrade CreateTrade(string assetName, TradeType side, DateTime date) => new()
    {
        AssetName = assetName,
        AcquisitionDisposal = side,
        Date = date,
        Description = "",
        Quantity = 1,
        Expenses = [],
        GrossProceed = new() { Amount = WrappedMoney.GetBaseCurrencyZero() },
        ContractValue = new() { Amount = new WrappedMoney(100000m), FxRate = 1m }
    };
}
