using System.Text.Json;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.Persistence.Contexts;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

// Checks the effective GOV.UK Notify API key and email template id, without sending anything.
// Uses the Preview channel purpose — the real client whenever a key exists, ignoring the sending
// switch, exactly the behaviour a check that sends nothing needs.
public sealed class NotifyKeyVerifier(
    INotifyRuntime notifyRuntime,
    IRateLimiter rateLimiter,
    IPortalDbContext dbContext,
    TimeProvider clock,
    ILogger<NotifyKeyVerifier> logger) : INotifyKeyVerifier
{
    private const string AuditEntityType = "NotifyServiceSettings";
    private const string AuditAction = "KeyVerified";
    private const int LimitPerHour = 20;

    public async Task<NotifyVerifyResult> VerifyAsync(string userId, CancellationToken cancellationToken = default)
    {
        var limit = await rateLimiter.AcquireAsync(
            $"notify-verify:user-hour:{userId}", LimitPerHour, TimeSpan.FromHours(1), cancellationToken);
        if (!limit.Allowed)
        {
            return new NotifyVerifyResult
            {
                Status = NotifyVerifyStatus.RateLimited, ResetsAtUtc = limit.ResetsAtUtc, LimitValue = LimitPerHour
            };
        }

        var channel = await notifyRuntime.GetChannelAsync(NotifyChannelPurpose.Preview, cancellationToken);
        if (channel.IsMocked)
        {
            // Nothing to check — the channel is mocked because there is no usable key at all.
            await AuditAsync(userId, NotifyVerifyStatus.NoKey, cancellationToken);
            return new NotifyVerifyResult { Status = NotifyVerifyStatus.NoKey };
        }

        var sdkOutcome = await channel.Client.VerifyKeyAsync(channel.TemplateId, cancellationToken);
        var status = sdkOutcome switch
        {
            NotifyVerifyOutcome.Works => NotifyVerifyStatus.Works,
            NotifyVerifyOutcome.WorksNoTemplate => NotifyVerifyStatus.WorksNoTemplate,
            NotifyVerifyOutcome.KeyRejected => NotifyVerifyStatus.KeyRejected,
            NotifyVerifyOutcome.TemplateNotFound => NotifyVerifyStatus.TemplateNotFound,
            NotifyVerifyOutcome.TemplateWrongShape => NotifyVerifyStatus.TemplateWrongShape,
            _ => NotifyVerifyStatus.Unreachable
        };

        logger.LogInformation("GOV.UK Notify key verification by {UserId}: {Status}", userId, status);
        await AuditAsync(userId, status, cancellationToken);
        return new NotifyVerifyResult { Status = status };
    }

    private async Task AuditAsync(string userId, NotifyVerifyStatus status, CancellationToken cancellationToken)
    {
        dbContext.AuditEntries.Add(new AuditEntry
        {
            EntityType = AuditEntityType,
            EntityId = "1",
            Action = AuditAction,
            NewValues = JsonSerializer.Serialize(new { outcome = status.ToString() }),
            Timestamp = clock.GetUtcNow().UtcDateTime,
            UserId = userId
        });

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
