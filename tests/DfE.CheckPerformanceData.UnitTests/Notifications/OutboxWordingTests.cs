using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Web.Models.Notifications;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

public sealed class OutboxWordingTests
{
    [Fact]
    public void Send_SaysEmailsGoOut()
    {
        Assert.Contains("email now or in their next summary", OutboxWording.AfterPublish(OutboxBehaviour.Send));
        Assert.Contains("will now be sent", OutboxWording.AfterSendingTurnedOn(OutboxBehaviour.Send));
    }

    [Fact]
    public void Hold_SaysEmailsWait()
    {
        Assert.Contains("will wait", OutboxWording.AfterPublish(OutboxBehaviour.Hold));
        Assert.Contains("still held", OutboxWording.AfterSendingTurnedOn(OutboxBehaviour.Hold));
    }

    // A simulating site marks emails sent, but nobody is emailed, so neither "get an email" nor
    // "held" is true.
    [Fact]
    public void Simulate_SaysNobodyIsEmailed_AndNeitherPromisesNorHolds()
    {
        var published = OutboxWording.AfterPublish(OutboxBehaviour.Simulate);
        var turnedOn = OutboxWording.AfterSendingTurnedOn(OutboxBehaviour.Simulate);

        Assert.Contains("nobody is emailed", published);
        Assert.Contains("nobody is emailed", turnedOn);
        Assert.DoesNotContain("Each gets", published);
        Assert.DoesNotContain("held", turnedOn);
        Assert.DoesNotContain("will wait", published);
    }
}
