using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class EmailLogDisplayTests
{
    [Theory]
    [InlineData("Generic", "list-signup-confirmation", "Mailing list confirmation")]
    [InlineData("Generic", "admin-test-email", "Test email")]
    [InlineData("Generic", "template-test-send", "Template test")]
    [InlineData("Generic", "page-change-preview", "Preview")]
    [InlineData("Generic", "3f2b8f3e-6f1c-4d57-9d7e-0a1b2c3d4e5f", "Page change")]
    [InlineData("Generic", null, "Email template")]
    [InlineData("Generic", "something-else", "Email template")]
    [InlineData("ListSignupConfirmation", null, "Mailing list confirmation")]
    [InlineData("Generic", "page-follow-confirmation", "Page follow confirmation")]
    [InlineData("PageFollowConfirmation", null, "Page follow confirmation")]
    [InlineData("Generic", "page-follow-welcome", "Page follow welcome")]
    [InlineData("SubmissionReceived", "3f2b8f3e-6f1c-4d57-9d7e-0a1b2c3d4e5f", "Submission received")]
    public void TemplateLabel_NamesTheEmailByItsReferenceThenItsTemplate(
        string templateKey, string? clientReference, string expected)
    {
        Assert.Equal(expected, EmailLogDisplay.TemplateLabel(templateKey, clientReference));
    }

    [Fact]
    public void TemplateLabel_WithoutAReference_StillWorksForTheOldCall()
    {
        Assert.Equal("Dead letter queue alert", EmailLogDisplay.TemplateLabel("DlqThreshold"));
    }

    [Fact]
    public void SendIdOf_ReadsASendIdFromTheReference_AndNothingElse()
    {
        var id = Guid.NewGuid();

        Assert.Equal(id, EmailLogDisplay.SendIdOf(id.ToString()));
        Assert.Null(EmailLogDisplay.SendIdOf("admin-test-email"));
        Assert.Null(EmailLogDisplay.SendIdOf(null));
        Assert.Null(EmailLogDisplay.SendIdOf(Guid.Empty.ToString()));
    }

    [Fact]
    public void SentByLabel_NullOrBlank_IsTheAutomaticService()
    {
        Assert.Equal("Service (automatic)", EmailLogDisplay.SentByLabel(null));
        Assert.Equal("Service (automatic)", EmailLogDisplay.SentByLabel("  "));
    }

    [Fact]
    public void SentByLabel_MasksAnAddress_AndShowsAnythingElseAsItIs()
    {
        Assert.Equal("j•••@e•••.uk", EmailLogDisplay.SentByLabel("jane@education.gov.uk"));
        Assert.Equal("Jane Admin", EmailLogDisplay.SentByLabel("Jane Admin"));
    }

    [Theory]
    [InlineData(EmailLogOutcome.NotSent, null, "Not sent")]
    [InlineData(EmailLogOutcome.NotSent, "delivered", "Not sent")]
    [InlineData(EmailLogOutcome.Failed, null, "Not sent")]
    [InlineData(EmailLogOutcome.Sent, null, "Waiting")]
    [InlineData(EmailLogOutcome.Sent, "delivered", "Delivered")]
    [InlineData(EmailLogOutcome.Sent, "permanent-failure", "Failed: address does not exist")]
    [InlineData(EmailLogOutcome.Sent, "temporary-failure", "Failed: inbox not accepting")]
    [InlineData(EmailLogOutcome.Sent, "technical-failure", "Failed: technical problem")]
    [InlineData(EmailLogOutcome.Sent, "unknown-after-retention", "Unknown")]
    [InlineData(EmailLogOutcome.Sent, "something-new", "Unknown")]
    public void DeliveryLabel_ReadsTheOutcomeAndTheNotifyStatus(
        EmailLogOutcome outcome, string? status, string expected) =>
        Assert.Equal(expected, EmailLogDisplay.DeliveryLabel(outcome, status));

    [Theory]
    [InlineData("PageChanged", "Page change")]
    [InlineData("ListWelcome", "Mailing list welcome")]
    [InlineData("DailyDigest", "Daily summary")]
    [InlineData("WeeklyDigest", "Weekly summary")]
    [InlineData(null, "Page change")]
    public void TemplateLabel_NamesAnOutboxEmailByTheKindOfItsSend(string? sendKind, string expected)
    {
        Assert.Equal(expected, EmailLogDisplay.TemplateLabel(
            "Generic", "0b1c2d3e-0000-4000-8000-000000000001", sendKind));
    }
}
