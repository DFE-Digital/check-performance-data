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
    private readonly List<Guid> _listIds = [];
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
        await ctx.ListSubscriptions.IgnoreQueryFilters().Where(s => _subscriberIds.Contains(s.SubscriberId)).ExecuteDeleteAsync();
        await ctx.MailingLists.IgnoreQueryFilters().Where(l => _listIds.Contains(l.Id)).ExecuteDeleteAsync();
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

    // "Retry failed" refuses a send an admin stopped, so a resend from the log refuses it too:
    // otherwise the log would be a way round the stop.
    [Fact]
    public async Task AnEmailFromAStoppedSend_IsRefused()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        var sendId = await AddSendAsync();
        await AddRecipientAsync(sendId, subscriberId, "Failed");
        await using (var stop = fixture.CreateContext())
        {
            await stop.NotificationSends.Where(s => s.Id == sendId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.CancelledAtUtc, DateTime.UtcNow));
        }
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString()));

        Assert.Contains("was stopped", refusal);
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

    // With the real limiter: a resend that sent nothing gives its allowance back, so the admin's
    // next resend still fits a limit of one an hour.
    [Fact]
    public async Task AnAllowanceGivenBack_IsThereForTheNextResend()
    {
        var email = NewAddress();
        await AddSubscriberAsync(email, follows: true);
        var sendId = await AddSendAsync();
        await using var ctx = fixture.CreateContext();
        var guard = RealLimiterSut(ctx, userId: $"admin-{Guid.NewGuid():N}", perUserPerHour: 1, perAddressPerDay: 50);
        var first = Entry(email, clientReference: sendId.ToString());

        Assert.Null(await guard.RefuseAsync(first));
        await guard.GiveBackAsync(first);

        Assert.Null(await guard.RefuseAsync(Entry(email, clientReference: sendId.ToString())));
        Assert.NotNull(await guard.RefuseAsync(Entry(email, clientReference: sendId.ToString())));
    }

    // A refusal by the address limit spends none of the admin's own allowance.
    [Fact]
    public async Task AnAddressLimitRefusal_LeavesTheAdminsAllowanceUnspent()
    {
        var first = NewAddress();
        var second = NewAddress();
        await AddSubscriberAsync(first, follows: true);
        await AddSubscriberAsync(second, follows: true);
        var sendId = await AddSendAsync();
        await using var ctx = fixture.CreateContext();
        _hasher.HashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => "HASH-" + ci.Arg<string>());
        var guard = RealLimiterSut(ctx, userId: $"admin-{Guid.NewGuid():N}", perUserPerHour: 2, perAddressPerDay: 1);

        Assert.Null(await guard.RefuseAsync(Entry(first, clientReference: sendId.ToString())));
        Assert.NotNull(await guard.RefuseAsync(Entry(first, clientReference: sendId.ToString())));

        Assert.Null(await guard.RefuseAsync(Entry(second, clientReference: sendId.ToString())));
    }

    // Aliases of one mailbox are one inbox, so they share one address allowance.
    [Fact]
    public async Task AliasesOfOneMailbox_ShareTheAddressAllowance()
    {
        var local = Guid.NewGuid().ToString("N");
        await using var ctx = fixture.CreateContext();
        _hasher.HashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => "HASH-" + ci.Arg<string>());
        var guard = RealLimiterSut(ctx, userId: $"admin-{Guid.NewGuid():N}", perUserPerHour: 10, perAddressPerDay: 1);

        Assert.Null(await guard.RefuseAsync(Entry($"{local}@school.test")));
        Assert.NotNull(await guard.RefuseAsync(Entry($"{local}+alias@school.test")));
    }

    private EmailResendGuard RealLimiterSut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx, string userId, int perUserPerHour, int perAddressPerDay)
    {
        var currentUser = Substitute.For<ICurrentUserService>();
        currentUser.UserId.Returns(userId);
        var abuse = new NotificationAbuseSettings
        {
            TestSendsPerUserPerWindow = perUserPerHour, TestSendsPerUserPerDay = 100,
            TestSendsPerAddressPerDay = perAddressPerDay, TestSendsPerEnvironmentPerDay = 100_000
        };
        var limiter = new PostgresRateLimiter(ctx, _hasher);
        return new EmailResendGuard(
            ctx, new TestSendRateLimits(limiter, abuse, new NotificationHostEnvironment($"env-{Guid.NewGuid():N}", false)),
            _hasher, currentUser);
    }

    // A list welcome names its list, and no page.
    private async Task<(Guid ListId, Guid SendId)> AddListWelcomeAsync(Guid? memberId)
    {
        var listId = Guid.NewGuid();
        _listIds.Add(listId);
        var sendId = Guid.NewGuid();
        _sendIds.Add(sendId);
        await using var ctx = fixture.CreateContext();
        ctx.MailingLists.Add(new MailingList
        {
            Id = listId, Key = $"rg-{listId:N}"[..16], Name = "Resend list", IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        });
        if (memberId is { } id)
        {
            ctx.ListSubscriptions.Add(new ListSubscription
            {
                Id = Guid.NewGuid(), SubscriberId = id, MailingListId = listId, CreatedAtUtc = DateTime.UtcNow
            });
        }
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = sendId, Kind = NotificationSendKinds.ListWelcome, MailingListId = listId, Subject = "Joined",
            CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        await ctx.SaveChangesAsync();
        return (listId, sendId);
    }

    [Fact]
    public async Task AListWelcome_ToAPersonWhoLeftTheList_IsRefused()
    {
        var email = NewAddress();
        await AddSubscriberAsync(email, follows: false);
        var (_, sendId) = await AddListWelcomeAsync(memberId: null);
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString()));

        Assert.Contains("no longer on the mailing list", refusal);
    }

    [Fact]
    public async Task AListWelcome_ToAnUnconfirmedMember_IsRefused()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: false, confirmed: false);
        var (_, sendId) = await AddListWelcomeAsync(subscriberId);
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString()));

        Assert.Contains("no longer on the mailing list", refusal);
    }

    [Fact]
    public async Task AListWelcome_ForADeletedList_IsRefused()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: false);
        var (listId, sendId) = await AddListWelcomeAsync(subscriberId);
        await using var ctx = fixture.CreateContext();
        await ctx.MailingLists.Where(l => l.Id == listId)
            .ExecuteUpdateAsync(set => set.SetProperty(l => l.DeletedAtUtc, DateTime.UtcNow));

        var refusal = await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString()));

        Assert.Contains("no longer on the mailing list", refusal);
    }

    [Fact]
    public async Task AListWelcome_ToAMember_IsAllowed()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: false);
        var (_, sendId) = await AddListWelcomeAsync(subscriberId);
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).RefuseAsync(Entry(email, clientReference: sendId.ToString())));
    }

    // A summary names no page. Its row for the address holds the page changes it gathered, each on
    // the follow that wanted it, as the summary job leaves them.
    private async Task<Guid> AddDigestAsync(Guid subscriberId, string kind)
    {
        var digestId = Guid.NewGuid();
        var changeId = Guid.NewGuid();
        _sendIds.Add(digestId);
        _sendIds.Add(changeId);
        var recipientId = Guid.NewGuid();
        await using var ctx = fixture.CreateContext();
        var followId = await ctx.PageSubscriptions
            .Where(p => p.SubscriberId == subscriberId && p.PageNodeId == _pageId)
            .Select(p => p.Id).SingleAsync();
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = changeId, Kind = NotificationSendKinds.PageChanged, PageNodeId = _pageId, Subject = "Changed",
            CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        ctx.NotificationSends.Add(new NotificationSend
        {
            Id = digestId, Kind = kind, Subject = "Summary", CreatedAtUtc = DateTime.UtcNow, RecipientCount = 1
        });
        ctx.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = recipientId, NotificationSendId = digestId, SubscriberId = subscriberId, Status = "Failed",
            CreatedAtUtc = DateTime.UtcNow
        });
        ctx.NotificationDigestItems.Add(new NotificationDigestItem
        {
            Id = Guid.NewGuid(), NotificationSendId = changeId, PageSubscriptionId = followId,
            DigestRecipientId = recipientId, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();
        return digestId;
    }

    private async Task SetCadenceAsync(Guid subscriberId, string cadence)
    {
        await using var ctx = fixture.CreateContext();
        await ctx.Subscribers.Where(s => s.Id == subscriberId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.DigestCadence, cadence));
    }

    [Theory]
    [InlineData(NotificationSendKinds.DailyDigest, DigestCadence.Daily)]
    [InlineData(NotificationSendKinds.WeeklyDigest, DigestCadence.Weekly)]
    public async Task ASummary_ToAPersonWhoStillGetsIt_IsAllowed(string kind, string cadence)
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        await SetCadenceAsync(subscriberId, cadence);
        var digestId = await AddDigestAsync(subscriberId, kind);
        await using var ctx = fixture.CreateContext();

        Assert.Null(await Sut(ctx).RefuseAsync(Entry(email, clientReference: digestId.ToString())));
    }

    [Theory]
    [InlineData(NotificationSendKinds.DailyDigest, DigestCadence.Immediate)]
    [InlineData(NotificationSendKinds.DailyDigest, DigestCadence.Weekly)]
    [InlineData(NotificationSendKinds.WeeklyDigest, DigestCadence.Daily)]
    public async Task ASummary_ToAPersonWhoChangedHowOftenTheyGetEmails_IsRefused(string kind, string now)
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        await SetCadenceAsync(subscriberId, kind == NotificationSendKinds.DailyDigest ? DigestCadence.Daily : DigestCadence.Weekly);
        var digestId = await AddDigestAsync(subscriberId, kind);
        await SetCadenceAsync(subscriberId, now);
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(email, clientReference: digestId.ToString()));

        Assert.Contains("no longer gets", refusal);
    }

    [Fact]
    public async Task ASummary_ToAPersonWhoStoppedFollowingItsPages_IsRefused()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        await SetCadenceAsync(subscriberId, DigestCadence.Daily);
        var digestId = await AddDigestAsync(subscriberId, NotificationSendKinds.DailyDigest);
        await using var ctx = fixture.CreateContext();
        await ctx.PageSubscriptions.Where(p => p.SubscriberId == subscriberId).ExecuteDeleteAsync();

        var refusal = await Sut(ctx).RefuseAsync(Entry(email, clientReference: digestId.ToString()));

        Assert.Contains("no longer gets", refusal);
    }

    [Fact]
    public async Task ASummary_ToAnUnconfirmedSubscriber_IsRefused()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true, confirmed: false);
        await SetCadenceAsync(subscriberId, DigestCadence.Daily);
        var digestId = await AddDigestAsync(subscriberId, NotificationSendKinds.DailyDigest);
        await using var ctx = fixture.CreateContext();

        var refusal = await Sut(ctx).RefuseAsync(Entry(email, clientReference: digestId.ToString()));

        Assert.Contains("no longer gets", refusal);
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

    // A resend that failed but may have reached Notify marks the send's failed row with the send id,
    // so "Retry failed" asks Notify about the email before it sends.
    [Fact]
    public async Task RecordMayHaveGone_PutsTheClientReferenceOnTheSendsFailedRow()
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        var sendId = await AddSendAsync();
        await AddRecipientAsync(sendId, subscriberId, "Failed");

        bool changed;
        await using (var ctx = fixture.CreateContext())
        {
            changed = await Sut(ctx).RecordMayHaveGoneAsync(Entry(email, clientReference: sendId.ToString()));
        }

        Assert.True(changed);
        await using var verify = fixture.CreateContext();
        var row = await verify.NotificationSendRecipients.AsNoTracking()
            .SingleAsync(r => r.NotificationSendId == sendId);
        Assert.Equal("Failed", row.Status);
        Assert.Equal(sendId.ToString(), row.UnconfirmedClientReference);
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Sent")]
    [InlineData("Skipped")]
    public async Task RecordMayHaveGone_LeavesARowThatIsNotFailed(string status)
    {
        var email = NewAddress();
        var subscriberId = await AddSubscriberAsync(email, follows: true);
        var sendId = await AddSendAsync();
        await AddRecipientAsync(sendId, subscriberId, status);

        await using var ctx = fixture.CreateContext();
        Assert.False(await Sut(ctx).RecordMayHaveGoneAsync(Entry(email, clientReference: sendId.ToString())));
        Assert.Null((await ctx.NotificationSendRecipients.AsNoTracking()
            .SingleAsync(r => r.NotificationSendId == sendId)).UnconfirmedClientReference);
    }

    [Fact]
    public async Task RecordMayHaveGone_ForAnEmailAboutNoSend_ChangesNothing()
    {
        var email = NewAddress();
        await AddSubscriberAsync(email, follows: true);
        await using var ctx = fixture.CreateContext();

        Assert.False(await Sut(ctx).RecordMayHaveGoneAsync(Entry(email, clientReference: "list-signup-confirmation")));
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
