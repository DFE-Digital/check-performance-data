using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;
using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// What an admin is told when an email is not sent to a blocked (suppressed) address, on each
// screen that sends one, and what the send history says about a person who stopped following a
// page. Each test signs in as the admin in its own browser context. Where the admin's own address
// must be blocked, the context sets the developer email override to a seeded suppressed address,
// so the shared admin address is never blocked.
[Collection("E2E")]
public sealed class NotificationAdminMessagesTests(PlaywrightFixture fixture) : PageTest
{
    private const string BlockedResult =
        "Not sent: this address is blocked because earlier emails to it bounced or an administrator blocked it";

    private const string EmailLogPath = "/admin/notifications/email-log";

    private readonly PlaywrightFixture _fixture = fixture;

    private string Url(string path) => $"{_fixture.BaseUrl}{path}";

    private async Task<IPage> AdminPageAsync(IBrowserContext context, string? ownAddress = null)
    {
        await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
        var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
        Assert.False(string.IsNullOrEmpty(cookie));
        var parts = cookie!.Split('=', 2);
        var cookies = new List<Cookie> { new() { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl } };
        if (ownAddress is not null)
        {
            cookies.Add(new Cookie { Name = "cypd-dev-impersonation-email", Value = ownAddress, Url = _fixture.BaseUrl });
        }

        await context.AddCookiesAsync(cookies);
        var page = await context.NewPageAsync();
        page.SetDefaultNavigationTimeout(60000);
        return page;
    }

    private static void ExpectNoStore(IResponse? response)
    {
        Assert.NotNull(response);
        var cacheControl = response!.Headers.TryGetValue("cache-control", out var value) ? value : "";
        Assert.Contains("no-store", cacheControl);
    }

    private async Task<string> MailingListConfirmationTemplateIdAsync(IPage page)
    {
        // The index is paged, so the link is not always on page one.
        var link = page.GetByRole(AriaRole.Link, new() { Name = "Mailing list confirmation", Exact = true });
        await AdminListPager.GotoPageWithAsync(
            page, Url("/admin/notifications/templates"), link, "the Mailing list confirmation template");
        var href = await link.GetAttributeAsync("href");
        Assert.NotNull(href);
        return href!.TrimEnd('/').Split('/').Last();
    }

    [SkippableFact]
    public async Task TheNotifyTestEmail_ToABlockedAddress_SaysItIsBlocked_AndIsSentNoStore()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var (id, email) = await SendStopAndSuppressionSeedHelper.SeedSuppressedSubscriberAsync(conn);
        try
        {
            await using var context = await Browser.NewContextAsync();
            var page = await AdminPageAsync(context);
            var form = await page.GotoAsync(Url("/admin/notifications/settings/test-email"));
            ExpectNoStore(form);

            await page.Locator("#To").FillAsync(email);
            await page.Locator("#Subject").FillAsync("Blocked address check");
            await page.Locator("#Body").FillAsync("This should not be sent.");
            // The POST answers with a redirect, so the result page is the GET that follows it.
            var response = await page.RunAndWaitForResponseAsync(
                () => page.GetByRole(AriaRole.Button, new() { Name = "Send test email" }).ClickAsync(),
                r => r.Url.EndsWith("/admin/notifications/settings/test-email") && r.Request.Method == "GET" && r.Request.RedirectedFrom is not null);

            ExpectNoStore(response);
            var row = page.Locator("table.govuk-table tbody tr");
            await Expect(row).ToHaveCountAsync(1);
            await Expect(row).ToContainTextAsync(BlockedResult);
            Assert.Equal(0L, await LoggedCountAsync(conn, email));
        }
        finally
        {
            await SendStopAndSuppressionSeedHelper.CleanupSubscriberAsync(conn, id);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task ATemplateTest_ToABlockedTypedAddress_ShowsABlockedResultRow()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var (id, email) = await SendStopAndSuppressionSeedHelper.SeedSuppressedSubscriberAsync(conn);
        try
        {
            await using var context = await Browser.NewContextAsync();
            var page = await AdminPageAsync(context);
            var templateId = await MailingListConfirmationTemplateIdAsync(page);
            await page.GotoAsync(Url($"/admin/notifications/templates/{templateId}/versions/1/test"));

            await page.Locator("#test-addresses").FillAsync(email);
            await page.GetByRole(AriaRole.Button, new() { Name = "Send a test to these addresses" }).ClickAsync();

            var results = page.Locator("table.govuk-table:has(caption:text('What happened')) tbody tr");
            await Expect(results).ToHaveCountAsync(1);
            await Expect(results.Locator("td").Nth(1)).ToHaveTextAsync(BlockedResult);
            Assert.Equal(0L, await LoggedCountAsync(conn, email));
        }
        finally
        {
            await SendStopAndSuppressionSeedHelper.CleanupSubscriberAsync(conn, id);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task ATemplateTest_SentToMyselfWhenMyAddressIsBlocked_ShowsTheBlockedError()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var (id, email) = await SendStopAndSuppressionSeedHelper.SeedSuppressedSubscriberAsync(conn);
        try
        {
            await using var context = await Browser.NewContextAsync();
            var page = await AdminPageAsync(context, ownAddress: email);
            var templateId = await MailingListConfirmationTemplateIdAsync(page);
            await page.GotoAsync(Url($"/admin/notifications/templates/{templateId}/versions/1/test"));

            await page.Locator("#send-to-me").ClickAsync();

            const string blocked =
                "This address is blocked because earlier emails to it bounced or an administrator blocked it. Nothing was sent. Use a different address.";
            await Expect(page.Locator(".govuk-error-summary")).ToContainTextAsync(blocked);
            await Expect(page.Locator(".govuk-error-summary a")).ToHaveAttributeAsync("href", "#send-to-me");
            await Expect(page.Locator("#send-to-me-error")).ToContainTextAsync(blocked);
            Assert.Equal(0L, await LoggedCountAsync(conn, email));
        }
        finally
        {
            await SendStopAndSuppressionSeedHelper.CleanupSubscriberAsync(conn, id);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // The guard refuses the resend, so nothing is sent and the resend claim is given back. A second
    // try at once gets the same answer, not "resent a moment ago".
    [SkippableFact]
    public async Task AResendToABlockedAddress_IsRefused_AndCanBeTriedAgainAtOnce()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var (subscriberId, email) = await SendStopAndSuppressionSeedHelper.SeedSuppressedSubscriberAsync(conn);
        var subject = $"E2E blocked resend {Guid.NewGuid():N}";
        var logId = await SendStopAndSuppressionSeedHelper.SeedEmailLogEntryAsync(
            conn, email, subject, "A body the log can send again.", "Failed");
        try
        {
            await using var context = await Browser.NewContextAsync();
            var page = await AdminPageAsync(context);
            var detail = await page.GotoAsync(Url($"{EmailLogPath}/{logId}"));
            ExpectNoStore(detail);

            const string refused = "This address is suppressed, so nothing can be sent to it.";
            var banner = page.Locator(".govuk-notification-banner[aria-labelledby='email-log-flash-title']");
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await page.GotoAsync(Url($"{EmailLogPath}/{logId}"));
                await page.GetByRole(AriaRole.Button, new() { Name = "Resend this email" }).ClickAsync();
                await Expect(banner).ToContainTextAsync(refused);
                await Expect(banner).Not.ToContainTextAsync("resent a moment ago");
            }

            Assert.Equal(1L, await LoggedCountAsync(conn, email));
            Assert.Equal(DBNull.Value, await ScalarAsync(conn, "SELECT resent_at_utc FROM email_log_entries WHERE id = @id", logId));
        }
        finally
        {
            await NotificationSendSeedHelper.CleanupEmailLogEntryAsync(conn, logId);
            await SendStopAndSuppressionSeedHelper.CleanupSubscriberAsync(conn, subscriberId);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task TheSendDetail_SaysWhenThePersonStoppedFollowingBeforeTheEmailWasSent()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var sendId = await NotificationSendSeedHelper.SeedSentSendAsync(conn, "E2E stopped following");
        try
        {
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    UPDATE notification_send_recipients
                    SET status = 'Skipped', skip_reason = 'Unsubscribed', sent_at_utc = NULL, notify_message_id = NULL
                    WHERE notification_send_id = @id
                    """;
                cmd.Parameters.AddWithValue("id", sendId);
                Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
            }

            await using var context = await Browser.NewContextAsync();
            var page = await AdminPageAsync(context);
            var response = await page.GotoAsync(Url($"/admin/notifications/sends/{sendId}"));

            ExpectNoStore(response);
            await Expect(page.Locator("main.admin-main")).ToContainTextAsync("The person stopped following the page before this was sent");
        }
        finally
        {
            await NotificationSendSeedHelper.CleanupAsync(conn, sendId);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // Admin pages that list addresses tell the browser and any proxy not to keep a copy.
    [SkippableTheory]
    [InlineData(EmailLogPath)]
    [InlineData("/admin/notifications/settings")]
    [InlineData("/admin/notifications/pages")]
    [InlineData("/admin/notifications/subscribers")]
    [InlineData("/admin/notifications/lists/development-testing")]
    public async Task AnAdminPageThatListsAddresses_IsSentNoStore(string path)
    {
        try
        {
            await using var context = await Browser.NewContextAsync();
            var page = await AdminPageAsync(context);

            var response = await page.GotoAsync(Url(path));

            Assert.Equal(200, response!.Status);
            ExpectNoStore(response);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    private static async Task<long> LoggedCountAsync(NpgsqlConnection conn, string email) =>
        (long)(await ScalarAsync(conn, "SELECT count(*) FROM email_log_entries WHERE recipient = @id", email))!;

    private static async Task<object?> ScalarAsync(NpgsqlConnection conn, string sql, object id)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync();
    }
}
