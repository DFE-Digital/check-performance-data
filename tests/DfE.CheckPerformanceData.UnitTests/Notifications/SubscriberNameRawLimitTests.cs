using System.Reflection;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// The name form is public. Raw text is bounded before it is normalised or matched, so a huge
// body cannot make the server do unbounded work, and a pattern that runs too long fails closed.
public sealed class SubscriberNameRawLimitTests
{
    // Normalising can only shrink text that a real name holds (a letter with its marks), so the
    // raw bound is a few times the name limit, not the limit itself.
    private const int RawBound = SubscriberNameRules.MaxLength * 4;

    [Fact]
    public void RawInputBeyondTheBound_IsInvalid_EvenWhenItWouldNormaliseToAShortName()
    {
        var padded = "Jane" + new string(' ', RawBound + 1) + "Smith";

        var result = SubscriberNameRules.Validate(NameCollection.Optional, padded, null);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Field == "FirstName" && e.Message.Contains("50 characters or fewer"));
    }

    [Fact]
    public void RawInputBeyondTheBound_IsInvalid_ForTheLastName()
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, null, new string('a', RawBound + 1));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Field == "LastName");
    }

    [Fact]
    public void RawInputAtTheBound_IsStillNormalised()
    {
        var padded = "Jane" + new string(' ', RawBound - 9) + "Smith";
        Assert.Equal(RawBound - 9 + 9, padded.Length);

        var result = SubscriberNameRules.Validate(NameCollection.Optional, padded, null);

        Assert.True(result.IsValid);
        Assert.Equal("Jane Smith", result.Names!.First);
    }

    [Theory]
    [InlineData("Zebedee", "Quennell")]
    [InlineData("Anne-Marie", "O'Neill")]
    [InlineData("J.R.", "St. John")]
    public void NormalNames_AreUnchanged(string first, string last)
    {
        var result = SubscriberNameRules.Validate(NameCollection.Required, first, last);

        Assert.True(result.IsValid);
        Assert.Equal(first, result.Names!.First);
        Assert.Equal(last, result.Names.Last);
    }

    [Theory]
    [InlineData("Allowed")]
    [InlineData("DomainLike")]
    [InlineData("Whitespace")]
    public void EveryPattern_HasAMatchTimeout(string field)
    {
        var regex = (Regex)typeof(SubscriberNameRules)
            .GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

        Assert.NotEqual(Regex.InfiniteMatchTimeout, regex.MatchTimeout);
    }
}
