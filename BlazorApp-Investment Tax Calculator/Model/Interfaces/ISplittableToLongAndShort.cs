using InvestmentTaxCalculator.Enumerations;

namespace InvestmentTaxCalculator.Model.Interfaces;
public interface ISplittableToLongAndShort<out T>
{
    public PositionType PositionType { get; set; }
    public T SplitTrade(decimal qty);
    /// <summary>
    /// Create a copy of the whole trade, so calculation can tag and rename it without changing the imported trade.
    /// </summary>
    public T CopyTrade();
}