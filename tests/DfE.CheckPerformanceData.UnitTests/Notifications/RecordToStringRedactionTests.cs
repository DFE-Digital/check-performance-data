using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

// Records print every member from ToString. These four hold tokens or addresses, so a log line
// or a failed assertion that prints one must not carry them.
public sealed class RecordToStringRedactionTests
{
    private static readonly string Token = new('A', 43);

    [Fact]
    public void RecipientLinks_ToString_MasksTheTokens()
    {
        var links = new RecipientLinks(
            EmailLinkRedaction.UnsubscribePath(Token), EmailLinkRedaction.PreferencesPath(Token));

        var text = links.ToString();

        Assert.DoesNotContain(Token, text);
        Assert.Contains("/notifications/unsubscribe/[redacted]", text);
        Assert.Contains("/notifications/preferences/[redacted]", text);
    }

    [Fact]
    public void RecipientLinks_ToString_CopesWithNoPreferencesLink()
    {
        var text = new RecipientLinks(EmailLinkRedaction.UnsubscribePath(Token), null).ToString();

        Assert.DoesNotContain(Token, text);
    }

    [Fact]
    public void NotifyAcceptedMessage_ToString_LeavesOutTheBody()
    {
        var text = new NotifyAcceptedMessage("id-1", "delivered", "Open /notifications/confirm/" + Token).ToString();

        Assert.DoesNotContain(Token, text);
        Assert.Contains("id-1", text);
        Assert.Contains("delivered", text);
    }

    [Fact]
    public void RenderedTemplate_ToString_MasksTheTokensInSubjectAndBody()
    {
        var text = new RenderedTemplate
        {
            Subject = "Hello",
            Body = "Stop: https://example.org/notifications/unsubscribe/" + Token
        }.ToString();

        Assert.DoesNotContain(Token, text);
        Assert.Contains("Hello", text);
    }

    [Fact]
    public void PageFollowerRow_ToString_LeavesOutTheAddressAndName()
    {
        var text = new PageFollowerRow(Guid.NewGuid(), "pat@school.test", "Pat Smith", DateTime.UtcNow).ToString();

        Assert.DoesNotContain("pat@school.test", text);
        Assert.DoesNotContain("Pat Smith", text);
    }
}
