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

    private static OptionTrade CallTrade(string date, TradeType type, decimal qty, decimal proceeds) => new()
    {
        AssetName = "XYZ  19-Dec-25C50",
        Date = DateTime.Parse(date, CultureInfo.InvariantCulture),
        Underlying = "XYZ",
        StrikePrice = new WrappedMoney(50),
        ExpiryDate = DateTime.Parse("19-Dec-25 16:20:00", CultureInfo.InvariantCulture),
        PUTCALL = PUTCALL.CALL,
        Multiplier = 100,
        TradeReason = TradeReason.OrderedTrade,
        Quantity = qty,
        GrossProceed = new DescribedMoney(proceeds, "GBP", 1),
        AcquisitionDisposal = type,
        Description = $"{type}"
    };

    /// <summary>
    /// 2 calls bought before leaving (£100 each) and 2 while away (£50 each), pool average £75. 3 sold while away for £600:
    /// the 2 bought while away are not taxable, the other is taxable on return. The last one, sold after return for £250, is taxable.
    /// </summary>
    [Fact]
    public void ContractsBoughtWhileAwayAreTaxableWhenSoldAfterReturn()
    {
        ResidencyStatusRecord residency = Residency("2023-04-06", "2025-04-05", ResidencyStatus.TemporaryNonResident);
        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(
            [CallTrade("01-Mar-23 10:00:00", TradeType.ACQUISITION, 2, 200),
             CallTrade("01-Jun-23 10:00:00", TradeType.ACQUISITION, 2, 100),
             CallTrade("01-Sep-23 10:00:00", TradeType.DISPOSAL, 3, 600),
             CallTrade("01-Jun-25 10:00:00", TradeType.DISPOSAL, 1, 250)], out _, residency);

        TradeCalculationResult summary = new(new UKTaxYear(), residency);
        summary.SetResult(result);
        summary.GetNumberOfDisposals([2025]).ShouldBe(2);
        summary.GetDisposalProceeds([2025]).ShouldBe(new WrappedMoney(450)); // 200 (1 of 3 sold while away) + 250
        summary.GetAllowableCosts([2025]).ShouldBe(new WrappedMoney(150));
        summary.GetTotalGain([2025]).ShouldBe(new WrappedMoney(300));
    }

    /// <summary>
    /// With "deduct closing cost in the tax year written" selected, a put written while non-resident and bought back or assigned
    /// after returning still has nothing taxable in either year, and no refund.
    /// </summary>
    [Theory]
    [InlineData(TradeReason.OrderedTrade, 100)]
    [InlineData(TradeReason.OptionAssigned, 0)]
    public void PutWrittenWhileNonResidentWithDeductInWrittenYearSetting(TradeReason closingReason, decimal closingCost)
    {
        ResidencyStatusRecord residency = Residency("2023-04-06", "2024-04-05", ResidencyStatus.NonResident);
        List<TaxEvent> events = [PutTrade("01-Mar-24 10:00:00", TradeType.DISPOSAL, TradeReason.OrderedTrade, 300),
            PutTrade("19-Apr-24 16:20:00", TradeType.ACQUISITION, closingReason, closingCost)];
        if (closingReason == TradeReason.OptionAssigned) events.Add(AssignedShares("19-Apr-24 16:20:00"));
        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(events, out _, residency,
            new OptionCalculationSetting { DeductClosingCostInWrittenTaxYear = true });

        result.OfType<OptionTradeTaxCalculation>().SelectMany(trade => trade.TaxRepayList).ShouldBeEmpty();
        TradeCalculationResult summary = new(new UKTaxYear(), residency);
        summary.SetResult(result);
        summary.GetNumberOfDisposals([2023, 2024], AssetGroupType.OTHERASSETS).ShouldBe(0);
        summary.GetTotalGain([2023, 2024], AssetGroupType.OTHERASSETS).ShouldBe(WrappedMoney.GetBaseCurrencyZero());
        summary.GetTotalLoss([2023, 2024], AssetGroupType.OTHERASSETS).ShouldBe(WrappedMoney.GetBaseCurrencyZero());
    }

    /// <summary>
    /// With "deduct closing cost in the tax year written" selected, a put written while resident (2023/24) and bought back while
    /// non-resident (2024/25) has its buyback cost deducted in 2023/24, the same net result as the default £300 gain less the £100 refund.
    /// </summary>
    [Fact]
    public void PutWrittenWhileResidentBoughtBackWhileNonResidentWithDeductInWrittenYearSetting()
    {
        ResidencyStatusRecord residency = Residency("2024-04-06", "2027-04-05", ResidencyStatus.NonResident);
        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(
            [PutTrade("01-Mar-24 10:00:00", TradeType.DISPOSAL, TradeReason.OrderedTrade, 300),
             PutTrade("15-Apr-24 10:00:00", TradeType.ACQUISITION, TradeReason.OrderedTrade, 100)], out _, residency,
            new OptionCalculationSetting { DeductClosingCostInWrittenTaxYear = true });

        result.OfType<OptionTradeTaxCalculation>().SelectMany(trade => trade.TaxRepayList).ShouldBeEmpty();
        TradeCalculationResult summary = new(new UKTaxYear(), residency);
        summary.SetResult(result);
        summary.GetTotalGain([2023]).ShouldBe(new WrappedMoney(200));
    }

    /// <summary>
    /// A cash-settled put written for £300 in 2023/24 and assigned in 2024/25 with £800 paid. Under TCGA 1992 s144A(2) the grant and the
    /// payment are one disposal made at exercise, so its taxability follows residency at exercise: written while resident and assigned
    /// while non-resident is not taxable (premium refunded to 2023/24); written while non-resident and assigned while resident is a
    /// £500 allowable loss in 2024/25.
    /// </summary>
    [Theory]
    [InlineData("2024-04-06", "2027-04-05", 300, 0)]
    [InlineData("2023-04-06", "2024-04-05", 0, -500)]
    public void CashSettledPutAssignedAcrossResidencyChange(string nonResidentStart, string nonResidentEnd, decimal expectedRefund, decimal expectedLossIn2024)
    {
        ResidencyStatusRecord residency = Residency(nonResidentStart, nonResidentEnd, ResidencyStatus.NonResident);
        CashSettlement settlement = new()
        {
            AssetName = Put,
            Date = DateTime.Parse("19-Apr-24 16:20:00", CultureInfo.InvariantCulture),
            Description = "Option Cash Settlement for: Assignment",
            TradeReason = TradeReason.OptionAssigned,
            Amount = new DescribedMoney(-800, "GBP", 1)
        };
        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(
            [PutTrade("01-Mar-24 10:00:00", TradeType.DISPOSAL, TradeReason.OrderedTrade, 300),
             PutTrade("19-Apr-24 16:20:00", TradeType.ACQUISITION, TradeReason.OptionAssigned, 0), settlement], out _, residency);

        result.OfType<OptionTradeTaxCalculation>().SelectMany(trade => trade.TaxRepayList).Sum(refund => refund.RefundAmount.Amount).ShouldBe(expectedRefund);
        TradeCalculationResult summary = new(new UKTaxYear(), residency);
        summary.SetResult(result);
        summary.GetTotalLoss([2024]).ShouldBe(new WrappedMoney(expectedLossIn2024));
        summary.GetTotalGain([2024]).ShouldBe(WrappedMoney.GetBaseCurrencyZero());
    }

    /// <summary>
    /// Number of disposals: a put written and assigned with delivery of shares in the same tax year is part of the share purchase
    /// (TCGA 1992 s144(2)), so it is not a disposal. A put written and bought back is.
    /// </summary>
    [Theory]
    [InlineData(TradeReason.OptionAssigned, 0)]
    [InlineData(TradeReason.OrderedTrade, 1)]
    public void WrittenPutCountsAsDisposalOnlyWhenNotAssignedWithShares(TradeReason closingReason, int expectedDisposals)
    {
        ResidencyStatusRecord residency = new();
        List<TaxEvent> events = [PutTrade("10-Apr-24 10:00:00", TradeType.DISPOSAL, TradeReason.OrderedTrade, 300),
            PutTrade("19-Apr-24 16:20:00", TradeType.ACQUISITION, closingReason, closingReason == TradeReason.OrderedTrade ? 100 : 0)];
        if (closingReason == TradeReason.OptionAssigned) events.Add(AssignedShares("19-Apr-24 16:20:00"));
        List<ITradeTaxCalculation> result = TradeCalculationHelper.CalculateTrades(events, out _, residency);

        TradeCalculationResult summary = new(new UKTaxYear(), residency);
        summary.SetResult(result);
        summary.GetNumberOfDisposals([2024], AssetGroupType.OTHERASSETS).ShouldBe(expectedDisposals);
    }
}
