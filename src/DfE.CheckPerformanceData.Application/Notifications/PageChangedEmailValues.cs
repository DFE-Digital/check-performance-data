namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Builds the placeholder values for a "page changed" email. Shared by the outbox drain and the
/// publish-and-notify preview so the two paths cannot drift into rendering different links for the
/// same page.
/// </summary>
public static class PageChangedEmailValues
{
    /// <param name="unsubscribePath">
    /// Null for the editor-preview / send-me-a-copy case: points ManageUrl and UnsubscribeUrl at the
    /// preferences page instead of minting a real token, so a preview cannot unsubscribe anyone.
    /// </param>
    public static Dictionary<string, string?> For(
        string pageTitle, string pagePath, string? unsubscribePath, string? linkBaseUrl) => new()
    {
        ["PageTitle"] = pageTitle,
        ["PageUrl"] = EmailLinkGuard.Absolute("/" + pagePath.TrimStart('/'), linkBaseUrl),
        ["ManageUrl"] = EmailLinkGuard.Absolute("/notifications", linkBaseUrl),
        ["UnsubscribeUrl"] = EmailLinkGuard.Absolute(unsubscribePath ?? "/notifications", linkBaseUrl)
    };
}
