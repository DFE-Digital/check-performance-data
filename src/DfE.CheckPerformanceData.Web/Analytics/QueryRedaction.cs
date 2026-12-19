using DfE.CheckPerformanceData.Application.Notifications;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;

namespace DfE.CheckPerformanceData.Web.Analytics;

/// <summary>
/// Masks the values of query-string parameters that carry pupil names or an
/// email address before the web_request analytics event is sent,
/// masks the token segment of the notification token paths, and says which pages
/// must not run third-party analytics. The custom events already omit the term;
/// this closes the request_query side channel.
/// </summary>
public static class QueryRedaction
{
    private static readonly HashSet<string> RedactedParams =
        new(StringComparer.OrdinalIgnoreCase) { "includedSearch", "nonIncludedSearch", "query", SubscriberFilterParam, SignInIntentParam };

    // The one-time value on the return from a sign-in that follows a page or joins a list. It is
    // live for 30 minutes and works once, so third parties never see it.
    private const string SignInIntentParam = "intent";

    // The subscriber filter on the page edit screen (PageTreeAdminController). It can hold an
    // email address a signed-in admin typed, so it is masked like the pupil-name parameters.
    private const string SubscriberFilterParam = "fq";

    public const string Mask = EmailLinkRedaction.Marker;

    /// <summary>
    /// Whether <paramref name="key"/> is one of the pupil-name-carrying params that
    /// must be masked. Shared with <see cref="QueryRedactionEventEnricher"/>, which
    /// applies the same denylist directly to <c>Event.RequestQuery</c>'s
    /// dictionary shape rather than via this string helper.
    /// </summary>
    public static bool IsRedactedParam(string key) => RedactedParams.Contains(key);

    // Every route the subscriber-administration search and person screens live under. Every query
    // value on a request to one of these is personal (a typed email address or name) or
    // near-personal (which person an admin looked at), so nothing there belongs in analytics —
    // unlike the pupil-name denylist above, which protects specific parameters on public pages that
    // are otherwise fine to see in BigQuery.
    private const string FullyRedactedPathPrefix = "/admin/notifications/";

    /// <summary>
    /// Whether every query value on a request to <paramref name="path"/> must be masked,
    /// regardless of parameter name. Case-insensitive; matches the prefix and anything under it.
    /// </summary>
    public static bool IsFullyRedactedPath(string? path) =>
        path is not null && CollapseSlashes(path).StartsWith(FullyRedactedPathPrefix, StringComparison.OrdinalIgnoreCase);

    // The router does not match a path with a repeated slash, so a mangled link ("//notifications/...")
    // is a 404, but the request log still records it and the token in it is live. Every path test
    // here looks at the path with repeated slashes collapsed, so it cannot be dodged that way.
    private static string CollapseSlashes(string path)
    {
        if (!path.Contains("//", StringComparison.Ordinal))
        {
            return path;
        }

        var builder = new System.Text.StringBuilder(path.Length);
        foreach (var c in path)
        {
            if (c != '/' || builder.Length == 0 || builder[^1] != '/')
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    // Public pages whose path carries a live token. The confirm token completes a mailing-list
    // sign-up on the address owner's behalf. The preferences and unsubscribe tokens live for
    // months (Notifications:LinkLifetimeMonths) and can change or stop every subscription that
    // person has. Nothing third party should see
    // them, even though these pages sit outside /admin entirely. The email log masks the same
    // links, so the prefixes come from the one rule in EmailLinkRedaction.
    private static readonly IReadOnlyList<string> TokenPathPrefixes = EmailLinkRedaction.TokenPathPrefixes;

    // The page shown after a sign-up is confirmed. It has no token in its path but it renders the
    // live preferences link, so it is kept from third parties like the token pages.
    private const string NotificationsRoot = "/notifications";

    private const string SignupConfirmedPath = "/notifications/confirmed";

    // The page edit screen lists the subscribers of the page, with their email addresses.
    private const string AdminPagesPrefix = "/admin/pages/";
    private const string AdminPageEditSuffix = "/edit";

    /// <summary>
    /// <see cref="SuppressesThirdPartyAnalytics(string?)"/> for the response being written. The 404
    /// and error pages are re-executed, so the request path is theirs, while the address bar still
    /// holds the original URL. A mangled token link or an exception on a token page is therefore
    /// checked by its original path too. The layouts and the security headers both use this.
    /// </summary>
    public static bool SuppressesThirdPartyAnalytics(HttpContext context) =>
        SuppressesThirdPartyAnalytics(context.Request.Path.Value)
        || SuppressesThirdPartyAnalytics(context.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalPath)
        || SuppressesThirdPartyAnalytics(context.Features.Get<IExceptionHandlerPathFeature>()?.Path);

    /// <summary>
    /// Whether third-party analytics (tag manager, session recording) must not run on a request to
    /// <paramref name="path"/>, and the referrer sent when leaving it must be suppressed. True for
    /// every fully-redacted admin path, the public token pages (confirm, preferences, unsubscribe),
    /// every public notifications page (the list join form, the page follow action and the sign-up pages) and the admin page edit screen (<c>/admin/pages/{guid}/edit</c>).
    /// Case-insensitive. A trailing slash makes no difference.
    /// </summary>
    public static bool SuppressesThirdPartyAnalytics(string? path)
    {
        if (path is null)
        {
            return false;
        }

        path = CollapseSlashes(path);
        if (IsFullyRedactedPath(path)
            || TokenPathPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var trimmed = path.TrimEnd('/');
        return trimmed.Equals(SignupConfirmedPath, StringComparison.OrdinalIgnoreCase)
            || IsNotificationsPath(trimmed)
            || IsAdminPageEditPath(trimmed);
    }

    // Every public notifications page: the list join form, the page follow action, the sign-up
    // pages and the token pages. Their paths and referrers can carry a list key, a page id or an
    // address entered on the form, so none of them goes to a third party.
    private static bool IsNotificationsPath(string trimmedPath) =>
        trimmedPath.Equals(NotificationsRoot, StringComparison.OrdinalIgnoreCase)
        || trimmedPath.StartsWith(NotificationsRoot + "/", StringComparison.OrdinalIgnoreCase);

    private static bool IsAdminPageEditPath(string trimmedPath)
    {
        // "/admin/pages/edit" matches both the prefix and the suffix with no room for an id
        // between them, so check the length first: a negative slice would throw on every
        // anonymous request for that path.
        if (trimmedPath.Length <= AdminPagesPrefix.Length + AdminPageEditSuffix.Length
            || !trimmedPath.StartsWith(AdminPagesPrefix, StringComparison.OrdinalIgnoreCase)
            || !trimmedPath.EndsWith(AdminPageEditSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var id = trimmedPath.AsSpan(
            AdminPagesPrefix.Length,
            trimmedPath.Length - AdminPagesPrefix.Length - AdminPageEditSuffix.Length);
        return Guid.TryParse(id, out _);
    }

    /// <summary>
    /// Replaces the token segment of a notification token path (confirm, preferences, unsubscribe)
    /// with <see cref="Mask"/>, so the token never reaches the request log or the analytics event.
    /// Returns <paramref name="path"/> unchanged when it is not a token path or has no token.
    /// Case-insensitive; keeps any segments after the token.
    /// </summary>
    public static string? RedactPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path;
        }

        var normalised = CollapseSlashes(path);
        foreach (var prefix in TokenPathPrefixes)
        {
            if (!normalised.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || normalised.Length == prefix.Length)
            {
                continue;
            }

            var tokenEnd = normalised.IndexOf('/', prefix.Length);
            return string.Concat(
                normalised.AsSpan(0, prefix.Length),
                Mask,
                tokenEnd < 0 ? ReadOnlySpan<char>.Empty : normalised.AsSpan(tokenEnd));
        }

        return path;
    }

    public static string? Redact(string? query, bool maskAll = false)
    {
        if (string.IsNullOrEmpty(query))
        {
            return query;
        }

        var parsed = QueryHelpers.ParseQuery(query.StartsWith('?') ? query : "?" + query);
        if (!maskAll && !parsed.Keys.Any(IsRedactedParam))
        {
            return query;
        }

        var builder = new QueryBuilder();
        foreach (var (key, values) in parsed)
        {
            foreach (var value in values)
            {
                var masked = (maskAll || IsRedactedParam(key)) && !string.IsNullOrEmpty(value)
                    ? Mask
                    : value ?? string.Empty;
                builder.Add(key, masked);
            }
        }

        // QueryBuilder emits a leading '?'; mirror the input's shape.
        var result = builder.ToQueryString().Value ?? string.Empty;
        return query.StartsWith('?') ? result : result.TrimStart('?');
    }
}
