using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Infrastructure.Notify;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

// Resending one row of the email log: each kind of email goes back out through the sender that
// owns it (which records the attempt as a new row), and the original row is then marked as resent
// whatever happened. Any row can be resent, as often as needed.
public sealed class EmailLogResenderTests
{
    private const string ResentBy = "admin@education.gov.uk";
    private static readonly DateTime ClaimedAt = new(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc);

    private readonly IEmailLog _log = Substitute.For<IEmailLog>();
    private readonly INotificationMailer _mailer = Substitute.For<INotificationMailer>();
    private readonly INotifyService _journey = Substitute.For<INotifyService>();
    private readonly IEmailResendGuard _guard = Substitute.For<IEmailResendGuard>();
    private readonly IEmailLinkRenewer _links = Substitute.For<IEmailLinkRenewer>();
    private readonly EmailLogResender _sut;

    public EmailLogResenderTests()
    {
        _sut = new EmailLogResender(_log, _mailer, _journey, _guard, _links);
        // NSubstitute answers a string with "", which would read as a refusal.
        _guard.RefuseAsync(Arg.Any<EmailLogEntryView>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);
        _links.RefuseAsync(Arg.Any<EmailLogEntryView>(), Arg.Any<CancellationToken>())
            .Returns((string?)null);
        _links.RenewAsync(Arg.Any<EmailLogEntryView>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<EmailLogEntryView>());
    }

    private EmailLogEntryView Stored(
        EmailLogSource source,
        string templateKey,
        IReadOnlyDictionary<string, string?> personalisation,
        EmailLogOutcome outcome = EmailLogOutcome.Failed,
        DateTime? resentAtUtc = null)
    {
        var entry = new EmailLogEntryView
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = DateTime.UtcNow,
            Source = source,
            TemplateKey = templateKey,
            Recipient = "alice@example.org",
            Subject = "Page changed",
            Personalisation = personalisation,
            ClientReference = "page-changed-42",
            UnsubscribeUrl = "https://cpd.example.gov.uk/unsubscribe/x",
            Outcome = outcome,
            ResentAtUtc = resentAtUtc
        };
        _log.GetAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        _log.TryClaimResendAsync(entry.Id, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ClaimedAt);
        return entry;
    }

    private EmailLogEntryView StoredGeneric(EmailLogOutcome outcome = EmailLogOutcome.Failed, DateTime? resentAtUtc = null) =>
        Stored(EmailLogSource.Module, NotificationMailer.GenericTemplateKey,
            new Dictionary<string, string?> { ["subject"] = "Page changed", ["body"] = "Body text" },
            outcome, resentAtUtc);

    private void MailerReturns(NotifySendOutcome outcome) =>
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(outcome);

    // --- The guard and the claim ---

    [Fact]
    public async Task AGuardRefusal_IsNotResendable_WithTheReason_AndSendsNothing_AndReleasesTheClaim()
    {
        var entry = StoredGeneric();
        _guard.RefuseAsync(entry, Arg.Any<CancellationToken>())
            .Returns("This address is suppressed, so nothing can be sent to it.");

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.Equal("This address is suppressed, so nothing can be sent to it.", result.Detail);
        Assert.Empty(_mailer.ReceivedCalls());
        await _log.Received(1).ReleaseResendClaimAsync(
            entry.Id, ResentBy, ClaimedAt, entry.ResentAtUtc, entry.ResentBy, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AGuardRefusal_OnARowResentBefore_ReleasesBackToTheEarlierResend()
    {
        var earlierAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var entry = StoredGeneric(resentAtUtc: earlierAt) with { ResentBy = "earlier@education.gov.uk" };
        _log.GetAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        _guard.RefuseAsync(entry, Arg.Any<CancellationToken>())
            .Returns("This address is suppressed, so nothing can be sent to it.");

        await _sut.ResendAsync(entry.Id, ResentBy);

        await _log.Received(1).ReleaseResendClaimAsync(
            entry.Id, ResentBy, ClaimedAt, earlierAt, "earlier@education.gov.uk", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ALostClaim_SpendsNoAllowance_AndReleasesNothing()
    {
        var entry = StoredGeneric();
        _log.TryClaimResendAsync(entry.Id, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((DateTime?)null);

        await _sut.ResendAsync(entry.Id, ResentBy);

        await _guard.DidNotReceiveWithAnyArgs().RefuseAsync(default!, default);
        await _log.DidNotReceiveWithAnyArgs().ReleaseResendClaimAsync(default, default!, default, default, default, default);
    }

    [Fact]
    public async Task TheClaim_IsTakenBeforeTheGuardSpendsAllowance()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "m" });

        await _sut.ResendAsync(entry.Id, ResentBy);

        Received.InOrder(() =>
        {
            _log.TryClaimResendAsync(entry.Id, ResentBy, Arg.Any<CancellationToken>());
            _guard.RefuseAsync(entry, Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task WhenLinkRenewalReturnsNull_NothingIsSent_AndTheClaimIsReleased()
    {
        var entry = StoredGeneric();
        _links.RenewAsync(entry, Arg.Any<CancellationToken>()).Returns((EmailLogEntryView?)null);

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.Empty(_mailer.ReceivedCalls());
        await _log.Received(1).ReleaseResendClaimAsync(
            entry.Id, ResentBy, ClaimedAt, entry.ResentAtUtc, entry.ResentBy, Arg.Any<CancellationToken>());
    }

    // The renewer can return a row that no sender can rebuild, although the stored row passed the
    // same check. Nothing is sent, the claim is given back, and the fresh links are revoked.
    [Fact]
    public async Task ARenewedRowThatCannotBeRebuilt_SendsNothing_ReleasesTheClaim_AndRevokesTheFreshLinks()
    {
        var entry = StoredGeneric();
        var renewed = entry with
        {
            Personalisation = new Dictionary<string, string?> { ["subject"] = "Page changed" }
        };
        _links.RenewAsync(entry, Arg.Any<CancellationToken>()).Returns(renewed);

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.Equal("The log does not hold enough of this email to send it again.", result.Detail);
        Assert.Empty(_mailer.ReceivedCalls());
        await _log.Received(1).ReleaseResendClaimAsync(
            entry.Id, ResentBy, ClaimedAt, entry.ResentAtUtc, entry.ResentBy, Arg.Any<CancellationToken>());
        await _links.Received(1).RevokeUnsentAsync(entry, renewed, Arg.Any<CancellationToken>());
        await _links.DidNotReceiveWithAnyArgs().RecordResendOutcomeAsync(default!, default, default);
    }

    // The mailer catches a failure of the Notify call itself, so an exception that reaches the
    // resender came before anything was sent: the template, the channel or the database. The fresh
    // links are revoked and the claim is given back, so no cooldown sticks and no live token waits
    // in an email that never went.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASendThatThrows_ReleasesTheClaim_RevokesTheFreshLinks_AndSaysNothingWasSent(bool cancelled)
    {
        var entry = StoredGeneric();
        using var cts = new CancellationTokenSource();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns<NotifySendOutcome>(_ =>
            {
                if (!cancelled) throw new InvalidOperationException("settings could not be read");
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });

        if (cancelled)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sut.ResendAsync(entry.Id, ResentBy, cts.Token));
        }
        else
        {
            var result = await _sut.ResendAsync(entry.Id, ResentBy, cts.Token);
            Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
            Assert.Equal("This email could not be sent. Nothing was sent. Try again later.", result.Detail);
        }

        await _log.Received(1).ReleaseResendClaimAsync(
            entry.Id, ResentBy, ClaimedAt, entry.ResentAtUtc, entry.ResentBy, Arg.Any<CancellationToken>());
        await _links.Received(1).RevokeUnsentAsync(entry, entry, Arg.Any<CancellationToken>());
        await _links.DidNotReceiveWithAnyArgs().RecordResendOutcomeAsync(default!, default, default);
    }

    // A renewer that left a link masked may still have made the others. They are revoked too.
    [Fact]
    public async Task ARenewedRowThatStillHoldsAMaskedLink_RevokesTheFreshLinks()
    {
        var entry = StoredGeneric();
        var renewed = entry with
        {
            Personalisation = new Dictionary<string, string?>
            {
                ["subject"] = "Page changed", ["body"] = "https://x.test/notifications/confirm/[redacted]"
            }
        };
        _links.RenewAsync(entry, Arg.Any<CancellationToken>()).Returns(renewed);

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        await _links.Received(1).RevokeUnsentAsync(entry, renewed, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AHappyPath_KeepsTheClaim()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "m" });

        await _sut.ResendAsync(entry.Id, ResentBy);

        await _log.DidNotReceiveWithAnyArgs().ReleaseResendClaimAsync(default, default!, default, default, default, default);
    }

    // --- The test-send allowance ---

    // The guard takes the admin's test-send allowance. A path that then sends nothing gives it back,
    // so a renewer fault or an outage does not use up the limits with no email sent.
    [Theory]
    [InlineData("renewal-null")]
    [InlineData("masked")]
    [InlineData("cannot-rebuild")]
    [InlineData("throws")]
    public async Task APathThatSendsNothing_AfterTheGuard_GivesBackTheAllowance(string path)
    {
        var entry = StoredGeneric();
        switch (path)
        {
            case "renewal-null":
                _links.RenewAsync(entry, Arg.Any<CancellationToken>()).Returns((EmailLogEntryView?)null);
                break;
            case "masked":
                _links.RenewAsync(entry, Arg.Any<CancellationToken>())
                    .Returns(entry with { UnsubscribeUrl = "/notifications/unsubscribe/" + EmailLinkRedaction.Marker });
                break;
            case "cannot-rebuild":
                _links.RenewAsync(entry, Arg.Any<CancellationToken>())
                    .Returns(entry with { Personalisation = new Dictionary<string, string?> { ["subject"] = "s" } });
                break;
            default:
                _mailer.SendRenderedAsync(
                        Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                        Arg.Any<CancellationToken>())
                    .Returns<NotifySendOutcome>(_ => throw new InvalidOperationException("settings could not be read"));
                break;
        }

        await _sut.ResendAsync(entry.Id, ResentBy);

        await _guard.Received(1).GiveBackAsync(entry);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAttemptThatReachedNotify_KeepsTheAllowance_SentOrFailed(bool succeeded)
    {
        var entry = StoredGeneric();
        MailerReturns(succeeded
            ? new NotifySendOutcome { Succeeded = true, MessageId = "m" }
            : new NotifySendOutcome { Succeeded = false, Error = "Notify said no" });

        await _sut.ResendAsync(entry.Id, ResentBy);

        await _guard.DidNotReceiveWithAnyArgs().GiveBackAsync(default!);
    }

    // Sending is off or the channel is a fake: the mailer answers Mocked, and nothing leaves the
    // service. The allowance limits real mail, so it comes back. The claim stays: the attempt has a
    // log row of its own, and the original row says it was resent and links to it.
    [Fact]
    public async Task AMockedSend_GivesBackTheAllowance_ButKeepsTheClaim()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, Mocked = true, MockReason = NotifyMockReason.SendingOff });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotSent, result.Status);
        await _guard.Received(1).GiveBackAsync(entry);
        await _log.DidNotReceiveWithAnyArgs().ReleaseResendClaimAsync(default, default!, default, default, default, default);
    }

    [Fact]
    public async Task AGuardRefusal_HasNoAllowanceToGiveBack()
    {
        var entry = StoredGeneric();
        _guard.RefuseAsync(entry, Arg.Any<CancellationToken>()).Returns("Suppressed.");

        await _sut.ResendAsync(entry.Id, ResentBy);

        await _guard.DidNotReceiveWithAnyArgs().GiveBackAsync(default!);
    }

    // Each clean-up step runs on its own. The likely cause of a throw is the database, so the first
    // step can fail too. The claim and the allowance must still come back, and the result says that
    // nothing was sent.
    [Fact]
    public async Task WhenRevokingTheLinksFails_TheClaimAndTheAllowanceStillComeBack()
    {
        var entry = StoredGeneric();
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns<NotifySendOutcome>(_ => throw new InvalidOperationException("database down"));
        _links.RevokeUnsentAsync(Arg.Any<EmailLogEntryView>(), Arg.Any<EmailLogEntryView>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("database down")));

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        await _log.Received(1).ReleaseResendClaimAsync(
            entry.Id, ResentBy, ClaimedAt, entry.ResentAtUtc, entry.ResentBy, Arg.Any<CancellationToken>());
        await _guard.Received(1).GiveBackAsync(entry);
    }

    // The claim lasts a minute. An exception before anything is sent must give it back, or the
    // admin is told "resent a moment ago" for an email that never went.
    [Fact]
    public async Task WhenTheGuardThrows_TheClaimIsGivenBack_AndNothingIsSent()
    {
        var entry = StoredGeneric();
        _guard.RefuseAsync(entry, Arg.Any<CancellationToken>())
            .Returns<string?>(_ => throw new InvalidOperationException("database down"));

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        await _log.Received(1).ReleaseResendClaimAsync(
            entry.Id, ResentBy, ClaimedAt, entry.ResentAtUtc, entry.ResentBy, CancellationToken.None);
        await _mailer.DidNotReceiveWithAnyArgs().SendRenderedAsync(default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task WhenTheRenewerThrows_TheClaimAndTheAllowanceAreGivenBack()
    {
        var entry = StoredGeneric();
        _links.RenewAsync(entry, Arg.Any<CancellationToken>())
            .Returns<EmailLogEntryView?>(_ => throw new InvalidOperationException("database down"));

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        await _log.Received(1).ReleaseResendClaimAsync(
            entry.Id, ResentBy, ClaimedAt, entry.ResentAtUtc, entry.ResentBy, CancellationToken.None);
        await _guard.Received(1).GiveBackAsync(entry);
    }

    [Fact]
    public async Task WhenTheRequestIsCancelledInTheGuard_TheClaimIsGivenBack_AndTheCancellationRethrown()
    {
        var entry = StoredGeneric();
        _guard.RefuseAsync(entry, Arg.Any<CancellationToken>())
            .Returns<string?>(_ => throw new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => _sut.ResendAsync(entry.Id, ResentBy));

        await _log.Received(1).ReleaseResendClaimAsync(
            entry.Id, ResentBy, ClaimedAt, entry.ResentAtUtc, entry.ResentBy, CancellationToken.None);
    }

    [Fact]
    public async Task AGuardRefusal_GivesTheClaimBack_EvenWhenTheRequestIsCancelled()
    {
        var entry = StoredGeneric();
        using var cts = new CancellationTokenSource();
        _guard.RefuseAsync(entry, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            cts.Cancel();
            return "This address is suppressed, so nothing can be sent to it.";
        });

        await _sut.ResendAsync(entry.Id, ResentBy, cts.Token);

        await _log.Received(1).ReleaseResendClaimAsync(
            entry.Id, ResentBy, ClaimedAt, entry.ResentAtUtc, entry.ResentBy, CancellationToken.None);
    }

    // --- A send's failed row ---

    [Fact]
    public async Task AResendThatWent_TakesOverTheSendsFailedRow()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "new-message" });

        await _sut.ResendAsync(entry.Id, ResentBy);

        await _guard.Received(1).RecordResentAsync(entry, "new-message", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheOutcome_IsRecordedOnTheFreshLinks_SentOrFailed()
    {
        var sent = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "m" });
        await _sut.ResendAsync(sent.Id, ResentBy);
        await _links.Received(1).RecordResendOutcomeAsync(sent, EmailLogOutcome.Sent, Arg.Any<CancellationToken>());

        var failed = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = false });
        await _sut.ResendAsync(failed.Id, ResentBy);
        await _links.Received(1).RecordResendOutcomeAsync(failed, EmailLogOutcome.Failed, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AResendThatFailedOrWasMocked_LeavesTheSendsRowAlone()
    {
        var failed = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = false });
        await _sut.ResendAsync(failed.Id, ResentBy);

        var mocked = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, Mocked = true, MessageId = "fake" });
        await _sut.ResendAsync(mocked.Id, ResentBy);

        await _guard.DidNotReceiveWithAnyArgs().RecordResentAsync(default!, default!, default);
    }

    [Fact]
    public async Task WhenTheSendsRowCannotBeMarked_TheResendStillReportsSent()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "new-message" });
        _guard.RecordResentAsync(entry, "new-message", Arg.Any<CancellationToken>())
            .Returns<bool>(_ => throw new InvalidOperationException("database down"));

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Sent, result.Status);
    }

    // The two records go in separate try blocks: an outcome record that throws must not stop the
    // send's failed row being taken over, or "Retry failed" delivers the email a second time.
    [Fact]
    public async Task WhenTheOutcomeCannotBeRecorded_TheSendsFailedRowIsStillTakenOver()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "new-message" });
        _links.RecordResendOutcomeAsync(Arg.Any<EmailLogEntryView>(), Arg.Any<EmailLogOutcome>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("database down"));

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Sent, result.Status);
        await _guard.Received(1).RecordResentAsync(entry, "new-message", Arg.Any<CancellationToken>());
    }

    // A timeout or a 5xx may have reached Notify, so the failed row keeps the send's reference and
    // "Retry failed" asks Notify before it sends. A 4xx did not go, so the row stays as it is.
    [Fact]
    public async Task AFailedResendThatMayHaveGone_MarksTheSendsRowAsUncertain()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = false, Error = "timeout" });

        await _sut.ResendAsync(entry.Id, ResentBy);

        await _guard.Received(1).RecordMayHaveGoneAsync(entry, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AFailedResendThatNotifyRefused_LeavesTheSendsRowAlone()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = false, NotSent = true, Error = "bad request" });

        await _sut.ResendAsync(entry.Id, ResentBy);

        await _guard.DidNotReceiveWithAnyArgs().RecordMayHaveGoneAsync(default!, default);
    }

    [Fact]
    public async Task WhenTheUncertainRowCannotBeMarked_TheResendStillReportsTheFailure()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = false, Error = "timeout" });
        _guard.RecordMayHaveGoneAsync(entry, Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new InvalidOperationException("database down"));

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Failed, result.Status);
    }

    // A resend that went but did not take over the send's failed row can be sent again by "Retry
    // failed". The log names the entry and the send, with no address or token, so it can be traced.
    private sealed class CapturingLogger : ILogger<EmailLogResender>
    {
        public List<(LogLevel Level, string Message)> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add((logLevel, formatter(state, exception)));
    }

    private (EmailLogResender Sut, CapturingLogger Logger) SutWithLogger()
    {
        var logger = new CapturingLogger();
        return (new EmailLogResender(_log, _mailer, _journey, _guard, _links, logger), logger);
    }

    [Fact]
    public async Task WhenNoFailedRowTakesTheResendOver_AWarningNamesTheEntryAndTheSend()
    {
        var entry = StoredGeneric() with { ClientReference = "0b1c2d3e-0000-4000-8000-000000000001" };
        _log.GetAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "new-message" });
        _guard.RecordResentAsync(entry, "new-message", Arg.Any<CancellationToken>()).Returns(false);
        var (sut, logger) = SutWithLogger();

        var result = await sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Sent, result.Status);
        var warning = Assert.Single(logger.Lines, l => l.Level == LogLevel.Warning);
        Assert.Contains(entry.Id.ToString(), warning.Message);
        Assert.Contains("0b1c2d3e-0000-4000-8000-000000000001", warning.Message);
        Assert.DoesNotContain("alice@example.org", warning.Message);
    }

    [Fact]
    public async Task WhenTheTakeOverThrows_AWarningNamesTheEntryAndTheSend_AndTheResultIsStillSent()
    {
        var entry = StoredGeneric() with { ClientReference = "0b1c2d3e-0000-4000-8000-000000000002" };
        _log.GetAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "new-message" });
        _guard.RecordResentAsync(entry, "new-message", Arg.Any<CancellationToken>())
            .Returns<bool>(_ => throw new InvalidOperationException("database down for alice@example.org"));
        var (sut, logger) = SutWithLogger();

        var result = await sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Sent, result.Status);
        var warning = Assert.Single(logger.Lines, l => l.Level == LogLevel.Warning);
        Assert.Contains(entry.Id.ToString(), warning.Message);
        Assert.Contains("0b1c2d3e-0000-4000-8000-000000000002", warning.Message);
        Assert.DoesNotContain("alice@example.org", warning.Message);
    }

    // --- Fresh links: the log keeps no live token ---

    private const string MaskedBody = "[Stop](https://x.test/notifications/unsubscribe/[redacted])";

    [Fact]
    public async Task ALinkRefusal_IsNotResendable_WithTheReason_AndNothingIsCheckedClaimedOrSent()
    {
        var entry = StoredGeneric();
        _links.RefuseAsync(entry, Arg.Any<CancellationToken>())
            .Returns("The sign-up no longer exists. The person can sign up again.");

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.Contains("sign up again", result.Detail);
        Assert.Empty(_mailer.ReceivedCalls());
        await _guard.DidNotReceiveWithAnyArgs().RefuseAsync(default!, default);
        await _log.DidNotReceiveWithAnyArgs().TryClaimResendAsync(default, default!, default);
        await _links.DidNotReceiveWithAnyArgs().RenewAsync(default!, default);
    }

    [Fact]
    public async Task TheRenewedRow_IsWhatGoesOut_WithItsFreshLinks()
    {
        var entry = Stored(EmailLogSource.Module, NotificationMailer.GenericTemplateKey,
            new Dictionary<string, string?> { ["subject"] = "Page changed", ["body"] = MaskedBody });
        var renewed = entry with
        {
            Personalisation = new Dictionary<string, string?>
            {
                ["subject"] = "Page changed", ["body"] = "[Stop](https://x.test/notifications/unsubscribe/FRESH)"
            },
            UnsubscribeUrl = "https://x.test/notifications/unsubscribe/FRESH"
        };
        _links.RenewAsync(entry, Arg.Any<CancellationToken>()).Returns(renewed);
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "m" });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Sent, result.Status);
        await _mailer.Received(1).SendRenderedAsync(
            entry.Recipient, "Page changed", "[Stop](https://x.test/notifications/unsubscribe/FRESH)",
            "https://x.test/notifications/unsubscribe/FRESH", entry.ClientReference, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ARenewalThatFailsAfterTheClaim_SendsNothing()
    {
        var entry = StoredGeneric();
        _links.RenewAsync(entry, Arg.Any<CancellationToken>()).Returns((EmailLogEntryView?)null);

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Detail));
        Assert.Empty(_mailer.ReceivedCalls());
        Assert.Empty(_journey.ReceivedCalls());
    }

    public static TheoryData<EmailLogSource, string, string, string?> MaskedRows => new()
    {
        { EmailLogSource.Module, NotificationMailer.GenericTemplateKey, "body", null },
        { EmailLogSource.Module, NotificationMailer.GenericTemplateKey, "subject", null },
        { EmailLogSource.Module, NotificationMailer.GenericTemplateKey, "none", "https://x.test/notifications/unsubscribe/[redacted]" },
        { EmailLogSource.Module, NotificationMailer.ListSignupConfirmationTemplateKey, "confirm url", null },
        { EmailLogSource.Module, NotificationMailer.PageFollowConfirmationTemplateKey, "ConfirmUrl", null },
        { EmailLogSource.Module, NotificationMailer.PageFollowWelcomeTemplateKey, "UnsubscribeUrl", null },
        { EmailLogSource.Journey, "SomeJourneyEmail", "link", null }
    };

    // The last check before a send: whatever the renewer returned, a masked link never goes out.
    [Theory]
    [MemberData(nameof(MaskedRows))]
    public async Task ARowThatStillHoldsAMaskedLink_IsNeverSent(
        EmailLogSource source, string templateKey, string maskedKey, string? unsubscribeUrl)
    {
        var values = new Dictionary<string, string?> { ["subject"] = "Page changed", ["body"] = "Body text" };
        values[maskedKey] = "https://x.test/notifications/confirm/[redacted]";
        var entry = Stored(source, templateKey, values) with { UnsubscribeUrl = unsubscribeUrl };
        _log.GetAsync(entry.Id, Arg.Any<CancellationToken>()).Returns(entry);

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.Empty(_mailer.ReceivedCalls());
        Assert.Empty(_journey.ReceivedCalls());
    }

    [Fact]
    public async Task ALostClaim_SendsNothing()
    {
        var entry = StoredGeneric();
        _log.TryClaimResendAsync(entry.Id, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((DateTime?)null);

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.Contains("a moment ago", result.Detail);
        Assert.Empty(_mailer.ReceivedCalls());
    }

    [Fact]
    public async Task TheClaim_IsTakenBeforeTheSend()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "m" });

        await _sut.ResendAsync(entry.Id, ResentBy);

        Received.InOrder(() =>
        {
            _log.TryClaimResendAsync(entry.Id, ResentBy, Arg.Any<CancellationToken>());
            _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task ARowThatCannotBeRebuilt_IsNeitherCheckedNorClaimed()
    {
        var entry = Stored(EmailLogSource.Module, NotificationMailer.GenericTemplateKey,
            new Dictionary<string, string?> { ["subject"] = "No body" });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.Empty(_guard.ReceivedCalls());
        await _log.DidNotReceiveWithAnyArgs().TryClaimResendAsync(default, default!, default);
    }

    // --- Which rows can be resent ---

    [Fact]
    public async Task NoSuchRow_IsNotFound_AndSendsNothing()
    {
        var result = await _sut.ResendAsync(Guid.NewGuid(), ResentBy);

        Assert.Equal(EmailLogResendStatus.NotFound, result.Status);
        Assert.Empty(_mailer.ReceivedCalls());
        Assert.Empty(_journey.ReceivedCalls());
    }

    [Fact]
    public async Task ASentRow_CanBeResent()
    {
        var entry = StoredGeneric(EmailLogOutcome.Sent);
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "message-2" });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Sent, result.Status);
        await _mailer.Received(1).SendRenderedAsync(
            "alice@example.org", "Page changed", "Body text",
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await _log.Received(1).TryClaimResendAsync(entry.Id, ResentBy, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnAlreadyResentRow_CanBeResentAgain()
    {
        var entry = StoredGeneric(EmailLogOutcome.NotSent, resentAtUtc: DateTime.UtcNow.AddMinutes(-5));
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "message-3" });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Sent, result.Status);
        await _log.Received(1).TryClaimResendAsync(entry.Id, ResentBy, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheAttempt_RunsInsideTheResendScope_AndTheScopeEndsAfterwards()
    {
        var entry = StoredGeneric();
        Guid? seenInside = null;
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seenInside = EmailLogResendScope.Current;
                return new NotifySendOutcome { Succeeded = true, MessageId = "m" };
            });

        await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(entry.Id, seenInside);
        Assert.Null(EmailLogResendScope.Current);
    }

    [Fact]
    public void ResendScope_NestsAndRestoresThePreviousValue()
    {
        var outer = Guid.NewGuid();
        var inner = Guid.NewGuid();

        using (EmailLogResendScope.Begin(outer))
        {
            using (EmailLogResendScope.Begin(inner))
            {
                Assert.Equal(inner, EmailLogResendScope.Current);
            }
            Assert.Equal(outer, EmailLogResendScope.Current);
        }

        Assert.Null(EmailLogResendScope.Current);
    }

    [Fact]
    public async Task AModuleRowOfAnUnknownKind_IsNotResendable()
    {
        var entry = Stored(EmailLogSource.Module, "SomethingElse", new Dictionary<string, string?>());

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.Empty(_mailer.ReceivedCalls());
        await _log.DidNotReceiveWithAnyArgs().TryClaimResendAsync(default, default!, default);
    }

    // --- The generic template ---

    [Fact]
    public async Task Generic_GoesBackThroughTheMailerWithTheStoredWords()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, MessageId = "message-1" });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        await _mailer.Received(1).SendRenderedAsync(
            "alice@example.org", "Page changed", "Body text",
            "https://cpd.example.gov.uk/unsubscribe/x", "page-changed-42", Arg.Any<CancellationToken>());
        Assert.Equal(EmailLogResendStatus.Sent, result.Status);
        Assert.Equal("message-1", result.NotifyMessageId);
    }

    [Fact]
    public async Task Generic_MockedSend_IsNotSentWithTheReasonInWords()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome
        {
            Succeeded = true, MessageId = "fake", Mocked = true, MockReason = NotifyMockReason.NoKey
        });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotSent, result.Status);
        Assert.Equal(NotifyMockReasonSentence.For(NotifyMockReason.NoKey), result.Detail);
        Assert.Null(result.NotifyMessageId);
    }

    [Fact]
    public async Task Generic_MockedSendWithNoReason_StillSaysWhy()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true, Mocked = true });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotSent, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Detail));
    }

    [Fact]
    public async Task Generic_FailedSend_IsFailedWithTheError()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = false, Error = "Status code 400: BadRequestError" });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Failed, result.Status);
        Assert.Equal("Status code 400: BadRequestError", result.Detail);
    }

    [Fact]
    public async Task Generic_RefusedByNotify_SaysWhyInWords()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome
        {
            Succeeded = false,
            Error = "Status code 400. Error: {\"errors\":[{\"error\":\"BadRequestError\",\"message\":\"Can\u2019t send to this recipient using a team-only API key\"}],\"status_code\":400} , Exception: Status code 400."
        });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Failed, result.Status);
        Assert.StartsWith("GOV.UK Notify will not send to this address with a team-only API key.", result.Detail);
    }

    [Fact]
    public async Task Generic_WithNoStoredBody_IsNotResendable()
    {
        var entry = Stored(EmailLogSource.Module, NotificationMailer.GenericTemplateKey,
            new Dictionary<string, string?> { ["subject"] = "Page changed" });

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.Empty(_mailer.ReceivedCalls());
    }

    // --- The list confirmation fallback ---

    [Fact]
    public async Task ListConfirmation_GoesBackThroughTheMailerWithTheStoredValues()
    {
        var values = new Dictionary<string, string?>
        {
            ["list name"] = "Weekly digest", ["confirm url"] = "https://cpd.example.gov.uk/confirm/abc"
        };
        var entry = Stored(EmailLogSource.Module, NotificationMailer.ListSignupConfirmationTemplateKey, values,
            EmailLogOutcome.NotSent);
        _mailer.ResendListConfirmationAsync("alice@example.org", values, Arg.Any<CancellationToken>())
            .Returns(new EmailResendResult(EmailLogOutcome.Sent, null, "message-2"));

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Sent, result.Status);
        Assert.Equal("message-2", result.NotifyMessageId);
        await _log.Received(1).TryClaimResendAsync(entry.Id, ResentBy, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PageFollowConfirmation_GoesBackThroughTheMailerWithTheStoredValues()
    {
        var values = new Dictionary<string, string?>
        {
            ["PageTitle"] = "Check your data", ["ConfirmUrl"] = "https://cpd.example.gov.uk/notifications/confirm/abc"
        };
        var entry = Stored(EmailLogSource.Module, NotificationMailer.PageFollowConfirmationTemplateKey, values,
            EmailLogOutcome.NotSent);
        _mailer.ResendPageFollowConfirmationAsync("alice@example.org", values, Arg.Any<CancellationToken>())
            .Returns(new EmailResendResult(EmailLogOutcome.NotSent, "No page follow confirmation template is published."));

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotSent, result.Status);
        await _log.Received(1).TryClaimResendAsync(entry.Id, ResentBy, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PageFollowWelcome_GoesBackThroughTheMailerWithTheStoredValues()
    {
        var values = new Dictionary<string, string?>
        {
            ["PageTitle"] = "Check your data",
            ["PageUrl"] = "https://cpd.example.gov.uk/guidance/ks4",
            ["UnsubscribeUrl"] = "https://cpd.example.gov.uk/notifications/unsubscribe/abc"
        };
        var entry = Stored(EmailLogSource.Module, NotificationMailer.PageFollowWelcomeTemplateKey, values,
            EmailLogOutcome.NotSent);
        _mailer.ResendPageFollowWelcomeAsync("alice@example.org", values, Arg.Any<CancellationToken>())
            .Returns(new EmailResendResult(EmailLogOutcome.Sent, null, "message-9"));

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.Sent, result.Status);
        await _log.Received(1).TryClaimResendAsync(entry.Id, ResentBy, Arg.Any<CancellationToken>());
    }

    // --- Journey emails ---

    [Theory]
    [InlineData(EmailLogOutcome.Sent, EmailLogResendStatus.Sent)]
    [InlineData(EmailLogOutcome.NotSent, EmailLogResendStatus.NotSent)]
    [InlineData(EmailLogOutcome.Failed, EmailLogResendStatus.Failed)]
    public async Task Journey_GoesBackThroughTheJourneySender(EmailLogOutcome outcome, EmailLogResendStatus status)
    {
        var values = new Dictionary<string, string?> { ["ref number"] = "REF001" };
        var entry = Stored(EmailLogSource.Journey, "SubmissionConfirmed", values);
        _journey.ResendAsync("alice@example.org", "SubmissionConfirmed", values, Arg.Any<CancellationToken>())
            .Returns(new EmailResendResult(outcome, "detail", outcome == EmailLogOutcome.Sent ? "message-3" : null));

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(status, result.Status);
        Assert.Equal("detail", result.Detail);
        await _log.Received(1).TryClaimResendAsync(entry.Id, ResentBy, Arg.Any<CancellationToken>());
    }

    // The log keeps no pupil names, so it cannot rebuild a bulk confirmation's list. Sending it
    // anyway would fail at Notify on the missing placeholder, or go out without the list.
    [Fact]
    public async Task ABulkConfirmation_IsNotResendable_BecauseTheLogKeepsNoPupilNames()
    {
        var values = new Dictionary<string, string?> { ["ref number"] = "BULK01", ["number of requests"] = "2" };
        var entry = Stored(EmailLogSource.Journey, "BulkSubmissionConfirmed", values);

        var result = await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(EmailLogResendStatus.NotResendable, result.Status);
        Assert.Contains("pupil names", result.Detail);
        Assert.Empty(_journey.ReceivedCalls());
        await _log.DidNotReceive().TryClaimResendAsync(entry.Id, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // --- The original row ---

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task AfterAnyAttempt_TheOriginalIsMarkedResent(bool succeeded, bool mocked)
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = succeeded, Mocked = mocked, Error = succeeded ? null : "x" });

        await _sut.ResendAsync(entry.Id, ResentBy);

        await _log.Received(1).TryClaimResendAsync(entry.Id, ResentBy, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithNobodyNamed_TheOriginalIsStillMarkedResent()
    {
        var entry = StoredGeneric();
        MailerReturns(new NotifySendOutcome { Succeeded = true });

        await _sut.ResendAsync(entry.Id, resentBy: null);

        await _log.Received(1).TryClaimResendAsync(
            entry.Id, Arg.Is<string>(s => !string.IsNullOrWhiteSpace(s)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AResend_IsStampedAsSentByWhoeverResentIt()
    {
        var entry = StoredGeneric();
        string? seenInside = null;
        _mailer.SendRenderedAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seenInside = EmailLogSentByScope.Current;
                return new NotifySendOutcome { Succeeded = true, MessageId = "m" };
            });

        await _sut.ResendAsync(entry.Id, ResentBy);

        Assert.Equal(ResentBy, seenInside);
        Assert.Null(EmailLogSentByScope.Current);
    }
}
