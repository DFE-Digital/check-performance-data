using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

public sealed class TemplateListFilterTests
{
    [Theory]
    [InlineData("active", TemplateListFilter.Active)]
    [InlineData("all", TemplateListFilter.All)]
    [InlineData("archived", TemplateListFilter.Archived)]
    [InlineData("ARCHIVED", TemplateListFilter.Archived)]
    [InlineData(" All ", TemplateListFilter.All)]
    public void Parse_ReadsEachOption(string show, TemplateListFilter expected) =>
        Assert.Equal(expected, TemplateListFilters.Parse(show));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("deleted")]
    [InlineData("1")]
    public void Parse_FallsBackToActive_ForNothingOrAnythingUnknown(string? show) =>
        Assert.Equal(TemplateListFilter.Active, TemplateListFilters.Parse(show));

    [Fact]
    public void QueryValue_RoundTripsThroughParse()
    {
        foreach (var filter in Enum.GetValues<TemplateListFilter>())
        {
            Assert.Equal(filter, TemplateListFilters.Parse(filter.ToQueryValue()));
        }
    }
}
