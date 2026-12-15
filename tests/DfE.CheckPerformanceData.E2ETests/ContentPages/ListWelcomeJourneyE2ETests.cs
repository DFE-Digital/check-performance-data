using System.Text.Json;
using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.ContentPages;

// A visitor joins the development testing list from the Email sign-up test page with the List
// welcome rule on, confirms the address, and the worker's outbox sends the welcome email. The
// email comes from /dev/notify/emails, so the test fails if the join does not queue the welcome,
// if the worker does not send it or if its links are wrong. The visitor then follows the leave link
// and a mail client posts the one-click unsubscribe link, so the list membership ends. A worker that
// answers its health check with an error fails the test. The test turns the seeded rule and
// sending on and puts both back at the end. Both are global, so the class is in the Isolated
// collection. It skips, with the reason, where the development capture or the worker is missing.
[Trait("Category", "FullRegression")]
[Trait("Category", "Slow")]
[Collection("Isolated")]
public sealed class ListWelcomeJourneyE2ETests(PlaywrightFixture fixture) : SeedingPageTest(fixture)
{
    private const string RuleName = "List welcome";
    private const string ListName = "Development testing list";
    private static readonly TimeSpan OutboxWait = TimeSpan.FromSeconds(120);

    private ILocator Banner => Page.Locator(".govuk-notification-banner--success .govuk-notification-banner__heading");

    private ILocator RuleRow => Page.Locator("tr.govuk-table__row", new() { HasText = RuleName });

    [SkippableFact]
    public async Task JoiningAListWithTheWelcomeRuleOn_SendsTheWelcomeEmail()
    {
        var address = $"e2e-welcome-{Guid.NewGuid():N}@example.test";
        bool? originalSending = null;
        var turnedRuleOn = false;
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await using (var clear = conn.CreateCommand())
        {
            clear.CommandText = "DELETE FROM notification_rate_limits";
            await clear.ExecuteNonQueryAsync();
        }
        try
        {
            await SignInAsAdminAsync();
            var captureStatus = (await GetEmailsAsync(address)).Status;
            var worker = await WorkerHealthAsync();
            var skip = EmailJourneyPreconditions.SkipReason(captureStatus, worker.Answered);
            Skip.If(skip is not null, skip);
            Assert.True(worker.Status is null or (>= 200 and < 300),
                $"The worker health check answered {worker.Status}. The worker runs but is not healthy.");

            originalSending = await ReadSendingEnabledAsync();
            if (!originalSending.Value) await SetSendingAsync(true);

            // The seeded rule is off. Turn it on in the admin screen.
            await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/rules");
            await RuleRow.GetByRole(AriaRole.Button, new() { Name = "Turn on" }).ClickAsync();
            turnedRuleOn = true;
            await Expect(Banner).ToContainTextAsync("turned on");

            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await anonymous.NewPageAsync();
            visitor.SetDefaultNavigationTimeout(60000);
            await visitor.GotoAsync($"{Fixture.BaseUrl}{FixtureContent.WidgetsPath}/email-sign-up-test-page");
            await visitor.Locator(".cpb-content a", new() { HasTextString = "Join the development testing list" }).ClickAsync();
            await visitor.Locator("#email").FillAsync(address);
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Continue" }).ClickAsync();
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Check your email");

            var confirm = await WaitForEmailAsync(address, e => e.Body.Contains("/notifications/confirm/", StringComparison.Ordinal));
            await visitor.GotoAsync($"{Fixture.BaseUrl}{new Uri(LinkIn(confirm.Body, "/notifications/confirm/")).PathAndQuery}");
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("You are signed up");

            // The welcome is the email that names the list and carries a leave link.
            var welcome = await WaitForEmailAsync(address,
                e => e.Body.Contains(ListName, StringComparison.OrdinalIgnoreCase)
                     && e.Body.Contains("/notifications/unsubscribe/", StringComparison.Ordinal));
            Assert.Equal(1, await ListMembershipCountAsync(conn, address));

            // The leave link opens a page that names the list. Opening it changes nothing.
            var leavePath = new Uri(LinkIn(welcome.Body, "/notifications/unsubscribe/")).PathAndQuery;
            await visitor.GotoAsync($"{Fixture.BaseUrl}{leavePath}");
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("Stop these emails");
            await Assertions.Expect(visitor.Locator("main")).ToContainTextAsync(ListName, new() { IgnoreCase = true });
            await Assertions.Expect(visitor.GetByRole(AriaRole.Button, new() { Name = "Unsubscribe" })).ToBeVisibleAsync();
            Assert.Equal(1, await ListMembershipCountAsync(conn, address));

            // The one-click link from the email header, posted the way a mail client posts it.
            Assert.False(string.IsNullOrEmpty(welcome.OneClickUnsubscribeUrl), "The welcome has no one-click unsubscribe link");
            var oneClick = LinkIn(welcome.OneClickUnsubscribeUrl!, "/notifications/unsubscribe/");
            var response = await anonymous.APIRequest.PostAsync($"{Fixture.BaseUrl}{new Uri(oneClick).PathAndQuery}", new()
            {
                Headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" },
                Data = "List-Unsubscribe=One-Click"
            });
            Assert.Equal(200, response.Status);
            Assert.Equal(0, await ListMembershipCountAsync(conn, address));

            // The leave link carries the same token, so it is now used.
            await visitor.GotoAsync($"{Fixture.BaseUrl}{leavePath}");
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("This link has expired");
        }
        finally
        {
            try
            {
                if (turnedRuleOn)
                {
                    await Page.GotoAsync($"{Fixture.BaseUrl}/admin/notifications/rules");
                    await RuleRow.GetByRole(AriaRole.Button, new() { Name = "Turn off" }).ClickAsync();
                    await Expect(Banner).ToContainTextAsync("turned off");
                }
            }
            catch (PlaywrightException) { }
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

    private Task<IAPIResponse> GetEmailsAsync(string address) =>
        Page.Context.APIRequest.GetAsync($"{Fixture.BaseUrl}/dev/notify/emails?address={Uri.EscapeDataString(address)}");

    private sealed record CapturedEmail(string Body, string? OneClickUnsubscribeUrl);

    // Each captured email: its personalisation values joined together, and its one-click link.
    private async Task<IReadOnlyList<CapturedEmail>> ReadEmailsAsync(string address)
    {
        var response = await GetEmailsAsync(address);
        Assert.True(response.Status == 200, $"/dev/notify/emails answered {response.Status}");
        using var json = JsonDocument.Parse(await response.TextAsync());
        return json.RootElement.EnumerateArray()
            .Select(e => new CapturedEmail(
                string.Join("\n", Property(e, "personalisation")
                    .EnumerateObject()
                    .Select(p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null)
                    .Where(v => v is not null)),
                Property(e, "oneClickUnsubscribeUrl") is { ValueKind: JsonValueKind.String } link ? link.GetString() : null))
            .ToList();
    }

    // The endpoint's JSON naming is the host's choice, so names are matched whatever their case.
    private static JsonElement Property(JsonElement element, string name) =>
        element.EnumerateObject().First(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    private async Task<CapturedEmail> WaitForEmailAsync(string address, Func<CapturedEmail, bool> match)
    {
        var deadline = DateTime.UtcNow + OutboxWait;
        while (true)
        {
            var found = (await ReadEmailsAsync(address)).FirstOrDefault(match);
            if (found is not null) return found;
            Assert.True(DateTime.UtcNow < deadline,
                $"No matching email for the address within {OutboxWait.TotalSeconds} seconds. " +
                "Is the worker running (compose profile \"all\") and draining the outbox?");
            await Task.Delay(500);
        }
    }

    private static string LinkIn(string text, string pathPart)
    {
        var match = Regex.Match(text, $@"https?://[^\s)\]""<>]*{Regex.Escape(pathPart)}[A-Za-z0-9_\-]+");
        Assert.True(match.Success, $"The email has no absolute link to {pathPart}");
        var expected = Environment.GetEnvironmentVariable("CPD_E2E_LINK_BASE_URL");
        if (!string.IsNullOrWhiteSpace(expected))
            Assert.StartsWith(expected.TrimEnd('/') + "/", match.Value, StringComparison.OrdinalIgnoreCase);
        return match.Value;
    }

    // Answered is null when no worker address is set, and false when the connection fails. Status
    // is the HTTP status of the health check when it answered.
    private static async Task<(bool? Answered, int? Status)> WorkerHealthAsync()
    {
        var url = Environment.GetEnvironmentVariable(EmailJourneyPreconditions.WorkerHealthUrlVariable);
        if (string.IsNullOrWhiteSpace(url)) return (null, null);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var response = await http.GetAsync(url);
            return (true, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, null);
        }
    }

    private static async Task<long> ListMembershipCountAsync(NpgsqlConnection conn, string address)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT count(*) FROM list_subscriptions ls
            JOIN subscribers s ON s.id = ls.subscriber_id
            WHERE s.email_normalised = @address
            """;
        cmd.Parameters.AddWithValue("address", address);
        return (long)(await cmd.ExecuteScalarAsync())!;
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

    // Removes the sends this test made (only those that reached this address) and the visitor.
    private static async Task CleanUpAsync(NpgsqlConnection conn, string address)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TEMP TABLE IF NOT EXISTS e2e_welcome_sends (id uuid);
            DELETE FROM e2e_welcome_sends;
            INSERT INTO e2e_welcome_sends
                SELECT r.notification_send_id FROM notification_send_recipients r
                JOIN subscribers s ON s.id = r.subscriber_id WHERE s.email_normalised = @address;
            DELETE FROM notification_send_recipients WHERE notification_send_id IN (SELECT id FROM e2e_welcome_sends);
            DELETE FROM notification_sends WHERE id IN (SELECT id FROM e2e_welcome_sends);
            DELETE FROM subscription_events WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM list_subscriptions WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM subscriber_tokens WHERE subscriber_id IN (SELECT id FROM subscribers WHERE email_normalised = @address);
            DELETE FROM subscribers WHERE email_normalised = @address;
            DELETE FROM email_log_entries WHERE recipient = @address;
            """;
        cmd.Parameters.AddWithValue("address", address);
        await cmd.ExecuteNonQueryAsync();
    }
}
