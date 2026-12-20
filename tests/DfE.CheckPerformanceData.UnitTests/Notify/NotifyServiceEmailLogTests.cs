using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Polly;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Every journey email leaves exactly one row in the email log per recipient, with its final
// outcome, including on hosts where journey mail is only written to the application log.
public sealed class NotifyServiceEmailLogTests
{
    private const string Deadline = "28 February 2025";
    private static readonly EmailSubstitutions Substitutions = new("KS4 June", "Pupil", "");

    private readonly INotifyEmailClient _client = Substitute.For<INotifyEmailClient>();
    private readonly ILogger<NotifyService> _logger = Substitute.For<ILogger<NotifyService>>();
    private readonly IEmailLog _log = Substitute.For<IEmailLog>();
    private readonly List<EmailLogRecord> _rows = [];

    private static NotifySettings Settings(string submissionTemplateId = "sub-template") => new()
    {
        ApiKey = "key",
        SubmissionNotificationTemplateId = submissionTemplateId,
        BulkSubmissionNotificationTemplateId = "bulk-template",
        PupilDataCheckConfirmTemplateId = "confirm-template",
        PupilDataCheckWithdrawTemplateId = "withdraw-check-template",
        WithdrawNotificationTemplateId = "withdraw-template",
        ResultsEnquirySubmittedTemplateId = "enquiry-template",
        DlqThresholdTemplateId = "dlq-template"
    };

    public NotifyServiceEmailLogTests()
    {
        _log.RecordAsync(Arg.Do<EmailLogRecord>(r => _rows.Add(r)), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns(new NotifySendResult { Id = "message-1" });
    }

    private NotifyService Sut(
        NotifySettings? settings = null, JourneyNotifyMode? mode = null,
        Polly.ResiliencePipeline? pipeline = null, INotifyEmailClient? client = null) =>
        new(client ?? _client, Options.Create(settings ?? Settings()), _logger, _log, pipeline, mode);

    private Task SendSubmission(NotifyService sut, params string[] recipients) =>
        sut.SendNotificationsAsync("REF001", Deadline, recipients, NotificationType.SubmissionConfirmed, Substitutions);

    [Fact]
    public async Task Sent_RecordsOneRowPerRecipient_WithTheNotifyMessageId()
    {
        await SendSubmission(Sut(), "alice@school.edu", "bob@school.edu");

        Assert.Equal(2, _rows.Count);
        var row = _rows[0];
        Assert.Equal(EmailLogSource.Journey, row.Source);
        Assert.Equal("SubmissionConfirmed", row.TemplateKey);
        Assert.Equal("alice@school.edu", row.Recipient);
        Assert.Equal("Submission confirmed", row.Subject);
        Assert.Equal("sub-template", row.TemplateId);
        Assert.Equal("REF001", row.Personalisation["ref number"]);
        Assert.Equal(Deadline, row.Personalisation["deadline"]);
        Assert.Equal("KS4 June", row.Personalisation["ce name"]);
        Assert.Null(row.ClientReference);
        Assert.Null(row.UnsubscribeUrl);
        Assert.Equal(EmailLogOutcome.Sent, row.Outcome);
        Assert.Null(row.OutcomeDetail);
        Assert.Equal("message-1", row.NotifyMessageId);
        Assert.Equal("bob@school.edu", _rows[1].Recipient);
    }

    // Every admin with the email log grant can search and read its rows. The bulk confirmation
    // lists pupils by name, and those names are about children, not the recipient, so the email
    // goes out with them and the log keeps none.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABulkConfirmation_SendsThePupilNames_ButTheLogKeepsNone(bool fails)
    {
        if (fails)
        {
            _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
                .Returns<NotifySendResult>(_ => throw new HttpRequestException("Status code 500"));
        }

        var sent = new List<Dictionary<string, object>>();
        _client.When(c => c.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>()))
            .Do(ci => sent.Add(ci.Arg<Dictionary<string, object>>()));
        BulkSubmissionReference[] references =
        [
            new() { ReferenceNumber = "REF001", PupilName = "Ada Lovelace", RequestType = "Data change request" },
            new() { ReferenceNumber = "REF002", PupilName = "Alan Turing", RequestType = "Data change request" }
        ];

        await Sut().SendNotificationsAsync(
            "BULK01", Deadline, ["alice@school.edu"], NotificationType.BulkSubmissionConfirmed, Substitutions,
            references: references);

        Assert.Contains("Ada Lovelace", (string)sent[0]["references"]);
        var row = Assert.Single(_rows);
        Assert.DoesNotContain("references", row.Personalisation.Keys);
        Assert.DoesNotContain(row.Personalisation.Values,
            v => v is string text && (text.Contains("Ada Lovelace") || text.Contains("Alan Turing")));
        Assert.Equal("2", row.Personalisation["number of requests"]);
        Assert.Equal("BULK01", row.Personalisation["ref number"]);
    }

    // The log keeps only keys known to hold no personal data about anyone but the recipient. A key
    // added to an email later stays out of the log until someone decides it is safe there.
    [Fact]
    public void TheLog_KeepsOnlyTheKeysOnItsList()
    {
        var kept = NotifyService.ForTheLog(new Dictionary<string, object>
        {
            ["ref number"] = "REF001",
            ["references"] = "REF001 – Ada Lovelace – Data change request",
            ["some new key"] = "anything"
        });

        Assert.Equal(new[] { "ref number" }, kept.Keys);
    }

    [Theory]
    [InlineData(NotificationType.SubmissionConfirmed, "Submission confirmed")]
    [InlineData(NotificationType.BulkSubmissionConfirmed, "Bulk submission confirmed")]
    [InlineData(NotificationType.DataCheckConfirmed, "Data check confirmed")]
    [InlineData(NotificationType.AmendmentWithdrawn, "Amendment withdrawn")]
    [InlineData(NotificationType.DataCheckWithdrawn, "Data check withdrawn")]
    [InlineData(NotificationType.ResultsEnquirySubmitted, "Results enquiry submitted")]
    public async Task EachJourneyEmail_IsRecordedUnderItsTypeWithAReadableSubject(NotificationType type, string subject)
    {
        await Sut().SendNotificationsAsync("REF001", Deadline, ["alice@school.edu"], type, Substitutions);

        var row = Assert.Single(_rows);
        Assert.Equal(type.ToString(), row.TemplateKey);
        Assert.Equal(subject, row.Subject);
    }

    [Fact]
    public async Task Failed_RecordsTheErrorAndCarriesOnToTheNextRecipient()
    {
        _client.SendEmailAsync("alice@school.edu", Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .ThrowsAsync(new HttpRequestException("connection reset"));

        await SendSubmission(Sut(), "alice@school.edu", "bob@school.edu");

        Assert.Equal(2, _rows.Count);
        Assert.Equal(EmailLogOutcome.Failed, _rows[0].Outcome);
        Assert.Equal("connection reset", _rows[0].OutcomeDetail);
        Assert.Null(_rows[0].NotifyMessageId);
        Assert.Equal(EmailLogOutcome.Sent, _rows[1].Outcome);
    }

    [Fact]
    public async Task RejectedKey_RecordsFailedWithoutTheExceptionText()
    {
        _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .ThrowsAsync(new AggregateException(
                new global::Notify.Exceptions.NotifyAuthException("Invalid secret or serviceId")));

        await SendSubmission(Sut(), "alice@school.edu");

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.Failed, row.Outcome);
        Assert.Equal("GOV.UK Notify rejected the API key.", row.OutcomeDetail);
    }

    [Fact]
    public async Task Retries_RecordOneRowWithTheFinalOutcome_NotOnePerAttempt()
    {
        var calls = 0;
        _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .Returns<NotifySendResult>(_ =>
            {
                if (++calls <= 2) throw new HttpRequestException("transient");
                return new NotifySendResult { Id = "message-3" };
            });

        await SendSubmission(Sut(pipeline: RetryPipeline(2)), "alice@school.edu");

        Assert.Equal(3, calls);
        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.Sent, row.Outcome);
        Assert.Equal("message-3", row.NotifyMessageId);
    }

    [Fact]
    public async Task NoTemplateConfigured_RecordsNotSentForEveryRecipient_AndWarnsOnce()
    {
        await SendSubmission(Sut(Settings(submissionTemplateId: "")), "alice@school.edu", "bob@school.edu");

        Assert.Equal(2, _rows.Count);
        Assert.All(_rows, row =>
        {
            Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
            Assert.Contains("Notify:SubmissionNotificationTemplateId", row.OutcomeDetail);
            Assert.Null(row.TemplateId);
            Assert.Equal("REF001", row.Personalisation["ref number"]);
        });
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(default!, default!);
        _logger.Received(1).Log(
            LogLevel.Warning, Arg.Any<EventId>(), Arg.Any<object>(), Arg.Any<Exception?>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task Mocked_RecordsNotSentWithTheReason_AndNoMessageId()
    {
        await SendSubmission(Sut(mode: new JourneyNotifyMode(true, "Notify:UseFake is on.")), "alice@school.edu");

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Equal("Notify:UseFake is on.", row.OutcomeDetail);
        Assert.Null(row.NotifyMessageId);
        Assert.Equal("REF001", row.Personalisation["ref number"]);
    }

    // On a mocked host the email still goes to the console client, so a developer can see it in the
    // application log, even where no template id is configured.
    [Fact]
    public async Task Mocked_WithNoTemplateConfigured_StillWritesTheEmailToTheConsoleClient()
    {
        await SendSubmission(
            Sut(Settings(submissionTemplateId: ""), mode: new JourneyNotifyMode(true, "no key")),
            "alice@school.edu");

        await _client.Received(1).SendEmailAsync("alice@school.edu", Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Equal("no key", row.OutcomeDetail);
    }

    [Fact]
    public async Task Mocked_OverTheConsoleClient_NeverThrows()
    {
        var console = new DevConsoleNotifyEmailClient(NullLogger<DevConsoleNotifyEmailClient>.Instance);
        var sut = Sut(mode: new JourneyNotifyMode(true, "no key"), client: console);

        var ex = await Record.ExceptionAsync(async () =>
        {
            await SendSubmission(sut, "alice@school.edu");
            await sut.SendDlqThresholdEmailAsync("ops@school.edu", 10, 5);
        });

        Assert.Null(ex);
        Assert.Equal(2, _rows.Count);
    }

    [Fact]
    public async Task DlqAlert_IsRecorded()
    {
        await Sut().SendDlqThresholdEmailAsync("ops@school.edu", 10, 5);

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogSource.Journey, row.Source);
        Assert.Equal("DlqThreshold", row.TemplateKey);
        Assert.Equal("Dead-letter queue alert", row.Subject);
        Assert.Equal("dlq-template", row.TemplateId);
        Assert.Equal(10, row.Personalisation["dlq_depth"]);
        Assert.Equal(5, row.Personalisation["threshold"]);
        Assert.Equal(EmailLogOutcome.Sent, row.Outcome);
        Assert.Equal("message-1", row.NotifyMessageId);
    }

    [Fact]
    public async Task DlqAlert_Failed_IsRecorded()
    {
        _client.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Dictionary<string, object>>())
            .ThrowsAsync(new HttpRequestException("connection reset"));

        await Sut().SendDlqThresholdEmailAsync("ops@school.edu", 10, 5);

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.Failed, row.Outcome);
        Assert.Equal("connection reset", row.OutcomeDetail);
    }

    [Fact]
    public async Task DlqAlert_Mocked_ReportsNotAccepted()
    {
        var accepted = await Sut(mode: new JourneyNotifyMode(true, "no key"))
            .SendDlqThresholdEmailAsync("ops@school.edu", 10, 5);

        Assert.False(accepted);
    }

    [Fact]
    public async Task DlqAlert_Sent_ReportsAccepted() =>
        Assert.True(await Sut().SendDlqThresholdEmailAsync("ops@school.edu", 10, 5));

    [Fact]
    public async Task DlqAlert_WithNoTemplateId_IsNotSentAndIsRecordedAsNotSent()
    {
        var settings = Settings();
        settings.DlqThresholdTemplateId = "";

        var accepted = await Sut(settings).SendDlqThresholdEmailAsync("ops@school.edu", 10, 5);

        Assert.False(accepted);
        await _client.DidNotReceiveWithAnyArgs().SendEmailAsync(default!, default!, default);
        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Contains("DlqThresholdTemplateId", row.OutcomeDetail);
    }

    [Fact]
    public async Task DlqAlert_Mocked_IsRecordedAsNotSent()
    {
        await Sut(mode: new JourneyNotifyMode(true, "no key")).SendDlqThresholdEmailAsync("ops@school.edu", 10, 5);

        var row = Assert.Single(_rows);
        Assert.Equal(EmailLogOutcome.NotSent, row.Outcome);
        Assert.Equal("no key", row.OutcomeDetail);
    }

    [Fact]
    public async Task ALogThatThrows_NeverBreaksTheSends()
    {
        _log.RecordAsync(Arg.Any<EmailLogRecord>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("database down"));
        var sut = Sut();

        var ex = await Record.ExceptionAsync(async () =>
        {
            await SendSubmission(sut, "alice@school.edu", "bob@school.edu");
            await sut.SendDlqThresholdEmailAsync("ops@school.edu", 10, 5);
        });

        Assert.Null(ex);
        await _client.Received(2).SendEmailAsync(
            Arg.Is<string>(e => e.EndsWith("@school.edu") && !e.StartsWith("ops")),
            Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
        await _client.Received(1).SendEmailAsync("ops@school.edu", Arg.Any<string>(), Arg.Any<Dictionary<string, object>>());
    }

    private static Polly.ResiliencePipeline RetryPipeline(int maxRetries) =>
        new Polly.ResiliencePipelineBuilder()
            .AddRetry(new Polly.Retry.RetryStrategyOptions
            {
                MaxRetryAttempts = maxRetries,
                DelayGenerator = _ => ValueTask.FromResult<TimeSpan?>(TimeSpan.FromMilliseconds(1)),
                ShouldHandle = new Polly.PredicateBuilder().Handle<HttpRequestException>()
            })
            .Build();
}
