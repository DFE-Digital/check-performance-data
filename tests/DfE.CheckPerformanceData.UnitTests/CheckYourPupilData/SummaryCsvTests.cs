using DfE.CheckPerformanceData.Application.CheckYourPupilData;

namespace DfE.CheckPerformanceData.Application.UnitTests.CheckYourPupilData;

// #953: the school's summary CSV comes from the GIAS establishment type in its sign-in.
// The claim arrives zero-padded from DfE Sign-in, and FR-004 gives an unmapped type the
// full state summary CSV.
public sealed class SummaryCsvTests
{
    [Theory]
    [InlineData("10", SummaryCsv.Independent)]
    [InlineData("11", SummaryCsv.Independent)]
    public void The_independent_school_types_give_the_independent_summary_csv(string giasTypeId, string expected)
        => Assert.Equal(expected, SummaryCsv.For(giasTypeId));

    [Fact]
    public void The_fe_college_type_gives_the_fe_college_summary_csv()
        => Assert.Equal(SummaryCsv.FeCollege, SummaryCsv.For("18"));

    [Fact]
    public void The_non_maintained_special_type_gives_the_non_maintained_special_summary_csv()
        => Assert.Equal(SummaryCsv.NonMaintainedSpecial, SummaryCsv.For("8"));

    [Fact]
    public void The_zero_padded_claim_parses_as_an_int()
    {
        // DfE Sign-in zero-pads the id: `010` is type 10, `01` is type 1.
        Assert.Equal(SummaryCsv.Independent, SummaryCsv.For("010"));
        Assert.Equal(SummaryCsv.State, SummaryCsv.For("01"));
    }

    [Fact]
    public void A_missing_type_gives_the_state_summary_csv()
        => Assert.Equal(SummaryCsv.State, SummaryCsv.For(null));

    [Fact]
    public void A_non_numeric_type_gives_the_state_summary_csv()
        => Assert.Equal(SummaryCsv.State, SummaryCsv.For("not-a-number"));

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("7")]
    [InlineData("9")]
    [InlineData("12")]
    [InlineData("99")]
    public void An_unmapped_type_gives_the_state_summary_csv(string giasTypeId)
        => Assert.Equal(SummaryCsv.State, SummaryCsv.For(giasTypeId));
}
