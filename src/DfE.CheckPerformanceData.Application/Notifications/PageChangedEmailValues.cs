namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Builds the placeholder values for a "page changed" email. Shared by the outbox drain and the
/// publish-and-notify preview so the two paths cannot drift into rendering different links for the
/// same page.
/// </summary>
public static class PageChangedEmailValues
{
    /// <summary>
    /// The public page that a preview or test email links to in place of the manage and
    /// unsubscribe links. It needs no sign-in and carries no token.
    /// </summary>
    public const string PreviewLinkPath = "/notifications/preview-link";

    /// <param name="unsubscribePath">
    /// Null for the editor-preview / send-me-a-copy case: points ManageUrl and UnsubscribeUrl at the
    /// preview-link page instead of minting a real token, so a preview cannot unsubscribe anyone.
    /// </param>
    /// <param name="managePath">
    /// The preferences link of a follower with no DfE Sign-in account. Null for everybody else, who
    /// manage their emails on the signed-in settings page.
    /// </param>
    public static Dictionary<string, string?> For(
        string pageTitle, string pagePath, string? unsubscribePath, string? linkBaseUrl,
        string? managePath = null) => new()
    {
        ["PageTitle"] = pageTitle,
        ["PageUrl"] = EmailLinkGuard.Absolute("/" + pagePath.TrimStart('/'), linkBaseUrl),
        ["ManageUrl"] = EmailLinkGuard.Absolute(managePath ?? (unsubscribePath is null ? PreviewLinkPath : EmailComposeContext.SignedInManagePath), linkBaseUrl),
        ["UnsubscribeUrl"] = EmailLinkGuard.Absolute(unsubscribePath ?? PreviewLinkPath, linkBaseUrl)
    };

    /// <summary>
    /// The values for the "you are now following this page" email. The page link is built the same
    /// way as in a page-change email, so the two cannot point at different addresses.
    /// </summary>
    public static Dictionary<string, string?> ForWelcome(
        string pageTitle, string pagePath, string unsubscribePath, string? linkBaseUrl) => new()
    {
        ["PageTitle"] = pageTitle,
        ["PageUrl"] = EmailLinkGuard.Absolute("/" + pagePath.TrimStart('/'), linkBaseUrl),
        ["UnsubscribeUrl"] = EmailLinkGuard.Absolute(unsubscribePath, linkBaseUrl)
    };
}
