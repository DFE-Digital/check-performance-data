using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Constructed directly with a substitute client rather than through DI, so these pin the
// mailer's own contract regardless of how AddNotifyService wires it together (that wiring is
// covered separately, by NotifyServiceCompositionTests).
public sealed class NotificationMailerTests
{
    private readonly INotifyEmailClient _client = Substitute.For<INotifyEmailClient>();
    private readonly ILogger<NotificationMailer> _logger = Substitute.For<ILogger<NotificationMailer>>();
    private readonly IEmailTemplateService _templates = Substitute.For<IEmailTemplateService>();
    private static readonly string ValidTemplateId = Guid.NewGuid().ToString();
    private static readonly string ValidReplyToId = Guid.NewGuid().ToString();

    public NotificationMailerTests()
    {
        // No published CMS template by default, so every pre-existing test below keeps exercising
        // the interim-template fallback path unchanged.
        _templates.RenderPublishedAsync(
                Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns((RenderedTemplate?)null);
    }

    private NotificationMailer Sut(NotifySettings settings, bool isFake = false) =>
        new(_client, Options.Create(settings), new NotifyIdentity(isFake, "Test"), _templates, _logger);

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

    // --- AC-T6 / AC-T7: what SendRenderedAsync tells Notify to sanitise, and what it logs back ---

    [Fact]
    public async Task SendRendered_AsksNotifyToSanitiseTheSubjectOnly()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        await _client.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<IReadOnlyList<string>>(l => l.SequenceEqual(new[] { "subject" })));
    }

    [Theory]
    [InlineData("Plain subject", "Plain body")]
    [InlineData("Key stage 4 (June 2026)", "# Heading\n[link](https://example.org/x)")]
    public async Task SendRendered_NeverAsksNotifyToSanitiseTheBody(string subject, string body)
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        await sut.SendRenderedAsync("alice@example.org", subject, body, null, "ref-1");

        await _client.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<IReadOnlyList<string>>(l => !l.Contains("body")));
    }

    [Fact]
    public async Task WhenNotifySanitisedSomething_AWarningNamesEachField()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new NotifySendResult
            {
                Id = "msg-1",
                SanitisedContent = new Dictionary<string, IReadOnlyDictionary<string, string>>
                {
                    ["subject"] = new Dictionary<string, string> { ["before"] = "x", ["after"] = "y" }
                }
            });
        var sut = Sut(RealSettings());

        await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        _logger.Received(1).Log(
            LogLevel.Warning,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o.ToString()!.Contains("subject")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task WhenNotifySanitisedNothing_NoWarningIsLogged()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        _logger.DidNotReceive().Log(
            LogLevel.Warning,
            Arg.Any<EventId>(),
            Arg.Any<object>(),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    // --- List confirmation from the CMS template (once published) ───────────────────────────

    [Fact]
    public async Task ListConfirmation_UsesThePublishedTemplate_WhenThereIsOne()
    {
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.ListSignupConfirmationKey,
                Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Confirm your list", Body = "Confirm here" });
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        Assert.True(result);
        await _client.Received(1).SendEmailAsync(
            "alice@example.org",
            ValidTemplateId,
            Arg.Is<Dictionary<string, object>>(d =>
                (string)d["subject"] == "Confirm your list" && (string)d["body"] == "Confirm here"),
            "list-signup-confirmation",
            Arg.Any<string>(),
            null,
            Arg.Is<IReadOnlyList<string>>(l => l.SequenceEqual(new[] { "subject" })));
    }

    [Fact]
    public async Task ListConfirmation_FallsBackToTheInterimTemplate_WhenNoneIsPublished()
    {
        // Default substitute setup already returns null — the fallback path.
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        Assert.True(result);
        await _client.Received(1).SendEmailAsync(
            "alice@example.org",
            ValidTemplateId,
            Arg.Is<Dictionary<string, object>>(d =>
                (string)d["list name"] == "Weekly digest"),
            "list-signup-confirmation",
            Arg.Any<string>(),
            Arg.Any<string>(),
            null);
    }

    [Fact]
    public async Task ListConfirmation_OnTheFake_UsesThePublishedTemplate_WithNoTemplateIdsConfigured()
    {
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.ListSignupConfirmationKey,
                Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Confirm your list", Body = "Confirm here" });
        ClientReturns(Result());
        var sut = Sut(RealSettings(templateId: ""), isFake: true);

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        Assert.True(result);
        await _client.Received(1).SendEmailAsync(
            "alice@example.org",
            string.Empty,
            Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task ListConfirmation_WithARejectedLink_DoesNotSend_AndReturnsFalse()
    {
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.ListSignupConfirmationKey,
                Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate
            {
                Subject = "Confirm your list", Body = "Confirm here", RejectedLinks = ["ConfirmUrl"]
            });
        var sut = Sut(RealSettings());

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        Assert.False(result);
        await _client.DidNotReceive().SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task ListConfirmation_PassesAnAbsoluteConfirmUrl()
    {
        var settings = RealSettings();
        settings.LinkBaseUrl = "https://example.org";
        IReadOnlyDictionary<string, string?>? captured = null;
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.ListSignupConfirmationKey,
                Arg.Do<IReadOnlyDictionary<string, string?>>(v => captured = v), Arg.Any<CancellationToken>())
            .Returns((RenderedTemplate?)null);
        ClientReturns(Result());
        var sut = Sut(settings);

        await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        Assert.NotNull(captured);
        Assert.Equal("https://example.org/confirm/abc", captured!["ConfirmUrl"]);
    }
}
