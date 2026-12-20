using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class EmailLogSentByScopeTests
{
    [Fact]
    public void OutsideAScope_ThereIsNoSender()
    {
        Assert.Null(EmailLogSentByScope.Current);
    }

    [Fact]
    public void InsideAScope_TheSenderIsSet_AndRestoredWhenDisposed()
    {
        using (EmailLogSentByScope.Begin("outer"))
        {
            using (EmailLogSentByScope.Begin("inner"))
            {
                Assert.Equal("inner", EmailLogSentByScope.Current);
            }

            Assert.Equal("outer", EmailLogSentByScope.Current);
        }

        Assert.Null(EmailLogSentByScope.Current);
    }

    [Fact]
    public void ABlankSender_IsStoredAsNoSender()
    {
        using (EmailLogSentByScope.Begin("  "))
        {
            Assert.Null(EmailLogSentByScope.Current);
        }
    }

    [Fact]
    public async Task TheSender_FlowsIntoAsyncWork()
    {
        using (EmailLogSentByScope.Begin("lead"))
        {
            var seen = await Task.Run(async () =>
            {
                await Task.Yield();
                return EmailLogSentByScope.Current;
            });

            Assert.Equal("lead", seen);
        }
    }
}
