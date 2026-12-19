using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Finds Markdown constructs an administrator might reasonably type that GOV.UK Notify's own
/// Markdown subset does not support — Notify renders these literally (asterisks and all) rather
/// than rejecting them, so the realistic failure is a template that looks fine in the editor and
/// wrong in every recipient's inbox. A warning, never a block: nothing here should stop a save.
/// </summary>
public static partial class NotifyMarkdownConformance
{
    [GeneratedRegex(@"\{\{[\s\S]*?\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex CurlyPlaceholder();

    [GeneratedRegex(@"\(\([\s\S]*?\)\)", RegexOptions.CultureInvariant)]
    private static partial Regex NotifyPlaceholder();

    [GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)", RegexOptions.CultureInvariant)]
    private static partial Regex Image();

    [GeneratedRegex(@"\[([^\]]*)\]\(([^)]*)\)", RegexOptions.CultureInvariant)]
    private static partial Regex Link();

    [GeneratedRegex(@"https?://\S+", RegexOptions.CultureInvariant)]
    private static partial Regex BareUrl();

    [GeneratedRegex(@"\*\*[^*\n]+?\*\*|(?<!\w)__[^_\n]+?__(?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex Bold();

    [GeneratedRegex(
        @"(?<![*\w])\*(?![\s*])[^*\n]+?(?<![\s*])\*(?![*\w])|(?<!\w)_(?![\s_])[^_\n]+?(?<![\s_])_(?!\w)",
        RegexOptions.CultureInvariant)]
    private static partial Regex Italics();

    [GeneratedRegex(
        @"^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)+\|?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex TableSeparator();

    [GeneratedRegex(@"</?[A-Za-z][A-Za-z0-9-]*(\s[^<>]*)?/?>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTag();

    /// <summary>
    /// Human-readable names of unsupported constructs found in <paramref name="body"/>, deduplicated,
    /// in a stable order. Placeholders and URLs are stripped before scanning so underscores or
    /// asterisks inside them are never mistaken for italics or bold.
    /// </summary>
    public static IReadOnlyList<string> FindUnsupported(string? body)
    {
        if (string.IsNullOrEmpty(body)) return [];

        var found = new List<string>();

        // Checked against the raw text, before the link-stripping step below turns "![alt](url)"
        // into "!alt" — by then there is nothing left for this regex to match.
        if (Image().IsMatch(body)) found.Add("images");

        var text = CurlyPlaceholder().Replace(body, string.Empty);
        text = NotifyPlaceholder().Replace(text, string.Empty);
        text = Link().Replace(text, "$1");
        text = BareUrl().Replace(text, string.Empty);

        if (Bold().IsMatch(text)) found.Add("bold text (**like this**)");
        // Bold spans are removed before the italics check, so "**bold**" is never also reported as
        // an italic span via its single leading/trailing asterisk.
        text = Bold().Replace(text, string.Empty);

        if (Italics().IsMatch(text)) found.Add("italic text (*like this* or _like this_)");
        if (TableSeparator().IsMatch(text)) found.Add("a table");
        if (HtmlTag().IsMatch(text)) found.Add("HTML tags (like <b>)");

        return found;
    }
}
