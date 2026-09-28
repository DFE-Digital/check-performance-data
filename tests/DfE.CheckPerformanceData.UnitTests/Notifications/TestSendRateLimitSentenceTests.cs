using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class TestSendRateLimitSentenceTests
{
    [Theory]
    [InlineData(TemplateTestLimit.Address, 5, "Not sent: this address has had 5 test emails in 24 hours")]
    [InlineData(TemplateTestLimit.UserHour, 20, "Not sent: you have sent 20 test emails in the last hour")]
    [InlineData(TemplateTestLimit.UserDay, 60, "Not sent: you have sent 60 test emails in 24 hours")]
    [InlineData(TemplateTestLimit.Environment, 200, "Not sent: this environment has sent 200 test emails in 24 hours")]
    public void For_UsesTheConfiguredNumber_NeverALiteral(TemplateTestLimit limit, int limitValue, string expected)
    {
        var refusal = new TestSendRateLimitRefusal(limit, limitValue, DateTime.UtcNow);

        Assert.Equal(expected, TestSendRateLimitSentence.For(refusal));
    }
}
