using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Constructed directly with a substitute channel rather than through DI, so these pin the
// mailer's own contract regardless of how AddNotifyService wires it together (that wiring is
// covered separately, by NotifyServiceCompositionTests). Which template id and reply-to id are
// effective, and whether the channel is mocked, are entirely INotifyRuntime's decision — the
// mailer just uses whatever channel it is handed, which is what MockedChannel_ReturnsSucceededAndMocked
// and LiveChannel_UsesEffectiveTemplateAndReplyTo pin directly.
public sealed class NotificationMailerTests
{
    private readonly INotifyEmailClient _client = Substitute.For<INotifyEmailClient>();
    private readonly INotifyRuntime _runtime = Substitute.For<INotifyRuntime>();
    private readonly ILogger<NotificationMailer> _logger = Substitute.For<ILogger<NotificationMailer>>();
    private readonly IEmailTemplateService _templates = Substitute.For<IEmailTemplateService>();
    private static readonly string ValidTemplateId = Guid.NewGuid().ToString();
    private static readonly string ValidReplyToId = Guid.NewGuid().ToString();

    public NotificationMailerTests()
    {
        // No published CMS template by default, so every pre-existing list-confirmation test below
        // keeps exercising the interim-template fallback path unchanged.
        _templates.RenderPublishedAsync(
                Arg.Any<string>(), Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns((RenderedTemplate?)null);
    }

    private NotificationMailer Sut(
        NotifySettings settings, string? templateId = null, string? replyToId = null,
        bool mocked = false, NotifyMockReason? mockReason = null)
    {
        var channel = new NotifyChannel(_client, null, mocked, mockReason, templateId ?? ValidTemplateId, replyToId);
        _runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, Arg.Any<CancellationToken>()).Returns(channel);
        _runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: NotifyMode.Live, KeySource: ValueSource.Configuration, KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.Configuration,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true, ServiceLabel: "Live", ConfiguredValueWarnings: [],
            DirectSends: DirectSendBehaviour.Send, Outbox: OutboxBehaviour.Send));
        return new NotificationMailer(_runtime, Options.Create(settings), _templates, Substitute.For<IEmailLog>(), _logger);
    }

    private static NotifySettings RealSettings(string? templateId = null) => new()
    {
        ApiKey = "key",
        GenericEmailTemplateId = templateId ?? ValidTemplateId,
        ListSignupConfirmTemplateId = templateId ?? ValidTemplateId
    };

    private void ClientReturns(NotifySendResult result) =>
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(result);

    private static NotifySendResult Result(string id = "msg-1") => new() { Id = id };

    // --- SendRenderedAsync ---

    [Fact]
    public async Task LiveChannel_UsesEffectiveTemplateAndReplyTo()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings(), templateId: ValidTemplateId, replyToId: ValidReplyToId);

        await sut.SendRenderedAsync("alice@example.org", "Subject text", "Body text", null, "ref-1");

        await _client.Received(1).SendEmailAsync(
            "alice@example.org",
            ValidTemplateId,
            Arg.Is<Dictionary<string, object>>(d =>
                (string)d["subject"] == "Subject text" && (string)d["body"] == "Body text"),
            "ref-1",
            ValidReplyToId,
            Arg.Any<string>(),
            Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task SendRenderedAsync_BlankReplyToId_PassesNullReplyTo()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings(), replyToId: null);

        await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        await _client.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            null, Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
    }

    [Fact]
    public async Task SendRenderedAsync_SendsTheSubjectAsPlainText_WithoutAskingNotifyToEscapeIt()
    {
        // Notify shows a subject as plain text. Its sanitiser escapes Markdown characters, so a
        // "[TEST]" prefix arrived in an inbox as "\[TEST\]". The mailer flattens line breaks and
        // control characters itself and asks Notify to sanitise nothing.
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        await sut.SendRenderedAsync("alice@example.org", "[TEST] Key stage 4 *results*\nnext\u0007", "b", null, "ref-1");

        await _client.Received(1).SendEmailAsync(
            Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<Dictionary<string, object>>(p => (string)p["subject"] == "[TEST] Key stage 4 *results* next"),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Is<IReadOnlyList<string>?>(l => l == null || l.Count == 0));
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
    public async Task MockedChannel_ReturnsSucceededAndMocked()
    {
        // A mocked channel is still built from DevConsoleNotifyEmailClient-shaped results — this
        // test only pins that the mailer trusts the channel's own IsMocked/MockReason rather than
        // deciding it itself.
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new NotifySendResult { Id = "fake-1", IsMocked = true });
        var sut = Sut(RealSettings(), mocked: true, mockReason: NotifyMockReason.SendingOff);

        var outcome = await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.True(outcome.Succeeded);
        Assert.True(outcome.Mocked);
        Assert.Equal(NotifyMockReason.SendingOff, outcome.MockReason);
    }

    [Fact]
    public async Task LiveChannel_ReportsNotMocked()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        var outcome = await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.False(outcome.Mocked);
        Assert.Null(outcome.MockReason);
    }

    [Fact]
    public async Task LiveChannelWithoutTemplate_IsNeverReached_ResolverRefusesLive()
    {
        // A guard, not a mailer behaviour: NotifyModeResolver never resolves Live without an
        // effective template id (see NotifyModeResolverTests.NoTemplate_...), so a "live but no
        // template" channel is not a shape the mailer should ever actually be handed. If it were,
        // it would still call Notify with an empty template id rather than silently doing nothing —
        // proving the mailer has no template-presence check of its own to fall out of step with
        // the resolver's.
        ClientReturns(Result());
        var sut = Sut(RealSettings(), templateId: null!, mocked: false);
        _runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(_client, null, IsMocked: false, MockReason: null, TemplateId: null, ReplyToId: null));

        await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        await _client.Received(1).SendEmailAsync(
            "alice@example.org", string.Empty, Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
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

    // Retry or give up is decided by the status code at the start of the SDK's message, never by
    // digits anywhere in it: a 500 or a 429 whose text happens to contain "400" is still worth
    // another go.
    [Theory]
    [InlineData("Status code 400. ValidationError: bad", false)]
    [InlineData("Status code 403. AuthError: Invalid token", false)]
    [InlineData("Status code 404. Exception: not found", false)]
    [InlineData("Status code 413. Exception: payload too large", false)]
    [InlineData("Status code 500. Exception: request 4003 failed", true)]
    [InlineData("Status code 429. RateLimitError: Exceeded rate limit for key type LIVE of 3000 requests per 60 seconds", true)]
    [InlineData("Status code 503. Exception: retry after 400 ms", true)]
    [InlineData("Something went wrong (code 400)", true)]
    public async Task SendRenderedAsync_DecidesRetryFromTheStatusCode(string message, bool retryable)
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new global::Notify.Exceptions.NotifyClientException(message));
        var sut = Sut(RealSettings());

        var outcome = await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.Equal(retryable, outcome.Retryable);
    }


    // NotSent is true only when Notify answered with a 4xx, so the caller may revoke the links it
    // minted. A 5xx, an unexpected exception or a message with no code may have sent the email.
    [Theory]
    [InlineData("Status code 400. ValidationError: bad", true)]
    [InlineData("Status code 403. AuthError: Invalid token", true)]
    [InlineData("Status code 429. RateLimitError: Exceeded rate limit", true)]
    [InlineData("Status code 500. Exception: request 4003 failed", false)]
    [InlineData("Status code 503. Exception: retry after 400 ms", false)]
    [InlineData("Something went wrong (code 400)", false)]
    public async Task SendRenderedAsync_MarksOnlyA4xxAnswerAsNotSent(string message, bool notSent)
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new global::Notify.Exceptions.NotifyClientException(message));

        var outcome = await Sut(RealSettings()).SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.Equal(notSent, outcome.NotSent);
    }

    // Only a refused key holds the whole outbox. Any other answer is about this email or is
    // a passing fault.
    [Theory]
    [InlineData("Status code 403. AuthError: Invalid token", true)]
    [InlineData("Status code 400. ValidationError: bad", false)]
    [InlineData("Status code 429. RateLimitError: Exceeded rate limit", false)]
    [InlineData("Status code 500. Exception: internal error", false)]
    [InlineData("Something went wrong (code 403)", false)]
    public async Task SendRenderedAsync_MarksOnlyA403AsKeyRejected(string message, bool keyRejected)
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new global::Notify.Exceptions.NotifyClientException(message));

        var outcome = await Sut(RealSettings()).SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.Equal(keyRejected, outcome.KeyRejected);
    }

    [Fact]
    public async Task SendRenderedAsync_AuthException_IsKeyRejected()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new global::Notify.Exceptions.NotifyAuthException(
                "Invalid secret or serviceId"));

        var outcome = await Sut(RealSettings()).SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.True(outcome.KeyRejected);
    }

    [Fact]
    public async Task SendRenderedAsync_UnexpectedException_IsNotKeyRejected()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new TimeoutException("timed out"));

        var outcome = await Sut(RealSettings()).SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.False(outcome.KeyRejected);
    }

    [Fact]
    public async Task SendRenderedAsync_UnexpectedException_IsNotMarkedNotSent()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new TimeoutException("timed out"));

        var outcome = await Sut(RealSettings()).SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.False(outcome.NotSent);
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

    // The real SDK signs a request before it reaches the network, and does that synchronously
    // inside what looks like an async method — so a key whose parts aren't GUIDs fails wrapped in
    // an AggregateException, not as a bare NotifyAuthException (proven against the real SDK by
    // NotifyApiKeyFormatSdkContractTests). Retrying never helps: the same key fails identically
    // every time until it's re-entered, so this is permanent, unlike an unexpected exception.
    [Fact]
    public async Task SendRenderedAsync_AggregateExceptionWrappingAuthException_IsNotRetryable()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new AggregateException(
                new global::Notify.Exceptions.NotifyAuthException("Invalid secret or serviceId")));
        var sut = Sut(RealSettings());

        var outcome = await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.False(outcome.Succeeded);
        Assert.False(outcome.Retryable);
    }

    [Fact]
    public async Task SendRenderedAsync_BareAuthException_IsNotRetryable()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new global::Notify.Exceptions.NotifyAuthException(
                "Invalid secret or serviceId"));
        var sut = Sut(RealSettings());

        var outcome = await sut.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.False(outcome.Succeeded);
        Assert.False(outcome.Retryable);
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

    // --- SendListConfirmationAsync ---

    [Fact]
    public async Task SendListConfirmationAsync_ClientThrows_ReportsThatItMayHaveGone()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new InvalidOperationException("boom"));
        var sut = Sut(RealSettings());

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm");

        Assert.Equal(DirectSendResult.MayHaveGone, result);
    }

    // The interim fallback reads a failed Notify call the same way as the generic send path. A
    // 4xx answer (a 429 too) means Notify did not take the email. A 5xx or a message with no status
    // code can come after Notify took it, so the outcome is unknown.
    [Theory]
    [InlineData("Status code 400. ValidationError: bad", DirectSendResult.NotSent)]
    [InlineData("Status code 403. AuthError: Invalid token", DirectSendResult.NotSent)]
    [InlineData("Status code 404. Exception: not found", DirectSendResult.NotSent)]
    [InlineData("Status code 429. RateLimitError: Exceeded rate limit", DirectSendResult.NotSent)]
    [InlineData("Status code 500. Exception: internal error", DirectSendResult.MayHaveGone)]
    [InlineData("Status code 503. Exception: retry after 400 ms", DirectSendResult.MayHaveGone)]
    [InlineData("Something went wrong (code 400)", DirectSendResult.MayHaveGone)]
    public async Task ListConfirmationFallback_ClassifiesANotifyAnswer_AsTheGenericPathDoes(
        string message, DirectSendResult expected)
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new global::Notify.Exceptions.NotifyClientException(message));

        var fallback = await Sut(RealSettings()).SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm");
        var generic = await Sut(RealSettings()).SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.Equal(expected, fallback);
        Assert.Equal(expected == DirectSendResult.NotSent, generic.NotSent);
    }

    [Fact]
    public async Task ListConfirmationFallback_WhenTheCallTimesOut_ReportsThatItMayHaveGone()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new TaskCanceledException("The request timed out."));

        var result = await Sut(RealSettings()).SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm");

        Assert.Equal(DirectSendResult.MayHaveGone, result);
    }

    // A key that the SDK cannot sign with fails before anything reaches Notify. It is a key
    // rejection, so the email certainly did not go, and the log says the key was rejected.
    [Fact]
    public async Task ListConfirmationFallback_WhenTheKeyIsRejected_ReportsNotSent_WithTheRejectedKeySentence()
    {
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new AggregateException(
                new global::Notify.Exceptions.NotifyAuthException("Invalid token")));
        var sut = Sut(RealSettings());

        var direct = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm");
        var resend = await sut.ResendListConfirmationAsync(
            "alice@example.org",
            new Dictionary<string, string?> { ["list name"] = "Weekly digest", ["confirm url"] = "/confirm" });

        Assert.Equal(DirectSendResult.NotSent, direct);
        Assert.Equal(EmailLogOutcome.Failed, resend.Outcome);
        Assert.Equal("GOV.UK Notify rejected the API key.", resend.Detail);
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
        var sut = Sut(RealSettings(), templateId: ValidTemplateId, replyToId: null);

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        Assert.Equal(DirectSendResult.Sent, result);
        await _client.Received(1).SendEmailAsync(
            "alice@example.org",
            ValidTemplateId,
            Arg.Is<Dictionary<string, object>>(d =>
                (string)d["subject"] == "Confirm your list" && (string)d["body"] == "Confirm here"),
            "list-signup-confirmation",
            Arg.Any<string>(),
            null,
            Arg.Is<IReadOnlyList<string>?>(l => l == null || l.Count == 0));
    }

    [Fact]
    public async Task ListConfirmation_PassesFirstAndLastNameValues()
    {
        IReadOnlyDictionary<string, string?>? captured = null;
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.ListSignupConfirmationKey,
                Arg.Do<IReadOnlyDictionary<string, string?>>(d => captured = d), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Confirm your list", Body = "Confirm here" });
        ClientReturns(Result());
        var sut = Sut(RealSettings(), templateId: ValidTemplateId, replyToId: null);

        await sut.SendListConfirmationAsync(
            "alice@example.org", "Weekly digest", "/confirm/abc", new SubscriberNames("Zebedee", "Quennell"));

        Assert.NotNull(captured);
        Assert.Equal("Zebedee", captured!["FirstName"]);
        Assert.Equal("Quennell", captured["LastName"]);
    }

    // --- List confirmation interim fallback: the configured id, sent through the Delivery channel ---

    [Fact]
    public async Task ListConfirmationFallback_LiveChannel_UsesTheConfiguredInterimId_AndTheEffectiveReplyTo()
    {
        // Default substitute setup already returns null for RenderPublishedAsync — the fallback path.
        ClientReturns(Result());
        var settings = RealSettings(templateId: "configured-interim-id");
        var sut = Sut(settings, templateId: "channel-effective-id", replyToId: ValidReplyToId);

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        Assert.Equal(DirectSendResult.Sent, result);
        // The interim id is always the configured one — never the channel's own effective
        // template id, which belongs to whatever service an admin key might point at.
        await _client.Received(1).SendEmailAsync(
            "alice@example.org",
            "configured-interim-id",
            Arg.Is<Dictionary<string, object>>(d => (string)d["list name"] == "Weekly digest"),
            "list-signup-confirmation",
            ValidReplyToId,
            null);
    }

    [Fact]
    public async Task ListConfirmationFallback_MockedChannel_LogsAndReportsMocked()
    {
        var sut = Sut(RealSettings(), mocked: true, mockReason: NotifyMockReason.NoKey);

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        // The confirmation row and token already exist by the time this runs (OpenSignupService's
        // job) — a mocked channel still reports success so the public flow completes normally.
        Assert.Equal(DirectSendResult.Mocked, result);
        await _client.Received(1).SendEmailAsync(
            "alice@example.org", Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>());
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

        Assert.Equal(DirectSendResult.NotSent, result);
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

    // --- What SendRenderedAsync tells Notify to sanitise (nothing), and what it logs back ---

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
            Arg.Is<IReadOnlyList<string>?>(l => l == null || !l.Contains("body")));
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

    // --- Page follow confirmation: only from the CMS template ---------------------------------

    [Fact]
    public async Task PageFollowConfirmation_UsesThePublishedTemplate_WithThePageTitleAndAnAbsoluteLink()
    {
        IReadOnlyDictionary<string, string?>? captured = null;
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.PageFollowConfirmationKey,
                Arg.Do<IReadOnlyDictionary<string, string?>>(d => captured = d), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Confirm page", Body = "Confirm here" });
        ClientReturns(Result());
        var settings = RealSettings();
        settings.LinkBaseUrl = "https://cpd.example";
        var sut = Sut(settings, templateId: ValidTemplateId, replyToId: null);

        var result = await sut.SendPageFollowConfirmationAsync("alice@example.org", "KS4 guidance", "/notifications/confirm/abc");

        Assert.Equal(DirectSendResult.Sent, result);
        Assert.Equal("KS4 guidance", captured!["PageTitle"]);
        Assert.Equal("https://cpd.example/notifications/confirm/abc", captured["ConfirmUrl"]);
        await _client.Received(1).SendEmailAsync(
            "alice@example.org",
            ValidTemplateId,
            Arg.Is<Dictionary<string, object>>(d =>
                (string)d["subject"] == "Confirm page" && (string)d["body"] == "Confirm here"),
            "page-follow-confirmation",
            Arg.Any<string>(),
            null,
            Arg.Any<IReadOnlyList<string>?>());
    }

    // There is no interim GOV.UK Notify template for this email. The template is seeded at start-up,
    // so this happens only when an administrator removes it from use.
    [Fact]
    public async Task PageFollowConfirmation_WithNoPublishedTemplate_SendsNothing_AndSaysSo()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        var result = await sut.SendPageFollowConfirmationAsync("alice@example.org", "KS4 guidance", "/notifications/confirm/abc");

        Assert.Equal(DirectSendResult.NotSent, result);
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(
            default!, default!, default!, default, default, default, default);
    }

    // --- Page follow welcome: sent to signed-in people when they start following a page ----------

    [Fact]
    public async Task PageFollowWelcome_UsesThePublishedTemplate_WithAbsoluteLinks_AndTheOneClickUnsubscribeHeader()
    {
        IReadOnlyDictionary<string, string?>? captured = null;
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.PageFollowWelcomeKey,
                Arg.Do<IReadOnlyDictionary<string, string?>>(d => captured = d), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Following KS4", Body = "You are following it" });
        ClientReturns(Result());
        var settings = RealSettings();
        settings.LinkBaseUrl = "https://cpd.example";
        var sut = Sut(settings, templateId: ValidTemplateId, replyToId: null);

        var result = await sut.SendPageFollowWelcomeAsync(
            "alice@example.org", "KS4 guidance", "guidance/ks4", "/notifications/unsubscribe/abc");

        Assert.Equal(DirectSendResult.Sent, result);
        Assert.Equal("KS4 guidance", captured!["PageTitle"]);
        Assert.Equal("https://cpd.example/guidance/ks4", captured["PageUrl"]);
        Assert.Equal("https://cpd.example/notifications/unsubscribe/abc", captured["UnsubscribeUrl"]);
        await _client.Received(1).SendEmailAsync(
            "alice@example.org",
            ValidTemplateId,
            Arg.Is<Dictionary<string, object>>(d =>
                (string)d["subject"] == "Following KS4" && (string)d["body"] == "You are following it"),
            "page-follow-welcome",
            Arg.Any<string>(),
            "https://cpd.example/notifications/unsubscribe/abc",
            Arg.Any<IReadOnlyList<string>?>());
    }

    private void PublishedWelcome() =>
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.PageFollowWelcomeKey,
                Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Following KS4", Body = "You are following it" });

    // A mocked channel only writes the welcome to the log: reported as mocked, never as sent.
    [Fact]
    public async Task PageFollowWelcome_OnAMockedChannel_ReportsMocked()
    {
        PublishedWelcome();
        ClientReturns(Result());
        var sut = Sut(RealSettings(), mocked: true, mockReason: NotifyMockReason.NoKey);

        var result = await sut.SendPageFollowWelcomeAsync(
            "alice@example.org", "KS4 guidance", "guidance/ks4", "/notifications/unsubscribe/abc");

        Assert.Equal(DirectSendResult.Mocked, result);
    }

    // A timeout can come after Notify accepted the email, so the outcome is unknown, not "not sent".
    [Fact]
    public async Task PageFollowWelcome_WhenTheCallTimesOut_ReportsThatItMayHaveGone()
    {
        PublishedWelcome();
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new TaskCanceledException("The operation has timed out."));
        var sut = Sut(RealSettings());

        var result = await sut.SendPageFollowWelcomeAsync(
            "alice@example.org", "KS4 guidance", "guidance/ks4", "/notifications/unsubscribe/abc");

        Assert.Equal(DirectSendResult.MayHaveGone, result);
    }

    // Rendering runs before the Notify call, so a failure there certainly sent nothing. The caller
    // is told NotSent, so it can end the link and give back the wait.
    [Fact]
    public async Task PageFollowWelcome_WhenTheTemplateCannotBeRendered_ReportsNotSent_AndCallsNoClient()
    {
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.PageFollowWelcomeKey, Arg.Any<IReadOnlyDictionary<string, string?>>(),
                Arg.Any<CancellationToken>())
            .Returns<RenderedTemplate?>(_ => throw new InvalidOperationException("The template store is down"));
        var sut = Sut(RealSettings());

        var result = await sut.SendPageFollowWelcomeAsync(
            "alice@example.org", "KS4 guidance", "guidance/ks4", "/notifications/unsubscribe/abc");

        Assert.Equal(DirectSendResult.NotSent, result);
        Assert.Empty(_client.ReceivedCalls());
    }

    // The channel is found before the Notify call too, so a failure there also sent nothing.
    [Fact]
    public async Task PageFollowWelcome_WhenTheChannelCannotBeFound_ReportsNotSent_AndCallsNoClient()
    {
        PublishedWelcome();
        var sut = Sut(RealSettings());
        _runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, Arg.Any<CancellationToken>())
            .Returns<NotifyChannel>(_ => throw new InvalidOperationException("The settings store is down"));

        var result = await sut.SendPageFollowWelcomeAsync(
            "alice@example.org", "KS4 guidance", "guidance/ks4", "/notifications/unsubscribe/abc");

        Assert.Equal(DirectSendResult.NotSent, result);
        Assert.Empty(_client.ReceivedCalls());
    }

    // A 4xx rejection: the email certainly did not go.
    [Fact]
    public async Task PageFollowWelcome_WhenNotifyRejectsIt_ReportsNotSent()
    {
        PublishedWelcome();
        _client.SendEmailAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>(),
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns<NotifySendResult>(_ => throw new global::Notify.Exceptions.NotifyClientException(
                "Status code 400. ValidationError: bad"));
        var sut = Sut(RealSettings());

        var result = await sut.SendPageFollowWelcomeAsync(
            "alice@example.org", "KS4 guidance", "guidance/ks4", "/notifications/unsubscribe/abc");

        Assert.Equal(DirectSendResult.NotSent, result);
    }

    // The published list confirmation template on a mocked channel: mocked too.
    [Fact]
    public async Task ListConfirmation_FromThePublishedTemplate_OnAMockedChannel_ReportsMocked()
    {
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.ListSignupConfirmationKey,
                Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate { Subject = "Confirm your list", Body = "Confirm here" });
        ClientReturns(Result());
        var sut = Sut(RealSettings(), mocked: true, mockReason: NotifyMockReason.SendingOff);

        var result = await sut.SendListConfirmationAsync("alice@example.org", "Weekly digest", "/confirm/abc");

        Assert.Equal(DirectSendResult.Mocked, result);
    }

    [Fact]
    public async Task PageFollowWelcome_WithNoPublishedTemplate_SendsNothing_AndSaysSo()
    {
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        var result = await sut.SendPageFollowWelcomeAsync(
            "alice@example.org", "KS4 guidance", "guidance/ks4", "/notifications/unsubscribe/abc");

        Assert.Equal(DirectSendResult.NotSent, result);
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(
            default!, default!, default!, default, default, default, default);
    }

    [Fact]
    public async Task PageFollowWelcome_WhenTheTemplateHasALinkThatIsNotAllowed_SendsNothing()
    {
        _templates.RenderPublishedAsync(
                EmailTemplateCatalogue.PageFollowWelcomeKey,
                Arg.Any<IReadOnlyDictionary<string, string?>>(), Arg.Any<CancellationToken>())
            .Returns(new RenderedTemplate
            {
                Subject = "s", Body = "b", RejectedLinks = ["https://elsewhere.example/"]
            });
        ClientReturns(Result());
        var sut = Sut(RealSettings());

        var result = await sut.SendPageFollowWelcomeAsync(
            "alice@example.org", "KS4 guidance", "guidance/ks4", "/notifications/unsubscribe/abc");

        Assert.Equal(DirectSendResult.NotSent, result);
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(
            default!, default!, default!, default, default, default, default);
    }
}
