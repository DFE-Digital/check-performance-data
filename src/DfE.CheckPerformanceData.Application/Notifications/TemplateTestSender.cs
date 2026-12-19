using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>The administrator asking for a test send, as far as this service needs to know them.</summary>
public sealed record TemplateTestSender(string UserId, string? DisplayName, string? Email)
{
    /// <summary>Who the email log names as the sender: the admin's address when there is one (it is
    /// masked when shown), otherwise the sign-in id.</summary>
    public string SentBy => string.IsNullOrWhiteSpace(Email) ? UserId : Email;
}
