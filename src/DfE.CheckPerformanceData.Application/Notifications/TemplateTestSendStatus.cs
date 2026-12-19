using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

public enum TemplateTestSendStatus
{
    Sent,
    Logged,
    NoSuchVersion,
    NoIdentity,
    NoOwnAddress,
    InvalidAddress,
    LinkRejected,
    RateLimited,
    SendFailed,
    NotOnGuestList,
    /// <summary>The address is suppressed (earlier emails to it bounced, or an administrator blocked it). Nothing was sent.</summary>
    Suppressed
}
