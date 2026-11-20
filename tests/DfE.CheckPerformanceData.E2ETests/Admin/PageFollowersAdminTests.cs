using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// The Pages screens under Notifications: the list of pages that have followers, the filter, a
// page's followers, and removing one. Followers are seeded straight into Postgres, so the tests
// need the test process to reach the database. They fail, not skip, when it cannot: a skipped test hides breakage.
[Collection("E2E")]
public sealed class PageFollowersAdminTests(PlaywrightFixture fixture) : PageTest
{
    private const string ListPath = "/admin/notifications/pages";

    private readonly PlaywrightFixture _fixture = fixture;

    [Fact]
    public async Task ThePagesList_ShowsAPageWithItsFollowerCount_AndTheFilterNarrowsIt()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();

        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E followers list", 2);
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{ListPath}");
            await Expect(Page.Locator("h1")).ToHaveTextAsync("Pages");
            await AxeChecks.ExpectNoViolationsAsync(Page, ListPath);

            await Page.GetByLabel("Filter by page name").FillAsync(seeded.Title.ToUpperInvariant());
            await Page.GetByRole(AriaRole.Button, new() { Name = "Filter" }).ClickAsync();

            var row = Page.Locator("table.govuk-table tbody tr", new() { HasText = seeded.Title });
            await Expect(row).ToHaveCountAsync(1);
            await Expect(row.Locator("td").Nth(2)).ToHaveTextAsync("2");

            await Page.GotoAsync($"{_fixture.BaseUrl}{ListPath}?q=no-such-page-{Guid.NewGuid():N}");
            await Expect(Page.Locator("main.admin-main")).ToContainTextAsync("No pages match your filter.");
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    [Fact]
    public async Task APagesFollowers_AreListed_FilterableAndOneCanBeUnsubscribed()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();

        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E followers detail", 2);
        var detailPath = $"{ListPath}/{seeded.PageId}";
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{ListPath}?q={Uri.EscapeDataString(seeded.Title)}");
            await Page.GetByRole(AriaRole.Link, new() { Name = seeded.Title }).ClickAsync();

            await Expect(Page.Locator("h1")).ToHaveTextAsync(seeded.Title);
            await Expect(Page.Locator("table.govuk-table tbody tr")).ToHaveCountAsync(2);
            await AxeChecks.ExpectNoViolationsAsync(Page, $"{ListPath}/{{id}}");

            // The filter keeps only the matching follower.
            var first = seeded.Followers[0];
            var second = seeded.Followers[1];
            await Page.GetByLabel("Filter by email address or name").FillAsync(first.Email);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Filter" }).ClickAsync();
            await Expect(Page.Locator("table.govuk-table tbody tr")).ToHaveCountAsync(1);
            await Expect(Page.Locator("table.govuk-table tbody")).ToContainTextAsync(first.Email);

            // Pressing the button with nobody selected changes nothing and says why.
            await Page.GetByRole(AriaRole.Button, new() { Name = "Unsubscribe selected" }).ClickAsync();
            await Expect(Page.Locator(".govuk-error-summary")).ToContainTextAsync("Select at least one person to unsubscribe");
            await Expect(Page.Locator("table.govuk-table tbody tr")).ToHaveCountAsync(1);

            // Unsubscribing one follower removes only that person.
            await Page.GotoAsync($"{_fixture.BaseUrl}{detailPath}");
            await Page.GetByLabel($"Select {first.Email}").CheckAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Unsubscribe selected" }).ClickAsync();

            await Expect(Page.Locator(".govuk-notification-banner--success"))
                .ToContainTextAsync("1 person no longer follows this page");
            await Expect(Page.Locator("table.govuk-table tbody")).Not.ToContainTextAsync(first.Email);
            await Expect(Page.Locator("table.govuk-table tbody")).ToContainTextAsync(second.Email);
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    [Fact]
    public async Task TheEditorsSubscribersTab_ShowsTheCountInItsLabel_AndUnsubscribingReturnsToTheTab()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();

        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E subscribers tab", 2);
        var editPath = $"/admin/pages/{seeded.PageId}/edit";
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}");

            var tab = Page.GetByRole(AriaRole.Link, new() { Name = "Subscribers (2)", Exact = true });
            await Expect(tab).ToBeVisibleAsync();
            await tab.ClickAsync();
            await Expect(Page.Locator("#subscribers table.govuk-table tbody tr")).ToHaveCountAsync(2);
            await AxeChecks.ExpectNoViolationsAsync(Page, "/admin/pages/{id}/edit#subscribers");

            // Filtering keeps the user on the tab.
            var first = seeded.Followers[0];
            var second = seeded.Followers[1];
            await Page.GetByLabel("Filter by email address or name").FillAsync(first.Email);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Filter" }).ClickAsync();
            await Expect(Page.Locator("#subscribers")).ToBeVisibleAsync();
            await Expect(Page.Locator("#subscribers table.govuk-table tbody tr")).ToHaveCountAsync(1);

            // Unsubscribing one person brings the user back to the tab, without that person.
            await Page.GetByLabel($"Select {first.Email}").CheckAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Unsubscribe selected" }).ClickAsync();

            await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("#subscribers$"));
            await Expect(Page.Locator("#subscribers")).ToBeVisibleAsync();
            await Expect(Page.Locator("#subscribers .govuk-notification-banner--success"))
                .ToContainTextAsync("1 person no longer follows this page");
            await Expect(Page.Locator("#subscribers")).Not.ToContainTextAsync(first.Email);
            await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Subscribers (1)", Exact = true })).ToBeVisibleAsync();

            // Clearing the filter shows the one person left.
            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}#subscribers");
            await Expect(Page.Locator("#subscribers")).ToContainTextAsync(second.Email);
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    [Fact]
    public async Task TheEditorsSubscribersTab_HasNoBrackets_WhenThePageHasNoFollowers()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();

        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E subscribers none", 0);
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/pages/{seeded.PageId}/edit");

            await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Subscribers", Exact = true })).ToBeVisibleAsync();
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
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
}
