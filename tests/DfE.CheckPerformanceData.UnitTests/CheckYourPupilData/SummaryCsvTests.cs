using DfE.CheckPerformanceData.Application.CheckYourPupilData;

namespace DfE.CheckPerformanceData.Application.UnitTests.CheckYourPupilData;

// #953: the school's summary CSV comes from the GIAS establishment type in its sign-in.
// The claim arrives zero-padded from DfE Sign-in. An unknown, missing or non-numeric type
// fails closed: it gets no summary CSV, so the tab shows no fields.
public sealed class SummaryCsvTests
{
    [Theory]
    [InlineData("01")]
    [InlineData("02")]
    [InlineData("03")]
    [InlineData("05")]
    [InlineData("06")]
    [InlineData("07")]
    [InlineData("12")]
    [InlineData("28")]
    [InlineData("33")]
    [InlineData("34")]
    [InlineData("35")]
    [InlineData("36")]
    [InlineData("40")]
    [InlineData("41")]
    [InlineData("44")]
    public void The_state_school_types_give_the_state_summary_csv(string giasTypeId)
        => Assert.Equal(SummaryCsv.State, SummaryCsv.For(giasTypeId));

    [Theory]
    [InlineData("10")]
    [InlineData("11")]
    public void The_independent_school_types_give_the_independent_summary_csv(string giasTypeId)
        => Assert.Equal(SummaryCsv.Independent, SummaryCsv.For(giasTypeId));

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
    public void A_missing_type_gives_no_summary_csv()
        => Assert.Equal(SummaryCsv.None, SummaryCsv.For(null));

    [Theory]
    [InlineData("")]
    [InlineData("not-a-number")]
    [InlineData("0")]
    [InlineData("4")]
    [InlineData("9")]
    [InlineData("13")]
    [InlineData("14")]
    [InlineData("24")]
    [InlineData("99")]
    public void An_unknown_type_gives_no_summary_csv(string giasTypeId)
        => Assert.Equal(SummaryCsv.None, SummaryCsv.For(giasTypeId));
}
