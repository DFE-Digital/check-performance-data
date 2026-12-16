using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Application.Notifications;

public sealed class WeeklyDigestEmailComposer(IDigestItemReader items, IOptions<NotifySettings> notifySettings)
    : DigestEmailComposer(items, notifySettings, NotificationSendKinds.WeeklyDigest);
