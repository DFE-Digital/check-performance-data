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
    // ── The mailbox key, for sign-up limits only ────────────────────────────

    [Theory]
    [InlineData("jane@example.com", "jane@example.com")]
    [InlineData("jane+news@example.com", "jane@example.com")]
    [InlineData("jane+a+b@example.com", "jane@example.com")]
    [InlineData("jane+@example.com", "jane@example.com")]
    [InlineData("jane.smith@example.com", "jane.smith@example.com")]
    [InlineData("j.a.n.e@gmail.com", "jane@gmail.com")]
    [InlineData("j.a.n.e+x@gmail.com", "jane@gmail.com")]
    [InlineData("jane@googlemail.com", "jane@gmail.com")]
    [InlineData("j.ane+y@googlemail.com", "jane@gmail.com")]
    [InlineData("Jane.Smith+Tag@Example.COM", "jane.smith@example.com")]
    [InlineData("J.A.N.E@GMAIL.COM", "jane@gmail.com")]
    public void MailboxKey_GivesOneKeyForEveryFormOfTheSameMailbox(string address, string expected)
    {
        Assert.Equal(expected, EmailAddressNormaliser.MailboxKey(address));
    }

    [Theory]
    [InlineData("+news@example.com", "+news@example.com")]
    [InlineData("...@gmail.com", "...@gmail.com")]
    [InlineData("\"jane+x\"@example.com", "\"jane+x\"@example.com")]
    [InlineData("jane.smith@mail.gmail.com", "jane.smith@mail.gmail.com")]
    [InlineData("jane.smith@notgmail.com", "jane.smith@notgmail.com")]
    public void MailboxKey_KeepsALocalPartThatCannotBeSafelyShortened(string address, string expected)
    {
        Assert.Equal(expected, EmailAddressNormaliser.MailboxKey(address));
    }

    [Fact]
    public void MailboxKey_GivesAUnicodeDomainAndItsAsciiFormOneKey()
    {
        Assert.Equal(
            EmailAddressNormaliser.MailboxKey("jane@xn--bcher-kva.example"),
            EmailAddressNormaliser.MailboxKey("jane+x@Bücher.example"));
        Assert.Equal("jane@xn--bcher-kva.example", EmailAddressNormaliser.MailboxKey("jane@bücher.example"));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("  ", "")]
    [InlineData("Not An Address", "not an address")]
    [InlineData("jane@", "jane@")]
    public void MailboxKey_NeverThrows_AndReturnsTheInputWhenItIsNotAnAddress(string? address, string expected)
    {
        Assert.Equal(expected, EmailAddressNormaliser.MailboxKey(address));
    }

    [Fact]
    public void MailboxKey_UsesTheLastAtSign()
    {
        Assert.Equal("\"a@b\"@example.com", EmailAddressNormaliser.MailboxKey("\"a@b\"@example.com"));
    }

    [Theory]
    [InlineData("  Jane.Doe@Example.COM ", "jane.doe@example.com")]
    [InlineData("Not An Address", "not an address")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Normalise_TrimsAndLowerCases_WithoutValidating(string? email, string expected)
    {
        Assert.Equal(expected, EmailAddressNormaliser.Normalise(email));
    }
}
