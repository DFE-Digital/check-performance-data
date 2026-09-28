using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Persistence.Notifications;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// The limit logic extracted from TemplateTestSendService.CheckLimitsAsync, now shared by the
// template-test-send form and the admin test-email form so the two share one allowance and
// nobody can double theirs by switching forms. IRateLimiter is a thin key/limit/window counter,
// so a substitute is enough to pin the order and the keys this checks against without a real
// Postgres-backed limiter.
public sealed class TestSendRateLimitsTests
{
    private readonly IRateLimiter _rateLimiter = Substitute.For<IRateLimiter>();
    private readonly NotificationAbuseSettings _abuse = new()
    {
        TestSendsPerUserPerWindow = 20, TestSendsPerUserPerDay = 60,
        TestSendsPerAddressPerDay = 5, TestSendsPerEnvironmentPerDay = 200
    };

    private TestSendRateLimits Sut(NotificationHostEnvironment? environment = null) =>
        new(_rateLimiter, _abuse, environment ?? new NotificationHostEnvironment("test-env", false));

    private void Allow(string key) =>
        _rateLimiter.AcquireAsync(key, Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(true, 1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)));

    private void Refuse(string key, DateTime resetsAtUtc) =>
        _rateLimiter.AcquireAsync(key, Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(false, 999, DateTime.UtcNow, resetsAtUtc));

    [Fact]
    public async Task AllLimitsAllow_ReturnsNull()
    {
        Allow("test-send:user-hour:u1");
        Allow("test-send:user-day:u1");
        Allow("test-send:addr-day:hash1");
        Allow("test-send:env-day:test-env");

        var result = await Sut().CheckAsync("u1", isSelf: false, addressHash: "hash1");

        Assert.Null(result);
    }

    [Fact]
    public async Task UserHourRefused_ReturnsUserHourWithoutCheckingLaterLimits()
    {
        var resetsAt = DateTime.UtcNow.AddMinutes(30);
        Refuse("test-send:user-hour:u1", resetsAt);

        var result = await Sut().CheckAsync("u1", isSelf: false, addressHash: "hash1");

        Assert.NotNull(result);
        Assert.Equal(TemplateTestLimit.UserHour, result!.Limit);
        Assert.Equal(_abuse.TestSendsPerUserPerWindow, result.LimitValue);
        Assert.Equal(resetsAt, result.ResetsAtUtc);
        await _rateLimiter.DidNotReceive().AcquireAsync(
            "test-send:user-day:u1", Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UserDayRefused_ReturnsUserDay()
    {
        Allow("test-send:user-hour:u1");
        var resetsAt = DateTime.UtcNow.AddHours(12);
        Refuse("test-send:user-day:u1", resetsAt);

        var result = await Sut().CheckAsync("u1", isSelf: false, addressHash: "hash1");

        Assert.Equal(TemplateTestLimit.UserDay, result!.Limit);
        Assert.Equal(_abuse.TestSendsPerUserPerDay, result.LimitValue);
        Assert.Equal(resetsAt, result.ResetsAtUtc);
    }

    [Fact]
    public async Task AddressRefused_ReturnsAddress()
    {
        Allow("test-send:user-hour:u1");
        Allow("test-send:user-day:u1");
        var resetsAt = DateTime.UtcNow.AddHours(6);
        Refuse("test-send:addr-day:hash1", resetsAt);

        var result = await Sut().CheckAsync("u1", isSelf: false, addressHash: "hash1");

        Assert.Equal(TemplateTestLimit.Address, result!.Limit);
        Assert.Equal(_abuse.TestSendsPerAddressPerDay, result.LimitValue);
    }

    [Fact]
    public async Task IsSelf_SkipsTheAddressLimitEntirely()
    {
        Allow("test-send:user-hour:u1");
        Allow("test-send:user-day:u1");
        Allow("test-send:env-day:test-env");

        var result = await Sut().CheckAsync("u1", isSelf: true, addressHash: null);

        Assert.Null(result);
        await _rateLimiter.DidNotReceive().AcquireAsync(
            Arg.Is<string>(k => k.StartsWith("test-send:addr-day:")), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EnvironmentRefused_ReturnsEnvironment()
    {
        Allow("test-send:user-hour:u1");
        Allow("test-send:user-day:u1");
        Allow("test-send:addr-day:hash1");
        var resetsAt = DateTime.UtcNow.AddHours(3);
        Refuse("test-send:env-day:test-env", resetsAt);

        var result = await Sut().CheckAsync("u1", isSelf: false, addressHash: "hash1");

        Assert.Equal(TemplateTestLimit.Environment, result!.Limit);
        Assert.Equal(_abuse.TestSendsPerEnvironmentPerDay, result.LimitValue);
    }

    [Fact]
    public async Task EnvironmentKey_UsesTheGivenEnvironmentName()
    {
        Allow("test-send:user-hour:u1");
        Allow("test-send:user-day:u1");
        Allow("test-send:addr-day:hash1");
        Allow("test-send:env-day:review-42");

        var result = await Sut(new NotificationHostEnvironment("review-42", false))
            .CheckAsync("u1", isSelf: false, addressHash: "hash1");

        Assert.Null(result);
        await _rateLimiter.Received(1).AcquireAsync(
            "test-send:env-day:review-42", Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }
}
