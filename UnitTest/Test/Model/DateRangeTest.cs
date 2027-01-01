using InvestmentTaxCalculator.Model;
using InvestmentTaxCalculator.Model.UkTaxModel;

using Shouldly;

namespace UnitTest.Test.Model;

public class DateRangeTest
{
    private static readonly UKTaxYear _taxYear = new();

    [Fact]
    public void TaxYearRange_RunsFrom6AprilToTheEndOf5April()
    {
        DateRange range = DateRange.ForTaxYear(2021, _taxYear);

        range.From.ShouldBe(new DateTime(2021, 4, 6));
        range.To.ShouldBe(new DateTime(2022, 4, 5));
        range.EndOfTo!.Value.ShouldBeGreaterThan(new DateTime(2022, 4, 5, 23, 59, 59));
        range.EndOfTo!.Value.ShouldBeLessThan(new DateTime(2022, 4, 6));
        range.GetExactTaxYear(_taxYear).ShouldBe(2021);
    }

    [Theory]
    [InlineData("2021-04-05", "2022-04-05")]
    [InlineData("2021-04-06", "2022-04-04")]
    [InlineData("2021-04-06", "2023-04-05")]
    [InlineData("2021-04-06", null)]
    [InlineData(null, "2022-04-05")]
    [InlineData(null, null)]
    public void OtherRanges_AreNotATaxYear(string? from, string? to)
    {
        Range(from, to).GetExactTaxYear(_taxYear).ShouldBeNull();
    }

    [Theory]
    [InlineData("2021-04-07", "2021-04-06", true)]
    [InlineData("2021-04-06", "2021-04-06", false)]
    [InlineData("2021-04-06", null, false)]
    [InlineData(null, "2021-04-06", false)]
    public void IsReversed_OnlyWhenFromIsAfterTo(string? from, string? to, bool expected)
    {
        Range(from, to).IsReversed.ShouldBe(expected);
    }

    private static DateRange Range(string? from, string? to) => new(Parse(from), Parse(to));

    private static DateTime? Parse(string? date) =>
        date is null ? null : DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture);
}
