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
// if the worker does not send it or if its links are wrong. The test turns the seeded rule and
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
            var skip = EmailJourneyPreconditions.SkipReason(captureStatus, await WorkerAnswersAsync());
            Skip.If(skip is not null, skip);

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

            var confirm = await WaitForEmailAsync(address, e => e.Contains("/notifications/confirm/", StringComparison.Ordinal));
            await visitor.GotoAsync($"{Fixture.BaseUrl}{new Uri(LinkIn(confirm, "/notifications/confirm/")).PathAndQuery}");
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
            await Assertions.Expect(visitor.Locator("h1")).ToHaveTextAsync("You are signed up");

            // The welcome is the email that names the list and carries a leave link.
            var welcome = await WaitForEmailAsync(address,
                e => e.Contains(ListName, StringComparison.OrdinalIgnoreCase)
                     && e.Contains("/notifications/unsubscribe/", StringComparison.Ordinal));
            LinkIn(welcome, "/notifications/unsubscribe/");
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

    // The text of each captured email: its personalisation values joined together.
    private async Task<IReadOnlyList<string>> ReadEmailsAsync(string address)
    {
        var response = await GetEmailsAsync(address);
        Assert.True(response.Status == 200, $"/dev/notify/emails answered {response.Status}");
        using var json = JsonDocument.Parse(await response.TextAsync());
        return json.RootElement.EnumerateArray()
            .Select(e => string.Join("\n", e.EnumerateObject()
                .First(p => string.Equals(p.Name, "personalisation", StringComparison.OrdinalIgnoreCase)).Value
                .EnumerateObject()
                .Select(p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null)
                .Where(v => v is not null)))
            .ToList();
    }

    private async Task<string> WaitForEmailAsync(string address, Func<string, bool> match)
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
