using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public class MailingListKeyTests
{
    [Theory]
    [InlineData("KS4 Updates 2026", "ks4-updates-2026")]
    [InlineData("  KS4 -- updates  ", "ks4-updates")]
    [InlineData("Café news", "caf-news")]
    [InlineData("a/b\\c", "a-b-c")]
    [InlineData("--x--", "x")]
    [InlineData("!!!", "")]
    [InlineData(null, "")]
    public void Normalise_ProducesLowerKebabAscii(string? input, string expected) =>
        Assert.Equal(expected, MailingListKey.Normalise(input));

    [Theory]
    [InlineData("new")]
    [InlineData("New")]
    [InlineData("NEW")]
    public void IsReserved_New_IsTrue_CaseInsensitive(string key) =>
        Assert.True(MailingListKey.IsReserved(key));

    [Fact]
    public void IsReserved_AnythingElse_IsFalse() =>
        Assert.False(MailingListKey.IsReserved("ks4-updates"));

    [Fact]
    public void MaxLength_MatchesTheColumn() =>
        // mailing_lists.key is varchar(100) — see MailingListConfiguration.
        Assert.Equal(100, MailingListKey.MaxLength);
}
