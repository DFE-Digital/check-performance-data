using DfE.CheckPerformanceData.Application.Common;

namespace DfE.CheckPerformanceData.Application.ContentPages;

// Derives a searchable plain-text body from a content page's widget tree, for the FTS SearchVector
// on PageNodeVersion.
//
// Lives here rather than as a private helper on one caller because three paths need the same
// answer — the widget editor, the idempotent draft save, and the guidance copy service — and a
// second, subtly different implementation is how a page ends up indexed one way when it is edited
// and another way when it is imported.
public static class ContentPagePlainText
{
    // Concatenates heading text, stripped richtext HTML, card title+body, published callout text and
    // button labels. Dividers, summary lists and the search/results/pagenav widgets contribute
    // nothing: they carry no prose an author would expect to find a page by.
    public static string Extract(IReadOnlyList<ContentNode> tree, IHtmlRenderingService htmlRenderer)
    {
        var parts = new List<string>();

        foreach (var widget in ContentTreeWalker.AllWidgets(tree))
        {
            var text = widget.Type switch
            {
                "heading"   => widget.GetString("text"),
                "richtext"  => htmlRenderer.StripTagsToPlainText(widget.GetString("html")),
                "card"      => JoinNonEmpty(widget.GetString("title"), widget.GetString("body")),
                "published" => widget.GetString("text"),
                // Label only. A button has the same shape as a card — a label plus a destination —
                // and the label is the part a visitor would search for. The destination is a URL,
                // and indexing it would make a search for a path segment match every page that
                // merely links there.
                "button"    => widget.GetString("text"),
                // Labels only, and never listKey. The label is prose a visitor might search for;
                // listKey is an internal identifier, and indexing it would make a search for a list
                // name match every page that happens to carry its sign-up control.
                "subscribe" => JoinNonEmpty(widget.GetString("text"), widget.GetString("textSubscribed")),
                // The alt text and caption describe the image; the credit names who made it.
                "image"     => JoinNonEmpty(widget.GetString("alt"), widget.GetString("caption")),
                _           => null
            };

            if (!string.IsNullOrWhiteSpace(text))
                parts.Add(text);
        }

        return string.Join(" ", parts);
    }

    private static string? JoinNonEmpty(params string?[] values)
    {
        var joined = string.Join(" ", values.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrEmpty(joined) ? null : joined;
    }
}
