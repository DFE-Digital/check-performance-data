using System.Text.Json;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Stages the welcome email for a person's own new membership of a mailing list. It adds the
// send, its one recipient row and the audit entry to the context and does not save: the caller
// saves them in the same SaveChanges as the membership, so a join that loses a duplicate race
// rolls the welcome back with it and the welcome goes out at most once. The outbox sends it, so
// the sending switch, fake mode, suppression and retries all apply.
internal static class ListWelcomeSend
{
    // A join and leave loop must not fill a mailbox with welcomes. A second welcome to the same
    // list for the same subscriber in this window is recorded as skipped, not sent. A real rejoin
    // after the window gets a welcome again.
    internal static readonly TimeSpan RepeatWindow = TimeSpan.FromHours(24);

    public static async Task StageAsync(
        IPortalDbContext dbContext, INotificationRuleService? rules, Subscriber subscriber, MailingList list,
        string? userId, TimeProvider clock, ILogger logger, CancellationToken cancellationToken)
    {
        if (rules is null)
        {
            logger.LogWarning(
                "No notification rule service is registered, so no welcome is queued for mailing list {ListKey}",
                list.Key);
            return;
        }

        // Nothing may email an address nobody has proven, or one that bounced.
        if (subscriber.ConfirmedAtUtc is null || subscriber.SuppressedAtUtc is not null) return;
        if (await AddressSuppression.IsSuppressedAsync(dbContext, subscriber.EmailNormalised, cancellationToken)) return;

        var rule = await rules.ResolveForListJoinAsync(list.Key, cancellationToken);
        if (rule is null) return;

        var sendId = Guid.NewGuid();
        var now = clock.GetUtcNow().UtcDateTime;
        var repeat = await HadRecentWelcomeAsync(dbContext, subscriber.Id, list.Id, now, cancellationToken);
        var subject = await SubjectAsync(dbContext, rule.TemplateVersionId, list.Name, cancellationToken);
        if (subject.Length > 500) subject = subject[..500];

        dbContext.NotificationSends.Add(new NotificationSend
        {
            Id = sendId,
            Kind = ListWelcomeEmailComposer.SendKind,
            MailingListId = list.Id,
            EmailTemplateVersionId = rule.TemplateVersionId,
            RuleKey = rule.RuleKey,
            Subject = subject,
            CreatedAtUtc = now,
            CreatedBy = userId,
            RecipientCount = repeat ? 0 : 1,
            // A skipped welcome has nothing for the outbox to do.
            CompletedAtUtc = repeat ? now : null
        });
        dbContext.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(),
            NotificationSendId = sendId,
            SubscriberId = subscriber.Id,
            Status = repeat ? "Skipped" : "Pending",
            SkipReason = repeat ? NotificationRecipientStates.RecentWelcome : null,
            CreatedAtUtc = now
        });
        dbContext.AuditEntries.Add(new AuditEntry
        {
            EntityType = "NotificationSend",
            EntityId = sendId.ToString(),
            Action = "Queue",
            NewValues = JsonSerializer.Serialize(new
            {
                sendId,
                kind = ListWelcomeEmailComposer.SendKind,
                mailingListId = list.Id,
                emailTemplateVersionId = rule.TemplateVersionId,
                ruleKey = rule.RuleKey,
                recipientCount = repeat ? 0 : 1,
                skipReason = repeat ? NotificationRecipientStates.RecentWelcome : null
            }),
            Timestamp = now,
            UserId = userId
        });
    }

    // Any earlier welcome row counts, whatever happened to it, except one this rule skipped: a
    // skipped repeat must not extend the window, or a loop would block a real rejoin for ever.
    private static Task<bool> HadRecentWelcomeAsync(
        IPortalDbContext dbContext, Guid subscriberId, Guid listId, DateTime now, CancellationToken cancellationToken)
    {
        var since = now - RepeatWindow;
        return dbContext.NotificationSendRecipients.AnyAsync(r =>
            r.SubscriberId == subscriberId
            && r.CreatedAtUtc >= since
            && r.SkipReason != NotificationRecipientStates.RecentWelcome
            && r.NotificationSend.Kind == ListWelcomeEmailComposer.SendKind
            && r.NotificationSend.MailingListId == listId,
            cancellationToken);
    }

    // The subject the email goes out with, rendered from the template version the send records.
    // Only the list name is filled in. A name placeholder uses the author's fallback, so the send
    // history, which every notifications admin can read, holds no person's name.
    private static async Task<string> SubjectAsync(
        IPortalDbContext dbContext, Guid templateVersionId, string listName, CancellationToken cancellationToken)
    {
        var version = await dbContext.EmailTemplateVersions
            .Where(v => v.Id == templateVersionId)
            .Select(v => new { v.Subject, v.EmailTemplate.Trigger })
            .SingleOrDefaultAsync(cancellationToken);
        if (version is null) return $"You have joined {listName}";

        var rendered = EmailTemplateRenderer.Render(
            version.Trigger, version.Subject, string.Empty,
            new Dictionary<string, string?> { ["ListName"] = listName }, linkBaseUrl: null);
        return string.IsNullOrWhiteSpace(rendered.Subject) ? $"You have joined {listName}" : rendered.Subject;
    }
}
