using System.Text.Json;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.ContentPages;

// The daily summary, end to end, on the deployed stack with the console fake:
//
//   1. A visitor who is not signed in follows a page and confirms with the link from the email.
//   2. From the confirmed page, the visitor opens their preferences page and chooses a daily summary.
//   3. An administrator publishes the page and notifies its followers. The change is held for the
//      summary, so no page-change email goes to the visitor.
//   4. The test runs the daily gather now with POST /dev/notify/digest, so it does not wait for the
//      due time. The worker's outbox sends the summary.
//   5. The visitor follows each link in the summary: the changed page, the preferences link and the
//      unsubscribe link. Then a mail client posts the one-click unsubscribe link.
//   6. The follow is gone.
//
// Every link comes from /dev/notify/emails. The test skips, with the reason, where the development
// capture or the worker is missing. A worker that answers its health check with an error fails it.
// The test turns sending on and puts it back at the end, so the class is in the Isolated collection.
[Trait("Category", "FullRegression")]
[Trait("Category", "Slow")]
[Collection("Isolated")]
public sealed class DailySummaryJourneyE2ETests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    private const string TestPageId = "00000000-cd94-4a01-8f01-0000000e010b";
    private const string TestPageTitle = "Email sign-up without signing in test page";

    // The outbox looks for work every 30 seconds when it is idle.
    private static readonly TimeSpan OutboxWait = TimeSpan.FromSeconds(120);

    private const string TemplateBody =
        "# {{PageTitle}} has been updated\n\n[Read the page]({{PageUrl}})\n\n" +
        "[Manage your emails]({{ManageUrl}})\n\n[Stop these emails]({{UnsubscribeUrl}})";

    private static string UniqueName(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private ILocator BannerWith(string text) =>
        Page.Locator(".govuk-notification-banner__heading", new() { HasText = text });

    [SkippableFact]
    public async Task AVisitorChoosesADailySummary_GetsTheSummaryAfterAPublish_AndFollowsEveryLinkInIt()
    {
        var address = $"e2e-summary-{Guid.NewGuid():N}@example.test";
        var pageId = Guid.Parse(TestPageId);
        var ruleName = UniqueName("E2E summary rule");
        // A minute early, in case the test runner and the database clocks differ.
        var startedAtUtc = DateTime.UtcNow.AddMinutes(-1);
        bool? originalSending = null;
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var mailClient = await Playwright.APIRequest.NewContextAsync(new() { BaseURL = Fixture.BaseUrl });
        try
        {
            await SignInAsAdminAsync();
            var captureStatus = (await GetEmailsAsync(address)).Status;
            var worker = await EmailJourneyPreconditions.WorkerHealthAsync();
            var skip = EmailJourneyPreconditions.SkipReason(captureStatus, worker.Answered, worker.DeclaredAbsent);
            Skip.If(skip is not null, skip);
            var failure = EmailJourneyPreconditions.FailureReason(worker.Answered);
            Assert.True(failure is null, failure);
            await ClearRateLimitsAsync(conn);
            Assert.True(worker.Status is null or (>= 200 and < 300),
                $"The worker health check answered {worker.Status}. The worker runs but is not healthy.");
            Assert.Empty(await ReadEmailsAsync(address));

            // 1. Follow the page without signing in, and confirm with the link from the email.
            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await anonymous.NewPageAsync();
            visitor.SetDefaultNavigationTimeout(60000);
            await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/pages/{TestPageId}/follow");
            await visitor.Locator("#email").FillAsync(address);
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Submit" }).ClickAsync();
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Check your email");

            var confirm = await WaitForEmailAsync(address,
                e => e.Body.Contains("/notifications/confirm/", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
            await visitor.GotoAsync(OnThisStack(LinkIn(confirm.Body, "/notifications/confirm/")));
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("You are signed up");
            Assert.Equal(1, await FollowCountAsync(conn, address, pageId));

            // 2. Choose a daily summary on the preferences page that the confirmed page links to.
            await visitor.GetByRole(AriaRole.Link, new() { Name = "your email notifications page" }).ClickAsync();
            await Assertions.Expect(visitor).ToHaveURLAsync(new Regex("/notifications/preferences/[A-Za-z0-9_-]+$"));
            await visitor.Locator("#cadence-daily").CheckAsync();
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Save how often" }).ClickAsync();
            await Assertions.Expect(visitor.Locator("#cadence-daily")).ToBeCheckedAsync();
            Assert.Equal("Daily", await CadenceAsync(conn, address));

            // 3. Publish and notify, with sending on and a rule that covers this page only.
            originalSending = await ReadSendingEnabledAsync();
            if (!originalSending.Value) await SetSendingAsync(true);
            var templateName = await CreateAndPublishTemplateAsync();
            var pagePath = await PagePathAsync(conn, pageId);
            await CreateRuleAsync(ruleName, pagePath, templateName);

            await Page.GotoAsync($"{Fixture.BaseUrl}/admin/pages/{TestPageId}/edit");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Publish and notify" }).ClickAsync();
            await Page.WaitForURLAsync($"**/admin/pages/{TestPageId}/publish-and-notify");
            await Page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Publish and notify") }).ClickAsync();
            await Page.WaitForURLAsync($"**/admin/pages/{TestPageId}/edit");
            await Expect(BannerWith("Page published.")).ToBeVisibleAsync();
            await WaitForHeldChangeAsync(conn, address, pageId);

            // 4. Gather the daily summary now. The worker's own pass can gather the change first, and
            // then this answers NoItems or AlreadyDone. The email that arrives is the proof. Only a
            // summary template that is not live stops the journey here.
            // The endpoint checks the antiforgery token. The GET stores the matching cookie in this
            // browser context, so the POST below carries both.
            var tokenPage = await Page.Context.APIRequest.GetAsync($"{Fixture.BaseUrl}/dev/antiforgery-token");
            var tokenMatch = Regex.Match(await tokenPage.TextAsync(), @"value=""([^""]+)""");
            Assert.True(tokenMatch.Success, $"/dev/antiforgery-token answered {tokenPage.Status} with no token");
            var form = Page.Context.APIRequest.CreateFormData();
            form.Set("__RequestVerificationToken", System.Net.WebUtility.HtmlDecode(tokenMatch.Groups[1].Value));
            var run = await Page.Context.APIRequest.PostAsync(
                $"{Fixture.BaseUrl}/dev/notify/digest?cadence=Daily", new() { Form = form });
            Assert.True(run.Status == 200, $"/dev/notify/digest answered {run.Status}");
            using (var json = JsonDocument.Parse(await run.TextAsync()))
            {
                var status = Property(json.RootElement, "status").GetString();
                Assert.True(status != "TemplateNotLive", "No version of the daily summary template is live on this stack");
            }

            var pageLinkPattern = new Regex($@"https?://[^\s)\]""<>]*/{Regex.Escape(pagePath.TrimStart('/'))}(?=[\s)\]""<>]|$)");
            var summary = await WaitForEmailAsync(address,
                e => pageLinkPattern.IsMatch(e.Body)
                     && e.Body.Contains("/notifications/preferences/", StringComparison.Ordinal)
                     && e.Body.Contains("/notifications/unsubscribe/", StringComparison.Ordinal)
                     && !string.IsNullOrEmpty(e.OneClickUnsubscribeUrl),
                OutboxWait);

            // The change went into the summary, not into its own page-change email.
            Assert.DoesNotContain(await ReadEmailsAsync(address),
                e => e.Body.Contains("has been updated", StringComparison.Ordinal));

            // 5a. The page link opens the changed page.
            var pageLink = pageLinkPattern.Match(summary.Body).Value;
            AssertLinkHost(pageLink);
            var pageResponse = await visitor.GotoAsync(OnThisStack(pageLink));
            Assert.Equal(200, pageResponse!.Status);
            Assert.Equal("/" + pagePath.TrimStart('/'), new Uri(visitor.Url).AbsolutePath);

            // 5b. The preferences link shows the page and the daily choice. Opening it changes nothing.
            await visitor.GotoAsync(OnThisStack(LinkIn(summary.Body, "/notifications/preferences/")));
            await Assertions.Expect(visitor.Locator("main table")).ToContainTextAsync(TestPageTitle);
            await Assertions.Expect(visitor.Locator("#cadence-daily")).ToBeCheckedAsync();
            Assert.Equal(1, await FollowCountAsync(conn, address, pageId));

            // 5c. The unsubscribe link opens the page that asks to confirm. Opening it changes nothing.
            var unsubscribeUrl = LinkIn(summary.Body, "/notifications/unsubscribe/");
            await visitor.GotoAsync(OnThisStack(unsubscribeUrl));
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Stop these emails");
            await Assertions.Expect(visitor.GetByRole(AriaRole.Button, new() { Name = "Unsubscribe" })).ToBeVisibleAsync();
            Assert.Equal(1, await FollowCountAsync(conn, address, pageId));

            // 5d. The one-click link from the email header, posted the way a mail client posts it.
            var oneClick = summary.OneClickUnsubscribeUrl!;
            AssertLinkHost(oneClick);
            var response = await mailClient.PostAsync(PathAndQuery(oneClick), new()
            {
                Headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" },
                Data = "List-Unsubscribe=One-Click"
            });
            Assert.Equal(200, response.Status);

            // 6. The follow is gone, and the used unsubscribe link says so.
            Assert.Equal(0, await FollowCountAsync(conn, address, pageId));
            await visitor.GotoAsync(OnThisStack(unsubscribeUrl));
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("This link has already been used or is no longer valid");
        }
        finally
        {
            await mailClient.DisposeAsync();
            try { await DeleteRuleIfPresentAsync(ruleName); } catch (PlaywrightException) { }
            try
            {
                if (originalSending is { } was && await ReadSendingEnabledAsync() != was) await SetSendingAsync(was);
            }
            finally
            {
                await CleanUpAsync(conn, address, pageId, startedAtUtc);
                await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
            }
        }
    }

    private sealed record CapturedEmail(string Body, string? OneClickUnsubscribeUrl);

    private Task<IAPIResponse> GetEmailsAsync(string address) =>
        Page.Context.APIRequest.GetAsync($"{Fixture.BaseUrl}/dev/notify/emails?address={Uri.EscapeDataString(address)}");

    private async Task<IReadOnlyList<CapturedEmail>> ReadEmailsAsync(string address)
    {
        var response = await GetEmailsAsync(address);
        Assert.True(response.Status == 200,
            $"/dev/notify/emails answered {response.Status}. It needs Dev:ToolsEnabled and Notify:UseFake on, " +
            "a host that is not Production, and an administrator.");

        using var json = JsonDocument.Parse(await response.TextAsync());
        return json.RootElement.EnumerateArray()
            .Select(e => new CapturedEmail(
                string.Join("\n", Property(e, "personalisation").EnumerateObject()
                    .Select(p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null)
                    .Where(v => v is not null)),
                Property(e, "oneClickUnsubscribeUrl") is { ValueKind: JsonValueKind.String } link ? link.GetString() : null))
            .ToList();
    }

    // The endpoint's JSON naming is the host's choice, so names are matched whatever their case.
    private static JsonElement Property(JsonElement element, string name) =>
        element.EnumerateObject().First(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    private async Task<CapturedEmail> WaitForEmailAsync(string address, Func<CapturedEmail, bool> match, TimeSpan wait)
    {
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            var found = (await ReadEmailsAsync(address)).FirstOrDefault(match);
            if (found is not null) return found;
            Assert.True(DateTime.UtcNow < deadline,
                $"No matching email for the address within {wait.TotalSeconds} seconds. " +
                "Is the worker running (compose profile \"all\") and draining the outbox?");
            await Task.Delay(500);
        }
    }

    // The first absolute link in the text whose path contains the part.
    private static string LinkIn(string text, string pathPart)
    {
        var match = Regex.Match(text, $@"https?://[^\s)\]""<>]*{Regex.Escape(pathPart)}[A-Za-z0-9_\-]+");
        Assert.True(match.Success, $"The email has no absolute link to {pathPart}");
        AssertLinkHost(match.Value);
        return match.Value;
    }

    private static void AssertLinkHost(string url)
    {
        Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps), $"Not an absolute http(s) link: {url}");

        var expected = Environment.GetEnvironmentVariable("CPD_E2E_LINK_BASE_URL");
        if (!string.IsNullOrWhiteSpace(expected))
            Assert.StartsWith(expected.TrimEnd('/') + "/", url, StringComparison.OrdinalIgnoreCase);
    }

    private static string PathAndQuery(string url) => new Uri(url).PathAndQuery;

    // The links carry the deployment's public base address. The runner may reach the stack by
    // another name, so it follows the same path on the address it tests.
    private string OnThisStack(string url) => $"{Fixture.BaseUrl}{PathAndQuery(url)}";

    // The publish holds the change for the visitor's summary: a digest item that no summary has yet.
    private static async Task WaitForHeldChangeAsync(NpgsqlConnection conn, string address, Guid pageId)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT count(*) FROM notification_digest_items i
                JOIN page_subscriptions ps ON ps.id = i.page_subscription_id
                JOIN subscribers s ON s.id = ps.subscriber_id
                WHERE s.email_normalised = @address AND ps.page_node_id = @page
                """;
            cmd.Parameters.AddWithValue("address", address);
            cmd.Parameters.AddWithValue("page", pageId);
            if ((long)(await cmd.ExecuteScalarAsync())! > 0) return;
            Assert.True(DateTime.UtcNow < deadline, "The publish did not hold the change for the daily summary");
            await Task.Delay(500);
        }
    }

    private static async Task<string?> CadenceAsync(NpgsqlConnection conn, string address)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT digest_cadence FROM subscribers WHERE email_normalised = @address";
        cmd.Parameters.AddWithValue("address", address);
        return (string?)await cmd.ExecuteScalarAsync();
    }

    private async Task SignInAsAdminAsync()
    {
        await AuthHelpers.ImpersonateAsAdminAsync(Fixture);
        var cookie = Fixture.SeedClient.ImpersonationCookieHeader;
        Assert.False(string.IsNullOrEmpty(cookie));
        var parts = cookie!.Split('=', 2);
        await Page.Context.AddCookiesAsync(
            [new Microsoft.Playwright.Cookie { Name = parts[0], Value = parts[1], Url = Fixture.BaseUrl }]);
    }

    private async Task<bool> ReadSendingEnabledAsync()
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/settings/sending");
        var yes = await Page.Locator("#sending-yes").IsCheckedAsync();
        var no = await Page.Locator("#sending-no").IsCheckedAsync();
        Assert.True(yes ^ no, "Expected exactly one sending option to be selected");
        return yes;
    }

    private async Task SetSendingAsync(bool enabled)
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/settings/sending");
        await Page.Locator(enabled ? "#sending-yes" : "#sending-no").CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Page.WaitForURLAsync("**/admin/notifications/settings");
    }

    private async Task<string> CreateAndPublishTemplateAsync()
    {
        var name = UniqueName("E2E summary tpl");
        await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/templates/new");
        await Page.Locator("#Name").FillAsync(name);
        await Page.Locator("#trigger-PagePublished").CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Create template" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/admin/notifications/templates/[0-9a-f-]{36}$"));
        await Page.Locator("#Subject").FillAsync("{{PageTitle}} changed");
        await Page.Locator("#Body").FillAsync(TemplateBody);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Publish now" }).ClickAsync();
        await Expect(BannerWith("is now in use")).ToBeVisibleAsync();
        return name;
    }

    private async Task CreateRuleAsync(string ruleName, string pathPrefix, string templateName)
    {
        await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/rules/new");
        await Page.Locator("#Name").FillAsync(ruleName);
        await Page.Locator("#ScopePathPrefix").FillAsync(pathPrefix);
        await Page.Locator("#EmailTemplateKey").SelectOptionAsync(new SelectOptionValue { Label = $"{templateName} (version 1)" });
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save rule" }).ClickAsync();
        await Page.WaitForURLAsync($"{Fixture.BaseUrl}/admin/notifications/rules");
        await Expect(BannerWith($"Rule '{ruleName}' added")).ToBeVisibleAsync();
    }

    private async Task DeleteRuleIfPresentAsync(string ruleName)
    {
        // The rules index is paged, so the rule is not always on page one.
        var row = Page.Locator("tr.govuk-table__row", new() { HasText = ruleName });
        if (!await AdminListPager.TryGotoPageWithAsync(Page, $"{Fixture.BaseUrl}/admin/notifications/rules", row)) return;
        await row.GetByRole(AriaRole.Button, new() { Name = "Delete" }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Yes, delete rule" }).ClickAsync();
        await Page.WaitForURLAsync($"{Fixture.BaseUrl}/admin/notifications/rules");
    }

    private static async Task<string> PagePathAsync(NpgsqlConnection conn, Guid pageId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT \"Path\" FROM \"PageNodes\" WHERE \"Id\" = @id";
        cmd.Parameters.AddWithValue("id", pageId);
        var path = (string?)await cmd.ExecuteScalarAsync();
        Assert.False(string.IsNullOrEmpty(path), $"The fixture page {TestPageId} is missing");
        return path!;
    }

    private static async Task<long> FollowCountAsync(NpgsqlConnection conn, string address, Guid pageId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT count(*) FROM page_subscriptions ps
            JOIN subscribers s ON s.id = ps.subscriber_id
            WHERE s.email_normalised = @address AND ps.page_node_id = @page
            """;
        cmd.Parameters.AddWithValue("address", address);
        cmd.Parameters.AddWithValue("page", pageId);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    // Each test that submits the sign-up form clears the counters, as the other sign-up tests do.
    private static async Task ClearRateLimitsAsync(NpgsqlConnection conn)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM notification_rate_limits";
        await cmd.ExecuteNonQueryAsync();
    }

    // Removes what this test made: the summary send (it reached this address), the page-change send
    // of this publish (a held follower has no row on it, so it is found by page and start time), the
    // summary run that points at the summary send, and the visitor.
    private static async Task CleanUpAsync(NpgsqlConnection conn, string address, Guid pageId, DateTime startedAtUtc)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TEMP TABLE IF NOT EXISTS e2e_summary_sends (id uuid);
            DELETE FROM e2e_summary_sends;
            INSERT INTO e2e_summary_sends
                SELECT r.notification_send_id FROM notification_send_recipients r
                JOIN subscribers s ON s.id = r.subscriber_id WHERE s.email_normalised = @address;
            INSERT INTO e2e_summary_sends
                SELECT id FROM notification_sends WHERE page_node_id = @page AND created_at_utc >= @started;
            DELETE FROM notification_digest_runs WHERE notification_send_id IN (SELECT id FROM e2e_summary_sends);
            DELETE FROM notification_digest_items WHERE notification_send_id IN (SELECT id FROM e2e_summary_sends);
            DELETE FROM notification_send_recipients WHERE notification_send_id IN (SELECT id FROM e2e_summary_sends);
            DELETE FROM notification_sends WHERE id IN (SELECT id FROM e2e_summary_sends);
            DELETE FROM subscription_events WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM page_subscriptions WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM subscriber_tokens WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM subscribers WHERE email_normalised = @address;
            DELETE FROM email_log_entries WHERE recipient = @address;
            """;
        cmd.Parameters.AddWithValue("address", address);
        cmd.Parameters.AddWithValue("page", pageId);
        cmd.Parameters.AddWithValue("started", startedAtUtc);
        await cmd.ExecuteNonQueryAsync();
    }
}
