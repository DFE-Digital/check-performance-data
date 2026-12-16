namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Decides if a published page offers a mailing list or a page follow, to a signed-in visitor or to
/// one who is not signed in. Every sign-up route asks it, and so does every confirm link.
/// </summary>
public interface IOpenSignupSourceCheck
{
    /// <summary>
    /// True only when <paramref name="sourcePageId"/> is a content page whose published version
    /// has an Email sign-up widget for <paramref name="listKey"/> in list mode, with "Only people
    /// signed in with DfE Sign-in can sign up" unticked. Each other case returns false, and the
    /// visitor must sign in.
    /// </summary>
    Task<bool> AllowsOpenListSignupAsync(
        Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// True only when <paramref name="sourcePageId"/> is a content page whose published version
    /// has an Email sign-up widget for <paramref name="listKey"/> in list mode. The sign-in setting
    /// of the widget does not matter. A signed-in visitor can join a list only from such a page.
    /// </summary>
    Task<bool> OffersListAsync(Guid? sourcePageId, string listKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// The page a visitor who is not signed in can follow by email, or null. Not null only when
    /// <paramref name="sourcePageId"/> is a content page whose published version has an Email
    /// sign-up widget in page mode with "Only people signed in with DfE Sign-in can sign up"
    /// unticked. The result has the page title, and asks for a name when one of those widgets
    /// asks for it.
    /// </summary>
    Task<OpenPageFollowSource?> GetOpenPageFollowAsync(
        Guid? sourcePageId, CancellationToken cancellationToken = default);

    /// <summary>
    /// True only when <paramref name="pageId"/> is a content page whose published version has an
    /// Email sign-up widget in page mode. The sign-in setting of the widget does not matter. A
    /// signed-in visitor can follow only such a page.
    /// </summary>
    Task<bool> OffersPageFollowAsync(Guid pageId, CancellationToken cancellationToken = default);

    /// <summary>
    /// True when <paramref name="pageId"/> is a page that exists, is not deleted and has a live
    /// published version. Used only to decide where to send the visitor back to.
    /// </summary>
    Task<bool> IsPublishedPageAsync(Guid pageId, CancellationToken cancellationToken = default);
}
