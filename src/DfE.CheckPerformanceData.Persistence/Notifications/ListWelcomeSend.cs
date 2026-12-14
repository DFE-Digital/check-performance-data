using System.Text.Json;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Stages the welcome email for a person's own new membership of a mailing list. It adds the
// send, its one recipient row and the audit entry to the context and does not save: the caller
// saves them in the same SaveChanges as the membership, so a join that loses a duplicate race
// rolls the welcome back with it and the welcome goes out at most once. The outbox sends it, so
// the sending switch, fake mode, suppression and retries all apply.
internal static class ListWelcomeSend
{
    public static async Task StageAsync(
        IPortalDbContext dbContext, INotificationRuleService? rules, Subscriber subscriber, MailingList list,
        string? userId, CancellationToken cancellationToken)
    {
        if (rules is null) return;

        // Nothing may email an address nobody has proven, or one that bounced.
        if (subscriber.ConfirmedAtUtc is null || subscriber.SuppressedAtUtc is not null) return;
        if (await AddressSuppression.IsSuppressedAsync(dbContext, subscriber.EmailNormalised, cancellationToken)) return;

        var rule = await rules.ResolveForListJoinAsync(list.Key, cancellationToken);
        if (rule is null) return;

        var sendId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var subject = $"You have joined {list.Name}";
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
            RecipientCount = 1
        });
        dbContext.NotificationSendRecipients.Add(new NotificationSendRecipient
        {
            Id = Guid.NewGuid(),
            NotificationSendId = sendId,
            SubscriberId = subscriber.Id,
            Status = "Pending",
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
                recipientCount = 1
            }),
            Timestamp = now,
            UserId = userId
        });
    }
}
