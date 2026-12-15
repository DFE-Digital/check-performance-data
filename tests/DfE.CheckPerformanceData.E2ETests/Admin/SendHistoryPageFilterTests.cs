using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// The send history can be narrowed to the sends about one page. Two sends are seeded, each about its
// own page, so choosing one page must leave only that page's send in the table.
[Collection("E2E")]
public sealed class SendHistoryPageFilterTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

    private async Task SignInAsAdminAsync()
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

    private static async Task<Guid> PageIdOfAsync(Npgsql.NpgsqlConnection conn, Guid sendId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT page_node_id FROM notification_sends WHERE id = @id";
        cmd.Parameters.AddWithValue("id", sendId);
        return (Guid)(await cmd.ExecuteScalarAsync())!;
    }

    [SkippableFact]
    public async Task ChoosingAPage_NarrowsTheTable_ToThatPagesSends()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var first = await NotificationSendSeedHelper.SeedSentSendAsync(conn, "E2E filter one");
        var second = await NotificationSendSeedHelper.SeedSentSendAsync(conn, "E2E filter two");
        try
        {
            var firstPageId = await PageIdOfAsync(conn, first);
            await SignInAsAdminAsync();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/sends");
            var table = Page.Locator("main.admin-main table.govuk-table");
            await Expect(table).ToContainTextAsync(first.ToString("N"));
            await Expect(table).ToContainTextAsync(second.ToString("N"));

            await Page.Locator("#send-history-page").SelectOptionAsync(firstPageId.ToString());
            await Page.GetByRole(AriaRole.Button, new() { Name = "Filter" }).ClickAsync();

            await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex($"pageId={firstPageId}"));
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("1 send for this page");
            await Expect(table).ToContainTextAsync(first.ToString("N"));
            await Expect(table).Not.ToContainTextAsync(second.ToString("N"));
            await Expect(Page.Locator("#send-history-page")).ToHaveValueAsync(firstPageId.ToString());

            // The drill-in's back link keeps the filter.
            await table.GetByRole(AriaRole.Link, new() { Name = first.ToString("N") }).First.ClickAsync();
            await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Back to send history" }))
                .ToHaveAttributeAsync("href", $"/admin/notifications/sends?pageId={firstPageId}");
        }
        finally
        {
            await NotificationSendSeedHelper.CleanupAsync(conn, first);
            await NotificationSendSeedHelper.CleanupAsync(conn, second);
        }
    }

    [SkippableFact]
    public async Task SendHistory_ShowsADigestSend()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var send = await NotificationSendSeedHelper.SeedSentSendAsync(conn, "E2E digest");
        try
        {
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "UPDATE notification_sends SET kind = 'DailyDigest', page_node_id = NULL WHERE id = @id";
                cmd.Parameters.AddWithValue("id", send);
                await cmd.ExecuteNonQueryAsync();
            }
            await SignInAsAdminAsync();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/sends");

            var row = Page.Locator("main.admin-main table.govuk-table tr", new() { HasText = send.ToString("N") });
            await Expect(row).ToContainTextAsync("Daily summary");
            await Expect(row).Not.ToContainTextAsync("Page no longer exists");
        }
        finally
        {
            await NotificationSendSeedHelper.CleanupAsync(conn, send);
        }
    }

    [SkippableFact]
    public async Task AGarbledPageId_ShowsTheWholeHistory()
    {
        await SignInAsAdminAsync();

        var response = await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/sends?pageId=not-a-guid");

        Assert.Equal(200, response!.Status);
        await Expect(Page.Locator("h1")).ToHaveTextAsync("Send history");
        await Expect(Page.Locator("main.admin-main")).Not.ToContainTextAsync("for this page");
    }

    [SkippableFact]
    public async Task ThePageFollowersDetail_ListsThePagesSends_AndLinksToTheFilteredHistory()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var send = await NotificationSendSeedHelper.SeedSentSendAsync(conn, "E2E page detail");
        try
        {
            var pageId = await PageIdOfAsync(conn, send);
            await SignInAsAdminAsync();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/pages/{pageId}");

            await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Emails sent about this page" })).ToBeVisibleAsync();
            var table = Page.Locator("#page-sends ~ div table.govuk-table");
            await Expect(table).ToContainTextAsync(send.ToString("N"));
            await Page.GetByRole(AriaRole.Link, new() { Name = "See all emails sent about this page" }).ClickAsync();
            await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex($"/admin/notifications/sends[?]pageId={pageId}"));
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("1 send for this page");
        }
        finally
        {
            await NotificationSendSeedHelper.CleanupAsync(conn, send);
        }
    }
}
