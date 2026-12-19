using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// A resend from the email log obeys the rules of a first send: no email to a suppressed address,
/// no page email to a person who stopped following the page, and the test-send rate limits.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class EmailResendGuardTests(PostgresFixture fixture) : IAsyncLifetime
{
    private readonly Guid _pageId = Guid.NewGuid();
    private readonly List<Guid> _subscriberIds = [];
    private readonly List<Guid> _sendIds = [];
    private readonly IRateLimiter _rateLimiter = Substitute.For<IRateLimiter>();
    private readonly IRecipientHasher _hasher = Substitute.For<IRecipientHasher>();
    private readonly ICurrentUserService _currentUser = Substitute.For<ICurrentUserService>();

    public async Task InitializeAsync()
    {
        await using var ctx = fixture.CreateContext();
        var slug = Guid.NewGuid().ToString("N")[..12];
        ctx.PageNodes.Add(new PageNode
        {
            Id = _pageId, Segment = slug, Path = $"resend-{slug}", Title = "Resend page",
            PageType = "content", CreatedDate = DateTime.UtcNow, UpdatedDate = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        _hasher.HashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("HASH");
        _currentUser.UserId.Returns("admin-user-id");
        _rateLimiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(true, 1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)));
    }

    public async Task DisposeAsync()
    {
        await using var ctx = fixture.CreateContext();
        await ctx.NotificationSends.Where(s => _sendIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.SubscriberTokens.Where(t => _subscriberIds.Contains(t.SubscriberId)).ExecuteDeleteAsync();
        await ctx.PageSubscriptions.Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
        await ctx.PageNodes.IgnoreQueryFilters().Where(p => p.Id == _pageId).ExecuteDeleteAsync();
    }

    private EmailResendGuard Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) =>
        new(ctx, new TestSendRateLimits(_rateLimiter, new NotificationAbuseSettings(),
            new NotificationHostEnvironment("test-env", false)), _hasher, _currentUser);

    private static string NewAddress() => $"{Guid.NewGuid():N}@school.test";

    private async Task<Guid> AddSubscriberAsync(string email, bool follows, bool suppressed = false, bool confirmed = true)
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = $"dsi-{id:N}", EmailNormalised = email, Origin = "SignedIn",
            ConfirmedAtUtc = confirmed ? DateTime.UtcNow : null, CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = suppressed ? DateTime.UtcNow : null, SuppressionReason = suppressed ? "test" : null
        });
        if (follows)
        {
            ctx.PageSubscriptions.Add(new PageSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, PageNodeId = _pageId, CreatedAtUtc = DateTime.UtcNow
            });
        }
        await ctx.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> AddSendAsync()
    {
        var id = Guid.NewGuid();
        _sendIds.Add(id);
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = id, Kind = "PageChanged", PageNodeId = _pageId, Subject = "Changed",
            CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        await ctx.SaveChangesAsync();
        return id;
    }

    private static EmailLogEntryView Entry(
        string recipient, string templateKey = "generic", string? clientReference = null, string? unsubscribeUrl = null) => new()
    {
        Id = Guid.NewGuid(), CreatedAtUtc = DateTime.UtcNow, Source = EmailLogSource.Module,
        TemplateKey = templateKey, Recipient = recipient, Subject = "Subject",
        Personalisation = new Dictionary<string, string?>(), ClientReference = clientReference,
        UnsubscribeUrl = unsubscribeUrl, Outcome = EmailLogOutcome.Failed
    };

    [Fact]
    public async Task ASuppressedAddress_IsRefused()
    {
        var email = NewAddress();
        await AddSubscriberAsync(email, follows: true, suppressed: true);
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(email));

        Assert.Contains("suppressed", refusal);
    }

    [Fact]
    public async Task APageChangeEmail_ToAPersonWhoStoppedFollowing_IsRefused()
    {
        var email = NewAddress();
        await AddSubscriberAsync(email, follows: false);
        var sendId = await AddSendAsync();
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString()));

        Assert.Contains("no longer follows", refusal);
    }

    // The outbox sends a page email only to a confirmed row, so a resend does the same.
    [Fact]
    public async Task APageChangeEmail_ToAnUnconfirmedFollower_IsRefused()
    {
        var email = NewAddress();
        await AddSubscriberAsync(email, follows: true, confirmed: false);
        var sendId = await AddSendAsync();
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString()));

        Assert.Contains("no longer follows", refusal);
    }

    [Fact]
    public async Task APageChangeEmail_ToAFollower_IsAllowed()
    {
        var email = NewAddress();
        await AddSubscriberAsync(email, follows: true);
        var sendId = await AddSendAsync();
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString())));
    }

    private async Task AddRecipientAsync(Guid sendId, Guid subscriberId, string status)
    {
        await using var ctx = fixture.CreateContext();
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(), NotificationSendId = sendId, SubscriberId = subscriberId, Status = status
        });
        await ctx.SaveChangesAsync();
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Sending")]
    [InlineData("Sent")]
    public async Task APageChangeEmail_WhoseSendStillHoldsTheAddress_IsRefused(string status)
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        var sendId = await AddSendAsync();
        await AddRecipientAsync(sendId, subscriberId, status);
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString()));

        Assert.Contains("still", refusal);
        Assert.Empty(_rateLimiter.ReceivedCalls());
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("Skipped")]
    public async Task APageChangeEmail_WhoseSendRowIsFailedOrSkipped_IsAllowed(string status)
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        var sendId = await AddSendAsync();
        await AddRecipientAsync(sendId, subscriberId, status);
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString())));
    }

    // A resend that went takes over the send's failed row. "Retry failed" then leaves the row
    // alone, so the person does not get the email twice, and the send is due for status checks.
    [Fact]
    public async Task RecordResent_MarksTheSendsFailedRowSent_SoARetryLeavesItAlone()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        var sendId = await AddSendAsync();
        await AddRecipientAsync(sendId, subscriberId, "Failed");
        await using (var ctx = fixture.CreateContext())
        {
            await ctx.NotificationSends.Where(s => s.Id == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.DeliveryReconciledAtUtc, DateTime.UtcNow));
        }

        bool changed;
        await using (var ctx = fixture.CreateContext())
        {
            changed = await Sut(ctx).RecordResentAsync(Entry(email, clientReference: sendId.ToString()), "resent-message");
        }

        Assert.True(changed);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Sent", row.Status);
        Assert.Equal("resent-message", row.NotifyMessageId);
        Assert.NotNull(row.SentAtUtc);
        Assert.Null((await verify.NotificationSends.SingleAsync(s => s.Id == sendId)).DeliveryReconciledAtUtc);
        var retry = await new NotificationOutbox(verify).RetryFailedAsync(sendId, "admin");
        Assert.Equal(SendRetryResult.NothingToRetry, retry.Result);
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Skipped")]
    public async Task RecordResent_LeavesARowThatIsNotFailed(string status)
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        var sendId = await AddSendAsync();
        await AddRecipientAsync(sendId, subscriberId, status);

        await using var ctx = fixture.CreateContext();
        Assert.False(await Sut(ctx).RecordResentAsync(Entry(email, clientReference: sendId.ToString()), "m"));
        Assert.Equal(status, (await ctx.NotificationSendRecipients.AsNoTracking()
            .SingleAsync(r => r.NotificationSendId == sendId)).Status);
    }

    [Fact]
    public async Task RecordResent_ForAnEmailAboutNoSend_ChangesNothing()
    {
        var email = NewAddress();
        await AddSubscriberAsync(email, follows: true);
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).RecordResentAsync(Entry(email, clientReference: "list-signup-confirmation"), "m"));
    }

    [Fact]
    public async Task APageChangeEmail_WhenOnlyAnotherAddressIsPending_IsAllowed()
    {
        var email = NewAddress();
        await AddSubscriberAsync(email, follows: true);
        var otherId = await AddSubscriberAsync(NewAddress(), follows: true);
        var sendId = await AddSendAsync();
        await AddRecipientAsync(sendId, otherId, "Pending");
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString())));
    }

    [Fact]
    public async Task APageChangeEmail_WhenTheSameAddressIsPendingInAnotherSend_IsAllowed()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        var failedSendId = await AddSendAsync();
        var otherSendId = await AddSendAsync();
        await AddRecipientAsync(failedSendId, subscriberId, "Failed");
        await AddRecipientAsync(otherSendId, subscriberId, "Pending");
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).RefuseAsync(Entry(email, clientReference: failedSendId.ToString())));
    }

    [Fact]
    public async Task AnEmailAboutNoPage_ToAnAddressWithNoSubscriber_IsAllowed()
    {
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).RefuseAsync(Entry(NewAddress(), "list-signup-confirmation")));
    }

    [Fact]
    public async Task WithNoSignedInUserId_TheResendIsRefused_AndNoAllowanceIsSpent()
    {
        _currentUser.UserId.Returns(string.Empty);
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(NewAddress()));

        Assert.Contains("no user id", refusal);
        Assert.Empty(_rateLimiter.ReceivedCalls());
    }

    [Fact]
    public async Task OverTheTestSendLimit_IsRefused_UsingTheTestSendKeys()
    {
        _rateLimiter.AcquireAsync(Arg.Is<string>(k => k.StartsWith("test-send:user-hour:")), Arg.Any<int>(),
                Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(false, 21, DateTime.UtcNow, new DateTime(2030, 1, 2, 9, 30, 0, DateTimeKind.Utc)));
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(NewAddress()));

        Assert.Contains("limit", refusal);
        Assert.Contains("09:30 UTC", refusal);
        await _rateLimiter.Received().AcquireAsync(
            "test-send:user-hour:admin-user-id", Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }
}
