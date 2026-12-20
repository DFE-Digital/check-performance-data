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

    // ── Names for a signed-in join ──────────────────────────────────────────
    //
    // The names come from the sign-in claims, or from the names form. They pass the same rules as a
    // typed name. A list that requires names gets both or asks; an optional list drops a bad name.

    [Fact]
    public void ForSignedInJoin_None_StoresNoNames()
    {
        var names = SubscriberNameRules.ForSignedInJoin(NameCollection.None, "Zebedee", "Quennell");

        Assert.Equal(SubscriberNames.None, names);
    }

    [Fact]
    public void ForSignedInJoin_Required_BothValid_GivesTheNormalisedNames()
    {
        var names = SubscriberNameRules.ForSignedInJoin(NameCollection.Required, "  Zebedee ", "Quennell");

        Assert.Equal(new SubscriberNames("Zebedee", "Quennell"), names);
    }

    [Theory]
    [InlineData("Zebedee", null)]
    [InlineData(null, "Quennell")]
    [InlineData("Zebedee", "  ")]
    [InlineData(null, null)]
    public void ForSignedInJoin_Required_EitherNameMissing_AsksForNames(string? first, string? last)
    {
        Assert.Null(SubscriberNameRules.ForSignedInJoin(NameCollection.Required, first, last));
    }

    [Theory]
    [InlineData("Zebedee2", "Quennell")]
    [InlineData("Zebedee", "<b>Quennell</b>")]
    public void ForSignedInJoin_Required_ANameOutsideTheAllowList_AsksForNames(string first, string last)
    {
        Assert.Null(SubscriberNameRules.ForSignedInJoin(NameCollection.Required, first, last));
    }

    [Fact]
    public void ForSignedInJoin_Required_ANameTooLong_AsksForNames()
    {
        Assert.Null(SubscriberNameRules.ForSignedInJoin(NameCollection.Required, new string('a', 51), "Quennell"));
    }

    [Fact]
    public void ForSignedInJoin_Optional_KeepsTheValidName_AndDropsTheOther()
    {
        var names = SubscriberNameRules.ForSignedInJoin(NameCollection.Optional, "Zebedee", "http://x.test");

        Assert.Equal(new SubscriberNames("Zebedee", null), names);
    }

    [Fact]
    public void ForSignedInJoin_Optional_DropsAFirstNameTooLong_AndKeepsTheLastName()
    {
        var names = SubscriberNameRules.ForSignedInJoin(NameCollection.Optional, new string('a', 51), "Quennell");

        Assert.Equal(new SubscriberNames(null, "Quennell"), names);
    }

    [Fact]
    public void ForSignedInJoin_Optional_NoNames_IsAllowed()
    {
        var names = SubscriberNameRules.ForSignedInJoin(NameCollection.Optional, null, " ");

        Assert.Equal(new SubscriberNames(null, null), names);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("-")]
    [InlineData("' -.")]
    public void Required_ANameWithNoLetterIsRefused(string typed)
    {
        var result = SubscriberNameRules.Validate(NameCollection.Required, typed, "Quennell");

        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Equal("FirstName", error.Field);
        Assert.Contains("at least one letter", error.Message);
    }

    [Fact]
    public void Optional_ANameWithNoLetterIsRefused()
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, "Zebedee", "-");

        Assert.False(result.IsValid);
        Assert.Equal("LastName", Assert.Single(result.Errors).Field);
    }

    [Theory]
    [InlineData("J.R.")]
    [InlineData("O'Brien")]
    [InlineData("Anne-Marie")]
    public void ANameWithLettersAndPunctuationStillPasses(string typed) =>
        Assert.True(SubscriberNameRules.Validate(NameCollection.Required, typed, "Quennell").IsValid);
}
