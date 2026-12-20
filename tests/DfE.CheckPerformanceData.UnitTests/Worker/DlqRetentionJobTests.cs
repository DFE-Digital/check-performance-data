using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.RulesEngineWorker.Maintenance;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

public sealed class DlqRetentionJobTests
{
    private const int Threshold = 10;
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private readonly ISettingService _settings = Substitute.For<ISettingService>();
    private readonly IQueueAdminService _queue = Substitute.For<IQueueAdminService>();
    private readonly INotifyService _notify = Substitute.For<INotifyService>();
    private readonly IDeadLetterAlertThrottle _throttle = Substitute.For<IDeadLetterAlertThrottle>();

    public DlqRetentionJobTests()
    {
        _settings.GetIntAsync(SettingKeys.DlqRetentionDays).Returns(90);
        _settings.GetIntAsync(SettingKeys.DlqAlertThreshold).Returns(Threshold);
        _settings.GetIntAsync(SettingKeys.DlqAlertIntervalHours).Returns(24);
        _settings.GetValueAsync(SettingKeys.DlqAlertRecipients).Returns("ops@example.com,owner@example.com");
        _queue.GetQueueDepthsAsync(Arg.Any<CancellationToken>()).Returns([]);
        _queue.GetDlqCountAsync(Arg.Any<CancellationToken>()).Returns(36);
        _notify.SendDlqThresholdEmailAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>()).Returns(true);
        _throttle.TryClaimAsync(Arg.Any<DateTime>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(true);
    }

    private Task Run() => new DlqRetentionJob(
            Substitute.For<IServiceScopeFactory>(),
            NullLogger<DlqRetentionJob>.Instance,
            timeProvider: new FakeTimeProvider(Now))
        .RunOnceAsync(_settings, _queue, _notify, _throttle, CancellationToken.None);

    private Task AssertNothingSent() =>
        _notify.DidNotReceiveWithAnyArgs().SendDlqThresholdEmailAsync(default!, default, default);

    [Fact]
    public async Task AboveTheThreshold_ClaimsTheIntervalAndEmailsEachRecipientOnce()
    {
        await Run();

        await _throttle.Received(1).TryClaimAsync(Now.UtcDateTime, TimeSpan.FromHours(24), Arg.Any<CancellationToken>());
        await _notify.Received(1).SendDlqThresholdEmailAsync("ops@example.com", 36, Threshold);
        await _notify.Received(1).SendDlqThresholdEmailAsync("owner@example.com", 36, Threshold);
        await _throttle.DidNotReceiveWithAnyArgs().ResetAsync(default);
    }

    [Fact]
    public async Task WhenTheIntervalIsAlreadyClaimed_SendsNothing()
    {
        _throttle.TryClaimAsync(Arg.Any<DateTime>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(false);

        await Run();

        await AssertNothingSent();
        await _throttle.DidNotReceiveWithAnyArgs().ResetAsync(default);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Threshold)]
    public async Task AtOrBelowTheThreshold_ResetsAndSendsNothing(int depth)
    {
        _queue.GetDlqCountAsync(Arg.Any<CancellationToken>()).Returns(depth);

        await Run();

        await _throttle.Received(1).ResetAsync(Arg.Any<CancellationToken>());
        await _throttle.DidNotReceiveWithAnyArgs().TryClaimAsync(default, default, default);
        await AssertNothingSent();
    }

    [Fact]
    public async Task WithNoRecipients_DoesNotClaim_SoTheFirstAddressIsToldOnTheNextTick()
    {
        _settings.GetValueAsync(SettingKeys.DlqAlertRecipients).Returns("");

        await Run();

        await _throttle.DidNotReceiveWithAnyArgs().TryClaimAsync(default, default, default);
        await AssertNothingSent();
    }

    [Fact]
    public async Task WhenNoEmailIsAccepted_ResetsSoTheNextTickTriesAgain()
    {
        _notify.SendDlqThresholdEmailAsync("ops@example.com", Arg.Any<int>(), Arg.Any<int>()).Returns(false);
        _notify.SendDlqThresholdEmailAsync("owner@example.com", Arg.Any<int>(), Arg.Any<int>())
            .ThrowsAsync(new InvalidOperationException("Notify is down"));

        await Run();

        await _throttle.Received(1).ResetAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenOneEmailFails_TheOthersAreSentAndTheClaimIsKept()
    {
        _notify.SendDlqThresholdEmailAsync("ops@example.com", Arg.Any<int>(), Arg.Any<int>())
            .ThrowsAsync(new InvalidOperationException("bad address"));

        await Run();

        await _notify.Received(1).SendDlqThresholdEmailAsync("owner@example.com", 36, Threshold);
        await _throttle.DidNotReceiveWithAnyArgs().ResetAsync(default);
    }

    [Fact]
    public async Task WhenStoppedBeforeAnyEmailIsAccepted_ResetsTheClaimWithAFreshTokenAndRethrows()
    {
        using var cts = new CancellationTokenSource();
        _notify.SendDlqThresholdEmailAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>())
            .Returns<Task<bool>>(_ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });

        var job = new DlqRetentionJob(
            Substitute.For<IServiceScopeFactory>(),
            NullLogger<DlqRetentionJob>.Instance,
            timeProvider: new FakeTimeProvider(Now));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => job.RunOnceAsync(_settings, _queue, _notify, _throttle, cts.Token));

        await _throttle.Received(1).ResetAsync(CancellationToken.None);
    }
}
