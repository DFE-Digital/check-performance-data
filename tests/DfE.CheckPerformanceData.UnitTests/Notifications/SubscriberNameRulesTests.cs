using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class SubscriberNameRulesTests
{
    [Fact]
    public void None_IgnoresAnythingTyped()
    {
        var result = SubscriberNameRules.Validate(NameCollection.None, "Zebedee", "Quennell");
        Assert.True(result.IsValid);
        Assert.Null(result.Names!.First);
        Assert.Null(result.Names.Last);
    }

    [Fact]
    public void Optional_BlankIsNotGiven()
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, "", "  ");
        Assert.True(result.IsValid);
        Assert.Null(result.Names!.First);
        Assert.Null(result.Names.Last);
    }

    [Fact]
    public void Required_BothBlank_IsTwoErrors()
    {
        var result = SubscriberNameRules.Validate(NameCollection.Required, "", "");
        Assert.False(result.IsValid);
        Assert.Equal(2, result.Errors.Count);
    }

    [Fact]
    public void Required_OnlyFirst_IsALastNameError()
    {
        var result = SubscriberNameRules.Validate(NameCollection.Required, "Zebedee", "");
        Assert.False(result.IsValid);
        Assert.Single(result.Errors);
        Assert.Contains(result.Errors, e => e.Field == "LastName");
    }

    [Fact]
    public void TrimsAndCollapsesWhitespace()
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, "  Zebedee   Charles  ", " Quennell ");
        Assert.True(result.IsValid);
        Assert.Equal("Zebedee Charles", result.Names!.First);
        Assert.Equal("Quennell", result.Names.Last);
    }

    [Theory]
    [InlineData("Siân")]
    [InlineData("O’Brien")]
    [InlineData("Anne-Marie")]
    [InlineData("St. John")]
    public void AcceptsUnicodeLettersHyphensApostrophesAndFullStops(string name)
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, name, null);
        Assert.True(result.IsValid);
        Assert.Equal(name, result.Names!.First);
    }

    [Theory]
    [InlineData("a@b")]
    [InlineData("x.com/y")]
    [InlineData("<b>")]
    [InlineData("http://")]
    [InlineData("Bob2")]
    public void RejectsDigitsAtSignSlashesAngleBracketsAndUrls(string name)
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, name, null);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Field == "FirstName");
    }

    [Fact]
    public void FiftyOneCharacters_IsTooLong()
    {
        var name = new string('a', 51);
        var result = SubscriberNameRules.Validate(NameCollection.Optional, name, null);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Field == "FirstName");
    }

    [Fact]
    public void FiftyCharacters_IsAccepted()
    {
        var name = new string('a', 50);
        var result = SubscriberNameRules.Validate(NameCollection.Optional, name, null);
        Assert.True(result.IsValid);
    }
}
