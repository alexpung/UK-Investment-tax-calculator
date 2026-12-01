using InvestmentTaxCalculator.Components;

using Shouldly;

namespace UnitTest.Test.Components;

public class CorporateActionHeaderRatioTest
{
    [Theory]
    [InlineData("1", "1", "1")]
    [InlineData("3", "1", "0.3333333333333333333333333333")]
    [InlineData("1", "2.5", "2.5")]
    [InlineData("0.0001", "0.0001", "1")]
    public void ValidRatioIsDestinationOverSource(string source, string destination, string expected)
    {
        CorporateActionHeader.TryGetRatio(decimal.Parse(source), decimal.Parse(destination), out decimal ratio).ShouldBeTrue();
        ratio.ShouldBe(decimal.Parse(expected));
    }

    // Zero, negative, and positive values that would display as 0.0000 in the 4-decimal ratio fields.
    [Theory]
    [InlineData("0", "1")]
    [InlineData("1", "0")]
    [InlineData("-1", "1")]
    [InlineData("1", "0.00001")]
    [InlineData("0.00009", "1")]
    public void RatioValueBelowMinimumIsRejected(string source, string destination)
    {
        CorporateActionHeader.TryGetRatio(decimal.Parse(source), decimal.Parse(destination), out _).ShouldBeFalse();
        CorporateActionHeader.GetRatioError(decimal.Parse(source), decimal.Parse(destination)).ShouldBe("Ratio values must be at least 0.0001.");
    }

    [Fact]
    public void RatioThatOverflowsIsRejectedWithoutThrowing()
    {
        CorporateActionHeader.TryGetRatio(0.0001m, decimal.MaxValue, out _).ShouldBeFalse();
        CorporateActionHeader.GetRatioError(0.0001m, decimal.MaxValue).ShouldStartWith("The exchange ratio is too large or too small");
    }

    [Fact]
    public void RatioThatRoundsToZeroIsRejected()
    {
        // 0.0001 / 7.9e28 is below the smallest decimal, so it rounds to 0 and would clear the holding.
        CorporateActionHeader.TryGetRatio(decimal.MaxValue, 0.0001m, out _).ShouldBeFalse();
    }
}
