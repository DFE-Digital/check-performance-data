using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class EmailAddressNormaliserTests
{
    [Theory]
    [InlineData("jane@example.com", "jane@example.com")]
    [InlineData("  Jane.Smith@Example.GOV.uk ", "jane.smith@example.gov.uk")]
    [InlineData("a+tag@sub.domain.org", "a+tag@sub.domain.org")]
    public void TryNormalise_AcceptsAValidAddress_AndLowerCasesIt(string input, string expected)
    {
        var accepted = EmailAddressNormaliser.TryNormalise(input, out var normalised);

        Assert.True(accepted);
        Assert.Equal(expected, normalised);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("jane")]
    [InlineData("jane@localhost")]
    [InlineData("jane@@example.com")]
    [InlineData("Jane <jane@example.com>")]
    [InlineData("jane@example.com, bob@example.com")]
    public void TryNormalise_RejectsAnInvalidAddress(string? input)
    {
        Assert.False(EmailAddressNormaliser.TryNormalise(input, out var normalised));
        Assert.Equal(string.Empty, normalised);
    }

    [Fact]
    public void TryNormalise_RejectsAnAddressLongerThan320Characters()
    {
        var tooLong = new string('a', 310) + "@example.com";
        Assert.True(tooLong.Length > 320);

        Assert.False(EmailAddressNormaliser.TryNormalise(tooLong, out _));
    }
}
