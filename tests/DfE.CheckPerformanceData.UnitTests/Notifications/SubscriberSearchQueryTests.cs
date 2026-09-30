using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class SubscriberSearchQueryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_IsNoSearch_NotAnError(string? q)
    {
        var query = SubscriberSearchQuery.Parse(q, null);

        Assert.Null(query.Error);
        Assert.Null(query.Term);
        Assert.False(query.HasSearch);
    }

    [Theory]
    [InlineData("a")]
    [InlineData(" a ")]
    public void OneCharacter_IsAnError(string q)
    {
        var query = SubscriberSearchQuery.Parse(q, null);

        Assert.Equal("Enter at least 2 characters to search", query.Error);
        Assert.False(query.HasSearch);
    }

    [Fact]
    public void TwoCharacters_IsASearch_AndIsTrimmed()
    {
        var query = SubscriberSearchQuery.Parse("  ab  ", null);

        Assert.Null(query.Error);
        Assert.Equal("ab", query.Term);
        Assert.True(query.HasSearch);
    }

    [Fact]
    public void TwoHundred_IsAllowed_AndTwoHundredAndOne_IsAnError()
    {
        Assert.Null(SubscriberSearchQuery.Parse(new string('a', 200), null).Error);

        var tooLong = SubscriberSearchQuery.Parse(new string('a', 201), null);
        Assert.Equal("Search must be 200 characters or fewer", tooLong.Error);
        Assert.False(tooLong.HasSearch);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData("abc", 1)]
    [InlineData("0", 1)]
    [InlineData("-5", 1)]
    [InlineData("3", 3)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("99999999999999", int.MaxValue)]
    [InlineData("99999999999999999999999", 1)]
    public void Page_Defaults_AndHugeValuesDoNotOverflow(string? page, int expected)
    {
        Assert.Equal(expected, SubscriberSearchQuery.Parse("ab", page).Page);
    }
}
