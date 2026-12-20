using System.Text.Json;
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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The properties worth pinning: a real send goes through INotificationMailer with the plain-text
/// composed body, a mocked channel is reported as "logged, not sent" with the reason, an invalid
/// address or a missing identity is refused before anything is sent, and every attempt that reaches
/// the mailer is audited by a keyed hash of the recipient rather than the address itself.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class TestEmailServiceTests : IAsyncLifetime
{
    private readonly PostgresFixture _fixture;
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();

    public TestEmailServiceTests(PostgresFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = true, MessageId = "n-1" });
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // One real, database-backed hasher shared by every test in this class — see
    // TemplateTestSendServiceTests for why: the key it reads is generated on first use and cached
    // for the life of the store, exactly as it would be in either host.
    private HmacRecipientHasher HasherFor(PortalDbContext ctx)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICurrentUserService>(new FakeCurrentUserService());
        services.AddDbContext<PortalDbContext>(o =>
            o.UseNpgsql(_fixture.ConnectionString, npgsql => npgsql.EnableRetryOnFailure()));
        services.AddScoped<IPortalDbContext>(sp => sp.GetRequiredService<PortalDbContext>());
        services.AddDataProtection();
        var provider = services.BuildServiceProvider();

        var store = new RecipientHashKeyStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IDataProtectionProvider>(),
            TimeProvider.System,
            NullLogger<RecipientHashKeyStore>.Instance);

        return new HmacRecipientHasher(store);
    }

    private static INotifyRuntime BuildRuntime(bool isLive = true, NotifyMockReason mockReason = NotifyMockReason.NoKey)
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

    private TestEmailService Sut(
        PortalDbContext ctx, INotifyRuntime? runtime = null, string? environmentName = null,
        ILogger<TestEmailService>? logger = null) =>
        BuildSut(ctx, runtime, environmentName, logger, new NotificationAbuseSettings(), AllowingLimiter());

    private static IRateLimiter AllowingLimiter()
    {
        var limiter = Substitute.For<IRateLimiter>();
        limiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(true, 1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)));
        return limiter;
    }

    private TestEmailService BuildSut(
        PortalDbContext ctx, INotifyRuntime? runtime, string? environmentName,
        ILogger<TestEmailService>? logger, NotificationAbuseSettings abuse, IRateLimiter limiter)
    {
        var environment = new NotificationHostEnvironment(environmentName ?? $"env-{Guid.NewGuid():N}", false);
        var hasher = HasherFor(ctx);
        var runner = new TestSendBatchRunner(new TestSendRateLimits(limiter, abuse, environment), hasher);
        return new(
            ctx, _mailer, hasher, runtime ?? BuildRuntime(), environment, runner,
            Microsoft.Extensions.Options.Options.Create(abuse),
            TimeProvider.System, logger ?? NullLogger<TestEmailService>.Instance);
    }

    [Fact]
    public async Task SendToAddressesAsync_SendsEachAllowedAddress_AuditsEach_AndSkipsTheRefusedOne()
    {
        var a = $"{Guid.NewGuid():N}@batch.test";
        var b = $"{Guid.NewGuid():N}@batch.test";
        var limiter = AllowingLimiter();
        // Refuse b's destination only: a is mailed and audited, b is skipped before any send.
        limiter.AcquireAsync(Arg.Is<string>(k => k.StartsWith("test-send:addr-day:")), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(
                new RateLimitDecision(true, 1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)),
                new RateLimitDecision(false, 0, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)));
        await using var ctx = _fixture.CreateContext();
        var sender = Sender();

        var result = await BuildSut(ctx, null, null, null, new NotificationAbuseSettings(), limiter)
            .SendToAddressesAsync($"{a}, {b}", "Subject", "Body", sender);

        Assert.True(result.IsValid);
        Assert.Equal(2, result.Outcomes.Count);
        Assert.Equal(TestEmailStatus.Sent, result.Outcomes[0].Result!.Status);
        Assert.False(result.Outcomes[1].WasAttempted);
        Assert.Equal(TemplateTestLimit.Address, result.Outcomes[1].Refusal!.Limit);
        await _mailer.Received(1).SendRenderedAsync(
            a, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _mailer.DidNotReceive().SendRenderedAsync(
            b, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_SuppressedAddress_ReturnsSuppressed_AndSendsNothing()
    {
        var id = Guid.NewGuid();
        var email = $"{id:N}@bounced.test";
        await using (var seed = _fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = null, EmailNormalised = email, Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = _fixture.CreateContext();

        var result = await Sut(ctx).SendAsync(
            new TestEmailRequest(email.ToUpperInvariant(), "Subject", "Body"), Sender());

        Assert.Equal(TestEmailStatus.Suppressed, result.Status);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default, default);
        await using var cleanup = _fixture.CreateContext();
        await cleanup.Subscribers.Where(s => s.Id == id).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task SendToAddressesAsync_SuppressedAddress_SpendsNoAllowance_AndIsAudited()
    {
        var id = Guid.NewGuid();
        var email = $"{id:N}@bounced.test";
        await using (var seed = _fixture.CreateContext())
        {
            seed.Subscribers.Add(new Subscriber
            {
                Id = id, UserSub = null, EmailNormalised = email, Origin = "Anonymous",
                ConfirmedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow,
                SuppressedAtUtc = DateTime.UtcNow, SuppressionReason = "permanent-failure"
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = _fixture.CreateContext();
        var limiter = AllowingLimiter();
        var sender = Sender();

        var result = await BuildSut(ctx, null, null, null, new NotificationAbuseSettings(), limiter)
            .SendToAddressesAsync(email, "Subject", "Body", sender);

        var outcome = Assert.Single(result.Outcomes);
        Assert.True(outcome.WasAttempted);
        Assert.Equal(TestEmailStatus.Suppressed, outcome.Result!.Status);
        await limiter.DidNotReceiveWithAnyArgs().AcquireAsync(default!, default, default, default);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(
            default!, default!, default!, default, default, default);
        Assert.True(await ctx.AuditEntries.AnyAsync(a =>
            a.EntityType == "NotifyTestEmail" && a.UserId == sender.UserId && a.NewValues!.Contains("Suppressed")));
        await using var cleanup = _fixture.CreateContext();
        await cleanup.Subscribers.Where(s => s.Id == id).ExecuteDeleteAsync();
    }

    // Notify's error body can quote the address it refused. The warning goes to the shared log
    // sinks, so the address in it is masked.
    [Fact]
    public async Task SendAsync_MailerFails_LogsTheErrorWithTheAddressMasked()
    {
        await using var ctx = _fixture.CreateContext();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = false, Error = "Can't send to recipient@example.com" });
        var logger = Substitute.For<ILogger<TestEmailService>>();

        await Sut(ctx, logger: logger).SendAsync(
            new TestEmailRequest("recipient@example.com", "Subject", "Body"), Sender());

        var logged = logger.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(ILogger.Log))
            .Select(c => c.GetArguments()[2]?.ToString() ?? string.Empty)
            .ToList();
        Assert.NotEmpty(logged);
        Assert.DoesNotContain(logged, line => line.Contains("recipient@example.com", StringComparison.Ordinal));
    }

    private static TemplateTestSender Sender(string? userId = null) =>
        new(userId ?? $"user-{Guid.NewGuid():N}", "Jane Admin", "jane.admin@education.gov.uk");

    [Fact]
    public async Task SendAsync_Live_SendsTheComposedPlainBody_AndReturnsSent()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);

        var result = await sut.SendAsync(
            new TestEmailRequest("recipient@example.com", "My subject", "My typed body"), Sender());

        Assert.Equal(TestEmailStatus.Sent, result.Status);
        await _mailer.Received(1).SendRenderedAsync(
            "recipient@example.com",
            "[TEST] My subject",
            Arg.Is<string>(body => body.Contains("This is a test email sent from the Check Performance Data admin area")
                && body.Contains("My typed body")),
            Arg.Is<string?>(u => u == null), "admin-test-email", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_Mocked_ReturnsLogged_WithTheReason()
    {
        await using var ctx = _fixture.CreateContext();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = true, Mocked = true, MockReason = NotifyMockReason.SendingOff });
        var sut = Sut(ctx, BuildRuntime(isLive: false));

        var result = await sut.SendAsync(
            new TestEmailRequest("recipient@example.com", "Subject", "Body"), Sender());

        Assert.Equal(TestEmailStatus.Logged, result.Status);
        Assert.Equal(NotifyMockReason.SendingOff, result.MockReason);
    }

    [Theory]
    [InlineData("Can't send to this recipient using a team-only API key")]
    [InlineData("This service is in trial mode")]
    public async Task SendAsync_GuestListRejection_ReturnsNotOnGuestList(string error)
    {
        await using var ctx = _fixture.CreateContext();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = false, Error = error });
        var sut = Sut(ctx);

        var result = await sut.SendAsync(
            new TestEmailRequest("recipient@example.com", "Subject", "Body"), Sender());

        Assert.Equal(TestEmailStatus.NotOnGuestList, result.Status);
    }

    [Fact]
    public async Task SendAsync_MailerFails_ReturnsSendFailed()
    {
        await using var ctx = _fixture.CreateContext();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new NotifySendOutcome { Succeeded = false, Error = "boom" });
        var sut = Sut(ctx);

        var result = await sut.SendAsync(
            new TestEmailRequest("recipient@example.com", "Subject", "Body"), Sender());

        Assert.Equal(TestEmailStatus.SendFailed, result.Status);
    }

    [Fact]
    public async Task SendAsync_InvalidAddress_ReturnsInvalidAddress_SendsNothing()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);

        var result = await sut.SendAsync(
            new TestEmailRequest("not-an-address", "Subject", "Body"), Sender());

        Assert.Equal(TestEmailStatus.InvalidAddress, result.Status);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task SendAsync_NoIdentity_ReturnsNoIdentity_SendsNothing()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);

        var result = await sut.SendAsync(
            new TestEmailRequest("recipient@example.com", "Subject", "Body"),
            new TemplateTestSender("", "Jane Admin", "jane@example.com"));

        Assert.Equal(TestEmailStatus.NoIdentity, result.Status);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task SendAsync_MasksTheRecipientInTheResult_NeverTheAddress()
    {
        await using var ctx = _fixture.CreateContext();
        var sut = Sut(ctx);

        var result = await sut.SendAsync(
            new TestEmailRequest("jane.smith@gmail.com", "Subject", "Body"), Sender());

        Assert.NotNull(result.MaskedRecipient);
        Assert.DoesNotContain("jane.smith", result.MaskedRecipient, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("j•••@g•••", result.MaskedRecipient);
    }

    [Fact]
    public async Task SendAsync_WritesAnAuditRow_WithTheHashNeverTheAddress()
    {
        await using var ctx = _fixture.CreateContext();
        var sender = Sender();
        var sut = Sut(ctx, environmentName: "review-99");

        await sut.SendAsync(new TestEmailRequest("audited@example.com", "My subject", "My body text"), sender);

        var row = await ctx.AuditEntries
            .Where(a => a.EntityType == "NotifyTestEmail" && a.UserId == sender.UserId)
            .OrderByDescending(a => a.Timestamp)
            .FirstAsync();

        Assert.Equal("SendTest", row.Action);
        Assert.DoesNotContain("audited@example.com", row.NewValues);
        Assert.DoesNotContain("My body text", row.NewValues);
        // The admin typed the subject, so it may hold a name or a pasted address. The audit row is
        // permanent: it records how long the subject was, never what it said.
        Assert.DoesNotContain("My subject", row.NewValues);

        using var doc = JsonDocument.Parse(row.NewValues!);
        var root = doc.RootElement;
        Assert.False(string.IsNullOrEmpty(root.GetProperty("recipientHash").GetString()));
        Assert.False(root.TryGetProperty("subject", out _));
        Assert.Equal("My subject".Length, root.GetProperty("subjectLength").GetInt32());
        Assert.Equal("My body text".Length, root.GetProperty("bodyLength").GetInt32());
        Assert.Equal("review-99", root.GetProperty("environment").GetString());
        Assert.Equal("Sent", root.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task SendAsync_LongSubject_IsAuditedByLengthOnly()
    {
        await using var ctx = _fixture.CreateContext();
        var sender = Sender();
        var sut = Sut(ctx);
        var longSubject = new string('a', 250);

        await sut.SendAsync(new TestEmailRequest("recipient@example.com", longSubject, "Body"), sender);

        var row = await ctx.AuditEntries
            .Where(a => a.EntityType == "NotifyTestEmail" && a.UserId == sender.UserId)
            .OrderByDescending(a => a.Timestamp)
            .FirstAsync();
        using var doc = JsonDocument.Parse(row.NewValues!);
        Assert.DoesNotContain("aaaaaaaaaa", row.NewValues);
        Assert.Equal(250, doc.RootElement.GetProperty("subjectLength").GetInt32());
    }

    [Fact]
    public async Task SendAsync_InvalidAddress_WritesNoAudit()
    {
        await using var ctx = _fixture.CreateContext();
        var sender = Sender();
        var sut = Sut(ctx);

        await sut.SendAsync(new TestEmailRequest("not-an-address", "Subject", "Body"), sender);

        var count = await ctx.AuditEntries.CountAsync(a => a.EntityType == "NotifyTestEmail" && a.UserId == sender.UserId);
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task SendAsync_StampsTheEmailAsSentByTheSignedInAdmin()
    {
        string? seen = null;
        _mailer.SendRenderedAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen = EmailLogSentByScope.Current;
                return new NotifySendOutcome { Succeeded = true, MessageId = "n-1" };
            });
        await using var ctx = _fixture.CreateContext();

        await Sut(ctx).SendAsync(
            new TestEmailRequest("recipient@example.com", "My subject", "My typed body"), Sender("admin-subject-1"));

        Assert.Equal("jane.admin@education.gov.uk", seen);
        Assert.Null(EmailLogSentByScope.Current);
    }
}
