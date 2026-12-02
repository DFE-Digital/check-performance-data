using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;

namespace DfE.CheckPerformanceData.Web.Analytics;

/// <summary>
/// Masks the values of query-string parameters that carry pupil names before
/// the web_request analytics event is sent (AB#286387 R3). The custom events
/// already omit the term; this closes the request_query side channel.
/// </summary>
public static class QueryRedaction
{
    private static readonly HashSet<string> RedactedParams =
        new(StringComparer.OrdinalIgnoreCase) { "includedSearch", "nonIncludedSearch", "query" };

    public const string Mask = "[redacted]";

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
        path is not null && path.StartsWith(FullyRedactedPathPrefix, StringComparison.OrdinalIgnoreCase);

    // The one public page carrying a live, single-use token that can complete a mailing-list
    // sign-up on the address owner's behalf, plus whatever name a stranger typed about them. Its
    // exposure is the same shape as the admin routes above — nothing third party should see it —
    // even though it sits outside /admin entirely.
    private const string ConfirmSignupPathPrefix = "/notifications/confirm/";

    // The preferences page of a subscriber with no DfE Sign-in account. Its token does not expire
    // and can stop every subscription that person has, so it is kept from third parties and from
    // the next page's referrer in the same way.
    private const string TokenPreferencesPathPrefix = "/notifications/preferences/";

    /// <summary>
    /// Whether third-party analytics (tag manager, session recording) must not run on a request to
    /// <paramref name="path"/>, and the referrer sent when leaving it must be suppressed. True for
    /// every fully-redacted admin path, the public confirmation-token page and the preferences page
    /// reached by a token.
    /// </summary>
    public static bool SuppressesThirdPartyAnalytics(string? path) =>
        IsFullyRedactedPath(path)
        || (path is not null
            && (path.StartsWith(ConfirmSignupPathPrefix, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(TokenPreferencesPathPrefix, StringComparison.OrdinalIgnoreCase)));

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
