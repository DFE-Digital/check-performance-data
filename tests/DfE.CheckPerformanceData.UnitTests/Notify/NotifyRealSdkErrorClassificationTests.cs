using System.Net;
using System.Text;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Notify.Client;
using Notify.Exceptions;
using Notify.Interfaces;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

/// <summary>
/// The other Notify tests throw hand-written NotifyClientException messages. These drive the real
/// GOV.UK Notify NotificationClient against a stub HTTP handler that answers with Notify's real
/// JSON error shape, so they prove what the SDK actually throws (and how) for each status code and
/// that the mailer and the key verifier's client classify it correctly. No network call is made.
/// </summary>
public sealed class NotifyRealSdkErrorClassificationTests
{
    private static readonly string TemplateId = Guid.NewGuid().ToString();

    // status, Notify error name, message, mailer retryable, verifier outcome
    public static TheoryData<int, string, string, bool, NotifyVerifyOutcome> Cases() => new()
    {
        { 400, "BadRequestError", "email_address Not a valid email address", false, NotifyVerifyOutcome.Unreachable },
        { 400, "ValidationError", "subject is a required property", false, NotifyVerifyOutcome.Unreachable },
        { 403, "AuthError", "Invalid token: API key not found", false, NotifyVerifyOutcome.KeyRejected },
        { 429, "RateLimitError", "Exceeded rate limit for key type LIVE of 3000 requests per 60 seconds", true, NotifyVerifyOutcome.Unreachable },
        { 429, "TooManyRequestsError", "Exceeded send limits (250000) for today", true, NotifyVerifyOutcome.Unreachable },
        { 500, "Exception", "Internal server error", true, NotifyVerifyOutcome.Unreachable },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task RealSdkNotificationClient_Http400And403And429And500Responses_AreClassifiedAndParsedThroughMailerAndVerifier(
        int status, string errorName, string errorMessage, bool mailerRetryable, NotifyVerifyOutcome verifierOutcome)
    {
        var http = new ErrorHttpClient(status, errorName, errorMessage);
        var sdk = new NotificationClient(http, $"test-{Guid.NewGuid():D}-{Guid.NewGuid():D}");

        // The raw SDK: what it throws, and the status code parsed from its message.
        var thrown = await Record.ExceptionAsync(() => sdk.GetTemplateByIdAsync(TemplateId));
        // HTTP error responses reach the caller as the bare NotifyClientException, not wrapped in an
        // AggregateException (only the SDK's request-signing failure is wrapped).
        var clientException = Assert.IsType<NotifyClientException>(thrown);
        Assert.Equal(status, EmailLogRecording.StatusCodeOf(clientException.Message));
        Assert.Contains(errorMessage, clientException.Message);

        // Through the mailer.
        var email = new NotifyEmailClient(sdk);
        var runtime = Substitute.For<INotifyRuntime>();
        runtime.GetChannelAsync(NotifyChannelPurpose.Delivery, Arg.Any<CancellationToken>())
            .Returns(new NotifyChannel(email, null, IsMocked: false, MockReason: null, TemplateId: TemplateId, ReplyToId: null));
        var mailer = new NotificationMailer(
            runtime, Options.Create(new NotifySettings()), Substitute.For<IEmailTemplateService>(),
            Substitute.For<IEmailLog>(), Substitute.For<ILogger<NotificationMailer>>());

        var outcome = await mailer.SendRenderedAsync("alice@example.org", "s", "b", null, "ref-1");

        Assert.False(outcome.Succeeded);
        Assert.Equal(mailerRetryable, outcome.Retryable);
        Assert.Contains(errorMessage, outcome.Error);

        // Through the key verifier's client, with and without a template id.
        Assert.Equal(verifierOutcome, await email.VerifyKeyAsync(TemplateId));
        Assert.Equal(verifierOutcome, await email.VerifyKeyAsync(null));
    }

    private sealed class ErrorHttpClient(int status, string errorName, string errorMessage) : IHttpClient
    {
        public Uri BaseAddress { get; set; } = new("https://notify.example.test");

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(
                    $$"""{"errors":[{"error":"{{errorName}}","message":"{{errorMessage}}"}],"status_code":{{status}}}""",
                    Encoding.UTF8, "application/json")
            });

        public void SetClientBaseAddress() { }
        public void AddContentHeader(string header) { }
        public void AddUserAgent(string userAgent) { }
        public void Dispose() { }
    }
}
