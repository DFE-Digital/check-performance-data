namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Rules for the names of lists people can join: mailing lists and the followers of a page.
/// Two lists must not share a name, so an editor can see which list a sign-up widget feeds.
/// Names are compared trimmed and without case.
/// </summary>
public static class ListNames
{
    public const int MaxLength = 200;

    /// <summary>The start of every default page list name.</summary>
    public const string DefaultPrefix = "Changes to ";

    /// <summary>The form of a name used to compare it with other names.</summary>
    public static string Normalise(string name) => name.Trim().ToLowerInvariant();

    /// <summary>The name of a page's follower list when an admin has not given it one.</summary>
    public static string DefaultFor(string pageTitle) => DefaultPrefix + pageTitle.Trim();

    /// <summary>The default name with the page path added. Used when the plain default is taken.</summary>
    public static string DefaultWithPathFor(string pageTitle, string pagePath) =>
        $"{DefaultFor(pageTitle)} (/{pagePath})";
}
