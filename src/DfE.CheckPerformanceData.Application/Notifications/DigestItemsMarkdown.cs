using System.Globalization;
using System.Text;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>One change that a digest reports: a page, and when it last changed.</summary>
public sealed record DigestPageItem(Guid PageNodeId, string Title, string PagePath, DateTime ChangedAtUtc);

/// <param name="Markdown">The list of changed pages, one bullet each. Empty when there is nothing to list.</param>
/// <param name="Sendable">False when nothing is listed or a link failed the link check. An email with
/// a missing or unsafe link must not go out.</param>
public sealed record DigestItemsResult(string Markdown, bool Sendable);

/// <summary>
/// Builds the <c>{{DigestItems}}</c> block of a digest email. Pure string work, so it is unit-testable.
/// Every title is escaped and every link is checked here. The template renderer checks the links
/// again before it inserts the block.
/// </summary>
public static class DigestItemsMarkdown
{
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    /// <summary>
    /// One bullet for each page (the newest change of that page), newest first, with the page title
    /// as a link and the London date it changed.
    /// </summary>
    public static DigestItemsResult Build(IEnumerable<DigestPageItem> items, string? linkBaseUrl)
    {
        var newestPerPage = items
            .GroupBy(i => i.PageNodeId)
            .Select(g => g.OrderByDescending(i => i.ChangedAtUtc).First())
            .OrderByDescending(i => i.ChangedAtUtc)
            .ThenBy(i => i.Title, StringComparer.Ordinal)
            .ToList();

        if (newestPerPage.Count == 0) return new DigestItemsResult(string.Empty, Sendable: false);

        var builder = new StringBuilder();
        foreach (var item in newestPerPage)
        {
            // Fails closed: one bad link drops the whole block rather than sending a partial list.
            // A page path is always root-relative. Anything else (a full address, a "//host" path)
            // would be glued onto the base and could still pass the check below.
            if (!item.PagePath.StartsWith('/') || item.PagePath.StartsWith("//", StringComparison.Ordinal)
                || !EmailLinkGuard.TryCheck(EmailLinkGuard.Absolute(item.PagePath, linkBaseUrl), linkBaseUrl, out var link))
            {
                return new DigestItemsResult(string.Empty, Sendable: false);
            }

            var londonDate = TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.SpecifyKind(item.ChangedAtUtc, DateTimeKind.Utc), London);
            if (builder.Length > 0) builder.Append('\n');
            builder.Append("* [")
                .Append(NotifyMarkdownEscaper.Escape(item.Title))
                .Append("](").Append(link).Append(") (changed ")
                .Append(londonDate.ToString("d MMMM yyyy", CultureInfo.InvariantCulture))
                .Append(')');
        }

        return new DigestItemsResult(builder.ToString(), Sendable: true);
    }
}
