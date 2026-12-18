using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A sign-up confirmation sent while GOV.UK Notify is mocked (sending off, or no key yet) only goes
/// to the application log. Nobody got it, so it must not count as emailed: once sending is live, a
/// repeat request sends one real email at once, rather than keeping the mocked link for its whole
/// life. Driven through the real mailer, sender, gate and sign-up service.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class MockedSignupConfirmationTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _listId = Guid.NewGuid();
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly string _address = $"mocked-{Guid.NewGuid():N}@example.test";
    private string _listKey = string.Empty;

    private readonly INotifyEmailClient _logOnlyClient = Substitute.For<INotifyEmailClient>();
    private readonly INotifyEmailClient _liveClient = Substitute.For<INotifyEmailClient>();
    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();
    private readonly IEmailTemplateService _templates = Substitute.For<IEmailTemplateService>();

    public async Task InitializeAsync()
    {
        _listKey = $"mocked-{_listId:N}"[..30];
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = _listId, Key = _listKey, Name = "KS4 updates", IsActive = true, CreatedAtUtc = DateTime.UtcNow
        });
        var slug = _pageId.ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"mocked-test-{slug}", Title = "KS4 guidance",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        foreach (var client in new[] { _logOnlyClient, _liveClient })
        {
            client.SendEmailAsync(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>?>(),
                    Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>?>())
                .Returns(new NotifySendResult { Id = "msg-1" });
        }

        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: NotifyMode.Live, KeySource: ValueSource.Configuration, KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.Configuration,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true, ServiceLabel: "Live", ConfiguredValueWarnings: [],
            DirectSends: DirectSendBehaviour.Send, Outbox: OutboxBehaviour.Send));
        Mocked();
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var ids = await ctx.Subscribers
            .Where(s => s.EmailNormalised == _address).Select(s => s.Id).ToListAsync();
        await ctx.ListSubscriptions.Where(s => ids.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => ids.Contains(s.SubscriberId) || s.PageNodeId == _pageId).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => ids.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.MailingLists.Where(l => l.Id == _listId).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    // Sending off: the channel's client only writes to the log.
    private void Mocked() =>
        _runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(
                _logOnlyClient, null, IsMocked: true, NotifyMockReason.SendingOff, "generic-template", null));

    private void Live() =>
        _runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(_liveClient, null, IsMocked: false, null, "generic-template", null));

    private void Published(string key) =>
        _templates.RenderPublishedAsync(key, Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Confirm", Body = "Confirm here" });

    private NotificationMailer Mailer() => new(
        _runtime,
        Options.Create(new NotifySettings
        {
            ApiKey = "key", GenericEmailTemplateId = "generic-template", ListSignupConfirmTemplateId = "interim-template",
            LinkBaseUrl = "https://example.test"
        }),
        _templates, Substitute.For<IEmailLog>(), NullLogger<NotificationMailer>.Instance);

    private static int Sends(INotifyEmailClient client) =>
        client.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(INotifyEmailClient.SendEmailAsync));

    private static string NewClient() => $"client-{Guid.NewGuid():N}";

    // One request, sent through the real mailer, sender and gate, and waited for.
    private async Task RequestAsync(Func<OpenSignupService, Task> request)
    {
        var queue = new ImmediateSignupConfirmationQueue(Mailer(), gate: new SignupConfirmationGate(fixture.CreateContext()));
        await using var ctx = fixture.CreateContext();
        await request(new OpenSignupService(
            ctx, new SubscriberTokenService(ctx, new Fixtures.StubSettingService()), queue, TestRateLimiter.For(ctx), new FakeSourceCheck(),
            Options.Create(new NotificationAbuseSettings()), NullLogger<OpenSignupService>.Instance, NoRules.Service()));
        await queue.DrainAsync();
    }

    private Task RequestListAsync() =>
        RequestAsync(sut => sut.RequestAsync(_address, _listKey, NewClient()));

    private Task RequestPageAsync() =>
        RequestAsync(sut => sut.RequestPageFollowAsync(_address, new OpenPageFollowSource(_pageId, "KS4 guidance", false), NewClient()));

    private async Task<List<SubscriberToken>> ConfirmLinksAsync()
    {
        await using var ctx = fixture.CreateContext();
        return await ctx.SubscriberTokens.AsNoTracking()
            .Where(t => t.EmailNormalised == _address && t.Scope == nameof(SubscriberTokenScope.ConfirmAddress))
            .ToListAsync();
    }

    [Fact]
    public async Task ListConfirmation_FromThePublishedTemplate_MockedThenLive_ARepeatSendsOneRealEmail()
    {
        Published(EmailTemplateCatalogue.ListSignupConfirmationKey);
        await RequestListAsync();
        Assert.Equal(1, Sends(_logOnlyClient));

        Live();
        await RequestListAsync();

        Assert.Equal(1, Sends(_liveClient));
    }

    [Fact]
    public async Task ListConfirmation_FromTheInterimTemplate_MockedThenLive_ARepeatSendsOneRealEmail()
    {
        // Nothing published: the interim Notify template from the app settings.
        await RequestListAsync();
        Assert.Equal(1, Sends(_logOnlyClient));

        Live();
        await RequestListAsync();

        Assert.Equal(1, Sends(_liveClient));
    }

    [Fact]
    public async Task PageFollowConfirmation_MockedThenLive_ARepeatSendsOneRealEmail()
    {
        Published(EmailTemplateCatalogue.PageFollowConfirmationKey);
        await RequestPageAsync();
        Assert.Equal(1, Sends(_logOnlyClient));

        Live();
        await RequestPageAsync();

        Assert.Equal(1, Sends(_liveClient));
    }

    // The mocked link is not marked as emailed, but it still works: a mocked host reads it from the
    // log, and its owner can still confirm with it.
    [Fact]
    public async Task MockedConfirmation_IsNotMarkedAsEmailed_AndItsLinkStillWorks()
    {
        Published(EmailTemplateCatalogue.ListSignupConfirmationKey);
        await RequestListAsync();

        var link = Assert.Single(await ConfirmLinksAsync());
        Assert.Null(link.EmailedAtUtc);
        Assert.NotNull(link.EmailFailedAtUtc);
        Assert.Null(link.RevokedAtUtc);
        Assert.Null(link.UsedAtUtc);
    }

    // Live all along: the link whose email went is kept, and a repeat sends nothing.
    [Fact]
    public async Task LiveConfirmation_ARepeatSendsNothing()
    {
        Live();
        Published(EmailTemplateCatalogue.ListSignupConfirmationKey);
        await RequestListAsync();
        await RequestListAsync();

        Assert.Equal(1, Sends(_liveClient));
        Assert.NotNull(Assert.Single(await ConfirmLinksAsync()).EmailedAtUtc);
    }
}
