using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Notifications;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The preferences link in an email to a person with no DfE Sign-in account. The link from an
/// earlier email keeps working until GOV.UK Notify accepts an email with a new link. An email that
/// does not go out ends no link that the person already has.
/// </summary>
public sealed partial class NotificationOutboxJobTests
{
    private const string ManageBody = "Manage: {{ManageUrl}} Stop: {{UnsubscribeUrl}}";

    private async Task<string> MintPreferencesLinkAsync(Guid subscriberId, TimeSpan age)
    {
        await using var ctx = fixture.CreateContext();
        var token = await new SubscriberTokenService(ctx, new Fixtures.StubSettingService()).MintAsync(subscriberId, SubscriberTokenScope.ManagePreferences);
        var hash = SubscriberTokenService.HashForLookup(token);
        await ctx.SubscriberTokens.Where(t => t.TokenHash == hash)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAtUtc, DateTime.UtcNow - age));
        return token;
    }

    private async Task<bool> PreferencesLinkWorksAsync(string token)
    {
        await using var ctx = fixture.CreateContext();
        return await new TokenPreferencesService(ctx).GetAsync(token) is not null;
    }

    private string PreferencesTokenInTheEmail()
    {
        var call = _mailer.ReceivedCalls()
            .Last(c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync));
        var body = (string)call.GetArguments()[2]!;
        var match = System.Text.RegularExpressions.Regex.Match(body, @"/notifications/preferences/([A-Za-z0-9_-]+)");
        Assert.True(match.Success, body);
        return match.Groups[1].Value;
    }

    private async Task BackdateSendAsync(Guid sendId, TimeSpan age)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSends.Where(s => s.Id == sendId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAtUtc, DateTime.UtcNow - age));
    }

    [Fact]
    public async Task AnAcceptedEmail_EndsTheEarlierPreferencesLink_AndItsOwnLinkWorks()
    {
        var sendId = await SeedSendAsync(watchers: 1, signedIn: false, body: ManageBody);
        await BackdateSendAsync(sendId, TimeSpan.FromHours(1));
        var yesterday = await MintPreferencesLinkAsync(_subscriberIds[0], TimeSpan.FromDays(1));
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.False(await PreferencesLinkWorksAsync(yesterday));
        Assert.True(await PreferencesLinkWorksAsync(PreferencesTokenInTheEmail()));
    }

    // The admin's template leaves out {{ManageUrl}}, so the accepted email carries no new
    // preferences link. The link from yesterday's email is the only one the person has.
    [Fact]
    public async Task AnAcceptedEmailWithNoPreferencesLink_LeavesTheEarlierPreferencesLinkWorking()
    {
        var sendId = await SeedSendAsync(watchers: 1, signedIn: false, body: "Stop: {{UnsubscribeUrl}}");
        await BackdateSendAsync(sendId, TimeSpan.FromHours(1));
        var yesterday = await MintPreferencesLinkAsync(_subscriberIds[0], TimeSpan.FromDays(1));
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal("Sent", (await OnlyRecipientAsync(sendId)).Status);
        Assert.True(await PreferencesLinkWorksAsync(yesterday));
    }

    // Notify refuses the email with a 4xx, so nothing reached the inbox. The link from yesterday's
    // email is the only one the person has, so it keeps working.
    [Fact]
    public async Task ARefusedEmail_LeavesTheEarlierPreferencesLinkWorking()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = false, Error = "Status code 400", Retryable = false, NotSent = true });
        var sendId = await SeedSendAsync(watchers: 1, signedIn: false, body: ManageBody);
        await BackdateSendAsync(sendId, TimeSpan.FromHours(1));
        var yesterday = await MintPreferencesLinkAsync(_subscriberIds[0], TimeSpan.FromDays(1));
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.True(await PreferencesLinkWorksAsync(yesterday));
        Assert.False(await PreferencesLinkWorksAsync(PreferencesTokenInTheEmail()));
    }

    // A 5xx does not say whether the email went out, so both links keep working.
    [Fact]
    public async Task AnUnclearAnswer_LeavesBothPreferencesLinksWorking()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Unclear());
        var sendId = await SeedSendAsync(watchers: 1, signedIn: false, body: ManageBody);
        await BackdateSendAsync(sendId, TimeSpan.FromHours(1));
        var yesterday = await MintPreferencesLinkAsync(_subscriberIds[0], TimeSpan.FromDays(1));
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.True(await PreferencesLinkWorksAsync(yesterday));
        Assert.True(await PreferencesLinkWorksAsync(PreferencesTokenInTheEmail()));
    }

    // An open sign-up shows a preferences link on the confirmed page and queues the list welcome
    // in the same request. The welcome goes out seconds later. The link on the screen was made
    // after the welcome was queued, so it keeps working.
    [Fact]
    public async Task TheListWelcome_LeavesThePreferencesLinkOnTheConfirmedPageWorking()
    {
        var (sendId, subscriberId) = await SeedListWelcomeAsync(signedIn: false);
        await BackdateSendAsync(sendId, TimeSpan.FromSeconds(5));
        var onScreen = await MintPreferencesLinkAsync(subscriberId, TimeSpan.FromSeconds(4));
        var older = await MintPreferencesLinkAsync(subscriberId, TimeSpan.FromDays(1));
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.True(await PreferencesLinkWorksAsync(onScreen));
        Assert.True(await PreferencesLinkWorksAsync(PreferencesTokenInTheEmail()));
        Assert.False(await PreferencesLinkWorksAsync(older));
    }

    // Without a template no email is composed, so none goes out and no link ends.
    [Fact]
    public async Task AnEmailSkippedForAMissingTemplate_LeavesTheEarlierPreferencesLinkWorking()
    {
        var templates = Substitute.For<IEmailTemplateService>();
        templates.RenderVersionByIdAsync(
                Arg.Any<Guid>(), Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns((RenderedTemplate?)null);
        var sendId = await SeedSendAsync(watchers: 1, signedIn: false, body: ManageBody);
        await BackdateSendAsync(sendId, TimeSpan.FromHours(1));
        var yesterday = await MintPreferencesLinkAsync(_subscriberIds[0], TimeSpan.FromDays(1));
        await using var services = BuildServices(templates: templates);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal("TemplateMissing", (await OnlyRecipientAsync(sendId)).SkipReason);
        Assert.Empty(_mailer.ReceivedCalls());
        Assert.True(await PreferencesLinkWorksAsync(yesterday));
    }

    // A worker lost the answer to a send that Notify had accepted. Notify is asked, finds the
    // email, and the row is recorded as sent. The email carries a preferences link, so the
    // earlier links end as they do when the answer arrives.
    [Fact]
    public async Task ARecoveredEmail_EndsTheEarlierPreferencesLink_AndKeepsTheOneItCarries()
    {
        var sendId = await SeedSendAsync(watchers: 1, signedIn: false, body: ManageBody);
        await BackdateSendAsync(sendId, TimeSpan.FromHours(1));
        var yesterday = await MintPreferencesLinkAsync(_subscriberIds[0], TimeSpan.FromDays(1));
        var delivered = await MintPreferencesLinkAsync(_subscriberIds[0], TimeSpan.FromMinutes(30));
        _lookup.FindAcceptedAsync(sendId.ToString(), await EmailOfAsync(sendId), Arg.Any<CancellationToken>())
            .Returns(new NotifyAcceptedMessage(
                "notify-found", "delivered", $"Manage: https://cpd.test/notifications/preferences/{delivered} Stop: x"));
        await LeaveAtTheCeilingByADeadWorkerAsync(sendId);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal("Sent", (await OnlyRecipientAsync(sendId)).Status);
        Assert.False(await PreferencesLinkWorksAsync(yesterday));
        Assert.True(await PreferencesLinkWorksAsync(delivered));
    }

    [Fact]
    public async Task ARecoveredEmailWithNoPreferencesLink_LeavesTheEarlierPreferencesLinkWorking()
    {
        var sendId = await SeedSendAsync(watchers: 1, signedIn: false, body: ManageBody);
        await BackdateSendAsync(sendId, TimeSpan.FromHours(1));
        var yesterday = await MintPreferencesLinkAsync(_subscriberIds[0], TimeSpan.FromDays(1));
        _lookup.FindAcceptedAsync(sendId.ToString(), await EmailOfAsync(sendId), Arg.Any<CancellationToken>())
            .Returns(new NotifyAcceptedMessage("notify-found", "delivered", "Stop: https://cpd.test/x"));
        await LeaveAtTheCeilingByADeadWorkerAsync(sendId);
        await using var services = BuildServices();

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal("Sent", (await OnlyRecipientAsync(sendId)).Status);
        Assert.True(await PreferencesLinkWorksAsync(yesterday));
    }

    // Notify took the email, but the claim ran out before the row could be marked sent, so another
    // worker holds the row. This worker ends no link. A second drain does not send the email again
    // while that claim is held. The third drain is the control: once the claim is old enough to
    // reclaim, the same drain does send, so the second drain's silence is the claim and not an
    // empty queue.
    [Fact]
    public async Task AnEmailWhoseClaimWasLost_EndsNoLink_AndIsNotSentAgainWhileTheClaimIsHeld()
    {
        var sendId = await SeedSendAsync(watchers: 1, signedIn: false, body: ManageBody);
        await BackdateSendAsync(sendId, TimeSpan.FromHours(1));
        var yesterday = await MintPreferencesLinkAsync(_subscriberIds[0], TimeSpan.FromDays(1));
        await using var services = BuildServices(markSentLost: true);

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        await using (var verify = fixture.CreateContext())
        {
            var held = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
            Assert.Equal("Sending", held.Status);
            Assert.NotNull(held.ClaimedAtUtc);
        }

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Single(_mailer.ReceivedCalls(),
            c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync));
        Assert.True(await PreferencesLinkWorksAsync(yesterday));

        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSendRecipients
                .Where(r => r.NotificationSendId == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.ClaimedAtUtc, DateTime.UtcNow.AddMinutes(-11)));
        }

        await NotificationOutboxJob.RunOnceAsync(services, CancellationToken.None);

        Assert.Equal(2, _mailer.ReceivedCalls().Count(
            c => c.GetMethodInfo().Name == nameof(INotificationMailer.SendRenderedAsync)));
    }
}
