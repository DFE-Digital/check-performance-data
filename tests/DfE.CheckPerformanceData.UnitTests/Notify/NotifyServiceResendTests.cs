using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// A resend of a journey email from the email log: the stored personalisation goes to the template
// id configured NOW for that email (the original usually failed because it was missing), and the
// attempt leaves its own new row in the log exactly as a normal send does.
public sealed class NotifyServiceResendTests
{
    private const string Recipient = "alice@school.edu";

    private static readonly IReadOnlyDictionary<string, string?> StoredValues = new Dictionary<string, string?>
    {
        ["email address"] = Recipient,
        ["ref number"] = "REF001",
        ["deadline"] = "28 February 2025",
        ["turnaround commitment"] = null
    };

    private readonly INotifyEmailClient _client = Substitute.For<INotifyEmailClient>();
    private readonly IEmailLog _log = Substitute.For<IEmailLog>();
    private readonly List<EmailLogRecord> _rows = [];
    private readonly ILogger<NotifyService> _logger = Substitute.For<ILogger<NotifyService>>();

    public NotifyServiceResendTests()
    {
        _log.RecordAsync(Arg.Do<EmailLogRecord>(r => _rows.Add(r)), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(new NotifySendResult { Id = "message-1" });
    }

    private NotifyService Sut(string? submissionTemplateId = "sub-template-now", JourneyNotifyMode? mode = null) =>
        new(_client,
            Options.Create(new NotifySettings
            {
                ApiKey = "key",
                SubmissionNotificationTemplateId = submissionTemplateId,
                DlqThresholdTemplateId = "dlq-template-now"
            }),
            _logger, _log, resiliencePipeline: null, mode);

    // The shared log sinks must never hold a recipient's address (AGENTS.md: no personal data in
    // logs). The failure line names a masked form instead.
    // A journey email that went is reported as Sent even when its log row cannot be written. The
    // email log resender treats an exception as "nothing was sent", so this path must never throw.
    [Fact]
    public async Task AResendThatWent_IsSent_EvenWhenTheLogCannotBeWritten()
    {
        _log.RecordAsync(Arg.Any<EmailLogRecord>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("database down"));

        var result = await Sut().ResendAsync(Recipient, "SubmissionConfirmed", StoredValues);

        Assert.Equal(EmailLogOutcome.Sent, result.Outcome);
        await _client.Received(1).SendEmailAsync(Recipient, Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    [Fact]
    public async Task Failure_LogsAMaskedAddress_NeverTheAddress()
    {
        _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .ThrowsAsync(new HttpRequestException("connection reset"));

        await Sut().ResendAsync(Recipient, "SubmissionConfirmed", StoredValues);

        var logged = _logger.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(ILogger.Log))
            .Select(c => c.GetArguments()[2]?.ToString() ?? string.Empty)
            .ToList();
        Assert.NotEmpty(logged);
        Assert.DoesNotContain(logged, line => line.Contains(Recipient, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Sent_UsesTheCurrentTemplateId_AndReturnsTheMessageId()
    {
        var result = await Sut().ResendAsync(Recipient, "SubmissionConfirmed", StoredValues);

        Assert.Equal(EmailLogOutcome.Sent, result.Outcome);
        Assert.Equal("message-1", result.NotifyMessageId);
        await _client.Received(1).SendEmailAsync(
            Recipient, "sub-template-now",
            Arg.Is<Dictionary<string, object>>(p => (string)p["ref number"] == "REF001"
                && (string)p["turnaround commitment"] == ""));
    }

    [Fact]
    public async Task Sent_RecordsANewRowLikeANormalSend()
    {
        await Sut().ResendAsync(Recipient, "SubmissionConfirmed", StoredValues);

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogSource.Journey, row.Source);
        Assert.Equal("SubmissionConfirmed", row.TemplateKey);
        Assert.Equal(Recipient, row.Recipient);
        Assert.Equal("Submission confirmed", row.Subject);
        Assert.Equal("sub-template-now", row.TemplateId);
        Assert.Equal("REF001", row.Personalisation["ref number"]);
        Assert.Equal(EmailLogOutcome.Sent, row.Outcome);
        Assert.Equal("message-1", row.NotifyMessageId);
    }

    [Fact]
    public async Task DlqAlert_UsesTheCurrentDlqTemplateId()
    {
        var result = await Sut().ResendAsync(
            "ops@example.gov.uk", NotifyService.DlqThresholdTemplateKey,
            new Dictionary<string, string?> { ["dlq_depth"] = "12", ["threshold"] = "10" });

        Assert.Equal(EmailLogOutcome.Sent, result.Outcome);
        await _client.Received(1).SendEmailAsync(
            "ops@example.gov.uk", "dlq-template-now", Arg.Any<Dictionary<string, object>>());
        var row = Assert.Single(_rows);
        Assert.Equal(NotifyService.DlqThresholdTemplateKey, row.TemplateKey);
        Assert.Equal("Dead-letter queue alert", row.Subject);
    }

    [Fact]
    public async Task StillNoTemplate_IsNotSentWithTheSettingToSet_AndStillRecordsARow()
    {
        var result = await Sut(submissionTemplateId: null).ResendAsync(Recipient, "SubmissionConfirmed", StoredValues);

        Assert.Equal(EmailLogOutcome.NotSent, result.Outcome);
        Assert.Contains("Notify:SubmissionNotificationTemplateId", result.Detail);
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(default!, default!, default!);
        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Equal(result.Detail, row.OutcomeDetail);
        Assert.Null(row.TemplateId);
    }

    [Theory]
    [InlineData("NoSuchEmail")]
    [InlineData("3")]
    public async Task UnknownKey_IsNotSentWithAClearReason_AndStillRecordsARow(string key)
    {
        var result = await Sut().ResendAsync(Recipient, key, StoredValues);

        Assert.Equal(EmailLogOutcome.NotSent, result.Outcome);
        Assert.Contains(key, result.Detail);
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(default!, default!, default!);
        var row = Assert.Single(_rows);
        Assert.Equal(key, row.TemplateKey);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
    }

    [Fact]
    public async Task Mocked_IsNotSentWithTheMockReason()
    {
        var result = await Sut(mode: JourneyNotifyMode.UseFakeIsOn)
            .ResendAsync(Recipient, "SubmissionConfirmed", StoredValues);

        Assert.Equal(EmailLogOutcome.NotSent, result.Outcome);
        Assert.Equal(JourneyNotifyMode.UseFakeIsOn.MockReason, result.Detail);
        Assert.Null(result.NotifyMessageId);
        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Equal(JourneyNotifyMode.UseFakeIsOn.MockReason, row.OutcomeDetail);
    }

    [Fact]
    public async Task Failure_IsFailedWithTheError_AndRecordsAFailedRow()
    {
        _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .ThrowsAsync(new HttpRequestException("connection reset"));

        var result = await Sut().ResendAsync(Recipient, "SubmissionConfirmed", StoredValues);

        Assert.Equal(EmailLogOutcome.Failed, result.Outcome);
        Assert.Equal("connection reset", result.Detail);
        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.Failed, row.Outcome);
        Assert.Equal("connection reset", row.OutcomeDetail);
    }

    [Fact]
    public async Task RejectedKey_IsFailedWithoutTheExceptionText()
    {
        _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .ThrowsAsync(new AggregateException(
                new global::Notify.Exceptions.NotifyAuthException("Invalid secret or serviceId")));

        var result = await Sut().ResendAsync(Recipient, "SubmissionConfirmed", StoredValues);

        Assert.Equal(EmailLogOutcome.Failed, result.Outcome);
        Assert.Equal("GOV.UK Notify rejected the API key.", result.Detail);
    }
}
