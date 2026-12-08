using DfE.CheckPerformanceData.Application.CheckYourPupilData;

namespace DfE.CheckPerformanceData.Application.UnitTests.CheckYourPupilData;

// #953: the school's summary report comes from the GIAS establishment type in its sign-in.
// The claim arrives zero-padded from DfE Sign-in, and FR-004 gives an unmapped type the
// full state report.
public sealed class SummaryReportTests
{
    [Theory]
    [InlineData("10", SummaryReport.Independent)]
    [InlineData("11", SummaryReport.Independent)]
    public void The_independent_school_types_give_the_independent_report(string giasTypeId, string expected)
        => Assert.Equal(expected, SummaryReport.For(giasTypeId));

    [Fact]
    public void The_fe_college_type_gives_the_fe_college_report()
        => Assert.Equal(SummaryReport.FeCollege, SummaryReport.For("18"));

    [Fact]
    public void The_non_maintained_special_type_gives_the_non_maintained_special_report()
        => Assert.Equal(SummaryReport.NonMaintainedSpecial, SummaryReport.For("8"));

    [Fact]
    public void The_zero_padded_claim_parses_as_an_int()
    {
        // DfE Sign-in zero-pads the id: `010` is type 10, `01` is type 1.
        Assert.Equal(SummaryReport.Independent, SummaryReport.For("010"));
        Assert.Equal(SummaryReport.State, SummaryReport.For("01"));
    }

    [Fact]
    public void A_missing_type_gives_the_state_report()
        => Assert.Equal(SummaryReport.State, SummaryReport.For(null));

    [Fact]
    public void A_non_numeric_type_gives_the_state_report()
        => Assert.Equal(SummaryReport.State, SummaryReport.For("not-a-number"));

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("7")]
    [InlineData("9")]
    [InlineData("12")]
    [InlineData("99")]
    public void An_unmapped_type_gives_the_state_report(string giasTypeId)
        => Assert.Equal(SummaryReport.State, SummaryReport.For(giasTypeId));
}
