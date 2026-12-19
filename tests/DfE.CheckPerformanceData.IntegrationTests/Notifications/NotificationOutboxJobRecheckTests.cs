using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A batch is claimed in one statement and can take minutes to send. An unsubscribe, a
/// suppression or a pause that lands after the claim stops the rows that have not gone yet.
/// </summary>
public sealed partial class NotificationOutboxJobTests
{
    // The first email goes out, and while it does, something happens to the other person.
    private void OnFirstSend(Action<string> otherSubscriberEmail)
    {
        var done = false;
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                if (!done)
                {
                    done = true;
                    var sentTo = (string)call.Args()[0];
                    var other = _subscriberIds.Select(id => $"{id:N}@school.test").Single(e => e != sentTo);
                    otherSubscriberEmail(other);
                }
                return Task.FromResult(Sent());
            });
    }

    [Fact]
    public async Task AnAddressSuppressedAfterTheClaim_IsNotSent()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        OnFirstSend(other =>
        {
            using var ctx = fixture.CreateContext();
            ctx.Subscribers.Where(s => s.EmailNormalised == other)
                .ExecuteUpdate(set => set.SetProperty(s => s.SuppressedAtUtc, DateTime.UtcNow));
        });
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(1);
        var rows = await RowsAsync(sendId);
        Assert.Single(rows, r => r.Status == "Sent");
        Assert.Single(rows, r => r.Status == "Skipped" && r.SkipReason == "Suppressed");
    }

    [Fact]
    public async Task APersonWhoUnfollowsAfterTheClaim_IsNotSent()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        OnFirstSend(other =>
        {
            using var ctx = fixture.CreateContext();
            ctx.PageSubscriptions.Where(p => p.PageNodeId == _pageId && p.Subscriber!.EmailNormalised == other)
                .ExecuteDelete();
        });
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(1);
        var rows = await RowsAsync(sendId);
        Assert.Single(rows, r => r.Status == "Sent");
        Assert.Single(rows, r => r.Status == "Skipped" && r.SkipReason == "Unsubscribed");
    }

    // The other worker paused the outbox. The rest of this batch goes back unsent, with no
    // attempt spent.
    [Fact]
    public async Task APauseSetByAnotherWorkerDuringTheBatch_StopsTheRestOfTheBatch()
    {
        var sendId = await SeedSendAsync(watchers: 2);
        OnFirstSend(_ =>
        {
            using var ctx = fixture.CreateContext();
            ctx.NotifyServiceSettings.ExecuteUpdate(
                set => set.SetProperty(s => s.OutboxPausedUntilUtc, DateTime.UtcNow.AddMinutes(10)));
        });
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await MailerReceivedAsync(1);
        var rows = await RowsAsync(sendId);
        Assert.Single(rows, r => r.Status == "Sent");
        Assert.Single(rows, r => r.Status == "Pending" && r.Attempts == 0);
    }
}
