using InvestmentTaxCalculator.Enumerations;
using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.Interfaces;
using InvestmentTaxCalculator.Model.TaxEvents;
using InvestmentTaxCalculator.Model.UkTaxModel;
using InvestmentTaxCalculator.Model.UkTaxModel.Options;

using System.Globalization;

using UnitTest.Helper;

namespace UnitTest.Test.Reproduction;

/// <summary>
/// Written options and residency: no refund for a premium that was never taxed, no double deduction of an assigned premium
/// during temporary non-residence, and option disposals with nothing taxable are not counted.
/// </summary>
public class OptionResidencyTest
{
    private const string Put = "XYZ  19-Apr-24P50";

    private static OptionTrade PutTrade(string date, TradeType type, TradeReason reason, decimal proceeds, string expiry = "19-Apr-24 16:20:00") => new()
    {
        AssetName = Put,
        Date = DateTime.Parse(date, CultureInfo.InvariantCulture),
        Underlying = "XYZ",
        StrikePrice = new WrappedMoney(50),
        ExpiryDate = DateTime.Parse(expiry, CultureInfo.InvariantCulture),
        PUTCALL = PUTCALL.PUT,
        Multiplier = 100,
        TradeReason = reason,
        Quantity = 1,
        GrossProceed = new DescribedMoney(proceeds, "GBP", 1),
        AcquisitionDisposal = type,
        Description = $"{reason} {type}"
    };

    private static Trade AssignedShares(string date) => new()
    {
        AssetName = "XYZ",
        Date = DateTime.Parse(date, CultureInfo.InvariantCulture),
        Quantity = 100,
        GrossProceed = new DescribedMoney(5000, "GBP", 1),
        AcquisitionDisposal = TradeType.ACQUISITION,
        Description = "Assigned put",
        TradeReason = TradeReason.OptionAssigned
    };

    private static ResidencyStatusRecord Residency(string start, string end, ResidencyStatus status)
    {
        ResidencyStatusRecord record = new();
        record.SetResidencyStatus(DateOnly.Parse(start, CultureInfo.InvariantCulture), DateOnly.Parse(end, CultureInfo.InvariantCulture), status);
        return record;
    }

    [Fact]
    public void PutWrittenWhileNonResidentAndBoughtBackLaterHasNoRefund()
    {
        ResidencyStatusRecord residency = Residency("2023-04-06", "2024-04-05", ResidencyStatus.NonResident);
        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(
            [PutTrade("01-Mar-24 10:00:00", TradeType.DISPOSAL, TradeReason.OrderedTrade, 300),
             PutTrade("15-Apr-24 10:00:00", TradeType.ACQUISITION, TradeReason.OrderedTrade, 100)], out _, residency);

        result.OfType<OptionTradeTaxCalculation>().SelectMany(trade => trade.TaxRepayList).ShouldBeEmpty();
    }

    [Fact]
    public void PutWrittenWhileNonResidentAndAssignedLaterHasNoRefund()
    {
        ResidencyStatusRecord residency = Residency("2023-04-06", "2024-04-05", ResidencyStatus.NonResident);
        Trade shares = AssignedShares("19-Apr-24 16:20:00");
        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(
            [PutTrade("01-Mar-24 10:00:00", TradeType.DISPOSAL, TradeReason.OrderedTrade, 300),
             PutTrade("19-Apr-24 16:20:00", TradeType.ACQUISITION, TradeReason.OptionAssigned, 0), shares], out _, residency);

        result.OfType<OptionTradeTaxCalculation>().SelectMany(trade => trade.TaxRepayList).ShouldBeEmpty();
        shares.NetProceed.ShouldBe(new WrappedMoney(4700));
    }

    [Fact]
    public void PutWrittenWhileResidentAndBoughtBackWhileNonResidentKeepsRefund()
    {
        ResidencyStatusRecord residency = Residency("2024-04-06", "2027-04-05", ResidencyStatus.NonResident);
        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(
            [PutTrade("01-Mar-24 10:00:00", TradeType.DISPOSAL, TradeReason.OrderedTrade, 300),
             PutTrade("15-Apr-24 10:00:00", TradeType.ACQUISITION, TradeReason.OrderedTrade, 100)], out _, residency);

        TaxRepay refund = result.OfType<OptionTradeTaxCalculation>().SelectMany(trade => trade.TaxRepayList).ShouldHaveSingleItem();
        refund.WrittenTaxYear.ShouldBe(2023);
        refund.RefundAmount.ShouldBe(new WrappedMoney(100));
    }

    [Fact]
    public void PutWrittenAndAssignedDuringTemporaryNonResidenceHasNoLoss()
    {
        ResidencyStatusRecord residency = Residency("2023-04-06", "2025-04-05", ResidencyStatus.TemporaryNonResident);
        Trade shares = AssignedShares("15-Sep-23 16:20:00");
        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(
            [PutTrade("01-Jun-23 10:00:00", TradeType.DISPOSAL, TradeReason.OrderedTrade, 300, "15-Sep-23 16:20:00"),
             PutTrade("15-Sep-23 16:20:00", TradeType.ACQUISITION, TradeReason.OptionAssigned, 0, "15-Sep-23 16:20:00"), shares], out _, residency);

        OptionTradeTaxCalculation written = result.OfType<OptionTradeTaxCalculation>().Single(trade => trade.AcquisitionDisposal == TradeType.DISPOSAL);
        written.TotalProceeds.ShouldBe(WrappedMoney.GetBaseCurrencyZero());
        written.Gain.ShouldBe(WrappedMoney.GetBaseCurrencyZero());
        shares.NetProceed.ShouldBe(new WrappedMoney(4700));

        TradeCalculationResult summary = new(new UKTaxYear(), residency);
        summary.SetResult(result);
        summary.GetNumberOfDisposals([2025]).ShouldBe(0);
        summary.GetTotalLoss([2025]).ShouldBe(WrappedMoney.GetBaseCurrencyZero());
    }

    [Fact]
    public void PutWrittenAndExpiredDuringTemporaryNonResidenceIsNotCounted()
    {
        ResidencyStatusRecord residency = Residency("2023-04-06", "2025-04-05", ResidencyStatus.TemporaryNonResident);
        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(
            [PutTrade("01-Jun-23 10:00:00", TradeType.DISPOSAL, TradeReason.OrderedTrade, 300, "15-Sep-23 16:20:00"),
             PutTrade("15-Sep-23 16:20:00", TradeType.ACQUISITION, TradeReason.Expired, 0, "15-Sep-23 16:20:00")], out _, residency);

        TradeCalculationResult summary = new(new UKTaxYear(), residency);
        summary.SetResult(result);
        summary.GetNumberOfDisposals([2025]).ShouldBe(0);
        summary.GetDisposalProceeds([2025]).ShouldBe(WrappedMoney.GetBaseCurrencyZero());
    }
}
