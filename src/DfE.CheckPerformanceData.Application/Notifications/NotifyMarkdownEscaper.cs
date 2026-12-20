using System.Globalization;
using System.Text;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Escapes a value being interpolated into an email body so it cannot inject formatting or links.
///
/// The body itself is deliberately Markdown — an administrator writes headings, bullets and links
/// on purpose. But the values dropped into it are not: a page title, an organisation name, a
/// mailing-list name. Those originate from content editors and, once anonymous signup exists, from
/// data paths that are not fully ours. An unescaped one can turn
/// <c>{{PageTitle}}</c> into a link pointing anywhere, inside an email from a gov.uk domain.
/// </summary>
/// <remarks>
/// <para>
/// This is ours rather than Notify's <c>sanitiseContentFor</c>. That parameter escapes every
/// Markdown character in a named placeholder <em>and strips URLs from it</em>, which is right for a
/// value we did not author and catastrophic for <c>((body))</c> — it would flatten the headings and
/// remove the links the administrator deliberately wrote, including the unsubscribe link.
/// </para>
/// <para>
/// So: we escape the body at the interpolation boundary, and flatten the subject (see
/// <see cref="Flatten"/>). We do not use <c>sanitiseContentFor</c> on the subject either: Notify
/// shows a subject as plain text, so its escaping appeared in the inbox as literal backslashes.
/// </para>
/// </remarks>
public static class NotifyMarkdownEscaper
{
    // Every character that begins a construct in Notify's Markdown subset, plus the ones that
    // continue one. Backslash is first so escaping it cannot re-escape the escapes. "^" starts
    // Notify's inset-text marker and is escaped for the same reason as everything else here — an
    // interpolated value must not be able to start one. "<" opens an HTML tag or an autolink.
    private const string Significant = @"\`*_{}[]()#+-.!|<>~^";

    // Control characters (C0, DEL and C1) and every Unicode Format character (bidirectional marks,
    // overrides and isolates, zero-width spaces and joiners, the word joiner, the byte-order mark,
    // the Arabic letter mark, the soft hyphen, and the tag characters in plane 14) are invisible in
    // an email but change what a reader sees or split a word a filter would match. Judged per Rune,
    // because a character above U+FFFF is two surrogate chars and neither half is a Format
    // character on its own. EmailLinkGuard refuses the same set in a link.
    internal static bool IsHidden(Rune rune) =>
        Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format;

    // The Unicode line and paragraph separators end a line like a newline does.
    private static bool IsLineBreak(Rune rune) =>
        rune.Value is 0x0D or 0x0A or 0x2028 or 0x2029;

    // The first pass for both Escape and Flatten: drop hidden characters and turn each run of line
    // breaks into one space. It runs BEFORE any escaping, so a hidden character cannot sit inside
    // "://" and hide it from the escape ("https:" + zero-width space + "//").
    private static string StripHiddenAndLineBreaks(string value)
    {
        var builder = new StringBuilder(value.Length);

        foreach (var rune in value.EnumerateRunes())
        {
            // A newline inside an interpolated value can end the construct it sits in, turning one
            // line of a bulleted list into several or closing a blockquote early. Collapsed to a
            // space, because a page title spanning lines is not something any email wants.
            if (IsLineBreak(rune))
            {
                if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' ');
                continue;
            }

            if (IsHidden(rune)) continue;

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    /// <summary>
    /// Returns <paramref name="value"/> with every Markdown-significant character escaped, and
    /// with line breaks flattened.
    /// </summary>
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var clean = StripHiddenAndLineBreaks(value);
        var builder = new StringBuilder(clean.Length + 16);

        for (var i = 0; i < clean.Length; i++)
        {
            var ch = clean[i];

            // "://" is what makes a mail client turn bare text into a link, so the colon of a scheme
            // separator is escaped. A colon anywhere else is left alone.
            var startsSchemeSeparator = ch == ':' && clean.AsSpan(i + 1).StartsWith("//");

            if (startsSchemeSeparator || Significant.Contains(ch)) builder.Append('\\');
            builder.Append(ch);
        }

        return builder.ToString().Trim();
    }

    /// <summary>
    /// Returns <paramref name="value"/> with control characters and line breaks removed, but with no
    /// Markdown escaping. For a <see cref="PlaceholderKind.Text"/> value interpolated into a
    /// subject line: Notify renders no Markdown in subjects, so backslash-escaping would show up as
    /// literal backslashes in an inbox. The mailer flattens the whole subject the same way.
    /// </summary>
    public static string Flatten(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        return StripHiddenAndLineBreaks(value).Trim();
    }
}
