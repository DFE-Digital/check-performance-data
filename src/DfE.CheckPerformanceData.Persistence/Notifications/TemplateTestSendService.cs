using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Sends a test of one template version straight through INotificationMailer rather than the
// outbox: this is one interactive send with an immediate answer, the same choice
// PagePublishNotifier.SendMeACopyAsync already made. A side effect worth stating plainly: a test
// send never writes a NotificationSend row, so it is invisible to delivery-status reconciliation and
// to the statistics dashboard by construction — correct, because a test is not a send to a
// subscriber.
public sealed class TemplateTestSendService : ITemplateTestSendService
{
    private const string AuditEntityType = "EmailTemplateTest";
    private const string AuditAction = "SendTest";
    private const string ClientReference = "template-test-send";

    private static readonly JsonSerializerOptions AuditJsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly IPortalDbContext _dbContext;
    private readonly IEmailTemplateService _templates;
    private readonly INotificationMailer _mailer;
    private readonly IRecipientHasher _hasher;
    private readonly NotificationAbuseSettings _abuse;
    private readonly NotifySettings _notifySettings;
    private readonly INotifyRuntime _runtime;
    private readonly NotificationHostEnvironment _environment;
    private readonly TestSendRateLimits _rateLimits;
    private readonly TestSendBatchRunner _batchRunner;
    private readonly TimeProvider _clock;
    private readonly ILogger<TemplateTestSendService> _logger;

    public TemplateTestSendService(
        IPortalDbContext dbContext,
        IEmailTemplateService templates,
        INotificationMailer mailer,
        IRateLimiter rateLimiter,
        IRecipientHasher hasher,
        IOptions<NotificationAbuseSettings> abuse,
        IOptions<NotifySettings> notifySettings,
        INotifyRuntime runtime,
        NotificationHostEnvironment environment,
        TimeProvider clock,
        ILogger<TemplateTestSendService> logger)
    {
        _dbContext = dbContext;
        _templates = templates;
        _mailer = mailer;
        _hasher = hasher;
        _abuse = abuse.Value;
        _notifySettings = notifySettings.Value;
        _runtime = runtime;
        _environment = environment;
        _rateLimits = new TestSendRateLimits(rateLimiter, _abuse, environment);
        _batchRunner = new TestSendBatchRunner(_rateLimits, hasher);
        _clock = clock;
        _logger = logger;
    }

    public async Task<TemplateTestSendContext?> GetContextAsync(
        Guid templateId, int versionId, CancellationToken cancellationToken = default)
    {
        var row = await LoadAsync(templateId, versionId, cancellationToken);
        if (row is null) return null;

        var sampleValues = EmailTemplateCatalogue.SampleValues(row.EmailTemplate.Trigger, _notifySettings.LinkBaseUrl);
        var rendered = await _templates.RenderVersionAsync(templateId, versionId, sampleValues, cancellationToken);
        var isLive = await IsLiveAsync(templateId, versionId, cancellationToken);

        return new TemplateTestSendContext(
            TemplateId: templateId,
            TemplateKey: row.EmailTemplate.Key,
            TemplateName: row.EmailTemplate.Name,
            VersionNumber: row.VersionId,
            IsLive: isLive,
            PreviewSubject: TestEmailComposer.SubjectPrefix + (rendered?.Subject ?? row.Subject),
            MarkdownWarnings: NotifyMarkdownConformance.FindUnsupported(row.Body));
    }

    public Task<TemplateTestSendResult> SendToSelfAsync(
        Guid templateId, int versionId, TemplateTestSender sender, CancellationToken cancellationToken = default) =>
        SendAsync(templateId, versionId, sender, address: null, cancellationToken);

    public async Task<TemplateTestSendBatchResult> SendToAddressesAsync(
        Guid templateId, int versionId, TemplateTestSender sender, string? raw,
        CancellationToken cancellationToken = default)
    {
        var row = await LoadAsync(templateId, versionId, cancellationToken);
        if (row is null) return new TemplateTestSendBatchResult { Status = TemplateTestSendStatus.NoSuchVersion };

        if (string.IsNullOrWhiteSpace(sender.UserId))
        {
            return new TemplateTestSendBatchResult { Status = TemplateTestSendStatus.NoIdentity };
        }

        var recipients = RecipientList.Parse(raw, _abuse.TestSendMaxRecipients);
        if (recipients.IsEmpty)
        {
            return new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.InvalidAddress,
                AddressListError = "Enter at least one email address"
            };
        }

        if (recipients.TooMany)
        {
            return new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.InvalidAddress,
                AddressListError = $"Enter no more than {_abuse.TestSendMaxRecipients} email addresses"
            };
        }

        if (recipients.Invalid.Count > 0)
        {
            return new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.InvalidAddress,
                AddressListError = "Enter email addresses in the correct format, like name@example.com. Check: " +
                    string.Join(", ", recipients.Invalid)
            };
        }

        // Rendered — and its link guard checked — before the limits are touched: a misconfigured
        // link address would otherwise reject every attempt while still spending the caller's
        // hourly, daily, destination and environment slots on sends that were never going to happen.
        var sampleValues = EmailTemplateCatalogue.SampleValues(row.EmailTemplate.Trigger, _notifySettings.LinkBaseUrl);
        var rendered = await _templates.RenderVersionAsync(templateId, versionId, sampleValues, cancellationToken);
        if (rendered is null) return new TemplateTestSendBatchResult { Status = TemplateTestSendStatus.NoSuchVersion };

        if (!rendered.IsSendable)
        {
            _logger.LogWarning(
                "Test send for template {TemplateKey} rejected: the rendered version referred to a " +
                "link outside the configured service address ({Placeholders}).",
                row.EmailTemplate.Key, string.Join(", ", rendered.RejectedLinks));
            return new TemplateTestSendBatchResult
            {
                Status = TemplateTestSendStatus.LinkRejected,
                AddressListError = "This email's links do not point at this service, so a test cannot be sent. " +
                    "Check the service's link address setting."
            };
        }

        var outcomes = await _batchRunner.RunAsync(
            recipients.Addresses, sender.UserId,
            (address, ct) => SendOneAsync(row, rendered, sender, address, ct), cancellationToken);

        var results = outcomes
            .Select(o => o.WasAttempted
                ? o.Result!
                : new TemplateTestRecipientResult(
                    RecipientMask.Mask(o.Address), TemplateTestSendStatus.RateLimited,
                    o.Refusal!.Limit, o.Refusal.LimitValue, null))
            .ToList();

        return new TemplateTestSendBatchResult { Status = TemplateTestSendStatus.Sent, Results = results };
    }

    private async Task<TemplateTestRecipientResult> SendOneAsync(
        EmailTemplateVersion row, RenderedTemplate rendered, TemplateTestSender sender, string normalisedAddress,
        CancellationToken cancellationToken)
    {
        var masked = RecipientMask.Mask(normalisedAddress);
        var hash = await _hasher.HashAsync(normalisedAddress, cancellationToken);

        // A bounced or blocked address is never mailed again, test sends included.
        if (await AddressSuppression.IsSuppressedAsync(_dbContext, normalisedAddress, cancellationToken))
        {
            await AuditAsync(row, sender, isSelf: false, hash, masked, TemplateTestSendStatus.Suppressed, cancellationToken);
            return new TemplateTestRecipientResult(masked, TemplateTestSendStatus.Suppressed, null, null, null);
        }

        var state = await _runtime.GetStateAsync(cancellationToken);
        var label = state.IsLive ? state.ServiceLabel : null;
        var composed = TestEmailComposer.Compose(
            rendered, sender.DisplayName ?? string.Empty, _clock.GetUtcNow().UtcDateTime, label);

        NotifySendOutcome outcome;
        using (EmailLogSentByScope.Begin(sender.SentBy))
        {
            outcome = await _mailer.SendRenderedAsync(
                normalisedAddress, composed.Subject, composed.Body, unsubscribeUrl: null, ClientReference, cancellationToken);
        }

        TemplateTestSendStatus status;
        NotifyMockReason? mockReason = null;
        if (outcome.Mocked && outcome.Succeeded)
        {
            status = TemplateTestSendStatus.Logged;
            mockReason = outcome.MockReason;
        }
        else if (outcome.Succeeded)
        {
            status = TemplateTestSendStatus.Sent;
        }
        else if (outcome.Error is not null &&
                 (outcome.Error.Contains("trial mode", StringComparison.OrdinalIgnoreCase) ||
                  outcome.Error.Contains("team-only", StringComparison.OrdinalIgnoreCase)))
        {
            status = TemplateTestSendStatus.NotOnGuestList;
        }
        else
        {
            status = TemplateTestSendStatus.SendFailed;
        }

        await AuditAsync(row, sender, isSelf: false, hash, masked, status, cancellationToken);

        return new TemplateTestRecipientResult(masked, status, null, null, mockReason);
    }

    public async Task<IReadOnlyList<TemplateTestSendRecord>> RecentAsync(
        Guid templateId, int take = 50, CancellationToken cancellationToken = default)
    {
        var versionIds = await _dbContext.EmailTemplateVersions
            .Where(v => v.EmailTemplateId == templateId)
            .Select(v => v.Id.ToString())
            .ToListAsync(cancellationToken);

        if (versionIds.Count == 0) return [];

        var rows = await _dbContext.AuditEntries
            .Where(a => a.EntityType == AuditEntityType && versionIds.Contains(a.EntityId))
            .OrderByDescending(a => a.Timestamp)
            .Take(take)
            .ToListAsync(cancellationToken);

        var records = new List<TemplateTestSendRecord>(rows.Count);
        foreach (var row in rows)
        {
            TestSendAuditPayload? payload;
            try
            {
                payload = JsonSerializer.Deserialize<TestSendAuditPayload>(row.NewValues ?? string.Empty, AuditJsonOptions);
            }
            catch (JsonException ex)
            {
                _logger.LogDebug(ex, "Could not parse a test-send audit row {Id}.", row.Id);
                continue;
            }

            if (payload is null) continue;

            records.Add(new TemplateTestSendRecord(
                SentAtUtc: row.Timestamp,
                SentBy: payload.SentBy ?? "Unknown",
                VersionNumber: payload.VersionId,
                RecipientKind: payload.RecipientKind == "Self" ? "Own address" : "Typed address",
                MaskedRecipient: payload.RecipientMasked ?? "—",
                Fingerprint: RecipientMask.Fingerprint(payload.RecipientHash),
                Outcome: payload.Outcome ?? "Unknown"));
        }

        return records;
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private async Task<TemplateTestSendResult> SendAsync(
        Guid templateId, int versionId, TemplateTestSender sender, string? address, CancellationToken cancellationToken)
    {
        var row = await LoadAsync(templateId, versionId, cancellationToken);
        if (row is null) return new TemplateTestSendResult { Status = TemplateTestSendStatus.NoSuchVersion };

        if (string.IsNullOrWhiteSpace(sender.UserId))
            return new TemplateTestSendResult { Status = TemplateTestSendStatus.NoIdentity };

        var isSelf = address is null;
        string normalised;
        string? hash;
        string masked;

        if (isSelf)
        {
            if (!EmailAddressNormaliser.TryNormalise(sender.Email, out normalised))
                return new TemplateTestSendResult { Status = TemplateTestSendStatus.NoOwnAddress };

            hash = null;
            masked = RecipientMask.Mask(normalised);
        }
        else
        {
            if (!EmailAddressNormaliser.TryNormalise(address, out normalised))
                return new TemplateTestSendResult { Status = TemplateTestSendStatus.InvalidAddress };

            hash = await _hasher.HashAsync(normalised, cancellationToken);
            masked = RecipientMask.Mask(normalised);
        }

        // Checked before anything is rendered or counted: a blocked address costs no allowance.
        if (await AddressSuppression.IsSuppressedAsync(_dbContext, normalised, cancellationToken))
            return new TemplateTestSendResult { Status = TemplateTestSendStatus.Suppressed, MaskedRecipient = masked };

        // Rendered — and its link guard checked — before the limits are touched: a misconfigured
        // link address would otherwise reject every attempt while still spending the caller's
        // hourly, daily, destination and environment slots on sends that were never going to happen.
        var sampleValues = EmailTemplateCatalogue.SampleValues(row.EmailTemplate.Trigger, _notifySettings.LinkBaseUrl);
        var rendered = await _templates.RenderVersionAsync(templateId, versionId, sampleValues, cancellationToken);
        if (rendered is null) return new TemplateTestSendResult { Status = TemplateTestSendStatus.NoSuchVersion };

        if (!rendered.IsSendable)
        {
            _logger.LogWarning(
                "Test send for template {TemplateKey} rejected: the rendered version referred to a " +
                "link outside the configured service address ({Placeholders}).",
                row.EmailTemplate.Key, string.Join(", ", rendered.RejectedLinks));
            return new TemplateTestSendResult { Status = TemplateTestSendStatus.LinkRejected, MaskedRecipient = masked };
        }

        var refusal = await _rateLimits.CheckAsync(sender.UserId, isSelf, hash, cancellationToken);
        if (refusal is not null)
        {
            _logger.LogWarning(
                "Test send refused by the {Limit} limit for user {UserId} on template {TemplateKey}",
                refusal.Limit, sender.UserId, row.EmailTemplate.Key);
            return new TemplateTestSendResult
            {
                Status = TemplateTestSendStatus.RateLimited,
                Limit = refusal.Limit,
                LimitValue = refusal.LimitValue,
                ResetsAtUtc = refusal.ResetsAtUtc,
                MaskedRecipient = masked
            };
        }

        var state = await _runtime.GetStateAsync(cancellationToken);
        var label = state.IsLive ? state.ServiceLabel : null;
        var composed = TestEmailComposer.Compose(rendered, sender.DisplayName ?? string.Empty, _clock.GetUtcNow().UtcDateTime, label);

        NotifySendOutcome outcome;
        using (EmailLogSentByScope.Begin(sender.SentBy))
        {
            outcome = await _mailer.SendRenderedAsync(
                normalised, composed.Subject, composed.Body, unsubscribeUrl: null, ClientReference, cancellationToken);
        }

        TemplateTestSendStatus status;
        NotifyMockReason? mockReason = null;
        if (outcome.Mocked && outcome.Succeeded)
        {
            status = TemplateTestSendStatus.Logged;
            mockReason = outcome.MockReason;
        }
        else if (outcome.Succeeded) status = TemplateTestSendStatus.Sent;
        else if (outcome.Error is not null &&
                 (outcome.Error.Contains("trial mode", StringComparison.OrdinalIgnoreCase) ||
                  outcome.Error.Contains("team-only", StringComparison.OrdinalIgnoreCase)))
        {
            status = TemplateTestSendStatus.NotOnGuestList;
        }
        else status = TemplateTestSendStatus.SendFailed;

        await AuditAsync(row, sender, isSelf, hash, masked, status, cancellationToken);

        return new TemplateTestSendResult { Status = status, MaskedRecipient = masked, MockReason = mockReason };
    }

    private async Task AuditAsync(
        EmailTemplateVersion row, TemplateTestSender sender, bool isSelf, string? hash, string masked,
        TemplateTestSendStatus status, CancellationToken cancellationToken)
    {
        var state = await _runtime.GetStateAsync(cancellationToken);
        var payload = JsonSerializer.Serialize(new
        {
            templateKey = row.EmailTemplate.Key,
            templateId = row.EmailTemplateId,
            versionId = row.VersionId,
            environment = _environment.Name,
            serviceLabel = state.ServiceLabel,
            recipientKind = isSelf ? "Self" : "Typed",
            recipientHash = hash,
            recipientMasked = masked,
            sentBy = sender.DisplayName,
            outcome = status.ToString()
        });

        _dbContext.AuditEntries.Add(new AuditEntry
        {
            EntityType = AuditEntityType,
            EntityId = row.Id.ToString(),
            Action = AuditAction,
            NewValues = payload,
            Timestamp = _clock.GetUtcNow().UtcDateTime,
            UserId = sender.UserId
        });

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    // Deleted versions excluded: this covers both "Send to me" and the addressed batch send, since
    // both call through here first.
    private Task<EmailTemplateVersion?> LoadAsync(Guid templateId, int versionId, CancellationToken cancellationToken) =>
        _dbContext.EmailTemplateVersions
            .Include(v => v.EmailTemplate)
            .Where(v => v.EmailTemplateId == templateId && v.VersionId == versionId && v.DeletedAtUtc == null
                        && v.EmailTemplate.ArchivedAtUtc == null)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<bool> IsLiveAsync(Guid templateId, int versionId, CancellationToken ct)
    {
        var summary = await _templates.GetByKeyAsync(
            (await _dbContext.EmailTemplates.Where(t => t.Id == templateId).Select(t => t.Key).SingleAsync(ct)), ct);
        return summary?.PublishedVersion == versionId;
    }

    // camelCase to match how JsonSerializer.Serialize wrote the anonymous object above;
    // PropertyNameCaseInsensitive means the PascalCase properties here still bind to it.
    private sealed record TestSendAuditPayload(
        string? TemplateKey, Guid TemplateId, int VersionId, string? Environment, string? ServiceLabel,
        string? RecipientKind, string? RecipientHash, string? RecipientMasked, string? SentBy, string? Outcome);
}
