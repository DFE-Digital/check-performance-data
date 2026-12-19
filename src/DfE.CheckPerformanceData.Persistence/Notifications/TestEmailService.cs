using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Sends a plain test email typed into the admin area straight through INotificationMailer, the
// same interactive, immediate-answer choice TemplateTestSendService makes for template tests. A
// multi-address submission calls SendAsync once per address; which addresses are even attempted is
// decided upstream by TestSendRateLimits, shared with the template test send so the two forms
// cannot double their allowance between them.
public sealed class TestEmailService(
    IPortalDbContext dbContext,
    INotificationMailer mailer,
    IRecipientHasher hasher,
    INotifyRuntime runtime,
    NotificationHostEnvironment environment,
    TestSendBatchRunner batchRunner,
    IOptions<NotificationAbuseSettings> abuseOptions,
    TimeProvider clock,
    ILogger<TestEmailService> logger) : ITestEmailService
{
    private const string AuditEntityType = "NotifyTestEmail";
    private const string AuditAction = "SendTest";
    private const string ClientReference = "admin-test-email";
    private const int AuditSubjectMaxLength = 200;

    private const int SubjectMaxLength = 200;
    private const int BodyMaxLength = 5000;
    private const string SignedInMessage = "You must be signed in to send a test.";

    public async Task<TestEmailBatchResult> SendToAddressesAsync(
        string? to, string? subject, string? body, TemplateTestSender sender,
        CancellationToken cancellationToken = default)
    {
        // Refused before anything is parsed or counted, as the template batch does: a blank user id
        // would otherwise share one limiter key with every other anonymous caller.
        if (string.IsNullOrWhiteSpace(sender.UserId))
        {
            return new TestEmailBatchResult { ToError = SignedInMessage };
        }

        var maxRecipients = abuseOptions.Value.TestSendMaxRecipients;
        var recipients = RecipientList.Parse(to, maxRecipients);

        string? subjectError = null;
        if (string.IsNullOrWhiteSpace(subject))
        {
            subjectError = "Enter a subject";
        }
        else if (subject.Length > SubjectMaxLength)
        {
            subjectError = "Subject must be 200 characters or fewer";
        }

        string? bodyError = null;
        if (string.IsNullOrWhiteSpace(body))
        {
            bodyError = "Enter a body";
        }
        else if (body.Length > BodyMaxLength)
        {
            bodyError = "Body must be 5,000 characters or fewer";
        }

        var toError = recipients.ErrorMessage(maxRecipients);
        if (toError is not null || subjectError is not null || bodyError is not null)
        {
            return new TestEmailBatchResult { ToError = toError, SubjectError = subjectError, BodyError = bodyError };
        }

        var outcomes = await batchRunner.RunAsync(
            recipients.Addresses,
            sender.UserId,
            (address, ct) => SendNormalisedAsync(new TestEmailRequest(address, subject!, body!), address, sender, ct),
            (address, ct) => AnswerIfSuppressedAsync(new TestEmailRequest(address, subject!, body!), sender, address, ct),
            cancellationToken);

        return new TestEmailBatchResult { Outcomes = outcomes };
    }

    public async Task<TestEmailSendResult> SendAsync(
        TestEmailRequest request, TemplateTestSender sender, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sender.UserId))
        {
            return new TestEmailSendResult { Status = TestEmailStatus.NoIdentity };
        }

        if (!EmailAddressNormaliser.TryNormalise(request.To, out var normalised))
        {
            return new TestEmailSendResult { Status = TestEmailStatus.InvalidAddress };
        }

        return await AnswerIfSuppressedAsync(request, sender, normalised, cancellationToken)
            ?? await SendNormalisedAsync(request, normalised, sender, cancellationToken);
    }

    // A bounced or blocked address is never mailed again, test sends included. The batch runner
    // asks this before it takes any allowance, so a blocked address costs none.
    private async Task<TestEmailSendResult?> AnswerIfSuppressedAsync(
        TestEmailRequest request, TemplateTestSender sender, string normalised, CancellationToken cancellationToken)
    {
        if (!await AddressSuppression.IsSuppressedAsync(dbContext, normalised, cancellationToken))
            return null;

        var masked = RecipientMask.Mask(normalised);
        var hash = await hasher.HashAsync(normalised, cancellationToken);
        await AuditAsync(request, sender, hash, masked, TestEmailStatus.Suppressed, cancellationToken);
        return new TestEmailSendResult { Status = TestEmailStatus.Suppressed, MaskedRecipient = masked };
    }

    private async Task<TestEmailSendResult> SendNormalisedAsync(
        TestEmailRequest request, string normalised, TemplateTestSender sender, CancellationToken cancellationToken)
    {
        var masked = RecipientMask.Mask(normalised);
        var hash = await hasher.HashAsync(normalised, cancellationToken);

        var subject = TestEmailComposer.SubjectPrefix + request.Subject;
        var state = await runtime.GetStateAsync(cancellationToken);
        var body = TestEmailComposer.ComposePlain(
            sender.DisplayName ?? string.Empty, clock.GetUtcNow().UtcDateTime, request.Body,
            state.ServiceLabel, consoleFake: !state.IsLive);

        NotifySendOutcome outcome;
        using (EmailLogSentByScope.Begin(sender.SentBy))
        {
            outcome = await mailer.SendRenderedAsync(
                normalised, subject, body, unsubscribeUrl: null, ClientReference, cancellationToken);
        }

        var (classified, mockReason) = TemplateTestSendClassifier.Classify(outcome);
        var status = classified switch
        {
            TemplateTestSendStatus.Logged => TestEmailStatus.Logged,
            TemplateTestSendStatus.Sent => TestEmailStatus.Sent,
            TemplateTestSendStatus.NotOnGuestList => TestEmailStatus.NotOnGuestList,
            _ => TestEmailStatus.SendFailed
        };

        if (status == TestEmailStatus.SendFailed)
        {
            logger.LogWarning("Admin test email to a typed address failed: {Error}", SendErrorText.Redact(outcome.Error));
        }

        await AuditAsync(request, sender, hash, masked, status, cancellationToken);

        return new TestEmailSendResult { Status = status, MaskedRecipient = masked, MockReason = mockReason };
    }

    private async Task AuditAsync(
        TestEmailRequest request, TemplateTestSender sender, string hash, string masked, TestEmailStatus status,
        CancellationToken cancellationToken)
    {
        var state = await runtime.GetStateAsync(cancellationToken);
        var subject = request.Subject.Length > AuditSubjectMaxLength
            ? request.Subject[..AuditSubjectMaxLength]
            : request.Subject;

        var payload = JsonSerializer.Serialize(new
        {
            recipientHash = hash,
            recipientMasked = masked,
            subject,
            bodyLength = request.Body.Length,
            environment = environment.Name,
            serviceLabel = state.ServiceLabel,
            sentBy = sender.DisplayName,
            outcome = status.ToString()
        });

        dbContext.AuditEntries.Add(new AuditEntry
        {
            EntityType = AuditEntityType,
            EntityId = Guid.NewGuid().ToString(),
            Action = AuditAction,
            NewValues = payload,
            Timestamp = clock.GetUtcNow().UtcDateTime,
            UserId = sender.UserId
        });

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
