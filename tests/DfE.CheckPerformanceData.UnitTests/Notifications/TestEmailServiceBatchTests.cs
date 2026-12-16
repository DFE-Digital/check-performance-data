using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// The admin test-email form's whole send, without the controller: the recipient-list, subject and
// body checks, and the hourly, daily and destination limits that decide which addresses are
// attempted. Every case here ends before any address is actually mailed (a refusal or a failed
// validation), so the database and mailer are never touched and are plain substitutes.
public sealed class TestEmailServiceBatchTests
{
    private readonly IRateLimiter _rateLimiter = Substitute.For<IRateLimiter>();
    private readonly IRecipientHasher _hasher = Substitute.For<IRecipientHasher>();
    private readonly NotificationAbuseSettings _abuse = new()
    {
        TestSendMaxRecipients = 3, TestSendsPerUserPerWindow = 20, TestSendsPerUserPerDay = 60,
        TestSendsPerAddressPerDay = 5, TestSendsPerEnvironmentPerDay = 200
    };
    private static readonly TemplateTestSender Sender = new("admin-1", "Jane Admin", "jane@example.com");

    public TestEmailServiceBatchTests()
    {
        _hasher.HashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult("hash-of-" + ci.Arg<string>().Split('@')[0]));
        _rateLimiter.AcquireAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(true, 1, DateTime.UtcNow, DateTime.UtcNow.AddHours(1)));
    }

    private TestEmailService Sut()
    {
        var env = new NotificationHostEnvironment("test-env", false);
        var runner = new TestSendBatchRunner(new TestSendRateLimits(_rateLimiter, _abuse, env), _hasher);
        return new TestEmailService(
            NoSuppressedSubscribers.Context(), Substitute.For<INotificationMailer>(), _hasher,
            Substitute.For<INotifyRuntime>(), env, runner, Options.Create(_abuse), TimeProvider.System,
            NullLogger<TestEmailService>.Instance);
    }

    private void Refuse(string keyPrefix) =>
        _rateLimiter.AcquireAsync(Arg.Is<string>(k => k.StartsWith(keyPrefix)), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(new RateLimitDecision(false, 0, DateTime.UtcNow, new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc)));

    // ── Validation: refused before any limiter slot is spent ──────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankUserId_IsRefusedUpFront_WithoutSpendingAnyAllowance(string userId)
    {
        var result = await Sut().SendToAddressesAsync(
            "a@example.com", "Subject", "Body", new TemplateTestSender(userId, "Jane Admin", "jane@example.com"));

        Assert.False(result.IsValid);
        Assert.Equal("You must be signed in to send a test.", result.ToError);
        Assert.Empty(result.Outcomes);
        await _rateLimiter.DidNotReceiveWithAnyArgs().AcquireAsync(default!, default, default, default);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ; , ")]
    public async Task BlankRecipients_ToError(string? to)
    {
        var result = await Sut().SendToAddressesAsync(to, "Subject", "Body", Sender);

        Assert.Equal("Enter at least one email address", result.ToError);
        Assert.False(result.IsValid);
        Assert.Empty(result.Outcomes);
        await _rateLimiter.DidNotReceiveWithAnyArgs().AcquireAsync(default!, default, default, default);
    }

    [Fact]
    public async Task TooManyRecipients_ToError_UsingTheConfiguredMaximum()
    {
        var result = await Sut().SendToAddressesAsync(
            "a@example.com,b@example.com,c@example.com,d@example.com", "Subject", "Body", Sender);

        Assert.Equal("Enter no more than 3 email addresses", result.ToError);
        await _rateLimiter.DidNotReceiveWithAnyArgs().AcquireAsync(default!, default, default, default);
    }

    [Fact]
    public async Task InvalidRecipient_ToErrorNamesTheBadEntries()
    {
        var result = await Sut().SendToAddressesAsync("good@example.com, not-an-address", "Subject", "Body", Sender);

        Assert.Equal(
            "Enter email addresses in the correct format, like name@example.com. Check: not-an-address",
            result.ToError);
        await _rateLimiter.DidNotReceiveWithAnyArgs().AcquireAsync(default!, default, default, default);
    }

    [Theory]
    [InlineData(null, "Enter a subject")]
    [InlineData("   ", "Enter a subject")]
    public async Task BlankSubject_SubjectError(string? subject, string expected)
    {
        var result = await Sut().SendToAddressesAsync("a@example.com", subject, "Body", Sender);

        Assert.Equal(expected, result.SubjectError);
        Assert.Null(result.ToError);
        Assert.Empty(result.Outcomes);
    }

    [Fact]
    public async Task SubjectOverTwoHundred_SubjectError_AndExactlyTwoHundredIsAccepted()
    {
        var tooLong = await Sut().SendToAddressesAsync("a@example.com", new string('a', 201), "Body", Sender);
        Assert.Equal("Subject must be 200 characters or fewer", tooLong.SubjectError);

        Refuse("test-send:user-hour:");
        var atLimit = await Sut().SendToAddressesAsync("a@example.com", new string('a', 200), "Body", Sender);
        Assert.Null(atLimit.SubjectError);
    }

    [Theory]
    [InlineData(null, "Enter a body")]
    [InlineData("", "Enter a body")]
    public async Task BlankBody_BodyError(string? body, string expected)
    {
        var result = await Sut().SendToAddressesAsync("a@example.com", "Subject", body, Sender);

        Assert.Equal(expected, result.BodyError);
    }

    [Fact]
    public async Task BodyOverFiveThousand_BodyError_AndExactlyFiveThousandIsAccepted()
    {
        var tooLong = await Sut().SendToAddressesAsync("a@example.com", "Subject", new string('a', 5001), Sender);
        Assert.Equal("Body must be 5,000 characters or fewer", tooLong.BodyError);

        Refuse("test-send:user-hour:");
        var atLimit = await Sut().SendToAddressesAsync("a@example.com", "Subject", new string('a', 5000), Sender);
        Assert.Null(atLimit.BodyError);
    }

    [Fact]
    public async Task EveryFieldBad_AllThreeErrorsAreReturnedTogether()
    {
        var result = await Sut().SendToAddressesAsync("", "", "", Sender);

        Assert.NotNull(result.ToError);
        Assert.NotNull(result.SubjectError);
        Assert.NotNull(result.BodyError);
    }

    // ── Limits: enforced here, with no controller in the way ──────────────

    [Theory]
    [InlineData("test-send:user-hour:", TemplateTestLimit.UserHour, 20)]
    [InlineData("test-send:user-day:", TemplateTestLimit.UserDay, 60)]
    [InlineData("test-send:env-day:", TemplateTestLimit.Environment, 200)]
    public async Task UserOrEnvironmentLimit_RefusesEveryAddress_WithoutSending(
        string keyPrefix, TemplateTestLimit limit, int limitValue)
    {
        Refuse(keyPrefix);

        var result = await Sut().SendToAddressesAsync("a@example.com,b@example.com", "Subject", "Body", Sender);

        Assert.True(result.IsValid);
        Assert.Equal(2, result.Outcomes.Count);
        Assert.All(result.Outcomes, o =>
        {
            Assert.False(o.WasAttempted);
            Assert.Equal(limit, o.Refusal!.Limit);
            Assert.Equal(limitValue, o.Refusal.LimitValue);
        });
    }

    [Fact]
    public async Task DestinationLimit_RefusesThatAddress_AndKeysTheLimiterOnTheHashNotTheAddress()
    {
        Refuse("test-send:addr-day:");

        var result = await Sut().SendToAddressesAsync("a@example.com", "Subject", "Body", Sender);

        var outcome = Assert.Single(result.Outcomes);
        Assert.Equal(TemplateTestLimit.Address, outcome.Refusal!.Limit);
        Assert.Equal(5, outcome.Refusal.LimitValue);
        await _rateLimiter.Received().AcquireAsync(
            "test-send:addr-day:hash-of-a", Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
        await _rateLimiter.DidNotReceive().AcquireAsync(
            Arg.Is<string>(k => k.Contains("a@example.com")), Arg.Any<int>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LimitsAreChecked_ForTheSignedInUser()
    {
        Refuse("test-send:user-hour:");

        await Sut().SendToAddressesAsync("a@example.com", "Subject", "Body", Sender);

        await _rateLimiter.Received().AcquireAsync(
            "test-send:user-hour:admin-1", 20, Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }
}
