using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Maps what Notify did with a test email to the status shown to the editor. Both the self-send
/// and the batch path use it, so the two cannot disagree.
/// </summary>
public static class TemplateTestSendClassifier
{
    public static (TemplateTestSendStatus Status, NotifyMockReason? MockReason) Classify(NotifySendOutcome outcome)
    {
        if (outcome.Mocked && outcome.Succeeded)
            return (TemplateTestSendStatus.Logged, outcome.MockReason);

        if (outcome.Succeeded)
            return (TemplateTestSendStatus.Sent, null);

        // Notify reports a trial-mode or team-only refusal only in the error text, so the text is
        // the one signal there is. This is the single place that reads it.
        if (outcome.Error is not null &&
            (outcome.Error.Contains("trial mode", StringComparison.OrdinalIgnoreCase) ||
             outcome.Error.Contains("team-only", StringComparison.OrdinalIgnoreCase)))
            return (TemplateTestSendStatus.NotOnGuestList, null);

        return (TemplateTestSendStatus.SendFailed, null);
    }
}
