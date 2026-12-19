using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotifyMockReasonSentenceTests
{
    [Theory]
    [InlineData(NotifyMockReason.NoKey, "There is no GOV.UK Notify API key.")]
    [InlineData(NotifyMockReason.SendingOff, "Email sending is turned off.")]
    [InlineData(NotifyMockReason.KeyUnreadable, "The stored GOV.UK Notify API key cannot be read.")]
    [InlineData(NotifyMockReason.NoTemplate, "There is no GOV.UK Notify email template ID.")]
    [InlineData(NotifyMockReason.NoLinkBase, "Links in emails cannot be built.")]
    public void For_ReturnsTheExactCopySentence(NotifyMockReason reason, string expected)
    {
        Assert.Equal(expected, NotifyMockReasonSentence.For(reason));
    }
}
