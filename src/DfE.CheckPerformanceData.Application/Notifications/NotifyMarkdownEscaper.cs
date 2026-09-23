using System.Text;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Escapes a value being interpolated into an email body so it cannot inject formatting or links.
///
/// The body itself is deliberately Markdown — an administrator writes headings, bullets and links
/// on purpose. But the values dropped into it are not: a page title, an organisation name, a
/// mailing-list name. Those originate from content editors and, once anonymous signup exists, from
/// data paths that are not fully ours. An unescaped one can turn
/// <c>((page title))</c> into a link pointing anywhere, inside an email from a gov.uk domain.
/// </summary>
/// <remarks>
/// <para>
/// This is ours rather than Notify's <c>sanitiseContentFor</c>. That parameter escapes every
/// Markdown character in a named placeholder <em>and strips URLs from it</em>, which is right for a
/// value we did not author and catastrophic for <c>((body))</c> — it would flatten the headings and
/// remove the links the administrator deliberately wrote, including the unsubscribe link.
/// </para>
/// <para>
/// So: we escape at the interpolation boundary, and pass <c>sanitiseContentFor: ["subject"]</c>
/// alongside, where Notify's stricter treatment is exactly right and its report of what it changed
/// acts as a free canary on this escaper.
/// </para>
/// </remarks>
public static class NotifyMarkdownEscaper
{
    // Every character that begins a construct in Notify's Markdown subset, plus the ones that
    // continue one. Backslash is first so escaping it cannot re-escape the escapes. "^" starts
    // Notify's inset-text marker (PRD §10.4) and is escaped for the same reason as everything else
    // here — an interpolated value must not be able to start one.
    private const string Significant = @"\`*_{}[]()#+-.!|>~^";

    /// <summary>
    /// Returns <paramref name="value"/> with every Markdown-significant character escaped, and
    /// with line breaks flattened.
    /// </summary>
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var builder = new StringBuilder(value.Length + 16);

        foreach (var ch in value)
        {
            // A newline inside an interpolated value can end the construct it sits in — turning
            // one line of a bulleted list into several, or closing a blockquote early. Collapsed to
            // a space, because a page title spanning lines is not something any email wants.
            if (ch is '\r' or '\n')
            {
                if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' ');
                continue;
            }

            if (Significant.Contains(ch)) builder.Append('\\');
            builder.Append(ch);
        }

        return builder.ToString().Trim();
    }

    /// <summary>
    /// Returns <paramref name="value"/> with control characters and line breaks removed, but with no
    /// Markdown escaping. For a <see cref="PlaceholderKind.Text"/> value interpolated into a
    /// subject line: Notify renders no Markdown in subjects, so backslash-escaping would show up as
    /// literal backslashes in an inbox, and <c>sanitiseContentFor: ["subject"]</c> is the actual
    /// protection there.
    /// </summary>
    public static string Flatten(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var builder = new StringBuilder(value.Length);

        foreach (var ch in value)
        {
            if (ch is '\r' or '\n')
            {
                if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' ');
                continue;
            }

            if (char.IsControl(ch)) continue;

            builder.Append(ch);
        }

        return builder.ToString().Trim();
    }
}
