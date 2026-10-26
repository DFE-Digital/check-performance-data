using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// At a phone width, none of the notifications admin screens should force the whole page to scroll
// sideways — a wide table is expected to scroll within itself, but the page around it (headings,
// tiles, the pager) must fit. The stats page, the two send-history screens and the two email log
// screens all carry the widest tables in the module, so they are the ones worth pinning here, and
// only with real rows in the tables: an empty state renders none of the wide markup that could
// overflow.
[Collection("E2E")]
public sealed class NotificationSendHistoryViewportTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

    private async Task SignInAsAdminOnThePageAsync()
    {
        await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
        var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
        if (!string.IsNullOrEmpty(cookie))
        {
            var parts = cookie.Split('=', 2);
            await Page.Context.AddCookiesAsync(
                [new Microsoft.Playwright.Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
        }
    }

    private async Task<int> PageScrollWidthAsync() =>
        await Page.EvaluateAsync<int>("document.documentElement.scrollWidth");

    private async Task<int> ViewportWidthAsync() =>
        await Page.EvaluateAsync<int>("document.documentElement.clientWidth");

    // document.documentElement.scrollWidth (checked above) is blind to an element that an
    // ancestor clips — an ancestor with overflow-x: hidden, say — even though that element's own
    // box still runs past the viewport and the reader still can't reach the rest of it. Walking
    // every element's own bounding rect catches an element that is genuinely positioned or sized
    // wider than the viewport, regardless of what any ancestor does. Elements inside a pane that
    // is deliberately scrollable sideways (the wide tables) are excluded — that is the one place
    // content is allowed to run wider than the viewport, because the pane itself gives a way to
    // reach it. The exclusion starts from the element's parent, not the element itself, so the
    // pane's own box (and anything else, if the pane itself ever grew past the viewport) is still
    // measured — only what the pane contains is exempt.
    //
    // Neither of those catches an unbroken run of text (a long token with no space to wrap at)
    // overflowing its own block: with the default overflow: visible, a block keeps its laid-out
    // width and the extra text simply paints outside it, so the block's own bounding rect never
    // grows and no ancestor's scrollWidth needs to either — the overflow is real, but invisible to
    // both of the checks above. Only that block's own scrollWidth exceeding its clientWidth shows
    // it, which is why the free-text elements a send's own subject, page title or template name
    // can land in (the drill-in heading, a summary-list value, a table cell) get their own check
    // in addition, rather than a body-wide one that would also flag ordinary sub-pixel rounding on
    // completely unrelated elements (a button, a skip link) with no real bug behind it.
    private async Task<string[]> ElementsExtendingPastTheViewportAsync() =>
        await Page.EvaluateAsync<string[]>("""
            (() => {
                const clientWidth = document.documentElement.clientWidth;
                const found = [];
                document.querySelectorAll('body *').forEach(el => {
                    if (el.parentElement?.closest('.moj-scrollable-pane') || el.parentElement?.closest('.sa-table-scroll')) return;
                    const rect = el.getBoundingClientRect();
                    if (rect.width > 0 && rect.right > clientWidth + 1) {
                        found.push(el.tagName + '.' + (el.className || '') + ' (bounding rect past viewport)');
                    }
                });
                document.querySelectorAll(
                    'h1, .govuk-summary-list__value, .govuk-table__cell'
                ).forEach(el => {
                    if (el.parentElement?.closest('.moj-scrollable-pane') || el.parentElement?.closest('.sa-table-scroll')) return;
                    if (el.scrollWidth > el.clientWidth + 2) {
                        found.push(el.tagName + '.' + (el.className || '') + ' (own text overflows its box)');
                    }
                });
                return found;
            })()
            """);

    [SkippableFact]
    public async Task StatsSendHistoryAndEmailLogPages_HaveNoPageLevelHorizontalScroll_At375px_WithDataPresent()
    {
        await using var conn = await NotificationSendSeedHelper.TryConnectAsync();
        Skip.IfNot(conn is not null, NotificationSendSeedHelper.UnavailableReason);

        var sendId = await NotificationSendSeedHelper.SeedSentSendAsync(
            conn!, "E2E viewport check");
        var logEntryId = await NotificationSendSeedHelper.SeedFailedEmailLogEntryAsync(
            conn!, "E2E viewport check");
        try
        {
            await SignInAsAdminOnThePageAsync();
            await Page.SetViewportSizeAsync(375, 800);

            foreach (var path in new[]
                     {
                         "/admin/notifications/stats",
                         "/admin/notifications/sends",
                         $"/admin/notifications/sends/{sendId}",
                         "/admin/notifications/email-log",
                         $"/admin/notifications/email-log/{logEntryId}"
                     })
            {
                var response = await Page.GotoAsync($"{_fixture.BaseUrl}{path}");
                Assert.NotNull(response);
                Assert.Equal(200, response!.Status);

                var viewportWidth = await ViewportWidthAsync();
                var scrollWidth = await PageScrollWidthAsync();
                Assert.True(
                    scrollWidth <= viewportWidth,
                    $"{path}: page scrollWidth {scrollWidth} exceeds the {viewportWidth}px viewport.");

                var overflowing = await ElementsExtendingPastTheViewportAsync();
                Assert.True(
                    overflowing.Length == 0,
                    $"{path}: element(s) extend past the {viewportWidth}px viewport: {string.Join(", ", overflowing)}");
            }
        }
        finally
        {
            await NotificationSendSeedHelper.CleanupAsync(conn!, sendId);
            await NotificationSendSeedHelper.CleanupEmailLogEntryAsync(conn!, logEntryId);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
