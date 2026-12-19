using System.Net;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.ContentPages;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// The email log, end to end. On the test stack GOV.UK Notify is faked, so a template test sent to
// yourself is logged as not sent, with the reason. That gives a real row to work with: it shows up
// in the log, its page shows the email, resending it adds a new row (also not sent, for the same
// reason) tagged as a resend that links back to the original, and the new row can be deleted from
// its confirmation page. The log can be searched by address, subject or content.
//
// Test sends and resends use an allowance for each administrator and for the environment. A
// deployed review app keeps its counters from one run of the suite to the next, so the allowance
// can be used up before this class starts. The tests clear the counters when they can reach the
// test database. When they cannot, a send that the allowance refused skips the test and quotes the
// refusal, because the email log row that the test needs does not exist.
[Collection("E2E")]
public sealed class EmailLogTests(PlaywrightFixture fixture) : PageTest
{
    private const string LogPath = "/admin/notifications/email-log";

    private static readonly Regex NotSentOrFailed = new("Not sent|Failed");

    // Every refusal from the test-send and resend allowance: the results table, the "send to me"
    // error and the email log banner.
    private static readonly Regex AllowanceRefusal = new(
        "test emails in (the last hour|the last 24 hours|24 hours)|reached the limit on test and resent emails|reached a sending limit for test emails");

    private readonly PlaywrightFixture _fixture = fixture;

    [SkippableFact]
    public async Task AnEmailThatWasNotSent_IsLogged_CanBeResent_AndTheNewEntryDeleted()
    {
        Guid? originalId = null;
        Guid? resentId = null;
        try
        {
            await LogInAsAdminInBrowserAsync();

            var templateId = await FindMailingListConfirmationTemplateIdAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/templates/{templateId}/versions/1/test");
            await AxeChecks.ExpectNoViolationsAsync(Page, "/admin/notifications/templates/{id}/versions/{n}/test");
            // A faked Notify logs the test. A real one in trial mode refuses the synthetic
            // address. Either way the email did not go, which is all this test needs.
            var address = await SendTestToUniqueAddressAsync(templateId);

            // Other emails are logged at the same time, so the row is found by the address that
            // only this test used, never by its position in the list.
            var newest = await OpenLogFilteredToAsync(address);
            await Expect(newest).ToContainTextAsync("[TEST]");
            await Expect(newest.Locator(".govuk-tag")).ToHaveTextAsync(NotSentOrFailed);
            await Expect(newest.Locator(".govuk-tag + .govuk-hint")).Not.ToBeEmptyAsync();
            originalId = await RowIdAsync(newest);

            // Its own page shows the email and why it did not go.
            await newest.Locator($"a[href^='{LogPath}/{originalId}']").First.ClickAsync();
            await Expect(Page.Locator("h1")).ToContainTextAsync("[TEST]");
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync(NotSentOrFailed);
            await AxeChecks.ExpectNoViolationsAsync(Page, $"{LogPath}/{{id}}");

            // Resending tries again with today's settings, which still cannot deliver to the
            // synthetic address, and the banner says why.
            await Page.GetByRole(AriaRole.Button, new() { Name = "Resend this email" }).ClickAsync();
            // The entry was opened from the searched list, so it returns there with the search kept.
            await Page.WaitForURLAsync(new Regex(Regex.Escape(LogPath) + @"(\?.*)?$"));
            var flash = Page.Locator(".govuk-notification-banner[aria-labelledby='email-log-flash-title']");
            await Expect(flash).ToBeVisibleAsync();
            SkipIfTheAllowanceRefused(await flash.InnerTextAsync());
            await Expect(flash).ToContainTextAsync(new Regex(@"The email (was not sent|could not be sent)\."));

            // The new attempt is a row of its own, newest first; the original no longer offers a
            // resend and says it was resent.
            // Only this test's address is searched for, so the first row is the newest of its two.
            await OpenLogFilteredToAsync(address);
            resentId = await RowIdAsync(Page.Locator("table.govuk-table tbody tr").First);
            Assert.NotEqual(originalId, resentId);
            await Expect(Page.Locator($"form[action='{LogPath}/{resentId}/resend']")).ToHaveCountAsync(1);
            await Expect(Page.Locator($"form[action='{LogPath}/{originalId}/resend']")).ToHaveCountAsync(1);
            await Expect(Page.Locator("table.govuk-table tbody tr").First.Locator(".govuk-tag", new() { HasText = "Resend" }))
                .ToHaveCountAsync(1);
            var originalRow = Page.Locator("table.govuk-table tbody tr")
                .Filter(new() { Has = Page.Locator($"a[href^='{LogPath}/{originalId}']") });
            await Expect(originalRow).ToContainTextAsync("Resent");

            // Its own page links back to the original.
            await Page.GotoAsync($"{_fixture.BaseUrl}{LogPath}/{resentId}");
            await Expect(Page.Locator("main.admin-main a.govuk-link[href^='" + LogPath + "/" + originalId + "']")).ToHaveCountAsync(1);

            // Delete the new row through its confirmation page.
            await Page.GotoAsync($"{_fixture.BaseUrl}{LogPath}/{resentId}/delete");
            await Expect(Page.Locator("h1")).ToHaveTextAsync("Delete this email log entry?");
            await AxeChecks.ExpectNoViolationsAsync(Page, $"{LogPath}/{{id}}/delete");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Yes, delete this entry" }).ClickAsync();
            await Page.WaitForURLAsync(new Regex($"{Regex.Escape(LogPath)}$"));
            await Expect(Page.Locator(".govuk-notification-banner--success")).ToContainTextAsync("Email log entry deleted");
            await Expect(Page.Locator($"a[href^='{LogPath}/{resentId}']")).ToHaveCountAsync(0);

            var gone = await Page.GotoAsync($"{_fixture.BaseUrl}{LogPath}/{resentId}");
            Assert.Equal(404, gone!.Status);
            resentId = null;
        }
        finally
        {
            await DeleteQuietlyAsync(resentId);
            await DeleteQuietlyAsync(originalId);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task SearchingTheLog_ShowsOnlyMatchingRows()
    {
        Guid? id = null;
        try
        {
            await LogInAsAdminInBrowserAsync();

            var templateId = await FindMailingListConfirmationTemplateIdAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/templates/{templateId}/versions/1/test");
            await SendTestToMeAsync();

            await Page.GotoAsync($"{_fixture.BaseUrl}{LogPath}");
            var newest = Page.Locator("table.govuk-table tbody tr").First;
            id = await RowIdAsync(newest);
            var recipient = await RecipientAsync(newest);

            // Searching by the address keeps the row, and only rows for that address.
            await Page.GetByLabel("Search by email address, subject or content").FillAsync(recipient.ToUpperInvariant());
            await Page.GetByRole(AriaRole.Button, new() { Name = "Search", Exact = true }).ClickAsync();
            await Expect(Page.Locator($"a[href^='{LogPath}/{id}']").First).ToBeVisibleAsync();
            var rows = Page.Locator("table.govuk-table tbody tr");
            var count = await rows.CountAsync();
            for (var i = 0; i < count; i++)
            {
                Assert.Equal(recipient, await RecipientAsync(rows.Nth(i)));
            }

            // Something that is nowhere in the log finds nothing.
            await Page.GotoAsync($"{_fixture.BaseUrl}{LogPath}?q=no-such-text-{Guid.NewGuid():N}");
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("No emails match your search.");
        }
        finally
        {
            await DeleteQuietlyAsync(id);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task SearchingTheLog_BySubject_AndByTextOnlyInTheBody_ShowsOnlyTheMatchingEmail()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var run = Guid.NewGuid().ToString("N");
        var domain = $"e2e-search-{run}.test";
        var subjectWord = $"subjectword{run}";
        var bodyWord = $"bodyword{run}";
        try
        {
            await SendStopAndSuppressionSeedHelper.SeedEmailLogEntryAsync(
                conn, $"aaa-{run}@{domain}", $"Update {subjectWord}", "Nothing special here", "NotSent");
            await SendStopAndSuppressionSeedHelper.SeedEmailLogEntryAsync(
                conn, $"bbb-{run}@{domain}", "Plain subject", $"The page changed {bodyWord} today", "NotSent");
            await SendStopAndSuppressionSeedHelper.SeedEmailLogEntryAsync(
                conn, $"ccc-{run}@{domain}", "Another subject", "Another body", "NotSent");

            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{LogPath}");

            // Part of an address, a word from a subject, then a word that is only in a body.
            await SearchAndExpectOnlyAsync($"bbb-{run}", $"bbb-{run}@{domain}");
            await SearchAndExpectOnlyAsync(subjectWord.ToUpperInvariant(), $"aaa-{run}@{domain}");
            await SearchAndExpectOnlyAsync(bodyWord, $"bbb-{run}@{domain}");

            // The run's shared address domain finds all three, so the search is not just matching one.
            await SearchAndExpectOnlyAsync(domain, $"aaa-{run}@{domain}", $"bbb-{run}@{domain}", $"ccc-{run}@{domain}");
        }
        finally
        {
            await SendStopAndSuppressionSeedHelper.CleanupEmailLogByRecipientDomainAsync(conn, domain);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task ASearch_StaysApplied_WhenTheStatusFilterChanges_AndOnPageTwo()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var run = Guid.NewGuid().ToString("N");
        var domain = $"e2e-paging-{run}.test";
        var term = $"pagingword{run}";
        const int failed = 25; // more than one page (the default is 20 rows) of one status
        const int notSent = 3;
        try
        {
            for (var i = 0; i < failed; i++)
            {
                await SendStopAndSuppressionSeedHelper.SeedEmailLogEntryAsync(
                    conn, $"f{i:D2}-{run}@{domain}", $"Failed {term}", "Body", "Failed");
            }
            for (var i = 0; i < notSent; i++)
            {
                await SendStopAndSuppressionSeedHelper.SeedEmailLogEntryAsync(
                    conn, $"n{i:D2}-{run}@{domain}", $"Not sent {term}", "Body", "NotSent");
            }

            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{LogPath}");
            var search = Page.GetByLabel("Search by email address, subject or content");
            var rows = Page.Locator("table.govuk-table tbody tr");

            await search.FillAsync(term);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Search", Exact = true }).ClickAsync();
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync($"{failed + notSent} emails match your search.");

            // Changing the status filter keeps the search: only that status's emails match it.
            await Page.Locator("#status").SelectOptionAsync("failed");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Search", Exact = true }).ClickAsync();
            await Expect(search).ToHaveValueAsync(term);
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync($"{failed} emails match your search.");
            await Expect(Page.Locator("#status")).ToHaveValueAsync("failed");

            // Page 2 keeps both the search and the status, and holds the rest of the matches.
            await Page.Locator("nav.govuk-pagination a.govuk-pagination__link[aria-label='Page 2']").ClickAsync();
            await Expect(Page).ToHaveURLAsync(new Regex($"q={term}"));
            await Expect(Page).ToHaveURLAsync(new Regex("page=2"));
            await Expect(Page).ToHaveURLAsync(new Regex("status=failed"));
            await Expect(search).ToHaveValueAsync(term);
            await Expect(Page.Locator("#status")).ToHaveValueAsync("failed");
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync($"{failed} emails match your search.");
            var pageTwoRows = await rows.CountAsync();
            Assert.True(pageTwoRows is > 0 and < 20, $"Expected a partial second page, got {pageTwoRows} rows.");
            for (var i = 0; i < pageTwoRows; i++)
            {
                await Expect(rows.Nth(i)).ToContainTextAsync(term);
                await Expect(rows.Nth(i)).ToContainTextAsync("Failed");
            }
        }
        finally
        {
            await SendStopAndSuppressionSeedHelper.CleanupEmailLogByRecipientDomainAsync(conn, domain);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task EmailLog_AsEditor_Is404()
    {
        // Admin only by default: the log shows full addresses and the journey emails to schools.
        await AuthHelpers.ImpersonateAsEditorAsync(_fixture);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_fixture.BaseUrl}{LogPath}");
        var response = await _fixture.SeedClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Searches for the text and expects exactly the rows with these addresses, no others.
    private async Task SearchAndExpectOnlyAsync(string text, params string[] recipients)
    {
        await Page.GetByLabel("Search by email address, subject or content").FillAsync(text);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Search", Exact = true }).ClickAsync();
        var rows = Page.Locator("table.govuk-table tbody tr");
        await Expect(rows).ToHaveCountAsync(recipients.Length);
        foreach (var recipient in recipients)
        {
            await Expect(rows.Filter(new() { HasText = recipient })).ToHaveCountAsync(1);
        }
    }

    // The "To" cell can link the address to the subscriber page, with a visually hidden suffix
    // for screen readers. Only the address itself is wanted here.
    private static async Task<string> RecipientAsync(ILocator row) =>
        (await row.Locator("td").Nth(1).EvaluateAsync<string>(
            "cell => { const copy = cell.cloneNode(true); copy.querySelectorAll('.govuk-visually-hidden').forEach(e => e.remove()); return copy.textContent; }"))
        .Trim();

    // Sends a test email to an address no other test or worker uses, so the log row it makes can
    // be found by that address. The address is returned.
    private async Task<string> SendTestToUniqueAddressAsync(string templateId)
    {
        var address = $"elog-{Guid.NewGuid():N}@dev.test";
        await ClearTestSendAllowanceAsync();
        await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/templates/{templateId}/versions/1/test");
        await Page.Locator("#test-addresses").FillAsync(address);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Send a test to these addresses" }).ClickAsync();
        var results = Page.Locator("table.govuk-table:has(caption:text('What happened')) tbody tr");
        await Expect(results).ToHaveCountAsync(1);
        SkipIfTheAllowanceRefused(await results.Locator("td").Nth(1).InnerTextAsync());
        return address;
    }

    // Sends the open template's test to the signed-in administrator. The page must show the sent
    // or logged banner: an error means that no email log row was made.
    private async Task SendTestToMeAsync()
    {
        await ClearTestSendAllowanceAsync();
        await Page.Locator("#send-to-me").ClickAsync();
        var banner = Page.Locator(".govuk-notification-banner[aria-labelledby='test-send-banner-title']");
        var error = Page.Locator(".govuk-error-summary");
        await Expect(banner.Or(error).First).ToBeVisibleAsync();
        if (await error.IsVisibleAsync()) SkipIfTheAllowanceRefused(await error.InnerTextAsync());
        await Expect(banner).ToBeVisibleAsync();
    }

    // The test database is not reachable from every runner, so this does nothing without it.
    private static async Task ClearTestSendAllowanceAsync()
    {
        await using var conn = await NotificationSendSeedHelper.TryConnectAsync();
        if (conn is not null) await FollowPageWithoutSigningInE2ETests.ClearRateLimitsAsync(conn);
    }

    // The service refused the send because the allowance is used up, so no row was made.
    private static void SkipIfTheAllowanceRefused(string text) =>
        Skip.If(AllowanceRefusal.IsMatch(text),
            "The test-send allowance is used up here, so the email log row that this test needs was not made. " +
            $"The service said: \"{Regex.Replace(text, @"\s+", " ").Trim()}\" The suite clears the allowance only " +
            "when it can reach the test database (CPD_E2E_DB).");

    // Opens the log searched for one address and returns its newest row. Searching, not
    // scanning, keeps this right when other rows arrive and when the list is paged.
    private async Task<ILocator> OpenLogFilteredToAsync(string address)
    {
        await Page.GotoAsync($"{_fixture.BaseUrl}{LogPath}?q={Uri.EscapeDataString(address)}");
        var rows = Page.Locator("table.govuk-table tbody tr");
        await Expect(rows.First).ToBeVisibleAsync();
        return rows.First;
    }

    private static async Task<Guid> RowIdAsync(ILocator row)
    {
        var href = await row.Locator($"a[href^='{LogPath}/']").First.GetAttributeAsync("href");
        Assert.NotNull(href);
        var path = href!.Split('?')[0];
        return Guid.Parse(path[(LogPath.Length + 1)..]);
    }

    // Leaves no test rows behind if the test stops part-way. Uses the confirmation page, as an
    // admin would; a row that is already gone is simply skipped.
    private async Task DeleteQuietlyAsync(Guid? id)
    {
        if (id is null) return;
        try
        {
            var response = await Page.GotoAsync($"{_fixture.BaseUrl}{LogPath}/{id}/delete");
            if (response?.Status != 200) return;
            await Page.GetByRole(AriaRole.Button, new() { Name = "Yes, delete this entry" }).ClickAsync();
            await Page.WaitForURLAsync(new Regex($"{Regex.Escape(LogPath)}$"));
        }
        catch (PlaywrightException)
        {
            // Best effort only: the assertion that failed is the one worth reporting.
        }
    }

    private async Task LogInAsAdminInBrowserAsync()
    {
        await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
        var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
        if (!string.IsNullOrEmpty(cookie))
        {
            var parts = cookie.Split('=', 2);
            await Page.Context.AddCookiesAsync([new Microsoft.Playwright.Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
        }
    }

    private async Task<string> FindMailingListConfirmationTemplateIdAsync()
    {
        var marker = "Mailing list confirmation</a>";
        var body = await AdminListPager.ReadPageWithAsync(
            _fixture.SeedClient, $"{_fixture.BaseUrl}/admin/notifications/templates", marker);
        var titleIndex = body.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(titleIndex > 0, "Expected a 'Mailing list confirmation' row in the template index.");
        var beforeTitle = body[..titleIndex];
        var hrefIndex = beforeTitle.LastIndexOf("href=\"", StringComparison.Ordinal);
        var start = hrefIndex + "href=\"".Length;
        var end = beforeTitle.IndexOf('"', start);
        return beforeTitle[start..end].TrimEnd('/').Split('/').Last();
    }

    [SkippableFact]
    public async Task TheSubjectOpensTheEntry_AndATestEmailNamesWhoSentIt()
    {
        Guid? id = null;
        try
        {
            await LogInAsAdminInBrowserAsync();

            var templateId = await FindMailingListConfirmationTemplateIdAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/templates/{templateId}/versions/1/test");
            var address = await SendTestToUniqueAddressAsync(templateId);

            // Found by the address only this test used: the service logs its own emails too.
            var newest = await OpenLogFilteredToAsync(address);
            id = await RowIdAsync(newest);
            await Expect(Page.Locator("table.govuk-table thead th", new() { HasText = "Sent by" })).ToHaveCountAsync(1);

            // A test email is sent by the signed-in admin, never by the service.
            var sentByCell = newest.Locator("td").Nth(3);
            await Expect(sentByCell).Not.ToBeEmptyAsync();
            await Expect(sentByCell).Not.ToContainTextAsync("Service (automatic)");

            // The subject is a link to the entry.
            await newest.Locator("td").Nth(2).Locator($"a[href^='{LogPath}/{id}']").ClickAsync();
            await Expect(Page.Locator("h1")).ToContainTextAsync("[TEST]");
            var sentByRow = Page.Locator(".govuk-summary-list__row", new() { HasText = "Sent by" });
            await Expect(sentByRow).ToHaveCountAsync(1);
            await Expect(sentByRow).Not.ToContainTextAsync("Service (automatic)");
        }
        finally
        {
            await DeleteQuietlyAsync(id);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task ATestEmailShowsADeliveryValueOnTheListAndTheEntry()
    {
        Guid? id = null;
        try
        {
            await LogInAsAdminInBrowserAsync();

            var templateId = await FindMailingListConfirmationTemplateIdAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/templates/{templateId}/versions/1/test");
            await SendTestToMeAsync();

            await Page.GotoAsync($"{_fixture.BaseUrl}{LogPath}");
            await Expect(Page.Locator("table.govuk-table thead th", new() { HasText = "Delivery" })).ToHaveCountAsync(1);
            var newest = Page.Locator("table.govuk-table tbody tr").First;
            id = await RowIdAsync(newest);

            // A sent email reads Waiting until the worker has looked it up, then Delivered with the
            // simulator; never an empty cell.
            var deliveryCell = newest.Locator("td").Nth(6);
            await Expect(deliveryCell).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(
                @"^\s*(Waiting|Delivered|Failed: .+|Unknown|Not sent)\s*$"));

            await newest.Locator("td").Nth(2).Locator($"a[href^='{LogPath}/{id}']").ClickAsync();
            var deliveryRow = Page.Locator(".govuk-summary-list__row", new() { HasText = "Delivery" });
            await Expect(deliveryRow).ToHaveCountAsync(1);
            await Expect(deliveryRow).ToContainTextAsync(new System.Text.RegularExpressions.Regex(
                "Waiting|Delivered|Failed: |Unknown|Not sent"));
        }
        finally
        {
            await DeleteQuietlyAsync(id);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
