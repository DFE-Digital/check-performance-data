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

    [SkippableFact]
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

    [SkippableFact]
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

    [SkippableFact]
    public async Task TheEditorsSubscribersTab_ShowsTheCountInItsLabel_AndUnsubscribingReturnsToTheTab()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();

        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E subscribers tab", 2);
        var editPath = $"/admin/pages/{seeded.PageId}/edit";
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}");

            var tab = Page.GetByRole(AriaRole.Tab, new() { Name = "Subscribers (2)", Exact = true });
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
            await Expect(Page.GetByRole(AriaRole.Tab, new() { Name = "Subscribers (1)", Exact = true })).ToBeVisibleAsync();

            // Clearing the filter shows the one person left.
            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}#subscribers");
            await Expect(Page.Locator("#subscribers")).ToContainTextAsync(second.Email);
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    [SkippableFact]
    public async Task EditorShowsHowManyPeopleWatchThePage()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();

        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E watching tag", 2);
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/pages/{seeded.PageId}/edit");

            await Expect(Page.Locator(".govuk-tag--blue"))
                .ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^2 people are watching this page$"));
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    [SkippableFact]
    public async Task TheEditorsSubscribersTab_HasNoBrackets_WhenThePageHasNoFollowers()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();

        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E subscribers none", 0);
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/pages/{seeded.PageId}/edit");

            await Expect(Page.GetByRole(AriaRole.Tab, new() { Name = "Subscribers", Exact = true })).ToBeVisibleAsync();
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    [SkippableFact]
    public async Task TheEditorsSubscribersTab_RenamesTheList_AndRefusesANameAnotherListHas()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();

        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E list name", 0);
        var other = await PageFollowerSeedHelper.SeedAsync(conn, "E2E list name other", 0);
        var editPath = $"/admin/pages/{seeded.PageId}/edit";
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{editPath}");
            await Page.GetByRole(AriaRole.Tab, new() { Name = "Subscribers", Exact = true }).ClickAsync();

            var panel = Page.Locator("#subscribers");
            await Expect(panel).ToContainTextAsync($"List name: Changes to {seeded.Title}");
            await Expect(panel).ToContainTextAsync("(default)");

            // A new name is saved and shown, and the user is back on the tab.
            var newName = $"E2E followers {Guid.NewGuid():N}";
            await Page.GetByLabel("Change list name").FillAsync(newName);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save list name" }).ClickAsync();

            await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("#subscribers$"));
            await Expect(panel.Locator(".govuk-notification-banner--success"))
                .ToContainTextAsync($"List name changed to '{newName}'");
            await Expect(panel).ToContainTextAsync($"List name: {newName}");
            await Expect(panel).Not.ToContainTextAsync("(default)");

            // The default name of another page is taken.
            var taken = $"Changes to {other.Title}";
            await Page.GetByLabel("Change list name").FillAsync(taken);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save list name" }).ClickAsync();

            await Expect(panel.Locator(".govuk-error-summary"))
                .ToContainTextAsync($"Another list is already called '{taken}'");
            await Expect(panel.Locator(".govuk-error-summary a")).ToHaveAttributeAsync("href", "#page-list-name");
            await Expect(panel.Locator("#page-list-name-error")).ToBeVisibleAsync();
            await Expect(Page.GetByLabel("Change list name")).ToHaveValueAsync(taken);
            await Expect(panel).ToContainTextAsync($"List name: {newName}");
            await AxeChecks.ExpectNoViolationsAsync(Page, "/admin/pages/{id}/edit#subscribers (list name error)");

            // A blank name goes back to the default.
            await Page.GetByLabel("Change list name").FillAsync("");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save list name" }).ClickAsync();
            await Expect(panel).ToContainTextAsync($"List name: Changes to {seeded.Title}");
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
            await PageFollowerSeedHelper.CleanupAsync(conn, other);
        }
    }

    // The Email sign-up test page from the development data has sign-up buttons in both modes.
    [SkippableFact]
    public async Task TheSubscribeWidgetEditor_ShowsTheListName_AndFollowsTheModeSelect()
    {
        const string emailSignUpTestPageId = "00000000-cd94-4a01-8f01-0000000e010a";
        await LogInAsAdminInBrowserAsync();
        await Page.GotoAsync($"{_fixture.BaseUrl}/admin/pages/{emailSignUpTestPageId}/edit");

        var widget = Page.Locator(".cpb-widget").Filter(new() { Has = Page.Locator("[data-cpb-subscribe-mode]") }).First;
        var nameLine = widget.Locator("[data-cpb-subscribe-listname]");
        var pageListName = await nameLine.GetAttributeAsync("data-page-list-name");
        Assert.False(string.IsNullOrWhiteSpace(pageListName));

        await widget.Locator("summary").First.ClickAsync();
        await Expect(nameLine).ToBeVisibleAsync();
        await Expect(nameLine).ToHaveTextAsync(new System.Text.RegularExpressions.Regex($@"List name:\s*{System.Text.RegularExpressions.Regex.Escape(pageListName!)}"));
        await Expect(widget.GetByRole(AriaRole.Link, new() { Name = "Change the list name on the Subscribers tab" })).ToBeVisibleAsync();

        // The first widget on the page follows the page and needs a sign-in.
        await Expect(widget.GetByRole(AriaRole.Checkbox, new() { Name = "Only people signed in with DfE Sign-in can sign up" }))
            .ToBeCheckedAsync();

        // List mode with no list chosen yet.
        await widget.Locator("[data-cpb-subscribe-mode]").SelectOptionAsync("list");
        await widget.Locator("[data-cpb-subscribe-listselect]").SelectOptionAsync("");
        await Expect(nameLine).ToContainTextAsync("Choose a mailing list");
        await Expect(widget.GetByRole(AriaRole.Link, new() { Name = "Change the list name on the Subscribers tab" })).ToBeHiddenAsync();

        // Back to page mode.
        await widget.Locator("[data-cpb-subscribe-mode]").SelectOptionAsync("page");
        await Expect(nameLine).ToContainTextAsync(pageListName!);

        // The link opens the Subscribers tab, where the name can be changed.
        await widget.GetByRole(AriaRole.Link, new() { Name = "Change the list name on the Subscribers tab" }).ClickAsync();
        await Expect(Page.Locator("#subscribers")).ToBeVisibleAsync();
        await Expect(Page.Locator("#subscribers")).ToContainTextAsync($"List name: {pageListName}");
    }

    // Checklist step 81.
    [SkippableFact]
    public async Task ThePagesFollowers_PageThroughMoreThanOnePage_AndUnsubscribingOneLowersTheCountOnTheList()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var pageLength = await SubscriberAdminSeedHelper.PageLengthAsync(conn);
        Assert.InRange(pageLength, 1, 200);
        var total = pageLength + 1;
        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E followers paging", total);
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}{ListPath}?q={Uri.EscapeDataString(seeded.Title)}");
            var listRow = Page.Locator("table.govuk-table tbody tr", new() { HasText = seeded.Title });
            await Expect(listRow.Locator("td").Nth(2)).ToHaveTextAsync(total.ToString());
            await listRow.GetByRole(AriaRole.Link, new() { Name = seeded.Title }).ClickAsync();

            var rows = Page.Locator("table.govuk-table tbody tr");
            await Expect(Page.Locator("main h2.govuk-heading-m").First).ToHaveTextAsync($"{total} followers");
            await Expect(rows).ToHaveCountAsync(pageLength);

            await Page.Locator(".govuk-pagination a[href*='=2']").First.ClickAsync();
            await Expect(rows).ToHaveCountAsync(1);
            await Expect(Page.Locator("main h2.govuk-heading-m").First).ToHaveTextAsync($"{total} followers");

            // Unsubscribe the person on page 2.
            var lastEmail = (await rows.First.Locator("td").Nth(1).InnerTextAsync()).Trim();
            await Page.GetByLabel($"Select {lastEmail}").CheckAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Unsubscribe selected" }).ClickAsync();
            await Expect(Page.Locator(".govuk-notification-banner--success"))
                .ToContainTextAsync("1 person no longer follows this page");

            // The count on the list of pages has gone down by one.
            await Page.GotoAsync($"{_fixture.BaseUrl}{ListPath}?q={Uri.EscapeDataString(seeded.Title)}");
            await Expect(Page.Locator("table.govuk-table tbody tr", new() { HasText = seeded.Title }).Locator("td").Nth(2))
                .ToHaveTextAsync((total - 1).ToString());
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    // Checklist step 82.
    [SkippableFact]
    public async Task TheEditorsSubscribersTab_PagesThroughFollowers_AndStaysOnTheTab()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var pageLength = await SubscriberAdminSeedHelper.PageLengthAsync(conn);
        Assert.InRange(pageLength, 1, 200);
        var total = pageLength + 1;
        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E subscribers paging", total);
        try
        {
            await LogInAsAdminInBrowserAsync();
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/pages/{seeded.PageId}/edit");
            await Page.GetByRole(AriaRole.Tab, new() { Name = $"Subscribers ({total})", Exact = true }).ClickAsync();

            var rows = Page.Locator("#subscribers table.govuk-table tbody tr");
            await Expect(rows).ToHaveCountAsync(pageLength);

            await Page.Locator("#subscribers .govuk-pagination a[href*='=2']").First.ClickAsync();
            await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("#subscribers$"));
            await Expect(Page.Locator("#subscribers")).ToBeVisibleAsync();
            await Expect(rows).ToHaveCountAsync(1);

            var email = (await rows.First.Locator("td").Nth(1).InnerTextAsync()).Trim();
            await Page.GetByLabel($"Select {email}").CheckAsync();
            await Page.GetByRole(AriaRole.Button, new() { Name = "Unsubscribe selected" }).ClickAsync();

            await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("#subscribers$"));
            await Expect(Page.Locator("#subscribers .govuk-notification-banner--success"))
                .ToContainTextAsync("1 person no longer follows this page");
            await Expect(Page.GetByRole(AriaRole.Tab, new() { Name = $"Subscribers ({total - 1})", Exact = true })).ToBeVisibleAsync();
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
        }
    }

    // Checklist step 83: a name another page has is refused even when it is typed in different case.
    [SkippableFact]
    public async Task TheEditorsSubscribersTab_RefusesAListNameAnotherPageHasInADifferentCase()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var first = await PageFollowerSeedHelper.SeedAsync(conn, "E2E case first", 0);
        var second = await PageFollowerSeedHelper.SeedAsync(conn, "E2E case second", 0);
        try
        {
            await LogInAsAdminInBrowserAsync();

            var name = $"e2e shared name {Guid.NewGuid():N}";
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/pages/{first.PageId}/edit");
            await Page.GetByRole(AriaRole.Tab, new() { Name = "Subscribers", Exact = true }).ClickAsync();
            await Page.GetByLabel("Change list name").FillAsync(name);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save list name" }).ClickAsync();
            await Expect(Page.Locator("#subscribers .govuk-notification-banner--success"))
                .ToContainTextAsync($"List name changed to '{name}'");

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/pages/{second.PageId}/edit");
            await Page.GetByRole(AriaRole.Tab, new() { Name = "Subscribers", Exact = true }).ClickAsync();
            var upper = name.ToUpperInvariant();
            await Page.GetByLabel("Change list name").FillAsync(upper);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save list name" }).ClickAsync();

            await Expect(Page.Locator("#subscribers .govuk-error-summary"))
                .ToContainTextAsync($"Another list is already called '{upper}'");
            await Expect(Page.Locator("#subscribers")).ToContainTextAsync($"List name: Changes to {second.Title}");
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, first);
            await PageFollowerSeedHelper.CleanupAsync(conn, second);
        }
    }

    [SkippableFact]
    public async Task PageGrid_ShowsTheFollowerCountOfTheEmailSignUpTestPage()
    {
        const string pageId = "00000000-cd94-4a01-8f01-0000000e010a";
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT \"ParentId\" FROM \"PageNodes\" WHERE \"Id\" = @id";
        cmd.Parameters.AddWithValue("id", Guid.Parse(pageId));
        var parentId = (Guid)(await cmd.ExecuteScalarAsync())!;

        await LogInAsAdminInBrowserAsync();
        await Page.GotoAsync($"{_fixture.BaseUrl}/admin/pages/{parentId}?q=email-sign-up-test-page");

        var row = Page.Locator("table.govuk-table tbody tr", new() { HasText = "email-sign-up-test-page" });
        await Expect(row).ToHaveCountAsync(1);
        await Expect(Page.Locator("table.govuk-table thead th").Nth(2)).ToHaveTextAsync("Followers");
        // A number, not a fixed one: other tests follow and unfollow this page.
        await Expect(row.Locator("td").Nth(2)).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^\d[\d,]*$"));
    }

    // Checklist step 86. The Email sign-up test page from the development data has follow buttons.
    [SkippableFact]
    public async Task FollowingAPageAsAdminAndThenAsEditor_CountsTwoFollowers()
    {
        const string pageId = "00000000-cd94-4a01-8f01-0000000e010a";
        const string publicPath = "/development-testing/widgets/email-sign-up-test-page";
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();

        async Task<long> FollowersAsync()
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM page_subscriptions WHERE page_node_id = @id";
            cmd.Parameters.AddWithValue("id", Guid.Parse(pageId));
            return (long)(await cmd.ExecuteScalarAsync())!;
        }

        async Task SignInAsync(Func<PlaywrightFixture, Task<string?>> impersonate)
        {
            var cookie = await impersonate(_fixture);
            var parts = cookie!.Split('=', 2);
            await Page.Context.AddCookiesAsync([new Microsoft.Playwright.Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
        }

        async Task StopAllAsync()
        {
            await Page.GotoAsync($"{_fixture.BaseUrl}/notifications/stop-all");
            var stop = Page.Locator("form[action='/notifications/stop-all'] button");
            if (await stop.CountAsync() > 0)
            {
                await stop.ClickAsync();
                await Page.WaitForURLAsync(new System.Text.RegularExpressions.Regex("/notifications/?$"));
            }
        }

        async Task FollowAsync()
        {
            await Page.GotoAsync($"{_fixture.BaseUrl}{publicPath}");
            await Page.Locator(".cpb-content form[action='/notifications/page/follow'] button").First.ClickAsync();
            await Expect(Page.Locator(".cpb-content form[action='/notifications/page/unfollow']").First).ToBeVisibleAsync();
        }

        try
        {
            await SignInAsync(AuthHelpers.ImpersonateAsAdminAsync);
            await StopAllAsync();
            await SignInAsync(AuthHelpers.ImpersonateAsEditorAsync);
            await StopAllAsync();
            var before = await FollowersAsync();

            await SignInAsync(AuthHelpers.ImpersonateAsAdminAsync);
            await FollowAsync();
            Assert.Equal(before + 1, await FollowersAsync());

            await SignInAsync(AuthHelpers.ImpersonateAsEditorAsync);
            await FollowAsync();
            Assert.Equal(before + 2, await FollowersAsync());

            // The admin screen counts both.
            await SignInAsync(AuthHelpers.ImpersonateAsAdminAsync);
            await Page.GotoAsync($"{_fixture.BaseUrl}{ListPath}/{pageId}");
            await Expect(Page.Locator("main h2.govuk-heading-m").First).ToHaveTextAsync($"{before + 2} followers");
        }
        finally
        {
            await SignInAsync(AuthHelpers.ImpersonateAsAdminAsync);
            await StopAllAsync();
            await SignInAsync(AuthHelpers.ImpersonateAsEditorAsync);
            await StopAllAsync();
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
