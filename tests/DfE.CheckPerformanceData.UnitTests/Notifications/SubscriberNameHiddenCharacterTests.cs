using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

/// <summary>
/// A name that looks like a domain must not get past the rules by hiding characters in it: a
/// combining mark after the full stop, a character that shows nothing, or a full-width full stop.
/// A real accented name, typed with a combining accent, still passes.
/// </summary>
public sealed class SubscriberNameHiddenCharacterTests
{
    [Theory]
    [InlineData("www.͏evil.͏example")]
    [InlineData("evil.͏ex")]
    [InlineData("evil.e͏x")]
    [InlineData("www.​evil.​example")]
    [InlineData("Sam​")]
    [InlineData("Sam‍")]
    [InlineData("Sam⁠")]
    [InlineData("Sam﻿")]
    [InlineData("www．evil．example")]
    [InlineData("́Sam")]
    [InlineData("Sam.́")]
    [InlineData("Sam-́")]
    public void ANameWithHiddenCharacters_IsRefused(string name)
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, name, null);

        Assert.False(result.IsValid);
        Assert.Equal("FirstName", Assert.Single(result.Errors).Field);
    }

    [Theory]
    [InlineData("Amélie")]
    [InlineData("Rémy")]
    [InlineData("Zoë")]
    public void AnAccentedNameTypedWithACombiningAccent_IsAccepted(string name)
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, name, null);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void ACombiningAccent_IsStoredAsOneCharacter()
    {
        var result = SubscriberNameRules.Validate(NameCollection.Optional, "Amélie", null);

        Assert.Equal("Amélie", result.Names!.First);
    }
}
