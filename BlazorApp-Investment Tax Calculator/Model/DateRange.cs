using InvestmentTaxCalculator.Model.Interfaces;

namespace InvestmentTaxCalculator.Model;

/// <summary>A range of whole days, including both ends. A null end is open.</summary>
public readonly record struct DateRange(DateTime? From, DateTime? To)
{
    /// <summary>The last moment of <see cref="To"/>, so that events later in that day are still in the range.</summary>
    public DateTime? EndOfTo => To?.Date.Add(TimeOnly.MaxValue.ToTimeSpan());

    public bool IsReversed => From?.Date > To?.Date;

    public static DateRange ForTaxYear(int year, ITaxYear taxYear) => new(
        taxYear.GetTaxYearStartDate(year).ToDateTime(TimeOnly.MinValue),
        taxYear.GetTaxYearEndDate(year).ToDateTime(TimeOnly.MinValue));

    /// <summary>The tax year that this range covers exactly, or null if it is any other range.</summary>
    public int? GetExactTaxYear(ITaxYear taxYear)
    {
        if (From is null || To is null) return null;
        int year = taxYear.ToTaxYear(From.Value);
        DateRange yearRange = ForTaxYear(year, taxYear);
        return From.Value.Date == yearRange.From && To.Value.Date == yearRange.To ? year : null;
    }
}
