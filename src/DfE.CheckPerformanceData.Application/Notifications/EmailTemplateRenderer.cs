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
        var renderedBody = Interpolate(
            WithUnsubscribeFooter(trigger, body, values), definition, values, linkBaseUrl, inSubject: false, rejected);

        // A template that needs the footer link and has no usable value is not sendable: an email
        // with no way to stop it must never go out.
        if (NeedsUnsubscribeFooter(trigger, body) && string.IsNullOrWhiteSpace(ValueOf(values, UnsubscribePlaceholder)))
        {
            rejected.Add(UnsubscribePlaceholder);
        }

        return new RenderedTemplate
        {
            Subject = renderedSubject,
            Body = renderedBody,
            RejectedLinks = rejected.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };
    }

    private const string UnsubscribePlaceholder = "UnsubscribeUrl";

    // Markdown, because the body goes to Notify as Markdown.
    private const string DigestUnsubscribeFooter =
        "\n\n[Stop getting emails about the pages you follow]({{" + UnsubscribePlaceholder + "}})";

    // The same, for a page-change or welcome email.
    private const string PageUnsubscribeFooter =
        "\n\n[Stop getting emails about this page]({{" + UnsubscribePlaceholder + "}})";

    private const string ListUnsubscribeFooter =
        "\n\n[Leave this mailing list]({{" + UnsubscribePlaceholder + "}})";

    // A digest covers every page the person follows, so its link says so. A list email leaves the list.
    private static string FooterFor(string trigger) => trigger switch
    {
        EmailTemplateTriggers.ListJoined => ListUnsubscribeFooter,
        EmailTemplateTriggers.PageDigest => DigestUnsubscribeFooter,
        _ => PageUnsubscribeFooter
    };

    // The one place that decides about the footer, so a real send, a preview and a test send all
    // show the same email. A page-change or welcome body that places the link itself gets nothing added, so
    // there is never a second link. With no link value there is nothing to point at, so no footer is
    // added and Render marks the email as not sendable.
    private static string WithUnsubscribeFooter(
        string trigger, string body, IReadOnlyDictionary<string, string?> values)
    {
        if (!NeedsUnsubscribeFooter(trigger, body)) return body;
        if (string.IsNullOrWhiteSpace(ValueOf(values, UnsubscribePlaceholder))) return body;
        return body.TrimEnd() + FooterFor(trigger);
    }

    // True for a page-change or welcome body that does not place the unsubscribe link itself.
    private static bool NeedsUnsubscribeFooter(string trigger, string body) =>
        trigger is EmailTemplateTriggers.PagePublished or EmailTemplateTriggers.PageFollowWelcome
            or EmailTemplateTriggers.ListJoined
            or EmailTemplateTriggers.PageDigest
        && !PlaceholdersIn(body).Contains(UnsubscribePlaceholder, StringComparer.OrdinalIgnoreCase);

    // Looks a value up by name, ignoring case, like Interpolate does.
    private static string? ValueOf(IReadOnlyDictionary<string, string?> values, string name)
    {
        if (values.TryGetValue(name, out var value)) return value;
        return values.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
    }

    /// <summary>Distinct placeholder names in <paramref name="text"/>, in order of first
    /// appearance — the name part only, with any <c>|fallback</c> stripped.</summary>
    public static IReadOnlyList<string> PlaceholdersIn(string text) =>
        PlaceholderTokensIn(text).Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Every <c>{{Name}}</c> or <c>{{Name|fallback}}</c> token in <paramref name="text"/>,
    /// split into its name and optional fallback (null when no <c>|</c> was present). Not
    /// de-duplicated: a validator checking a fallback needs every occurrence, not just the first.</summary>
    public static IReadOnlyList<(string Name, string? Fallback)> PlaceholderTokensIn(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];

        return Placeholder().Matches(text)
            .Select(m => SplitToken(m.Groups[1].Value))
            .Where(t => t.Name.Length > 0)
            .ToList();
    }

    // Splits on the FIRST '|' only. A fallback is free text, and the validator checks only its
    // length, so a fallback can contain a further '|'. It stays part of the fallback.
    private static (string Name, string? Fallback) SplitToken(string raw)
    {
        var bar = raw.IndexOf('|');
        if (bar < 0) return (raw.Trim(), null);

        var name = raw[..bar].Trim();
        var fallback = raw[(bar + 1)..].Trim();
        return (name, fallback);
    }

    /// <summary>Names of link placeholders in <paramref name="text"/> that are not the whole
    /// address of a Markdown link, or standing apart, and instead touch other
    /// characters. Such a placeholder could be built into another site's address.</summary>
    public static IReadOnlyList<string> MisplacedLinkPlaceholders(string text, EmailTriggerDefinition? definition)
    {
        if (string.IsNullOrEmpty(text) || definition is null) return [];

        var found = new List<string>();
        foreach (Match match in Placeholder().Matches(text))
        {
            var name = SplitToken(match.Groups[1].Value).Name;
            var placeholder = definition.Placeholders
                .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (placeholder is not { Kind: PlaceholderKind.Url }) continue;
            if (IsWellPlacedLink(text, match)) continue;
            if (!found.Contains(placeholder.Name, StringComparer.OrdinalIgnoreCase)) found.Add(placeholder.Name);
        }

        return found;
    }

    // A link placeholder is safe in two places only. (a) As a whole Markdown destination: "](" just
    // before it and ")" just after. (b) Standing apart outside any "](…)": the start of the text or
    // white space before it, and the end, white space or sentence punctuation after it. Brackets,
    // quotes and a "(" that merely look like boundaries are not enough, because a destination can
    // hold them: "[x](https://tracker.example/r({{ManageUrl}}))" would send the token to the tracker.
    private static bool IsWellPlacedLink(string text, Match match)
    {
        if (IsInsideDestination(text, match, out var wholeDestination)) return wholeDestination;

        var start = match.Index;
        var end = match.Index + match.Length;

        if (start != 0 && !char.IsWhiteSpace(text[start - 1])) return false;

        if (end >= text.Length || char.IsWhiteSpace(text[end])) return true;
        return ".,;:!?".Contains(text[end]) && (end + 1 >= text.Length || char.IsWhiteSpace(text[end + 1]));
    }

    // True when the match sits inside an authored "](…)" destination. A destination ends at the
    // first ")" that is not inside a placeholder (the same shape Notify reads); one that is never
    // closed runs to the end of the text, so it counts as inside too.
    private static bool IsInsideDestination(string text, Match match, out bool wholeDestination)
    {
        wholeDestination = false;
        var from = 0;
        while (true)
        {
            var open = text.IndexOf("](", from, StringComparison.Ordinal);
            if (open < 0 || open + 2 > match.Index) return false;

            var inner = open + 2;
            var close = inner;
            while (close < text.Length && text[close] != ')')
            {
                var token = text[close] == '{' ? Placeholder().Match(text, close) : Match.Empty;
                close += token.Success && token.Index == close ? token.Length : 1;
            }

            if (match.Index + match.Length <= close)
            {
                wholeDestination = match.Index == inner && match.Index + match.Length == close && close < text.Length;
                return true;
            }

            from = Math.Max(close, inner);
        }
    }

    /// <summary>Names of placeholders that carry a person's own details (a name, a title) but sit
    /// inside the address of an authored link. The address could belong to another site, which
    /// would then receive them.</summary>
    public static IReadOnlyList<string> PlaceholdersInsideLinkAddresses(string text, EmailTriggerDefinition? definition)
    {
        if (string.IsNullOrEmpty(text) || definition is null) return [];

        var found = new List<string>();
        foreach (Match match in Placeholder().Matches(text))
        {
            var name = SplitToken(match.Groups[1].Value).Name;
            var placeholder = definition.Placeholders
                .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (placeholder is null or { Kind: PlaceholderKind.Url }) continue;
            if (!IsInsideDestination(text, match, out _)) continue;
            if (!found.Contains(placeholder.Name, StringComparer.OrdinalIgnoreCase)) found.Add(placeholder.Name);
        }

        return found;
    }

    /// <summary>True when <paramref name="text"/> holds a curly bracket that is not part of a whole
    /// <c>{{Name}}</c> token, such as <c>{{{Name}}}</c>, <c>{{Name}</c> or <c>{Name}}</c>.</summary>
    public static bool HasStrayBraces(string text) =>
        !string.IsNullOrEmpty(text) && Placeholder().Replace(text, string.Empty).AsSpan().IndexOfAny('{', '}') >= 0;

    /// <summary>True when <paramref name="text"/> holds a token with no name, such as
    /// <c>{{}}</c> or <c>{{|fallback}}</c>.</summary>
    public static bool HasUnnamedPlaceholder(string text) =>
        !string.IsNullOrEmpty(text)
        && Placeholder().Matches(text).Any(m => SplitToken(m.Groups[1].Value).Name.Length == 0);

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
            var (name, fallback) = SplitToken(match.Groups[1].Value);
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

            // A name or title inside an authored link address would go to whichever site the
            // address names, so it is refused. A link placeholder is judged below, on its own rules.
            if (placeholder.Kind != PlaceholderKind.Url && IsInsideDestination(text, match, out _))
            {
                rejected.Add(placeholder.Name);
                return string.Empty;
            }

            // Built by the service, which escapes each title and checks each link as it goes. A
            // subject never carries one (the validator refuses it), so a stray value is dropped.
            // The value is checked again here: a value with an unsafe link is left out, and the
            // email is not sendable.
            if (placeholder.Kind == PlaceholderKind.Markdown)
            {
                if (inSubject || string.IsNullOrEmpty(value)) return string.Empty;
                if (MarkdownIsSafe(value, linkBaseUrl)) return value;

                rejected.Add(placeholder.Name);
                return string.Empty;
            }

            if (placeholder.Kind == PlaceholderKind.Url)
            {
                // A private link never belongs in a subject (the validator refuses it too).
                if (inSubject)
                {
                    rejected.Add(placeholder.Name);
                    return string.Empty;
                }

                // Defence in depth: the validator refuses a link placeholder inside other text, but
                // a version saved before that rule, or written past the validator, must not send a
                // private link to another site.
                if (!IsWellPlacedLink(text, match))
                {
                    rejected.Add(placeholder.Name);
                    return string.Empty;
                }

                if (EmailLinkGuard.TryCheck(value, linkBaseUrl, out var normalised)) return normalised;

                rejected.Add(placeholder.Name);
                return string.Empty;
            }

            // A blank value falls back to the author's own text (escaped exactly like a real
            // value, never trusted as markup) when one was given; with none, blank stays empty —
            // the pre-existing behaviour for every placeholder that carries no fallback.
            if (string.IsNullOrWhiteSpace(value) && fallback is not null)
            {
                return inSubject ? NotifyMarkdownEscaper.Flatten(fallback) : NotifyMarkdownEscaper.Escape(fallback);
            }

            return inSubject ? NotifyMarkdownEscaper.Flatten(value) : NotifyMarkdownEscaper.Escape(value);
        });
    }

    // True when every inline link in a Markdown value passes the link check, and the value holds no
    // unescaped "<" (an HTML tag or an autolink) and no unescaped "]:" (a link reference
    // definition). An escaped character ("\]") is text, so the scan steps over it. A "](" with no
    // closing bracket fails.
    private static bool MarkdownIsSafe(string value, string? linkBaseUrl)
    {
        for (var i = 0; i < value.Length; i++)
        {
            switch (value[i])
            {
                case '\\':
                    i++;
                    break;
                case '<':
                case ']' when i + 1 < value.Length && value[i + 1] == ':':
                    return false;
                case ']' when i + 1 < value.Length && value[i + 1] == '(':
                    var close = value.IndexOf(')', i + 2);
                    if (close < 0 || !EmailLinkGuard.TryCheck(value[(i + 2)..close], linkBaseUrl, out _)) return false;
                    i = close;
                    break;
            }
        }

        return true;
    }
}
