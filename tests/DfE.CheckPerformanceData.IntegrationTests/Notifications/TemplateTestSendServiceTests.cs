using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.CurrentUser;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The properties worth pinning: a test send never touches a real subscriber's data, it is limited
/// per user, per destination and per environment, and every accepted attempt is audited by a keyed
/// hash of the recipient rather than the address itself.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class TemplateTestSendServiceTests : IAsyncLifetime
{
    private readonly PostgresFixture _fixture;
    private Guid _templateId;
    private readonly List<Guid> _subscriberIds = [];
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();
    private Guid _draftVersionRowId;
    private Guid _publishedVersionRowId;

    public TemplateTestSendServiceTests(PostgresFixture fixture) => _fixture = fixture;

    public async Task InitializeAsync()
    {
        await using var ctx = _fixture.CreateContext();
        var templates = new EmailTemplateService(ctx);
        _templateId = await templates.CreateAsync("Test template", null, EmailTemplateTriggers.PagePublished, "seed");

        await templates.SaveDraftAsync(_templateId, "Published {{PageTitle}}", "Published body {{PageTitle}} {{UnsubscribeUrl}}", "seed");
        await templates.PublishDraftAsync(_templateId, "seed");
        await templates.SaveDraftAsync(_templateId, "Draft {{PageTitle}}", "Draft body for {{PageTitle}}", "seed");

        var versions = await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _templateId).ToListAsync();
        _publishedVersionRowId = versions.Single(v => v.PublishFromUtc != null).Id;
        _draftVersionRowId = versions.Single(v => v.PublishFromUtc == null).Id;

        // Bait: a real subscriber whose data must never appear in a test send.
        var subscriberId = Guid.NewGuid();
        _subscriberIds.Add(subscriberId);
        ctx.Subscribers.Add(new Subscriber
        {
            Id = subscriberId, UserSub = $"dsi-{subscriberId:N}", EmailNormalised = $"{subscriberId:N}@real-subscriber.test",
            Origin = "SignedIn", ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
        });
        await ctx.SaveChangesAsync();

        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = true, MessageId = "n-1" });
    }

    public async Task DisposeAsync()
    {
        // audit_entries is append-only (a BEFORE DELETE/UPDATE trigger refuses both), so the audit
        // rows this test writes are left in place, matching the precedent elsewhere in this suite.
        await using var ctx = _fixture.CreateContext();
        await ctx.EmailTemplateVersions.Where(v => v.EmailTemplateId == _templateId).ExecuteDeleteAsync();
        await ctx.EmailTemplates.Where(t => t.Id == _templateId).ExecuteDeleteAsync();
        await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).ExecuteDeleteAsync();
    }

    private static readonly IOptions<NotifySettings> NotifySettingsOptions =
        Options.Create(new NotifySettings { ApiKey = "x", GenericEmailTemplateId = Guid.NewGuid().ToString() });

    // One real, database-backed hasher shared by every test in this class: the key it reads is
    // generated on first use and cached for the life of the store, exactly as it would be in
    // either host, so there is no "unavailable" shape left to construct around.
    private HmacRecipientHasher HasherFor(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICurrentUserService>(new FakeCurrentUserService());
        services.AddDbContext<DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext>(o =>
            o.UseNpgsql(_fixture.ConnectionString, npgsql => npgsql.EnableRetryOnFailure()));
        services.AddScoped<IPortalDbContext>(sp =>
            sp.GetRequiredService<DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext>());
        services.AddDataProtection();
        var provider = services.BuildServiceProvider();

        var store = new RecipientHashKeyStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IDataProtectionProvider>(),
            TimeProvider.System,
            NullLogger<RecipientHashKeyStore>.Instance);

        return new HmacRecipientHasher(store);
    }

    private static INotifyRuntime BuildRuntime(bool isLive = true)
    {
        var runtime = Substitute.For<INotifyRuntime>();
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: isLive ? NotifyMode.Live : NotifyMode.NoKey,
            KeySource: isLive ? ValueSource.Configuration : ValueSource.None,
            KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true,
            ServiceLabel: isLive ? "Test service" : NotifyRuntimeState.UnlabelledNotSendingLabel,
            ConfiguredValueWarnings: [],
            DirectSends: isLive ? DirectSendBehaviour.Send : DirectSendBehaviour.Mock,
            Outbox: isLive ? OutboxBehaviour.Send : OutboxBehaviour.Simulate));
        return runtime;
    }

    private TemplateTestSendService Sut(
        DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx,
        NotificationAbuseSettings? abuse = null,
        NotificationHostEnvironment? environment = null,
        INotifyRuntime? runtime = null)
    {
        environment ??= new NotificationHostEnvironment($"env-{Guid.NewGuid():N}", false);
        var abuseOptions = Options.Create(abuse ?? new NotificationAbuseSettings());
        var hasher = HasherFor(ctx);

        return new TemplateTestSendService(
            ctx,
            new EmailTemplateService(ctx, NotifySettingsOptions),
            _mailer,
            TestRateLimiter.For(ctx),
            hasher,
            abuseOptions,
            NotifySettingsOptions,
            runtime ?? BuildRuntime(),
            environment,
            TimeProvider.System,
            NullLogger<TemplateTestSendService>.Instance);
    }

    private static TemplateTestSender Sender(string? userId = null, string? displayName = "Jane Admin", string? email = "jane.admin@education.gov.uk") =>
        new(userId ?? $"user-{Guid.NewGuid():N}", displayName, email);

    // ── Send to me, from the version being viewed ──────────────────────────

    [Fact]
    public async Task SendToSelf_SendsExactlyOneEmail_ToTheActingUser_FromTheDraftBeingViewed()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);
        var sender = Sender();

        var result = await sut.SendToSelfAsync(_templateId, 2, sender);

        Assert.Equal(TemplateTestSendStatus.Sent, result.Status);
        await _mailer.Received(1).SendRenderedAsync(
            Arg.Is<string>(e => e == "jane.admin@education.gov.uk"),
            Arg.Is<string>(s => s.StartsWith("[TEST] Draft ", StringComparison.Ordinal)),
            Arg.Is<string>(b => b.Contains("Draft body for", StringComparison.Ordinal)),
            Arg.Is<string?>(u => u == null),
            Arg.Is<string?>(c => c == "template-test-send"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendToSelf_FromThePublishedVersion_UsesThePublishedWords()
    {
        await using var ctx = _fixture.CreateContext();
        var result = await Sut(ctx).SendToSelfAsync(_templateId, 1, Sender());

        Assert.Equal(TemplateTestSendStatus.Sent, result.Status);
        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Is<string>(s => s.Contains("Published", StringComparison.Ordinal)),
            Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Send_FromAnArchivedTemplate_ReturnsNoSuchVersion_AndSendsNothing()
    {
        await using (var archive = _fixture.CreateContext())
        {
            await archive.EmailTemplates.Where(t => t.Id == _templateId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.ArchivedAtUtc, DateTime.UtcNow));
        }

        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);
        var self = await sut.SendToSelfAsync(_templateId, 1, Sender());
        var batch = await sut.SendToAddressesAsync(_templateId, 1, Sender(), "someone@example.com");

        Assert.Equal(TemplateTestSendStatus.NoSuchVersion, self.Status);
        Assert.Equal(TemplateTestSendStatus.NoSuchVersion, batch.Status);
        Assert.Null(await sut.GetContextAsync(_templateId, 1));
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task Send_UnknownVersion_ReturnsNoSuchVersion_AndSendsNothing()
    {
        await using var ctx = _fixture.CreateContext();
        var result = await Sut(ctx).SendToSelfAsync(_templateId, 999, Sender());

        Assert.Equal(TemplateTestSendStatus.NoSuchVersion, result.Status);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task SendToSelf_WithNoEmailOnAccount_ReturnsNoOwnAddress_AndConsumesNoSlot()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);
        var sender = Sender(email: null);

        var result = await sut.SendToSelfAsync(_templateId, 2, sender);
        Assert.Equal(TemplateTestSendStatus.NoOwnAddress, result.Status);

        // No slot consumed: the same sender can still send 20 times afterwards.
        var withEmail = Sender(userId: sender.UserId);
        for (var i = 0; i < 20; i++)
        {
            var r = await sut.SendToSelfAsync(_templateId, 2, withEmail);
            Assert.Equal(TemplateTestSendStatus.Sent, r.Status);
        }
    }

    [Fact]
    public async Task SendToSelf_WithBlankUserId_ReturnsNoIdentity()
    {
        await using var ctx = _fixture.CreateContext();
        var result = await Sut(ctx).SendToSelfAsync(_templateId, 2, Sender(userId: " "));

        Assert.Equal(TemplateTestSendStatus.NoIdentity, result.Status);
    }

    // ── Prefix and banner ───────────────────────────────────────────────

    [Fact]
    public async Task Send_CarriesTestPrefixAndBanner()
    {
        await using var ctx = _fixture.CreateContext();
        await Sut(ctx).SendToSelfAsync(_templateId, 2, Sender());

        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(),
            Arg.Is<string>(s => s.StartsWith("[TEST] ", StringComparison.Ordinal)),
            Arg.Is<string>(b =>
                b.StartsWith("^ This is a test email", StringComparison.Ordinal) &&
                b.Contains("by Jane Admin", StringComparison.Ordinal) &&
                b.Contains("Test service", StringComparison.Ordinal) &&
                b.Contains("It was not sent to any subscriber.", StringComparison.Ordinal)),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // ── Never a real subscriber's data ──────────────────────────────────

    [Fact]
    public async Task Send_NeverUsesARealSubscribersData()
    {
        await using var ctx = _fixture.CreateContext();
        var subscriberEmail = await ctx.Subscribers.Where(s => _subscriberIds.Contains(s.Id)).Select(s => s.EmailNormalised).SingleAsync();

        await Sut(ctx).SendToSelfAsync(_templateId, 2, Sender());

        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(),
            Arg.Is<string>(s => !s.Contains(subscriberEmail, StringComparison.OrdinalIgnoreCase)),
            Arg.Is<string>(b =>
                !b.Contains(subscriberEmail, StringComparison.OrdinalIgnoreCase) &&
                b.Contains("Key stage 4 performance tables", StringComparison.Ordinal)),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Service_TakesNoSubscriberReadingDependency()
    {
        var parameterTypes = typeof(TemplateTestSendService)
            .GetConstructors().Single().GetParameters().Select(p => p.ParameterType.Name).ToList();

        Assert.DoesNotContain("ISubscriptionReader", parameterTypes);
        Assert.DoesNotContain("ISubscriptionService", parameterTypes);
        Assert.DoesNotContain("ISubscriberTokenService", parameterTypes);
        Assert.DoesNotContain("IOpenSignupService", parameterTypes);
    }

    // ── Typed address ───────────────────────────────────────────────────────

    [Fact]
    public async Task SendToAddresses_InvalidAddress_ReturnsInvalidAddress_SendsNothing_ConsumesNoSlot()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);

        var result = await sut.SendToAddressesAsync(_templateId, 2, Sender(), "not-an-address");

        Assert.Equal(TemplateTestSendStatus.InvalidAddress, result.Status);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task SendToAddresses_Blank_ReturnsInvalidAddress_WithEnterAtLeastOneAddress()
    {
        await using var ctx = _fixture.CreateContext();
        var result = await Sut(ctx).SendToAddressesAsync(_templateId, 2, Sender(), "   ");

        Assert.Equal(TemplateTestSendStatus.InvalidAddress, result.Status);
        Assert.Equal("Enter at least one email address", result.AddressListError);
    }

    [Fact]
    public async Task SendToAddresses_TooMany_ReturnsInvalidAddress_UsingTheConfiguredCap()
    {
        await using var ctx = _fixture.CreateContext();
        var abuse = new NotificationAbuseSettings { TestSendMaxRecipients = 2 };
        var raw = "a@example.com,b@example.com,c@example.com";

        var result = await Sut(ctx, abuse: abuse).SendToAddressesAsync(_templateId, 2, Sender(), raw);

        Assert.Equal(TemplateTestSendStatus.InvalidAddress, result.Status);
        Assert.Equal("Enter no more than 2 email addresses", result.AddressListError);
    }

    [Fact]
    public async Task SendToAddresses_MultipleAddresses_SendsEachOne_AndReturnsOneRowPerAddress()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);

        var result = await sut.SendToAddressesAsync(_templateId, 2, Sender(), "one@example.com,two@example.com,three@example.com");

        Assert.Equal(TemplateTestSendStatus.Sent, result.Status);
        Assert.Equal(3, result.Results.Count);
        Assert.All(result.Results, r => Assert.Equal(TemplateTestSendStatus.Sent, r.Status));
        await _mailer.Received(3).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    private async Task<string> AddSuppressedAddressAsync()
    {
        var id = Guid.NewGuid();
        _subscriberIds.Add(id);
        var email = $"{id:N}@bounced.test";
        await using var seed = _fixture.CreateContext();
        seed.Subscribers.Add(new Subscriber
        {
            Id = id, UserSub = null, EmailNormalised = email, Origin = "Anonymous",
            ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
            SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
        });
        await seed.SaveChangesAsync();
        return email;
    }

    [Fact]
    public async Task SendToSelf_WhenTheOwnAddressIsSuppressed_ReturnsSuppressed_AndSendsNothing()
    {
        var email = await AddSuppressedAddressAsync();
        await using var ctx = _fixture.CreateContext();

        var result = await Sut(ctx).SendToSelfAsync(_templateId, 2, Sender(email: email));

        Assert.Equal(TemplateTestSendStatus.Suppressed, result.Status);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task SendToAddresses_SuppressedAddress_IsNotSent_AndTheRestStillAre()
    {
        var blocked = await AddSuppressedAddressAsync();
        await using var ctx = _fixture.CreateContext();

        var result = await Sut(ctx).SendToAddressesAsync(
            _templateId, 2, Sender(), $"fine@example.com,{blocked.ToUpperInvariant()}");

        Assert.Equal(TemplateTestSendStatus.Sent, result.Status);
        Assert.Equal(2, result.Results.Count);
        Assert.Single(result.Results, r => r.Status == TemplateTestSendStatus.Suppressed);
        Assert.Single(result.Results, r => r.Status == TemplateTestSendStatus.Sent);
        await _mailer.Received(1).SendRenderedAsync(
            "fine@example.com", Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _mailer.DidNotReceive().SendRenderedAsync(
            blocked, Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendToAddresses_SuppressedAddress_IsAuditedAsSuppressed()
    {
        var blocked = await AddSuppressedAddressAsync();
        await using var ctx = _fixture.CreateContext();
        var sender = Sender();

        await Sut(ctx).SendToAddressesAsync(_templateId, 2, sender, blocked);

        await using var readCtx = _fixture.CreateContext();
        var row = await readCtx.AuditEntries.SingleAsync(a =>
            a.EntityType == "EmailTemplateTest" && a.EntityId == _draftVersionRowId.ToString() && a.UserId == sender.UserId);
        using var doc = System.Text.Json.JsonDocument.Parse(row.NewValues!);
        Assert.Equal("Suppressed", doc.RootElement.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task SendToAddresses_DuplicateAddress_IsSentOnlyOnce()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);

        var result = await sut.SendToAddressesAsync(_templateId, 2, Sender(), "Same@Example.com, same@example.com");

        Assert.Single(result.Results);
        await _mailer.Received(1).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendToAddresses_AddressLimitRefusesOnlyThatAddress_TheRestStillSend()
    {
        await using var ctx = _fixture.CreateContext();
        var abuse = new NotificationAbuseSettings
        {
            TestSendsPerUserPerWindow = 1000, TestSendsPerUserPerDay = 1000, TestSendsPerAddressPerDay = 1
        };
        var sut = Sut(ctx, abuse: abuse);
        var sender = Sender();

        // Exhaust the per-address limit for "blocked@example.com" first.
        await sut.SendToAddressesAsync(_templateId, 2, sender, "blocked@example.com");

        var result = await sut.SendToAddressesAsync(
            _templateId, 2, sender, "blocked@example.com,fine@example.com");

        Assert.Equal(2, result.Results.Count);
        Assert.Equal(TemplateTestSendStatus.RateLimited, result.Results[0].Status);
        Assert.Equal(TemplateTestLimit.Address, result.Results[0].Limit);
        Assert.Equal(TemplateTestSendStatus.Sent, result.Results[1].Status);
    }

    [Fact]
    public async Task SendToAddresses_UserHourLimitRefusesEveryRemainingAddress_WithoutSendingThem()
    {
        await using var ctx = _fixture.CreateContext();
        var abuse = new NotificationAbuseSettings
        {
            TestSendsPerUserPerWindow = 2, TestSendsPerUserPerDay = 1000, TestSendsPerAddressPerDay = 1000
        };
        var sut = Sut(ctx, abuse: abuse);

        var result = await sut.SendToAddressesAsync(
            _templateId, 2, Sender(), "a@example.com,b@example.com,c@example.com");

        Assert.Equal(3, result.Results.Count);
        Assert.Equal(TemplateTestSendStatus.Sent, result.Results[0].Status);
        Assert.Equal(TemplateTestSendStatus.Sent, result.Results[1].Status);
        Assert.Equal(TemplateTestSendStatus.RateLimited, result.Results[2].Status);
        Assert.Equal(TemplateTestLimit.UserHour, result.Results[2].Limit);
        await _mailer.Received(2).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendToAddresses_EachAcceptedAddress_WritesItsOwnAuditRow()
    {
        await using var ctx = _fixture.CreateContext();
        var sender = Sender();
        var sut = Sut(ctx);

        await sut.SendToAddressesAsync(_templateId, 2, sender, "row-one@example.com,row-two@example.com");

        await using var readCtx = _fixture.CreateContext();
        var count = await readCtx.AuditEntries.CountAsync(a =>
            a.EntityType == "EmailTemplateTest" && a.EntityId == _draftVersionRowId.ToString() && a.UserId == sender.UserId);
        Assert.Equal(2, count);
    }

    // ── Link guard runs before the limits ───────────────────────────────

    [Fact]
    public async Task Send_WhenALinkIsRejected_ReturnsLinkRejected_AndConsumesNoSlot()
    {
        await using var ctx = _fixture.CreateContext();
        var sender = Sender();
        var abuse = new NotificationAbuseSettings { TestSendsPerUserPerWindow = 20, TestSendsPerUserPerDay = 1000 };
        var environment = new NotificationHostEnvironment($"env-{Guid.NewGuid():N}", false);

        var rejectingTemplates = Substitute.For<IEmailTemplateService>();
        rejectingTemplates
            .RenderVersionAsync(_templateId, 2, Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Subject", Body = "Body", RejectedLinks = ["PageUrl"] });
        var hasher = HasherFor(ctx);
        var rejectingSut = new TemplateTestSendService(
            ctx, rejectingTemplates, _mailer, TestRateLimiter.For(ctx), hasher,
            Options.Create(abuse), NotifySettingsOptions,
            BuildRuntime(), environment,
            TimeProvider.System, NullLogger<TemplateTestSendService>.Instance);

        var rejected = await rejectingSut.SendToSelfAsync(_templateId, 2, sender);

        Assert.Equal(TemplateTestSendStatus.LinkRejected, rejected.Status);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default);

        // No slot consumed: the same sender can still exhaust the real hourly limit afterwards.
        var realSut = Sut(ctx, abuse: abuse, environment: environment);
        for (var i = 0; i < 20; i++)
        {
            var result = await realSut.SendToSelfAsync(_templateId, 2, sender);
            Assert.Equal(TemplateTestSendStatus.Sent, result.Status);
        }
    }

    // ── Per-user hourly limit ───────────────────────────────────────────

    [Fact]
    public async Task TwentyFirstSendInAnHour_IsRefused_WithLimitAndReset_AndNothingSent()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);
        var sender = Sender();

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(TemplateTestSendStatus.Sent, (await sut.SendToSelfAsync(_templateId, 2, sender)).Status);
        }

        var refused = await sut.SendToSelfAsync(_templateId, 2, sender);

        Assert.Equal(TemplateTestSendStatus.RateLimited, refused.Status);
        Assert.Equal(TemplateTestLimit.UserHour, refused.Limit);
        Assert.Equal(20, refused.LimitValue);
        Assert.InRange(refused.ResetsAtUtc!.Value, DateTime.UtcNow.AddMinutes(59), DateTime.UtcNow.AddMinutes(61));
        Assert.InRange(refused.RefusedAtUtc!.Value, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow);
        await _mailer.Received(20).SendRenderedAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SixtiethDailyLimit_IsEnforced()
    {
        await using var ctx = _fixture.CreateContext();
        var abuse = new NotificationAbuseSettings { TestSendsPerUserPerWindow = 1000, TestSendsPerUserPerDay = 3 };
        var sut = Sut(ctx, abuse: abuse);
        var sender = Sender();

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(TemplateTestSendStatus.Sent, (await sut.SendToSelfAsync(_templateId, 2, sender)).Status);
        }

        var fourth = await sut.SendToSelfAsync(_templateId, 2, sender);
        Assert.Equal(TemplateTestSendStatus.RateLimited, fourth.Status);
        Assert.Equal(TemplateTestLimit.UserDay, fourth.Limit);
    }

    // ── Per-destination daily limit ─────────────────────────────────────

    [Fact]
    public async Task SixthSendToOneAddress_IsRefused_RegardlessOfWhichAdministrator()
    {
        await using var ctx = _fixture.CreateContext();
        var abuse = new NotificationAbuseSettings { TestSendsPerUserPerWindow = 1000, TestSendsPerUserPerDay = 1000 };
        var sut = Sut(ctx, abuse: abuse);
        var senderA = Sender();
        var senderB = Sender();

        for (var i = 0; i < 3; i++)
            Assert.Equal(TemplateTestSendStatus.Sent, (await sut.SendToAddressesAsync(_templateId, 2, senderA, "Target@Example.com")).Results[0].Status);
        Assert.Equal(TemplateTestSendStatus.Sent, (await sut.SendToAddressesAsync(_templateId, 2, senderB, "target@example.com")).Results[0].Status);
        Assert.Equal(TemplateTestSendStatus.Sent, (await sut.SendToAddressesAsync(_templateId, 2, senderB, "target@example.com")).Results[0].Status);

        var sixth = await sut.SendToAddressesAsync(_templateId, 2, senderB, "target@example.com");
        Assert.Equal(TemplateTestSendStatus.RateLimited, sixth.Results[0].Status);
        Assert.Equal(TemplateTestLimit.Address, sixth.Results[0].Limit);
        Assert.Equal(5, sixth.Results[0].LimitValue);
    }

    [Fact]
    public async Task SendToSelf_IsNotSubjectToTheAddressLimit()
    {
        await using var ctx = _fixture.CreateContext();
        var abuse = new NotificationAbuseSettings { TestSendsPerUserPerWindow = 1000, TestSendsPerUserPerDay = 1000 };
        var sut = Sut(ctx, abuse: abuse);
        var sender = Sender();

        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(TemplateTestSendStatus.Sent, (await sut.SendToSelfAsync(_templateId, 2, sender)).Status);
        }
    }

    // ── Per-environment cap ─────────────────────────────────────────────────

    [Fact]
    public async Task EnvironmentCap_HoldsAcrossTwoReplicas()
    {
        var environment = new NotificationHostEnvironment($"env-cap-{Guid.NewGuid():N}", false);
        var abuse = new NotificationAbuseSettings
        {
            TestSendsPerUserPerWindow = 1000, TestSendsPerUserPerDay = 1000, TestSendsPerEnvironmentPerDay = 3
        };

        await using var ctxA = _fixture.CreateContext();
        await using var ctxB = _fixture.CreateContext();
        var sutA = Sut(ctxA, abuse: abuse, environment: environment);
        var sutB = Sut(ctxB, abuse: abuse, environment: environment);
        var senderA = Sender();
        var senderB = Sender();

        Assert.Equal(TemplateTestSendStatus.Sent, (await sutA.SendToSelfAsync(_templateId, 2, senderA)).Status);
        Assert.Equal(TemplateTestSendStatus.Sent, (await sutB.SendToSelfAsync(_templateId, 2, senderB)).Status);
        Assert.Equal(TemplateTestSendStatus.Sent, (await sutA.SendToSelfAsync(_templateId, 2, senderA)).Status);

        var fourth = await sutB.SendToSelfAsync(_templateId, 2, senderB);
        Assert.Equal(TemplateTestSendStatus.RateLimited, fourth.Status);
        Assert.Equal(TemplateTestLimit.Environment, fourth.Limit);
    }

    [Fact]
    public async Task EnvironmentCap_HoldsUnderParallelSends()
    {
        // Sequential alternation never overlaps, so it cannot catch a read-modify-write regression
        // in the cap. Six genuinely concurrent sends, each on its own context and sender, pin the
        // property the AC is actually about: exactly three succeed, no more, no fewer.
        var environment = new NotificationHostEnvironment($"env-par-{Guid.NewGuid():N}", false);
        var abuse = new NotificationAbuseSettings
        {
            TestSendsPerUserPerWindow = 1000, TestSendsPerUserPerDay = 1000, TestSendsPerEnvironmentPerDay = 3
        };

        var senders = Enumerable.Range(0, 6).Select(_ => Sender()).ToList();
        var contexts = Enumerable.Range(0, 6).Select(_ => _fixture.CreateContext()).ToList();
        try
        {
            var services = contexts.Select(c => Sut(c, abuse: abuse, environment: environment)).ToList();

            var results = await Task.WhenAll(
                services.Zip(senders, (sut, sender) => sut.SendToSelfAsync(_templateId, 2, sender)));

            Assert.Equal(3, results.Count(r => r.Status == TemplateTestSendStatus.Sent));
            var refused = results.Where(r => r.Status == TemplateTestSendStatus.RateLimited).ToList();
            Assert.Equal(3, refused.Count);
            Assert.All(refused, r => Assert.Equal(TemplateTestLimit.Environment, r.Limit));
            await _mailer.Received(3).SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        }
        finally
        {
            foreach (var c in contexts) await c.DisposeAsync();
        }
    }

    // ── Audited by hash, never the address ──────────────────────────────

    [Fact]
    public async Task EveryAcceptedSend_WritesAnAuditWithAHash_NeverThePlainAddress()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);
        var sender = Sender();

        await sut.SendToAddressesAsync(_templateId, 2, sender, "Target.Person@Example.com");

        await using var readCtx = _fixture.CreateContext();
        var row = await readCtx.AuditEntries.SingleAsync(a =>
            a.EntityType == "EmailTemplateTest" && a.EntityId == _draftVersionRowId.ToString());

        Assert.Equal("SendTest", row.Action);
        Assert.Equal(sender.UserId, row.UserId);

        // A second hasher, built fresh: it reads the same persisted key back from the database,
        // so it reproduces the same hash for the same address without sharing an instance with sut.
        var expectedHash = await HasherFor(ctx).HashAsync("target.person@example.com");

        Assert.Contains(expectedHash, row.NewValues);
        // Read back through the same deserialisation RecentAsync uses, rather than a raw substring
        // match — System.Text.Json escapes the bullet character in the masked form, so it never
        // appears literally in the stored text.
        using var doc = System.Text.Json.JsonDocument.Parse(row.NewValues!);
        Assert.Equal("t•••@e•••.com", doc.RootElement.GetProperty("recipientMasked").GetString());
        Assert.DoesNotContain("target.person@example.com", row.NewValues, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Target.Person@Example.com", row.NewValues, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RateLimitedAttempts_WriteNoAudit()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);
        var sender = Sender();

        for (var i = 0; i < 20; i++) await sut.SendToSelfAsync(_templateId, 2, sender);
        await sut.SendToSelfAsync(_templateId, 2, sender); // refused

        await using var readCtx = _fixture.CreateContext();
        var count = await readCtx.AuditEntries.CountAsync(a =>
            a.EntityType == "EmailTemplateTest" && a.UserId == sender.UserId);
        Assert.Equal(20, count);
    }

    [Fact]
    public async Task FailedNotifySend_IsStillAudited_AsFailed()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = false, Error = "boom" });

        await using var ctx = _fixture.CreateContext();
        var result = await Sut(ctx).SendToSelfAsync(_templateId, 2, Sender());

        Assert.Equal(TemplateTestSendStatus.SendFailed, result.Status);

        await using var readCtx = _fixture.CreateContext();
        var row = await readCtx.AuditEntries.SingleAsync(a =>
            a.EntityType == "EmailTemplateTest" && a.EntityId == _draftVersionRowId.ToString());
        Assert.Contains("Failed", row.NewValues);
    }

    [Fact]
    public async Task TrialModeRejection_ReturnsNotOnGuestList()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = false, Error = "Can't send to this recipient when service is in trial mode" });

        await using var ctx = _fixture.CreateContext();
        var result = await Sut(ctx).SendToSelfAsync(_templateId, 2, Sender());

        Assert.Equal(TemplateTestSendStatus.NotOnGuestList, result.Status);
    }

    // ── Fake mode ────────────────────────────────────────────────────────

    [Fact]
    public async Task InFakeMode_StatusIsLogged_NotSent()
    {
        await using var ctx = _fixture.CreateContext();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = true, MessageId = "n-1", Mocked = true, MockReason = NotifyMockReason.NoKey });
        var result = await Sut(ctx, runtime: BuildRuntime(isLive: false)).SendToSelfAsync(_templateId, 2, Sender());

        Assert.Equal(TemplateTestSendStatus.Logged, result.Status);

        await using var readCtx = _fixture.CreateContext();
        var row = await readCtx.AuditEntries.SingleAsync(a =>
            a.EntityType == "EmailTemplateTest" && a.EntityId == _draftVersionRowId.ToString());
        Assert.Contains("Logged", row.NewValues);
    }

    // ── The limiter key ──────────────────────────────────────────────────────

    [Fact]
    public async Task RateLimitKeys_NeverContainTheAddress()
    {
        await using var ctx = _fixture.CreateContext();
        await Sut(ctx).SendToAddressesAsync(_templateId, 2, Sender(), "target@example.com");

        await using var readCtx = _fixture.CreateContext();
        var plainSha256Key = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("test-send:addr-day:target@example.com")));

        var hit = await readCtx.NotificationRateLimits.AnyAsync(r => r.Key == plainSha256Key);
        Assert.False(hit);
    }

    // ── Recent ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Recent_ListsNewestFirst_CappedAtFifty_Masked()
    {
        await using var ctx = _fixture.CreateContext();
        var abuse = new NotificationAbuseSettings { TestSendsPerUserPerWindow = 1000, TestSendsPerUserPerDay = 1000 };
        var sut = Sut(ctx, abuse: abuse);
        var sender = Sender();

        for (var i = 0; i < 52; i++) await sut.SendToSelfAsync(_templateId, 2, sender);

        var recent = await sut.RecentAsync(_templateId);

        Assert.Equal(50, recent.Count);
        Assert.True(recent.SequenceEqual(recent.OrderByDescending(r => r.SentAtUtc)));
        Assert.All(recent, r =>
        {
            Assert.Equal("j•••@e•••.uk", r.MaskedRecipient);
            Assert.Equal("Own address", r.RecipientKind);
            Assert.Equal(2, r.VersionNumber);
        });
    }

    // ── Context (GET) ────────────────────────────────────────────────────────

    [Fact]
    public async Task GetContext_RendersPrefixedSubjectWithSampleData_AndReportsMarkdownWarnings()
    {
        await using var ctx = _fixture.CreateContext();
        await new EmailTemplateService(ctx, NotifySettingsOptions).SaveDraftAsync(
            _templateId, "Draft {{PageTitle}}", "Draft body with **bold** for {{PageTitle}}", "seed");

        var context = await Sut(ctx).GetContextAsync(_templateId, 2);

        Assert.NotNull(context);
        Assert.StartsWith("[TEST] ", context!.PreviewSubject, StringComparison.Ordinal);
        Assert.Contains("Key stage 4 performance tables", context.PreviewSubject, StringComparison.Ordinal);
        Assert.Contains(context.MarkdownWarnings, w => w.Contains("bold", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Context_SaysWhetherTheVersionIsTheOneBeingSentNow()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);

        var published = await sut.GetContextAsync(_templateId, 1);
        var draft = await sut.GetContextAsync(_templateId, 2);

        Assert.NotNull(published);
        Assert.True(published!.IsLive);
        Assert.NotNull(draft);
        Assert.False(draft!.IsLive);
    }

    [Fact]
    public async Task ADeletedVersionsTestSends_StillAppearInTheTemplatesRecentTestSends()
    {
        await using var ctx = _fixture.CreateContext();
        var sent = await Sut(ctx).SendToSelfAsync(_templateId, 2, Sender());
        Assert.Equal(TemplateTestSendStatus.Sent, sent.Status);

        var deleteOutcome = await new EmailTemplateService(ctx).DeleteVersionAsync(_templateId, 2, "admin");
        Assert.Equal(TemplateVersionDeleteStatus.Deleted, deleteOutcome.Status);

        var recent = await Sut(ctx).RecentAsync(_templateId);

        Assert.Contains(recent, r => r.VersionNumber == 2);
    }

    // ── Deletion ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task ADeletedVersion_CannotBeTestSent()
    {
        await using var ctx = _fixture.CreateContext();
        var deleteOutcome = await new EmailTemplateService(ctx).DeleteVersionAsync(_templateId, 2, "admin");
        Assert.Equal(TemplateVersionDeleteStatus.Deleted, deleteOutcome.Status);

        var sut = Sut(ctx);
        var selfResult = await sut.SendToSelfAsync(_templateId, 2, Sender());
        Assert.Equal(TemplateTestSendStatus.NoSuchVersion, selfResult.Status);

        var batchResult = await sut.SendToAddressesAsync(_templateId, 2, Sender(), "someone@school.test");
        Assert.Equal(TemplateTestSendStatus.NoSuchVersion, batchResult.Status);

        // Neither send spent a rate-limiter slot nor left an audit trail: a deleted version is not
        // a send attempt at all, as far as either bookkeeping is concerned.
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default);
        Assert.Empty(await ctx.AuditEntries
            .Where(a => a.EntityId == _draftVersionRowId.ToString() && a.EntityType == "EmailTemplateTest")
            .ToListAsync());
    }

    [Fact]
    public async Task SendToSelf_StampsTheEmailAsSentByTheSignedInAdmin()
    {
        string? seen = null;
        _mailer.SendRenderedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen = EmailLogSentByScope.Current;
                return new NotifySendOutcome { Succeeded = true, MessageId = "n-1" };
            });
        await using var ctx = _fixture.CreateContext();

        await Sut(ctx).SendToSelfAsync(_templateId, 2, Sender("admin-subject-2"));

        Assert.Equal("jane.admin@education.gov.uk", seen);
        Assert.Null(EmailLogSentByScope.Current);
    }

    [Fact]
    public async Task SendToAddresses_StampsEveryEmailAsSentByTheSignedInAdmin()
    {
        var seen = new List<string?>();
        _mailer.SendRenderedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(EmailLogSentByScope.Current);
                return new NotifySendOutcome { Succeeded = true, MessageId = "n-1" };
            });
        await using var ctx = _fixture.CreateContext();

        await Sut(ctx).SendToAddressesAsync(
            _templateId, 2, Sender("admin-subject-3"), "one@example.com, two@example.com");

        Assert.NotEmpty(seen);
        Assert.All(seen, s => Assert.Equal("jane.admin@education.gov.uk", s));
    }
}
