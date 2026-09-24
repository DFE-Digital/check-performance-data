using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// At a phone width, none of the notifications admin screens should force the whole page to scroll
// sideways — a wide table is expected to scroll within itself, but the page around it (headings,
// tiles, the pager) must fit. The stats page and the two send-history screens all carry the widest
// tables in the module, so they are the ones worth pinning here, and only with real rows in the
// tables: an empty state renders none of the wide markup that could overflow.
[Collection("E2E")]
public sealed class NotificationSendHistoryViewportTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

    private async Task SignInAsAdminOnThePageAsync()
    {
        await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
        var cookie = TestHttpClients.ImpersonationCookieHeader;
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

    [SkippableFact]
    public async Task StatsAndSendHistoryPages_HaveNoPageLevelHorizontalScroll_At375px_WithDataPresent()
    {
        await using var conn = await NotificationSendSeedHelper.TryConnectAsync();
        Skip.IfNot(conn is not null, NotificationSendSeedHelper.UnavailableReason);

        var sendId = await NotificationSendSeedHelper.SeedSentSendAsync(
            conn!, "E2E viewport check");
        try
        {
            await SignInAsAdminOnThePageAsync();
            await Page.SetViewportSizeAsync(375, 800);

            foreach (var path in new[]
                     {
                         "/admin/notifications/stats",
                         "/admin/notifications/sends",
                         $"/admin/notifications/sends/{sendId}"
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
            }
        }
        finally
        {
            await NotificationSendSeedHelper.CleanupAsync(conn!, sendId);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
