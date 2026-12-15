using System.Text.Json;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.ContentPages;

// One journey that really sends, end to end, on the deployed stack with the console fake:
//
//   1. A visitor who is not signed in follows a page and confirms with the link from the email.
//   2. An administrator publishes the page and notifies its followers, with sending on.
//   3. The worker's outbox sends the page-change email, and the recipient row reaches Sent.
//   4. The visitor opens the preferences link from that email.
//   5. A mail client posts the one-click unsubscribe link from the email header (RFC 8058).
//   6. The follow is gone.
//
// Every link comes from /dev/notify/emails, which returns the links the console fake was given.
// Nothing reads or plants a token in the database. So the test fails if the worker does not
// drain the outbox, if a link has the wrong host, or if a token does not match its stored hash.
//
// The test skips, with the reason, where the environment lacks a part: /dev/notify/emails answers
// 404 (no development capture), or CPD_E2E_WORKER_HEALTH_URL is set and the worker does not answer
// there (the compose "e2e" profile starts no worker). Otherwise it runs, and a worker that never
// sends the email fails it. The web host and the worker need Dev:ToolsEnabled and Notify:UseFake. When CPD_E2E_LINK_BASE_URL is set, every
// link must start with it. The test turns sending on and restores the original choice at the end.
// That is a global setting, so the class is in the Isolated collection.
[Trait("Category", "FullRegression")]
[Trait("Category", "Slow")]
[Collection("Isolated")]
public sealed class FollowPublishAndUnsubscribeJourneyE2ETests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    private const string TestPagePath = "email-sign-up-test-page/follow-without-signing-in";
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
    public async Task AVisitorFollowsAPage_GetsThePageChangeEmail_UsesItsPreferencesLink_AndUnsubscribesInOneClick()
    {
        var address = $"e2e-journey-{Guid.NewGuid():N}@example.test";
        var pageId = Guid.Parse(TestPageId);
        var ruleName = UniqueName("E2E journey rule");
        bool? originalSending = null;
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await ClearRateLimitsAsync(conn);
        var mailClient = await Playwright.APIRequest.NewContextAsync(new() { BaseURL = Fixture.BaseUrl });
        try
        {
            // The dev endpoint is for administrators, so the admin's browser reads the emails.
            await SignInAsAdminAsync();
            var captureStatus = (await GetEmailsAsync(address)).Status;
            var skip = EmailJourneyPreconditions.SkipReason(captureStatus, await WorkerAnswersAsync());
            Skip.If(skip is not null, skip);
            Assert.Empty(await ReadEmailsAsync(address));

            // 1. Follow the page without signing in, and confirm with the link from the email.
            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await anonymous.NewPageAsync();
            visitor.SetDefaultNavigationTimeout(60000);
            await visitor.GotoAsync($"{Fixture.BaseUrl}/notifications/pages/{TestPageId}/follow");
            await visitor.Locator("#email").FillAsync(address);
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Submit" }).ClickAsync();
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Check your email");

            var confirmUrl = await WaitForLinkAsync(address, "/notifications/confirm/", TimeSpan.FromSeconds(30));
            await visitor.GotoAsync(OnThisStack(confirmUrl));
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Confirm your email address");
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("You are signed up");
            Assert.Equal(1, await FollowCountAsync(conn, address, pageId));

            // 2. Publish and notify, with sending on and a rule that covers this page only.
            originalSending = await ReadSendingEnabledAsync();
            if (!originalSending.Value) await SetSendingAsync(true);
            var templateName = await CreateAndPublishTemplateAsync();
            await CreateRuleAsync(ruleName, await PagePathAsync(conn, pageId), templateName);

            await Page.GotoAsync($"{Fixture.BaseUrl}/admin/pages/{TestPageId}/edit");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Publish and notify" }).ClickAsync();
            await Page.WaitForURLAsync($"**/admin/pages/{TestPageId}/publish-and-notify");
            // The visitor follows the page, so the count is at least 1. A count of 0 fails here.
            await Page.GetByRole(AriaRole.Button, new() { NameRegex = new Regex(@"^Publish and notify [1-9][0-9]* subscribers?$") }).ClickAsync();
            await Page.WaitForURLAsync($"**/admin/pages/{TestPageId}/edit");
            await Expect(BannerWith("Page published.")).ToBeVisibleAsync();

            // 3. The worker sends it: the recipient row reaches Sent (mocked, on the console fake).
            await WaitForSentAsync(conn, address, pageId);
            // Picked by the template's own words and its two links. The page title is escaped for
            // Markdown in the body, so the test does not match on it.
            var pageChange = await WaitForEmailAsync(address,
                e => e.Body.Contains("has been updated", StringComparison.Ordinal)
                     && e.Body.Contains("/notifications/preferences/", StringComparison.Ordinal)
                     && !string.IsNullOrEmpty(e.OneClickUnsubscribeUrl),
                OutboxWait);

            // 4. The preferences link from the email lists the page. Using it changes nothing yet.
            var preferencesUrl = LinkIn(pageChange.Body, "/notifications/preferences/");
            await visitor.GotoAsync(OnThisStack(preferencesUrl));
            await Assertions.Expect(visitor).ToHaveURLAsync(new Regex("/notifications/preferences/[A-Za-z0-9_-]+$"));
            await Assertions.Expect(visitor.Locator("main table")).ToContainTextAsync(TestPageTitle);
            await Assertions.Expect(visitor.GetByRole(AriaRole.Button, new() { Name = $"Stop getting emails about {TestPageTitle}" }))
                .ToBeVisibleAsync();
            Assert.Equal(1, await FollowCountAsync(conn, address, pageId));

            // 5. The one-click link from the email header, posted the way a mail client posts it.
            var oneClick = pageChange.OneClickUnsubscribeUrl;
            AssertLinkHost(oneClick!);
            var response = await mailClient.PostAsync(PathAndQuery(oneClick!), new()
            {
                Headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" },
                Data = "List-Unsubscribe=One-Click"
            });
            Assert.Equal(200, response.Status);

            // 6. The follow is gone, and the preferences link now lists nothing.
            Assert.Equal(0, await FollowCountAsync(conn, address, pageId));
            await visitor.GotoAsync(OnThisStack(preferencesUrl));
            await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync("You are not getting any email notifications.");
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
                await CleanUpAsync(conn, address);
                await AuthHelpers.ImpersonateAsEditorAsync(Fixture);
            }
        }
    }

    private sealed record CapturedEmail(string Body, string? OneClickUnsubscribeUrl);

    private Task<IAPIResponse> GetEmailsAsync(string address) =>
        Page.Context.APIRequest.GetAsync($"{Fixture.BaseUrl}/dev/notify/emails?address={Uri.EscapeDataString(address)}");

    // Null when no worker address is set: a deployed environment is taken to run a worker. Any
    // HTTP answer means the worker process is up; only a failed connection means it is not.
    private static async Task<bool?> WorkerAnswersAsync()
    {
        var url = Environment.GetEnvironmentVariable(EmailJourneyPreconditions.WorkerHealthUrlVariable);
        if (string.IsNullOrWhiteSpace(url)) return null;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var _ = await http.GetAsync(url);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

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
            Assert.True(DateTime.UtcNow < deadline, $"No matching email for the address within {wait.TotalSeconds} seconds");
            await Task.Delay(500);
        }
    }

    private async Task<string> WaitForLinkAsync(string address, string pathPart, TimeSpan wait)
    {
        var email = await WaitForEmailAsync(address, e => e.Body.Contains(pathPart, StringComparison.Ordinal), wait);
        return LinkIn(email.Body, pathPart);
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

    private static async Task WaitForSentAsync(NpgsqlConnection conn, string address, Guid pageId)
    {
        var deadline = DateTime.UtcNow + OutboxWait;
        string? status = null;
        while (DateTime.UtcNow < deadline)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT r.status FROM notification_send_recipients r
                JOIN notification_sends n ON n.id = r.notification_send_id
                JOIN subscribers s ON s.id = r.subscriber_id
                WHERE s.email_normalised = @address AND n.page_node_id = @page
                ORDER BY n.created_at_utc DESC LIMIT 1
                """;
            cmd.Parameters.AddWithValue("address", address);
            cmd.Parameters.AddWithValue("page", pageId);
            status = (string?)await cmd.ExecuteScalarAsync();
            if (status is "Sent") return;
            Assert.False(status is "Failed" or "Skipped", $"The recipient row reached {status}, not Sent");
            await Task.Delay(1000);
        }

        Assert.Fail($"The recipient row is {status ?? "missing"} after {OutboxWait.TotalSeconds} seconds. " +
                    "Is the worker running (compose profile \"all\") and draining the outbox?");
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
        var name = UniqueName("E2E journey tpl");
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
        await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/rules");
        var row = Page.Locator("tr.govuk-table__row", new() { HasText = ruleName });
        if (await row.CountAsync() == 0) return;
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
        Assert.False(string.IsNullOrEmpty(path), $"The fixture page {FixtureContent.WidgetsPath}/{TestPagePath} is missing");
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

    // Removes the send this test made (only sends that reached this address) and the visitor.
    private static async Task CleanUpAsync(NpgsqlConnection conn, string address)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TEMP TABLE IF NOT EXISTS e2e_journey_sends (id uuid);
            DELETE FROM e2e_journey_sends;
            INSERT INTO e2e_journey_sends
                SELECT r.notification_send_id FROM notification_send_recipients r
                JOIN subscribers s ON s.id = r.subscriber_id WHERE s.email_normalised = @address;
            DELETE FROM notification_send_recipients WHERE notification_send_id IN (SELECT id FROM e2e_journey_sends);
            DELETE FROM notification_sends WHERE id IN (SELECT id FROM e2e_journey_sends);
            DELETE FROM subscription_events WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM page_subscriptions WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM subscriber_tokens WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM subscribers WHERE email_normalised = @address;
            DELETE FROM email_log_entries WHERE recipient = @address;
            """;
        cmd.Parameters.AddWithValue("address", address);
        await cmd.ExecuteNonQueryAsync();
    }
}
