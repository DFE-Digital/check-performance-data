using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// Pins the mapping from a Notify outcome to a test-send status. Written against the behaviour the
// service had before the mapping moved into one place, so a regression shows up here.
public sealed class TemplateTestSendClassifierTests
{
    [Fact]
    public void Succeeded_IsSent()
    {
        var (status, reason) = TemplateTestSendClassifier.Classify(new NotifySendOutcome { Succeeded = true });

        Assert.Equal(TemplateTestSendStatus.Sent, status);
        Assert.Null(reason);
    }

    [Fact]
    public void MockedAndSucceeded_IsLogged_AndCarriesTheReason()
    {
        var outcome = new NotifySendOutcome
        {
            Succeeded = true, Mocked = true, MockReason = default(NotifyMockReason)
        };

        var (status, reason) = TemplateTestSendClassifier.Classify(outcome);

        Assert.Equal(TemplateTestSendStatus.Logged, status);
        Assert.Equal(outcome.MockReason, reason);
    }

    [Fact]
    public void MockedButFailed_IsNotLogged()
    {
        var (status, reason) = TemplateTestSendClassifier.Classify(
            new NotifySendOutcome { Succeeded = false, Mocked = true, Error = "boom" });

        Assert.Equal(TemplateTestSendStatus.SendFailed, status);
        Assert.Null(reason);
    }

    [Theory]
    [InlineData("Can't send to this recipient using a team-only API key")]
    [InlineData("TEAM-ONLY key")]
    [InlineData("Can't send to this recipient when service is in trial mode")]
    [InlineData("TRIAL MODE")]
    [InlineData("Trial Mode: see guest list")]
    public void FailedWithTrialModeOrTeamOnlyText_IsNotOnGuestList_InAnyCase(string error)
    {
        var (status, _) = TemplateTestSendClassifier.Classify(
            new NotifySendOutcome { Succeeded = false, Error = error });

        Assert.Equal(TemplateTestSendStatus.NotOnGuestList, status);
    }

    [Theory]
    [InlineData("Internal server error")]
    [InlineData("")]
    [InlineData("trial  mode")]
    public void FailedWithOtherText_IsSendFailed(string error)
    {
        var (status, _) = TemplateTestSendClassifier.Classify(
            new NotifySendOutcome { Succeeded = false, Error = error });

        Assert.Equal(TemplateTestSendStatus.SendFailed, status);
    }

    [Fact]
    public void FailedWithNoErrorText_IsSendFailed()
    {
        var (status, _) = TemplateTestSendClassifier.Classify(new NotifySendOutcome { Succeeded = false });

        Assert.Equal(TemplateTestSendStatus.SendFailed, status);
    }

    [Fact]
    public void SucceededWithTrialModeText_IsStillSent()
    {
        var (status, _) = TemplateTestSendClassifier.Classify(
            new NotifySendOutcome { Succeeded = true, Error = "trial mode" });

        Assert.Equal(TemplateTestSendStatus.Sent, status);
    }
}
