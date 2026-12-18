using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;
using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// The page editor's "Publish and notify" button, its confirm screen and the send it queues.
// Each test seeds its own page (unique path, hidden from menu and search) with followers on the
// reserved e2e-followers.test domain, and an email rule scoped to that page's path only, so no
// other page and no real follower can be emailed. Sending is turned off for the duration (the
// original choice is restored in a finally block), so nothing is handed to Notify, and the queued
// send, the rule and the seeded rows are deleted afterwards. A template cannot be deleted from the
// admin area, so each test leaves its uniquely named, unused template behind.
[Collection("E2E")]
public sealed class PublishAndNotifyTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

    private const string ValidBody =
        "# {{PageTitle}} has been updated\n\n[Read the page]({{PageUrl}})\n\n[Stop these emails]({{UnsubscribeUrl}})";

    private static string UniqueName(string prefix) => $"{prefix} {Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private ILocator BannerWith(string text) =>
        Page.Locator(".govuk-notification-banner__heading", new() { HasText = text });

    private ILocator RuleRow(string ruleName) =>
        Page.Locator("tr.govuk-table__row", new() { HasText = ruleName });

    // The rules index is paged, so a rule is not always on page one.
    private Task GotoRuleAsync(string ruleName) =>
        AdminListPager.GotoPageWithAsync(
            Page, $"{_fixture.BaseUrl}/admin/notifications/rules", RuleRow(ruleName), $"the rule '{ruleName}'");

    private async Task SignInAsAdminAsync()
    {
        await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
        var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
        Assert.False(string.IsNullOrEmpty(cookie));
        var parts = cookie!.Split('=', 2);
        await Page.Context.AddCookiesAsync(
            [new Microsoft.Playwright.Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
    }

    private async Task<bool> ReadSendingEnabledAsync()
    {
        await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/settings/sending");
        var yes = await Page.Locator("#sending-yes").IsCheckedAsync();
        var no = await Page.Locator("#sending-no").IsCheckedAsync();
        Assert.True(yes ^ no, "Expected exactly one sending option to be selected");
        return yes;
    }

    private async Task SetSendingAsync(bool enabled)
    {
        await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/settings/sending");
        await Page.Locator(enabled ? "#sending-yes" : "#sending-no").CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Page.WaitForURLAsync("**/admin/notifications/settings");
    }

    private async Task<string> CreateAndPublishTemplateAsync()
    {
        var name = UniqueName("E2E pntpl");
        await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/templates/new");
        await Page.Locator("#Name").FillAsync(name);
        await Page.Locator("#trigger-PagePublished").CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Create template" }).ClickAsync();
        await Page.WaitForURLAsync(new Regex(@"/admin/notifications/templates/[0-9a-f-]{36}$"));
        await Page.Locator("#Subject").FillAsync("{{PageTitle}} changed");
        await Page.Locator("#Body").FillAsync(ValidBody);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Publish now" }).ClickAsync();
        await Expect(BannerWith("is now in use")).ToBeVisibleAsync();
        return name;
    }

    private async Task CreateRuleAsync(string ruleName, string pathPrefix, string templateName)
    {
        await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/rules/new");
        await Page.Locator("#Name").FillAsync(ruleName);
        await Page.Locator("#ScopePathPrefix").FillAsync(pathPrefix);
        await Page.Locator("#EmailTemplateKey").SelectOptionAsync(new SelectOptionValue { Label = $"{templateName} (version 1)" });
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save rule" }).ClickAsync();
        await Page.WaitForURLAsync($"{_fixture.BaseUrl}/admin/notifications/rules");
        await Expect(BannerWith($"Rule '{ruleName}' added")).ToBeVisibleAsync();
    }

    private async Task DeleteRuleIfPresentAsync(string ruleName)
    {
        if (!await AdminListPager.TryGotoPageWithAsync(
                Page, $"{_fixture.BaseUrl}/admin/notifications/rules", RuleRow(ruleName))) return;
        await RuleRow(ruleName).GetByRole(AriaRole.Button, new() { Name = "Delete" }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Yes, delete rule" }).ClickAsync();
        await Page.WaitForURLAsync($"{_fixture.BaseUrl}/admin/notifications/rules");
    }

    private static async Task DeleteSendsForPageAsync(NpgsqlConnection conn, Guid pageId)
    {
        foreach (var sql in new[]
                 {
                     "DELETE FROM notification_send_recipients WHERE notification_send_id IN (SELECT id FROM notification_sends WHERE page_node_id = @id)",
                     "DELETE FROM notification_sends WHERE page_node_id = @id"
                 })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("id", pageId);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static string PathOf(PageFollowerSeedHelper.Seeded seeded) => $"e2e-followers-{seeded.PageId:N}";

    [SkippableFact]
    public async Task TheEditorOffersPublishAndNotify_OnlyOnceAnEnabledRuleCoversTheFollowedPage()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E pn offer", 2);
        var ruleName = UniqueName("E2E pn rule");
        var systemRuleTurnedOff = false;
        try
        {
            await SignInAsAdminAsync();

            // The stack ships a site-wide "Page change" rule that covers every page. Turn it off
            // for this test (restored in the finally block) so only the page-scoped rule decides.
            await GotoRuleAsync("Page change");
            var systemRow = RuleRow("Page change");
            if (await systemRow.Locator(".govuk-tag").First.InnerTextAsync() == "On")
            {
                await systemRow.GetByRole(AriaRole.Button, new() { Name = "Turn off" }).ClickAsync();
                systemRuleTurnedOff = true;
                await Expect(BannerWith("turned off")).ToBeVisibleAsync();
            }

            var button = Page.GetByRole(AriaRole.Button, new() { Name = "Publish and notify" });
            var editUrl = $"{_fixture.BaseUrl}/admin/pages/{seeded.PageId}/edit";

            // Followers, but no rule covers the page: no button.
            await Page.GotoAsync(editUrl);
            await Expect(Page.Locator("h1")).ToContainTextAsync(seeded.Title);
            await Expect(button).ToHaveCountAsync(0);

            var templateName = await CreateAndPublishTemplateAsync();
            await CreateRuleAsync(ruleName, PathOf(seeded), templateName);

            // An enabled rule covers it: the button names the follower count.
            await Page.GotoAsync(editUrl);
            await Expect(button).ToHaveCountAsync(1);
            await Expect(button).ToContainTextAsync("2 subscribers");

            // Turn the rule off: the button goes again.
            await GotoRuleAsync(ruleName);
            await RuleRow(ruleName).GetByRole(AriaRole.Button, new() { Name = "Turn off" }).ClickAsync();
            await Expect(BannerWith($"Rule '{ruleName}' turned off")).ToBeVisibleAsync();
            await Page.GotoAsync(editUrl);
            await Expect(button).ToHaveCountAsync(0);
        }
        finally
        {
            try { await DeleteRuleIfPresentAsync(ruleName); } catch (PlaywrightException) { }
            if (systemRuleTurnedOff)
            {
                // Not the throwing helper: a failure here must not skip the clean-up below.
                if (await AdminListPager.TryGotoPageWithAsync(
                        Page, $"{_fixture.BaseUrl}/admin/notifications/rules", RuleRow("Page change")))
                {
                    await RuleRow("Page change").GetByRole(AriaRole.Button, new() { Name = "Turn on" }).ClickAsync();
                    await Expect(BannerWith("turned on")).ToBeVisibleAsync();
                }
            }
            await DeleteSendsForPageAsync(conn, seeded.PageId);
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // The editor's own address is blocked (the developer email override points the sign-in at a
    // suppressed address). The preview copy is not sent, the banner says why, and nothing is published.
    [SkippableFact]
    public async Task SendMeACopy_WhenMyAddressIsBlocked_SaysItWasNotSentAndWhy()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E pn blocked copy", 1);
        var (blockedId, blockedEmail) = await SendStopAndSuppressionSeedHelper.SeedSuppressedSubscriberAsync(conn);
        var ruleName = UniqueName("E2E pn rule");
        try
        {
            await SignInAsAdminAsync();
            var templateName = await CreateAndPublishTemplateAsync();
            await CreateRuleAsync(ruleName, PathOf(seeded), templateName);

            await Page.Context.AddCookiesAsync([new Microsoft.Playwright.Cookie
            {
                Name = "cypd-dev-impersonation-email", Value = blockedEmail, Url = _fixture.BaseUrl
            }]);
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/pages/{seeded.PageId}/publish-and-notify");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Send me a copy first" }).ClickAsync();

            await Page.WaitForURLAsync($"**/admin/pages/{seeded.PageId}/publish-and-notify");
            await Expect(Page.Locator(".govuk-notification-banner")).ToContainTextAsync(
                $"The preview was not sent. {blockedEmail} is blocked because earlier emails to it bounced or an administrator blocked it. Nothing has been published.");
            await using var logged = conn.CreateCommand();
            logged.CommandText = "SELECT count(*) FROM email_log_entries WHERE recipient = @email";
            logged.Parameters.AddWithValue("email", blockedEmail);
            Assert.Equal(0L, (long)(await logged.ExecuteScalarAsync())!);
            await using var sends = conn.CreateCommand();
            sends.CommandText = "SELECT count(*) FROM notification_sends WHERE page_node_id = @id";
            sends.Parameters.AddWithValue("id", seeded.PageId);
            Assert.Equal(0L, (long)(await sends.ExecuteScalarAsync())!);
        }
        finally
        {
            await Page.Context.ClearCookiesAsync(new() { Name = "cypd-dev-impersonation-email" });
            try { await DeleteRuleIfPresentAsync(ruleName); } catch (PlaywrightException) { }
            await DeleteSendsForPageAsync(conn, seeded.PageId);
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
            await SendStopAndSuppressionSeedHelper.CleanupSubscriberAsync(conn, blockedId);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task PublishAndNotify_ShowsTheAudienceAndPreview_ThenQueuesASendThatAppearsInTheSendsList()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E pn send", 2);
        var ruleName = UniqueName("E2E pn rule");
        bool? originalSending = null;
        try
        {
            await SignInAsAdminAsync();

            // Hold sending first, so confirming only queues the email and nothing reaches Notify.
            originalSending = await ReadSendingEnabledAsync();
            await SetSendingAsync(false);

            var templateName = await CreateAndPublishTemplateAsync();
            await CreateRuleAsync(ruleName, PathOf(seeded), templateName);

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/pages/{seeded.PageId}/edit");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Publish and notify" }).ClickAsync();
            await Page.WaitForURLAsync($"**/admin/pages/{seeded.PageId}/publish-and-notify");

            // The confirm screen: the audience, the rule and template, the subject and a preview.
            await Expect(Page.Locator("h1")).ToHaveTextAsync("Publish and notify subscribers");
            await AxeChecks.ExpectNoViolationsAsync(Page, "/admin/pages/{id}/publish-and-notify");
            await Expect(Page.Locator(".govuk-summary-list__row", new() { HasText = "People who follow this page" }))
                .ToContainTextAsync("2");
            await Expect(Page.Locator(".govuk-summary-list__row", new() { HasText = "Email rule" }))
                .ToContainTextAsync(ruleName);
            await Expect(Page.Locator(".govuk-summary-list__row", new() { HasText = "Subject" }))
                .ToContainTextAsync($"{seeded.Title} changed");
            await Expect(Page.Locator(".cpb-email-preview")).ToContainTextAsync($"{seeded.Title} has been updated");
            await Expect(Page.Locator(".govuk-inset-text").Filter(new() { HasText = "Email sending" })).ToContainTextAsync("Email sending is currently turned off");

            await Page.GetByRole(AriaRole.Button, new() { Name = "Publish and notify 2 subscribers" }).ClickAsync();

            // Back on the editor, saying how many people follow the page.
            await Page.WaitForURLAsync($"**/admin/pages/{seeded.PageId}/edit");
            await Expect(BannerWith("Page published. 2 people follow this page.")).ToBeVisibleAsync();

            // The send history has a row for this page, with two recipients.
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/sends");
            var row = Page.Locator("tr.govuk-table__row", new() { HasText = seeded.Title });
            await Expect(row).ToHaveCountAsync(1);
            await Expect(row).ToContainTextAsync($"{seeded.Title} changed");
            await Expect(row.Locator("td.govuk-table__cell--numeric")).ToHaveTextAsync("2");
        }
        finally
        {
            try { await DeleteRuleIfPresentAsync(ruleName); } catch (PlaywrightException) { }
            await DeleteSendsForPageAsync(conn, seeded.PageId);
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
            try
            {
                if (originalSending is { } was && await ReadSendingEnabledAsync() != was) await SetSendingAsync(was);
            }
            finally
            {
                await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
            }
        }
    }
}
