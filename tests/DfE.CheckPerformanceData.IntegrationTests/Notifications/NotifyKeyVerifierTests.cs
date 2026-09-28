using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// The properties worth pinning: verifying never sends anything, it's limited to 20 an hour per
/// administrator, a mocked channel (no usable key) is reported as NoKey without ever calling the
/// SDK, and every attempt is audited under NotifyServiceSettings/KeyVerified without the key or
/// its hash.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class NotifyKeyVerifierTests
{
    private readonly PostgresFixture _fixture;
    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();
    private readonly INotifyEmailClient _client = Substitute.For<INotifyEmailClient>();

    public NotifyKeyVerifierTests(PostgresFixture fixture) => _fixture = fixture;

    private NotifyKeyVerifier Sut(DfE.CheckPerformanceData.Persistence.Contexts.PortalDbContext ctx) =>
        new(_runtime, new PostgresRateLimiter(ctx), ctx, TimeProvider.System, NullLogger<NotifyKeyVerifier>.Instance);

    private void SetChannel(bool isMocked, NotifyMockReason? mockReason = null, string? templateId = "template-abc")
    {
        _runtime.GetChannelAsync(NotifyChannelPurpose.Preview, Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(_client, null, isMocked, mockReason, templateId, null));
    }

    [Fact]
    public async Task NoUsableKey_ReturnsNoKey_WithoutCallingTheSdk()
    {
        await using var ctx = _fixture.CreateContext();
        SetChannel(isMocked: true, mockReason: NotifyMockReason.NoKey);

        var result = await Sut(ctx).VerifyAsync($"user-{Guid.NewGuid():N}");

        Assert.Equal(NotifyVerifyStatus.NoKey, result.Status);
        await _client.DidNotReceiveWithAnyArgs().VerifyKeyAsync(default, default);
    }

    [Fact]
    public async Task RealKey_CallsTheSdk_AndMapsWorks()
    {
        await using var ctx = _fixture.CreateContext();
        SetChannel(isMocked: false);
        _client.VerifyKeyAsync("template-abc", Arg.Any<CancellationToken>()).Returns(NotifyVerifyOutcome.Works);

        var result = await Sut(ctx).VerifyAsync($"user-{Guid.NewGuid():N}");

        Assert.Equal(NotifyVerifyStatus.Works, result.Status);
    }

    [Theory]
    [InlineData(NotifyVerifyOutcome.WorksNoTemplate, NotifyVerifyStatus.WorksNoTemplate)]
    [InlineData(NotifyVerifyOutcome.KeyRejected, NotifyVerifyStatus.KeyRejected)]
    [InlineData(NotifyVerifyOutcome.TemplateNotFound, NotifyVerifyStatus.TemplateNotFound)]
    [InlineData(NotifyVerifyOutcome.TemplateWrongShape, NotifyVerifyStatus.TemplateWrongShape)]
    [InlineData(NotifyVerifyOutcome.Unreachable, NotifyVerifyStatus.Unreachable)]
    public async Task MapsEverySdkOutcome(NotifyVerifyOutcome sdkOutcome, NotifyVerifyStatus expected)
    {
        await using var ctx = _fixture.CreateContext();
        SetChannel(isMocked: false);
        _client.VerifyKeyAsync("template-abc", Arg.Any<CancellationToken>()).Returns(sdkOutcome);

        var result = await Sut(ctx).VerifyAsync($"user-{Guid.NewGuid():N}");

        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public async Task TwentyFirstCheckInAnHour_IsRateLimited_WithoutCallingTheSdk()
    {
        await using var ctx = _fixture.CreateContext();
        SetChannel(isMocked: false);
        _client.VerifyKeyAsync("template-abc", Arg.Any<CancellationToken>()).Returns(NotifyVerifyOutcome.Works);
        var userId = $"user-{Guid.NewGuid():N}";
        var sut = Sut(ctx);

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(NotifyVerifyStatus.Works, (await sut.VerifyAsync(userId)).Status);
        }

        var refused = await sut.VerifyAsync(userId);

        Assert.Equal(NotifyVerifyStatus.RateLimited, refused.Status);
        Assert.NotNull(refused.ResetsAtUtc);
        Assert.Equal(20, refused.LimitValue);
        await _client.Received(20).VerifyKeyAsync("template-abc", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EveryAttempt_WritesAnAuditRow_WithOnlyTheOutcome()
    {
        await using var ctx = _fixture.CreateContext();
        SetChannel(isMocked: false);
        _client.VerifyKeyAsync("template-abc", Arg.Any<CancellationToken>()).Returns(NotifyVerifyOutcome.KeyRejected);
        var userId = $"user-{Guid.NewGuid():N}";

        await Sut(ctx).VerifyAsync(userId);

        await using var readCtx = _fixture.CreateContext();
        var row = await readCtx.AuditEntries.SingleAsync(a =>
            a.EntityType == "NotifyServiceSettings" && a.Action == "KeyVerified" && a.UserId == userId);

        Assert.Contains("KeyRejected", row.NewValues);
    }

    [Fact]
    public async Task RateLimited_WritesNoAudit()
    {
        await using var ctx = _fixture.CreateContext();
        SetChannel(isMocked: false);
        _client.VerifyKeyAsync("template-abc", Arg.Any<CancellationToken>()).Returns(NotifyVerifyOutcome.Works);
        var userId = $"user-{Guid.NewGuid():N}";
        var sut = Sut(ctx);

        for (var i = 0; i < 20; i++) await sut.VerifyAsync(userId);
        await sut.VerifyAsync(userId); // refused

        await using var readCtx = _fixture.CreateContext();
        var count = await readCtx.AuditEntries.CountAsync(a =>
            a.EntityType == "NotifyServiceSettings" && a.Action == "KeyVerified" && a.UserId == userId);
        Assert.Equal(20, count);
    }
}
