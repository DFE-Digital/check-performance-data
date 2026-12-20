namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// How the email log marks the sign-up confirmation emails and the page follow welcome email. They
/// are here, not with the mailer, because the purge of unconfirmed sign-ups deletes exactly the
/// confirmation rows, and a resend reads each kind to make fresh links. An email that is not sent
/// is logged under its own template key. An email sent through a published template is logged under
/// the generic key, with its own client reference.
/// </summary>
public static class EmailLogTemplateKeys
{
    public const string ListSignupConfirmation = "ListSignupConfirmation";
    public const string PageFollowConfirmation = "PageFollowConfirmation";
    public const string PageFollowWelcome = "PageFollowWelcome";

    public const string ListSignupConfirmationReference = "list-signup-confirmation";
    public const string PageFollowConfirmationReference = "page-follow-confirmation";
    public const string PageFollowWelcomeReference = "page-follow-welcome";
}
