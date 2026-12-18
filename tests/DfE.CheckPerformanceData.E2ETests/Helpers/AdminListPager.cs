using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Xunit.Sdk;

namespace DfE.CheckPerformanceData.E2ETests.Helpers;

/// <summary>
/// Finds a row on a paged admin list. Each admin list shows one page of CMS:PageLength rows, so a
/// row that a test made is not always on page one. These helpers start at the first page and follow
/// the pager's Next link. Tests run in parallel, and another test can add a row that moves the row
/// to the next page between two page loads. So the search starts again from page one once before it
/// gives up. Use the page's own search instead when the list has one. A page with two paged tables
/// has a pager for each, in an element with a test id. Give that test id to follow one pager only.
/// </summary>
public static partial class AdminListPager
{
    private const int MaxPages = 200;

    /// <summary>Goes to the page of the list that shows <paramref name="row"/>. False when no page shows
    /// it; the browser is then on the last page. <paramref name="pagerTestId"/> names the pager to
    /// follow when the page has more than one.</summary>
    public static async Task<bool> TryGotoPageWithAsync(
        IPage page, string firstPageUrl, ILocator row, string? pagerTestId = null)
    {
        const string nextLink = ".govuk-pagination__next a[rel=next]";
        var nextSelector = pagerTestId is null ? nextLink : $"[data-testid='{pagerTestId}'] {nextLink}";
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await page.GotoAsync(firstPageUrl);
            for (var visited = 0; visited < MaxPages; visited++)
            {
                if (await row.CountAsync() > 0) return true;

                var next = page.Locator(nextSelector);
                if (await next.CountAsync() == 0) break;
                var href = await next.GetAttributeAsync("href");
                await page.GotoAsync(new Uri(new Uri(page.Url), href).ToString());
            }
        }

        return false;
    }

    /// <summary>Goes to the page of the list that shows <paramref name="row"/>, or fails the test with a
    /// message that names <paramref name="what"/> and the list.</summary>
    public static async Task GotoPageWithAsync(
        IPage page, string firstPageUrl, ILocator row, string what, string? pagerTestId = null)
    {
        if (!await TryGotoPageWithAsync(page, firstPageUrl, row, pagerTestId))
        {
            throw new XunitException($"Expected {what} on a page of {firstPageUrl}, but no page shows it.");
        }
    }

    /// <summary>Reads every page of the list through <paramref name="client"/> and returns their HTML,
    /// first page first. The client's own SendAsync adds the sign-in cookie.</summary>
    public static async Task<IReadOnlyList<string>> ReadAllPagesAsync(TestHttpClient client, string firstPageUrl)
    {
        var bodies = new List<string>();
        var url = firstPageUrl;
        while (url is not null && bodies.Count < MaxPages)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync();
            bodies.Add(body);

            var next = NextLink().Match(body);
            url = next.Success ? new Uri(new Uri(url), WebUtility.HtmlDecode(next.Groups[1].Value)).ToString() : null;
        }

        return bodies;
    }

    /// <summary>The HTML of the first page of the list that contains <paramref name="text"/>, or fails
    /// the test with a message that names the text and the list.</summary>
    public static async Task<string> ReadPageWithAsync(TestHttpClient client, string firstPageUrl, string text)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var match = (await ReadAllPagesAsync(client, firstPageUrl))
                .FirstOrDefault(b => b.Contains(text, StringComparison.Ordinal));
            if (match is not null) return match;
        }

        throw new XunitException($"Expected '{text}' on a page of {firstPageUrl}, but no page shows it.");
    }

    [GeneratedRegex("<a [^>]*href=\"([^\"]+)\" rel=\"next\"")]
    private static partial Regex NextLink();
}
