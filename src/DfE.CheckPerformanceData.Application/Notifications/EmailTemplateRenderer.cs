using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Turns a template's stored subject/body and a trigger's placeholder catalogue into the text
/// actually handed to GOV.UK Notify. Pure string work — no database access — so it is unit-testable
/// without Postgres and reusable by the preview pane, the outbox drain and the publish-and-notify
/// preview alike.
/// </summary>
public static partial class EmailTemplateRenderer
{
    // {{ Name }} — our own syntax, deliberately distinct from Notify's ((…)). The name group is
    // anything but braces, trimmed; matching is case-insensitive.
    [GeneratedRegex(@"\{\{\s*([^{}]*?)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    // Notify's own placeholder syntax. Never substituted here — a leftover one is a validation
    // error, not something this renderer resolves — but recognised so callers can find it.
    [GeneratedRegex(@"\(\(\s*([^()]+?)\s*\)\)", RegexOptions.CultureInvariant)]
    private static partial Regex NotifyStylePlaceholder();

    public static RenderedTemplate Render(
        string trigger, string subject, string body,
        IReadOnlyDictionary<string, string?> values, string? linkBaseUrl)
    {
        var definition = EmailTemplateCatalogue.ForTrigger(trigger);
        var rejected = new List<string>();

        var renderedSubject = Interpolate(subject, definition, values, linkBaseUrl, inSubject: true, rejected);
        var renderedBody = Interpolate(body, definition, values, linkBaseUrl, inSubject: false, rejected);

        return new RenderedTemplate
        {
            Subject = renderedSubject,
            Body = renderedBody,
            RejectedLinks = rejected.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    /// <summary>Distinct placeholder names in <paramref name="text"/>, in order of first appearance.</summary>
    public static IReadOnlyList<string> PlaceholdersIn(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];

        return Placeholder().Matches(text)
            .Select(m => m.Groups[1].Value.Trim())
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<string> NotifyStylePlaceholdersIn(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];

        return NotifyStylePlaceholder().Matches(text)
            .Select(m => m.Groups[1].Value.Trim())
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string Interpolate(
        string text, EmailTriggerDefinition? definition, IReadOnlyDictionary<string, string?> values,
        string? linkBaseUrl, bool inSubject, List<string> rejected)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        return Placeholder().Replace(text, match =>
        {
            var name = match.Groups[1].Value.Trim();
            var placeholder = definition?.Placeholders
                .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

            // Not offered by this trigger, or nothing supplied: a gap, never the raw syntax.
            if (placeholder is null) return string.Empty;

            values.TryGetValue(name, out var value);
            // A key match may also arrive with different casing than the placeholder's canonical name.
            if (value is null)
            {
                var found = values.FirstOrDefault(
                    pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase));
                value = found.Value;
            }

            if (placeholder.Kind == PlaceholderKind.Url)
            {
                if (EmailLinkGuard.TryCheck(value, linkBaseUrl, out var normalised)) return normalised;

                rejected.Add(placeholder.Name);
                return string.Empty;
            }

            return inSubject ? NotifyMarkdownEscaper.Flatten(value) : NotifyMarkdownEscaper.Escape(value);
        });
    }
}
