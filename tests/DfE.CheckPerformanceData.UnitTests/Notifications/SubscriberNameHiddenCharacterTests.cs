using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

/// <summary>
/// A name that looks like a domain must not get past the rules by hiding characters in it: a
/// combining mark after the full stop, a character that shows nothing, or a full-width full stop.
/// Text that is not valid Unicode is refused, not an error. A real accented name, typed with a
/// combining accent, still passes.
/// </summary>
public sealed class SubscriberNameHiddenCharacterTests
{
    [Theory]
    [InlineData("www.\u034Fevil.\u034Fexample")]
    [InlineData("evil.\u034Fex")]
    [InlineData("evil.e\u034Fx")]
    [InlineData("www.\u200Bevil.\u200Bexample")]
    [InlineData("Sam\u200B")]
    [InlineData("Sam\u200D")]
    [InlineData("Sam\u2060")]
    [InlineData("Sam\uFEFF")]
    [InlineData("www\uFF0Eevil\uFF0Eexample")]
    [InlineData("\u0301Sam")]
    [InlineData("Sam.\u0301")]
    [InlineData("Sam-\u0301")]
    [InlineData("Sam\uFFFE")]
    [InlineData("Sam\uD800")]
    [InlineData("\uDC00Sam")]
    public void ANameWithHiddenCharacters_IsRefused(string name)
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, name, null);

        Assert.False(result.IsValid);
        Assert.Equal("FirstName", Assert.Single(result.Errors).Field);
    }

    [Theory]
    [InlineData("Ame\u0301lie")]
    [InlineData("Re\u0301my")]
    [InlineData("Zoe\u0308")]
    public void AnAccentedNameTypedWithACombiningAccent_IsAccepted(string name)
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, name, null);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void ACombiningAccent_IsStoredAsOneCharacter()
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, "Ame\u0301lie", null);

        Assert.Equal("Am\u00E9lie", result.Names!.First);
    }

    [Fact]
    public void ASignedInJoin_WithTextThatIsNotValidUnicode_DropsThatName()
    {
        var names = SubscriberNameRules.ForSignedInJoin(NameCollection.Optional, "Sam\uD800", "Taylor");

        Assert.Equal(new SubscriberNames(null, "Taylor"), names);
    }
}
