using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A worker died while it held a row, and then an admin stopped the send. The dead worker may
/// have handed the email to GOV.UK Notify, so the row is not recorded as not sent until Notify is
/// asked. It is never sent again.
/// </summary>
public sealed partial class NotificationOutboxJobTests
{
    private async Task AbandonThenStopAsync(Guid sendId)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSendRecipients.Where(r => r.NotificationSendId == sendId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.Status, "Sending")
                .SetProperty(r => r.Attempts, 1)
                .SetProperty(r => r.ClaimedAtUtc, DateTime.UtcNow.AddMinutes(-11)));
        await new NotificationOutbox(ctx).CancelAsync(sendId, "admin");
    }

    [Fact]
    public async Task AnAbandonedRowOnAStoppedSend_ThatNotifyHas_IsRecordedAsSent()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        _lookup.FindAcceptedAsync(sendId.ToString(), await EmailOfAsync(sendId), Arg.Any<CancellationToken>())
            .Returns(new NotifyAcceptedMessage("notify-found", "delivered"));
        await AbandonThenStopAsync(sendId);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(0);
        var row = await RowAsync(sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("notify-found", row.NotifyMessageId);
    }

    [Fact]
    public async Task AnAbandonedRowOnAStoppedSend_ThatNotifyDoesNotHave_IsStopped_AndNotSent()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        await AbandonThenStopAsync(sendId);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await _lookup.Received(1).FindAcceptedAsync(
            sendId.ToString(), await EmailOfAsync(sendId), Arg.Any<CancellationToken>());
        await MailerReceivedAsync(0);
        var row = await RowAsync(sendId);
        Assert.Equal("Skipped", row.Status);
        Assert.Equal("SendCancelled", row.SkipReason);
        await using var verify = fixture.CreateContext();
        Assert.NotNull((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).CompletedAtUtc);
    }

    // Notify cannot answer. The row waits to be asked again; it is neither sent nor recorded as
    // not sent.
    [Fact]
    public async Task AnAbandonedRowOnAStoppedSend_WhoseLookupFails_WaitsToBeAskedAgain()
    {
        var sendId = await SeedSendAsync(watchers: 1);
        _lookup.FindAcceptedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("connection refused"));
        await AbandonThenStopAsync(sendId);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(0);
        var row = await RowAsync(sendId);
        Assert.Equal("Pending", row.Status);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);

        // The settle pass at the top of the next drain leaves it for the lookup.
        await using var ctx = fixture.CreateContext();
        await new NotificationOutbox(ctx).SettleAsync();
        Assert.Equal("Pending", (await RowAsync(sendId)).Status);
    }
}
