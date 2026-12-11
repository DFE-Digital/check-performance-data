using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.Extensions.Logging;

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
    TimeProvider clock,
    ILogger<TestEmailService> logger) : ITestEmailService
{
    private const string AuditEntityType = "NotifyTestEmail";
    private const string AuditAction = "SendTest";
    private const string ClientReference = "admin-test-email";
    private const int AuditSubjectMaxLength = 200;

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

        var masked = RecipientMask.Mask(normalised);

        // A bounced or blocked address is never mailed again, test sends included.
        if (await AddressSuppression.IsSuppressedAsync(dbContext, normalised, cancellationToken))
        {
            return new TestEmailSendResult { Status = TestEmailStatus.Suppressed, MaskedRecipient = masked };
        }

        var hash = await hasher.HashAsync(normalised, cancellationToken);

        var subject = TestEmailComposer.SubjectPrefix + request.Subject;
        var body = TestEmailComposer.ComposePlain(
            sender.DisplayName ?? string.Empty, clock.GetUtcNow().UtcDateTime, request.Body);

        NotifySendOutcome outcome;
        using (EmailLogSentByScope.Begin(sender.SentBy))
        {
            outcome = await mailer.SendRenderedAsync(
                normalised, subject, body, unsubscribeUrl: null, ClientReference, cancellationToken);
        }

        TestEmailStatus status;
        NotifyMockReason? mockReason = null;
        if (outcome.Mocked && outcome.Succeeded)
        {
            status = TestEmailStatus.Logged;
            mockReason = outcome.MockReason;
        }
        else if (outcome.Succeeded)
        {
            status = TestEmailStatus.Sent;
        }
        else if (outcome.Error is not null &&
                 (outcome.Error.Contains("trial mode", StringComparison.OrdinalIgnoreCase) ||
                  outcome.Error.Contains("team-only", StringComparison.OrdinalIgnoreCase)))
        {
            status = TestEmailStatus.NotOnGuestList;
        }
        else
        {
            status = TestEmailStatus.SendFailed;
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
