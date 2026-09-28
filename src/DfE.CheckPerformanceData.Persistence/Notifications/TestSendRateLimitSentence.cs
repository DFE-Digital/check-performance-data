using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>The exact "Not sent: …" sentence for one rate-limit refusal, shared by every results
/// table that lists per-address outcomes: the admin test-email form and the multi-address
/// template test send. The numbers come from the refusal itself (i.e. from settings), never
/// literals.</summary>
public static class TestSendRateLimitSentence
{
    public static string For(TestSendRateLimitRefusal refusal) => For(refusal.Limit, refusal.LimitValue);

    public static string For(TemplateTestLimit limit, int limitValue) => limit switch
    {
        TemplateTestLimit.Address =>
            $"Not sent: this address has had {limitValue} test emails in 24 hours",
        TemplateTestLimit.UserHour =>
            $"Not sent: you have sent {limitValue} test emails in the last hour",
        TemplateTestLimit.UserDay =>
            $"Not sent: you have sent {limitValue} test emails in 24 hours",
        _ =>
            $"Not sent: this environment has sent {limitValue} test emails in 24 hours"
    };
}
