namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// How the email log marks the two sign-up confirmation emails. They are here, not with the
/// mailer, because the purge of unconfirmed sign-ups deletes exactly these rows. A confirmation
/// that is not sent is logged under its own template key. A confirmation sent through a published
/// template is logged under the generic key, with its own client reference.
/// </summary>
public static class EmailLogTemplateKeys
{
    public const string ListSignupConfirmation = "ListSignupConfirmation";
    public const string PageFollowConfirmation = "PageFollowConfirmation";

    public const string ListSignupConfirmationReference = "list-signup-confirmation";
    public const string PageFollowConfirmationReference = "page-follow-confirmation";
}
