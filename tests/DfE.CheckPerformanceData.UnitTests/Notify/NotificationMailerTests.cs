using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Backfill: NotificationMailer had no tests before this ticket. Constructed directly with a
// substitute client rather than through DI, so these pin the mailer's own contract regardless of
// how AddNotifyService wires it together (that wiring is covered separately, by
// NotifyServiceCompositionTests).
public sealed class NotificationMailerTests
{
    private readonly INotifyEmailClient _client = Substitute.For<INotifyEmailClient>();
    private readonly ILogger<NotificationMailer> _logger = Substitute.For<ILogger<NotificationMailer>>();
    private static readonly string ValidTemplateId = Guid.NewGuid().ToString();
    private static readonly string ValidReplyToId = Guid.NewGuid().ToString();

    private NotificationMailer Sut(NotifySettings settings, bool isFake = false) =>
        new(_client, Options.Create(settings), new NotifyIdentity(isFake, "Test"), _logger);

    private static NotifySettings RealSettings(string? templateId = null, string? replyToId = null) => new()
    {
        ApiKey = "key",
        GenericEmailTemplateId = templateId ?? ValidTemplateId,
        ListSignupConfirmTemplateId = templateId ?? ValidTemplateId,
        ReplyToId = replyToId
    };

    private void ClientReturns(NotifySendResult result) =>
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(result);

    private static NotifySendResult Result(string id = "msg-1") => new() { Id = id };

    // --- SendRenderedAsync ---

    [Fact]
    public async Task SendRenderedAsync_UsesGenericEmailTemplateId_AndPassesSubjectAndBody()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings(templateId: ValidTemplateId));

        await sut.SendRenderedAsync("alice@example.org", "Subject text", "Body text", null, "ref-1");

        await _client.Received(1).SendEmailAsync(
            "alice@example.org",
            ValidTemplateId,
            Arg.Is<Dictionary<string, object>>(d =>
                (string)d["subject"] == "Subject text" && (string)d["body"] == "Body text"),
            "ref-1",
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task SendRenderedAsync_PassesConfiguredReplyToId()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings(replyToId: ValidReplyToId));

        await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        await _client.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            ValidReplyToId, Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task SendRenderedAsync_BlankReplyToId_PassesNullReplyTo()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings(replyToId: null));

        await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        await _client.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            null, Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task SendRenderedAsync_SanitisesSubjectOnly()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        await _client.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<IReadOnlyList<string>>(l => l.SequenceEqual(new List<string> { "subject" })));
    }

    [Fact]
    public async Task SendRenderedAsync_RelativeUnsubscribeUrl_IsMadeAbsoluteAgainstLinkBaseUrl()
    {
        ClientReturns(Result());
        var settings = RealSettings();
        settings.LinkBaseUrl = "https://example.org";
        var sut = Sut(settings);

        await sut.SendRenderedAsync("alice@example.org", "s", "b", "/notifications/unsubscribe/abc", "ref-1");

        await _client.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            Arg.Any<string>(), "https://example.org/notifications/unsubscribe/abc",
            Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task SendRenderedAsync_MissingTemplateOnRealService_ReturnsNonRetryableFailure_WithoutCallingClient()
    {
        var sut = Sut(RealSettings(templateId: ""));

        var outcome = await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.False(outcome.Succeeded);
        Assert.False(outcome.Retryable);
        await _client.DidNotReceive().SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task SendRenderedAsync_ValidationErrorFromNotify_IsNotRetryable()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new global::Notify.Exceptions.NotifyClientException(
                "Status code 400. ValidationError: subject is a required property"));
        var sut = Sut(RealSettings());

        var outcome = await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.False(outcome.Succeeded);
        Assert.False(outcome.Retryable);
    }

    [Fact]
    public async Task SendRenderedAsync_UnexpectedException_IsRetryable()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new InvalidOperationException("boom"));
        var sut = Sut(RealSettings());

        var outcome = await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.False(outcome.Succeeded);
        Assert.True(outcome.Retryable);
    }

    [Fact]
    public async Task SendRenderedAsync_ReturnsNotifyMessageId()
    {
        ClientReturns(Result("message-abc"));
        var sut = Sut(RealSettings());

        var outcome = await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.True(outcome.Succeeded);
        Assert.Equal("message-abc", outcome.MessageId);
    }

    [Fact]
    public async Task SendRenderedAsync_MissingTemplateOnFake_StillSends()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings(templateId: ""), isFake: true);

        var outcome = await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.True(outcome.Succeeded);
        await _client.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }

    // --- SendListConfirmationAsync ---

    [Fact]
    public async Task SendListConfirmationAsync_PassesConfiguredReplyToId()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings(replyToId: ValidReplyToId));

        await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/notifications/confirm/abc");

        await _client.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            ValidReplyToId, Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task SendListConfirmationAsync_MissingTemplateOnRealService_ReturnsFalse_WithoutCallingClient()
    {
        var sut = Sut(RealSettings(templateId: ""));

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm");

        Assert.False(result);
        await _client.DidNotReceive().SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task SendListConfirmationAsync_ClientThrows_ReturnsFalse()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new InvalidOperationException("boom"));
        var sut = Sut(RealSettings());

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm");

        Assert.False(result);
    }

    [Fact]
    public async Task SendListConfirmationAsync_MissingTemplateOnFake_StillSends()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings(templateId: ""), isFake: true);

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm");

        Assert.True(result);
    }
}
