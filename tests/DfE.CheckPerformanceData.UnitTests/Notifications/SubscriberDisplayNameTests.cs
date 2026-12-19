using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class SubscriberDisplayNameTests
{
    [Fact]
    public void Normalise_LeavesANormalNameUnchanged() =>
        Assert.Equal("Jane O'Neil-Smith", SubscriberDisplayName.Normalise("Jane O'Neil-Smith"));

    [Fact]
    public void Normalise_TrimsSurroundingSpace() =>
        Assert.Equal("Jane Smith", SubscriberDisplayName.Normalise("  Jane Smith \t"));

    [Fact]
    public void Normalise_CutsAnOverLongNameToTheColumnLimit()
    {
        var result = SubscriberDisplayName.Normalise(new string('a', 500));

        Assert.Equal(SubscriberDisplayName.MaxLength, result!.Length);
    }

    [Fact]
    public void Normalise_DoesNotSplitASurrogatePairAtTheLimit()
    {
        var result = SubscriberDisplayName.Normalise(new string('a', 199) + "\U0001F600\U0001F600");

        Assert.Equal(new string('a', 199), result);
    }

    [Fact]
    public void Normalise_RemovesControlAndHiddenCharacters() =>
        Assert.Equal("JaneSmith", SubscriberDisplayName.Normalise("Jane\u0000\r\n​Sm‮ith﻿"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u0000​")]
    public void Normalise_GivesNullForNothingUsable(string? value) =>
        Assert.Null(SubscriberDisplayName.Normalise(value));
}
