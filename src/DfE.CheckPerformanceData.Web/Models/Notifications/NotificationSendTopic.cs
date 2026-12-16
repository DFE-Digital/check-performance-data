using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

/// <summary>What a send is about. See <see cref="NotificationSendDisplay.Topic"/>.</summary>
public enum NotificationSendTopic
{
    Summary,
    MailingList,
    DeletedPage,
    MissingPage,
    Page
}
