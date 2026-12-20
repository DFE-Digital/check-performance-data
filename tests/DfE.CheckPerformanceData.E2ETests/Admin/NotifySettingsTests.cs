using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// The GOV.UK Notify settings pages. Sending on/off and the API key are global settings of the
// stack under test, so each test reads the current sending choice first and puts it back in a
// finally block, and nothing here ever saves an API key: the key test only reaches validation.
[Collection("E2E")]
public sealed class NotifySettingsTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

    private string Url(string path) => $"{_fixture.BaseUrl}{path}";

    private async Task SignInAsAdminAsync()
    {
        await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
        var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
        Assert.False(string.IsNullOrEmpty(cookie));
        var parts = cookie!.Split('=', 2);
        await Page.Context.AddCookiesAsync([new Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
    }

    private async Task<bool> ReadSendingEnabledAsync()
    {
        await Page.GotoAsync(Url("/admin/notifications/settings/sending"));
        var yes = await Page.Locator("#sending-yes").IsCheckedAsync();
        var no = await Page.Locator("#sending-no").IsCheckedAsync();
        Assert.True(yes ^ no, "Expected exactly one sending option to be selected");
        return yes;
    }

    private async Task SetSendingAsync(bool enabled)
    {
        await Page.GotoAsync(Url("/admin/notifications/settings/sending"));
        await Page.Locator(enabled ? "#sending-yes" : "#sending-no").CheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Page.WaitForURLAsync("**/admin/notifications/settings");
    }

    [SkippableFact]
    public async Task UnconfirmedSignups_ShowsOnTheSettingsPage_AndRefusesBadDaysWithoutSaving()
    {
        await SignInAsAdminAsync();

        await Page.GotoAsync(Url("/admin/notifications/settings"));
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Unconfirmed sign-ups" })).ToBeVisibleAsync();
        await Expect(Page.GetByText("Days to wait before deleting").First).ToBeVisibleAsync();

        await Page.GotoAsync(Url("/admin/notifications/settings/unconfirmed-signups"));
        // One day below the minimum: unconfirmed sign-ups are kept as long as their confirm link lives.
        await Page.Locator("#days").FillAsync("6");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();

        var summary = Page.Locator(".govuk-error-summary");
        await Expect(summary).ToContainTextAsync("The number of days must be between 7 and 365");
        await Expect(summary.Locator("a")).ToHaveAttributeAsync("href", "#days");
        await Expect(Page.Locator("#days-error")).ToBeVisibleAsync();
    }

    // A wait saved before the minimum went up to the life of the confirm link is shown, and used,
    // as the minimum. The form hint says why fewer days are not allowed.
    [SkippableFact]
    public async Task UnconfirmedSignups_AWaitSavedBelowTheMinimum_IsShownAsTheMinimum_AndTheHintSaysWhy()
    {
        const string key = "Notifications:UnconfirmedSignupPurgeDays";
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        string? original;
        await using (var read = conn.CreateCommand())
        {
            read.CommandText = "SELECT \"Value\" FROM \"Settings\" WHERE \"Key\" = @key";
            read.Parameters.AddWithValue("key", key);
            original = (string?)await read.ExecuteScalarAsync();
        }

        try
        {
            await using (var save = conn.CreateCommand())
            {
                save.CommandText = """
                    INSERT INTO "Settings" ("Key", "Value") VALUES (@key, '3')
                    ON CONFLICT ("Key") DO UPDATE SET "Value" = '3'
                    """;
                save.Parameters.AddWithValue("key", key);
                await save.ExecuteNonQueryAsync();
            }

            await SignInAsAdminAsync();
            await Page.GotoAsync(Url("/admin/notifications/settings"));
            var waitRow = Page.Locator(".govuk-summary-list__row", new() { HasText = "Days to wait before deleting" });
            await Expect(waitRow.Locator(".govuk-summary-list__value")).ToHaveTextAsync("7");

            await waitRow.GetByRole(AriaRole.Link, new() { Name = "Change days to wait before deleting" }).ClickAsync();
            await Expect(Page.Locator("#days")).ToHaveValueAsync("7");
            await Expect(Page.Locator("#days-hint")).ToContainTextAsync("Enter a whole number from 7 to 365.");
            await Expect(Page.Locator("#days-hint")).ToContainTextAsync(
                "The confirmation link stops working after 7 days, so you cannot wait fewer days than that.");
        }
        finally
        {
            await using var restore = conn.CreateCommand();
            restore.CommandText = original is null
                ? "DELETE FROM \"Settings\" WHERE \"Key\" = @key"
                : "UPDATE \"Settings\" SET \"Value\" = @value WHERE \"Key\" = @key";
            restore.Parameters.AddWithValue("key", key);
            if (original is not null) restore.Parameters.AddWithValue("value", original);
            await restore.ExecuteNonQueryAsync();
        }
    }

    [SkippableFact]
    public async Task TheApiKeyPage_WithNoKeyAnywhere_OffersToAddOne_AndClaimsNoKeyIsInUse()
    {
        // The test stack uses the fake Notify client, so it has no configured key, and no test
        // saves a key on this page.
        await SignInAsAdminAsync();

        await Page.GotoAsync(Url("/admin/notifications/settings"));
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Add API key" })).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Remove API key" })).ToHaveCountAsync(0);

        await Page.GotoAsync(Url("/admin/notifications/settings/api-key"));
        await Expect(Page.Locator("h1")).ToHaveTextAsync("Add a GOV.UK Notify API key");
        await Expect(Page.Locator("main .govuk-inset-text")).ToHaveCountAsync(0);
        await Expect(Page.Locator("#ApiKey")).ToHaveValueAsync("");
    }

    [SkippableFact]
    public async Task AMalformedApiKey_IsRefusedWithAnErrorSummary_AndNothingIsSaved()
    {
        await SignInAsAdminAsync();

        await Page.GotoAsync(Url("/admin/notifications/settings/api-key"));
        await Page.Locator("#ApiKey").FillAsync("not-a-notify-key");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save API key" }).ClickAsync();

        var summary = Page.Locator(".govuk-error-summary");
        await Expect(summary).ToContainTextAsync("There is a problem");
        await Expect(summary.Locator("a")).ToHaveAttributeAsync("href", "#ApiKey");
        await Expect(Page.Locator("#ApiKey-error")).ToBeVisibleAsync();
        await Expect(Page.Locator("#ApiKey")).ToHaveValueAsync("");
        Assert.EndsWith("/admin/notifications/settings/api-key", new Uri(Page.Url).AbsolutePath);

        // Refused, not saved: the settings page shows no "API key saved" banner for it.
        await Page.GotoAsync(Url("/admin/notifications/settings"));
        await Expect(Page.Locator(".govuk-notification-banner--success")).ToHaveCountAsync(0);
    }

    [SkippableFact]
    public async Task TurningSendingOff_ShowsTheNotBeingSentBanner_AndTurningItOnShowsTheSuccessBanner()
    {
        await SignInAsAdminAsync();
        var original = await ReadSendingEnabledAsync();
        try
        {
            await SetSendingAsync(true);
            await SetSendingAsync(false);
            await Expect(Page.Locator(".govuk-notification-banner--success")).ToContainTextAsync("Email sending turned off");
            var important = Page.Locator(".govuk-notification-banner:not(.govuk-notification-banner--success)");
            await Expect(important).ToContainTextAsync("not currently being sent");

            await Page.GotoAsync(Url("/admin/notifications/templates"));
            await Expect(Page.Locator(".govuk-notification-banner:not(.govuk-notification-banner--success)"))
                .ToContainTextAsync("not currently being sent");

            await SetSendingAsync(true);
            await Expect(Page.Locator(".govuk-notification-banner--success")).ToContainTextAsync("Email sending turned on");
            // The second sentence depends on the environment's Notify configuration. Unit tests
            // check which sentence the controller picks.
            await Expect(Page.Locator(".govuk-notification-banner--success")).ToContainTextAsync(
                new Regex("Page-change emails that were waiting will now be sent|Sending is on, but emails are (still held|simulated)"));
            await Expect(Page.GetByText("not currently being sent")).ToHaveCountAsync(0);
        }
        finally
        {
            if (await ReadSendingEnabledAsync() != original)
            {
                await SetSendingAsync(original);
            }

            Assert.Equal(original, await ReadSendingEnabledAsync());
        }
    }
}
