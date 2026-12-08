namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// The email log's labels for the two sign-up confirmation emails. They are here, not with the
/// mailer, because the purge of unconfirmed sign-ups deletes exactly these rows.
/// </summary>
public static class EmailLogTemplateKeys
{
    public const string ListSignupConfirmation = "ListSignupConfirmation";
    public const string PageFollowConfirmation = "PageFollowConfirmation";
}
