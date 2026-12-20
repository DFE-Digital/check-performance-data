using DfE.CheckPerformanceData.Application.Notifications;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// Shared sequential-with-early-stop batch logic behind both the admin test-email form and the
// multi-address template test send: each address is checked against TestSendRateLimits in turn,
// and only when it's allowed does the caller's own send delegate run. TestSendRateLimits is
// sealed, so it's built for real here over a substituted IRateLimiter — the same pattern
// TestSendRateLimitsTests itself uses — rather than substituted directly.
public sealed class TestSendBatchRunnerTests
{
    private readonly IRateLimiter _rateLimiter = Substitute.For<IRateLimiter>();
    private readonly IRecipientHasher _hasher = Substitute.For<IRecipientHasher>();
    private readonly NotificationAbuseSettings _abuse = new()
    {
        TestSendsPerUserPerWindow = 20, TestSendsPerUserPerDay = 60,
        TestSendsPerAddressPerDay = 5, TestSendsPerEnvironmentPerDay = 200
    };

    private TestSendBatchRunner Sut()
    {
        var rateLimits = new TestSendRateLimits(_rateLimiter, _abuse, new NotificationHostEnvironment("test-env", false));
        return new TestSendBatchRunner(rateLimits, _hasher);
    }

    public TestSendBatchRunnerTests()
    {
        _hasher.HashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult($"hash-of-{ci.Arg<string>()}"));
        AllowEverything();
    }

    private void AllowEverything() =>
        _rateLimiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(true, 1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)));

    private void Refuse(string keyPrefix, DateTime resetsAtUtc) =>
        _rateLimiter.AcquireAsync(Arg.Is<string>(k => k.StartsWith(keyPrefix)), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(false, 999, DateTime.UtcNow, resetsAtUtc));

    [Fact]
    public async Task AllAllowed_SendsEveryAddress_InOrder()
    {
        var sent = new List<string>();

        var results = await Sut().RunAsync(
            ["a@example.com", "b@example.com", "c@example.com"], "u1",
            (address, ct) => { sent.Add(address); return Task.FromResult($"sent:{address}"); });

        Assert.Equal(["a@example.com", "b@example.com", "c@example.com"], sent);
        Assert.All(results, r => Assert.True(r.WasAttempted));
        Assert.Equal(["sent:a@example.com", "sent:b@example.com", "sent:c@example.com"], results.Select(r => r.Result));
    }

    [Fact]
    public async Task AddressLevelRefusal_SkipsOnlyThatAddress_AndTriesTheRest()
    {
        Refuse("test-send:addr-day:hash-of-b@example.com", DateTime.UtcNow.AddHours(1));
        var sent = new List<string>();

        var results = await Sut().RunAsync(
            ["a@example.com", "b@example.com", "c@example.com"], "u1",
            (address, ct) => { sent.Add(address); return Task.FromResult($"sent:{address}"); });

        Assert.Equal(["a@example.com", "c@example.com"], sent);
        Assert.Equal(3, results.Count);
        Assert.True(results[0].WasAttempted);
        Assert.False(results[1].WasAttempted);
        Assert.Equal(TemplateTestLimit.Address, results[1].Refusal!.Limit);
        Assert.True(results[2].WasAttempted);
    }

    [Fact]
    public async Task UserHourRefusal_StopsAndRefusesEveryRemainingAddress_WithoutSendingThem()
    {
        Refuse("test-send:user-hour:", DateTime.UtcNow.AddMinutes(45));
        var sent = new List<string>();

        var results = await Sut().RunAsync(
            ["a@example.com", "b@example.com", "c@example.com"], "u1",
            (address, ct) => { sent.Add(address); return Task.FromResult($"sent:{address}"); });

        Assert.Empty(sent);
        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.False(r.WasAttempted));
        Assert.All(results, r => Assert.Equal(TemplateTestLimit.UserHour, r.Refusal!.Limit));
        Assert.Equal(["a@example.com", "b@example.com", "c@example.com"], results.Select(r => r.Address));
    }


    // Aliases of one mailbox are one inbox, so the address limit counts them together.
    [Fact]
    public async Task AliasesOfOneMailbox_ShareTheAddressLimit()
    {
        Refuse("test-send:addr-day:hash-of-a@example.com", DateTime.UtcNow.AddHours(1));
        var sent = new List<string>();

        var results = await Sut().RunAsync(
            ["a+one@example.com", "A.b@example.com", "a@example.com"], "u1",
            (address, ct) => { sent.Add(address); return Task.FromResult($"sent:{address}"); });

        Assert.Equal(["A.b@example.com"], sent);
        Assert.Equal(TemplateTestLimit.Address, results[0].Refusal!.Limit);
        Assert.Equal(TemplateTestLimit.Address, results[2].Refusal!.Limit);
    }

    // After a user-level refusal, an address that is suppressed is still reported as suppressed,
    // not as rate-limited.
    [Fact]
    public async Task AfterAUserLimitRefusal_ASuppressedAddressIsStillAnsweredAsSuppressed()
    {
        Refuse("test-send:user-hour:", DateTime.UtcNow.AddMinutes(45));

        var results = await Sut().RunAsync(
            ["a@example.com", "blocked@example.com", "c@example.com"], "u1",
            (address, ct) => Task.FromResult($"sent:{address}"),
            (address, ct) => Task.FromResult<string?>(address == "blocked@example.com" ? "suppressed" : null));

        Assert.Equal("suppressed", results[1].Result);
        Assert.Null(results[1].Refusal);
        Assert.Equal(TemplateTestLimit.UserHour, results[0].Refusal!.Limit);
        Assert.Equal(TemplateTestLimit.UserHour, results[2].Refusal!.Limit);
    }
    [Fact]
    public async Task EnvironmentRefusalPartway_StopsAndRefusesTheRemainder_ButKeepsEarlierSends()
    {
        // Allow the first address, then refuse from the environment limit on the second onward.
        var callCount = 0;
        _rateLimiter.AcquireAsync(Arg.Is<string>(k => k.StartsWith("test-send:env-day:")), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                callCount++;
                return callCount == 1
                    ? new RateLimitDecision(true, 1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1))
                    : new RateLimitDecision(false, 999, DateTime.UtcNow, DateTime.UtcNow.AddHours(2));
            });
        var sent = new List<string>();

        var results = await Sut().RunAsync(
            ["a@example.com", "b@example.com", "c@example.com"], "u1",
            (address, ct) => { sent.Add(address); return Task.FromResult($"sent:{address}"); });

        Assert.Equal(["a@example.com"], sent);
        Assert.True(results[0].WasAttempted);
        Assert.False(results[1].WasAttempted);
        Assert.False(results[2].WasAttempted);
        Assert.Equal(TemplateTestLimit.Environment, results[1].Refusal!.Limit);
        Assert.Equal(TemplateTestLimit.Environment, results[2].Refusal!.Limit);
    }

    [Fact]
    public async Task EmptyAddressList_ReturnsEmpty_CallsNothing()
    {
        var results = await Sut().RunAsync([], "u1", (address, ct) => Task.FromResult("never"));

        Assert.Empty(results);
    }

    [Fact]
    public async Task SuppressedAddress_IsAnsweredBeforeAnyAllowanceIsSpent()
    {
        var sent = new List<string>();

        var results = await Sut().RunAsync(
            ["a@example.com", "blocked@example.com", "c@example.com"], "u1",
            (address, ct) => { sent.Add(address); return Task.FromResult($"sent:{address}"); },
            (address, ct) => Task.FromResult(address.StartsWith("blocked") ? "suppressed" : null),
            CancellationToken.None);

        Assert.Equal(["a@example.com", "c@example.com"], sent);
        Assert.All(results, r => Assert.True(r.WasAttempted));
        Assert.Equal("suppressed", results[1].Result);
        // Each sent address spends four slots (user hour, user day, address, environment); the
        // suppressed one spends none.
        await _rateLimiter.DidNotReceive().AcquireAsync(
            Arg.Is<string>(k => k.Contains("hash-of-blocked@example.com")),
            Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        await _rateLimiter.Received(8).AcquireAsync(
            Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UserLimitRefusal_StillStopsTheRun_WhenTheSuppressionCheckAllowsEveryAddress()
    {
        Refuse("test-send:user-hour:", DateTime.UtcNow.AddMinutes(45));

        var results = await Sut().RunAsync(
            ["a@example.com", "b@example.com"], "u1",
            (address, ct) => Task.FromResult($"sent:{address}"),
            (address, ct) => Task.FromResult<string?>(null),
            CancellationToken.None);

        Assert.All(results, r => Assert.False(r.WasAttempted));
    }
}
