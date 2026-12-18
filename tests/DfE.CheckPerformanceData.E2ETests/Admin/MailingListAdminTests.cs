using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// Mailing-list administration end to end: creating one, a signed-in join landing it in the
// member table and in the export, closing changing its tag, and deleting hiding it. Each test uses
// its own GUID-suffixed key so parallel runs against the same environment never collide. A deleted
// list is only hidden, and a run's other lists are left in place, exactly as the email-template
// admin suite leaves its probe template.
[Collection("E2E")]
public sealed class MailingListAdminTests(PlaywrightFixture fixture) : PageTest
{
    private readonly PlaywrightFixture _fixture = fixture;

    private static string NewKey() => $"e2e-lists-{Guid.NewGuid():N}"[..24];

    private async Task SignInAsAdminOnThePageAsync()
    {
        await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
        var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
        if (!string.IsNullOrEmpty(cookie))
        {
            var parts = cookie.Split('=', 2);
            await Page.Context.AddCookiesAsync(
                [new Microsoft.Playwright.Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
        }
    }


    private async Task<string> CreateListAsync(string label)
    {
        var key = NewKey();
        await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/new");
        await Page.Locator("#Key").FillAsync(key);
        await Page.Locator("#Name").FillAsync($"E2E {label} {key}");
        await Page.Locator("form[action$='/new'] button[type=submit]").ClickAsync();
        await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");
        return key;
    }

    // A signed-in person joins a list only from a published page that offers it, by the widget's
    // button. This makes such a page, joins from it as the browser's user, and returns the page id
    // for cleanup.
    private async Task<Guid> JoinFromAPublishedPageAsync(string key)
    {
        var segment = $"e2e-join-{Guid.NewGuid():N}";
        var pageId = await CmsSeedHelpers.CreatePageNodeAsync(
            _fixture.SeedClient, FixtureContent.RootId, "content", segment, "E2E join a list");
        await CmsSeedHelpers.AddWidgetAsync(_fixture.SeedClient, pageId, "0.0", "subscribe");
        await CmsSeedHelpers.UpdateWidgetAsync(_fixture.SeedClient, pageId, "0.0", "subscribe",
            new Dictionary<string, string> { ["mode"] = "list", ["listKey"] = key });
        await CmsSeedHelpers.PublishDraftAsync(_fixture.SeedClient, pageId);

        await Page.GotoAsync($"{_fixture.BaseUrl}{FixtureContent.RootPath}/{segment}");
        // The widget links to the join page, which asks a signed-in visitor before it joins.
        await Page.Locator($"a.gem-c-single-page-notification-button__submit[href*='/notifications/lists/{key}/join']").ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Join this list" }).ClickAsync();
        await Page.WaitForURLAsync($"**{FixtureContent.RootPath}/{segment}");
        return pageId;
    }

    // Hides a list this test created. Best effort: a failure here must not mask the test's own result.
    private async Task TryDeleteListAsync(string? key)
    {
        if (key is null) return;
        try
        {
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/{key}/delete");
            await Page.Locator($"form[action$='/{key}/delete'] button[type=submit]").ClickAsync();
            await Page.WaitForURLAsync("**/admin/notifications/lists");
        }
        catch (Exception)
        {
            // Left behind; reported by the run, not fatal.
        }
    }

    [SkippableFact]
    public async Task TheNameChangeLink_RenamesTheList_AndTheDescriptionChangeLinkStillEditsTheDescription()
    {
        string? key = null;
        try
        {
            await SignInAsAdminOnThePageAsync();
            key = await CreateListAsync("rename");
            var renamed = $"E2E renamed {key}";

            await Page.GetByRole(AriaRole.Link, new() { Name = "Change name" }).ClickAsync();
            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}/edit");
            await Page.Locator("#Name").FillAsync(renamed);
            await Page.Locator("form[action$='/edit'] button[type=submit]").ClickAsync();

            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");
            await Expect(Page.Locator("h1.govuk-heading-l")).ToContainTextAsync(renamed);

            await Page.GetByRole(AriaRole.Link, new() { Name = "Change description" }).ClickAsync();
            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}/edit");
            var description = $"Described {key}";
            await Page.Locator("#Description").FillAsync(description);
            await Page.Locator("form[action$='/edit'] button[type=submit]").ClickAsync();

            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");
            await Expect(Page.Locator(".govuk-summary-list__row", new() { HasText = "Description" })).ToContainTextAsync(description);
            await Expect(Page.Locator("h1.govuk-heading-l")).ToContainTextAsync(renamed);
        }
        finally
        {
            await TryDeleteListAsync(key);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task TheMemberTable_ShowsNameAndJoinDate_FiltersByDateAndSearch_AndExplainsABadDate()
    {
        string? key = null;
        Guid? pageId = null;
        try
        {
            await SignInAsAdminOnThePageAsync();
            key = await CreateListAsync("filter");
            pageId = await JoinFromAPublishedPageAsync(key);

            var detail = $"{_fixture.BaseUrl}/admin/notifications/lists/{key}";
            await Page.GotoAsync($"{detail}?status=all");
            var rows = Page.Locator("table.govuk-table tbody tr");
            await Expect(rows).ToHaveCountAsync(1);
            await Expect(rows.First).ToContainTextAsync(
                DateTime.UtcNow.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture));
            var email = (await rows.First.Locator("td a").First.InnerTextAsync()).Trim();
            Assert.False(string.IsNullOrEmpty(email));

            // Date filter through the form: a window that excludes today, then one that includes it.
            await Page.Locator("#from").FillAsync("2100-12-31");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Apply filters" }).ClickAsync();
            await Expect(Page.Locator("body")).ToContainTextAsync("No members match these filters.");
            await Page.Locator("#from").FillAsync("2000-01-01");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Apply filters" }).ClickAsync();
            await Expect(rows).ToHaveCountAsync(1);

            // Search: the member's email matches, a made-up string does not.
            await Page.Locator("#q").FillAsync(email);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Apply filters" }).ClickAsync();
            await Expect(rows).ToHaveCountAsync(1);
            await Page.Locator("#q").FillAsync($"nobody-{Guid.NewGuid():N}");
            await Page.GetByRole(AriaRole.Button, new() { Name = "Apply filters" }).ClickAsync();
            await Expect(Page.Locator("body")).ToContainTextAsync("No members match these filters.");

            // A date input in the browser will not submit free text, so a bad date arrives by URL.
            await Page.GotoAsync($"{detail}?status=all&from=not-a-date");
            var summary = Page.Locator(".govuk-error-summary");
            await Expect(summary).ToBeVisibleAsync();
            await Expect(summary).ToContainTextAsync("There is a problem");
            await Expect(summary.Locator("a[href='#from']")).ToBeVisibleAsync();
            await Expect(Page.Locator("#from-error")).ToBeVisibleAsync();
        }
        finally
        {
            if (pageId is { } page) await CmsSeedHelpers.TryDeletePageAsync(_fixture.SeedClient, page);
            await TryDeleteListAsync(key);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task AClosedList_CanBeReopened_AndItsTagGoesBackToOpen()
    {
        string? key = null;
        try
        {
            await SignInAsAdminOnThePageAsync();
            key = await CreateListAsync("reopen");

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/{key}/close");
            await Page.Locator("form[action$='/close'] button[type=submit]").ClickAsync();
            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");
            await Expect(Page.Locator("h1.govuk-heading-l .govuk-tag")).ToContainTextAsync("Closed");
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Close list" })).ToHaveCountAsync(0);

            await Page.GetByRole(AriaRole.Button, new() { Name = "Reopen list" }).ClickAsync();
            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");
            await Expect(Page.Locator("h1.govuk-heading-l .govuk-tag")).ToContainTextAsync("Open");
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Close list" })).ToBeVisibleAsync();
        }
        finally
        {
            await TryDeleteListAsync(key);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
    [SkippableFact]
    public async Task Admin_CreatesAList_AndSeesItOnTheIndexWithZeroMembers()
    {
        try
        {
            await SignInAsAdminOnThePageAsync();
            var key = NewKey();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/new");
            await Page.Locator("#Key").FillAsync(key);
            await Page.Locator("#Name").FillAsync($"E2E list {key}");
            await Page.Locator("form[action$='/new'] button[type=submit]").ClickAsync();

            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");
            await Expect(Page.Locator("body")).ToContainTextAsync("created.");

            // The index is paged, so search for the list by its key.
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists?q={key}");
            var row = Page.Locator("tr", new PageLocatorOptions { HasText = key });
            await Expect(row).ToBeVisibleAsync();
            await Expect(row.Locator("td.govuk-table__cell--numeric").First).ToHaveTextAsync("0");
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    // A page's follower list is a list too, so a new mailing list cannot take its default name.
    [SkippableFact]
    public async Task Admin_CannotCreateAList_WithThePageListNameOfAPage()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var seeded = await PageFollowerSeedHelper.SeedAsync(conn, "E2E list name clash", 0);
        try
        {
            await SignInAsAdminOnThePageAsync();
            var key = NewKey();
            var taken = $"Changes to {seeded.Title}";

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/new");
            await Page.Locator("#Key").FillAsync(key);
            await Page.Locator("#Name").FillAsync(taken);
            await Page.Locator("form[action$='/new'] button[type=submit]").ClickAsync();

            await Expect(Page.Locator(".govuk-error-summary")).ToContainTextAsync($"Another list is already called '{taken}'");
            await Expect(Page.Locator("#Name-error")).ToBeVisibleAsync();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists?q={key}");
            await Expect(Page.Locator("tr", new PageLocatorOptions { HasText = key })).ToHaveCountAsync(0);
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task SignedInJoin_ShowsUpInTheMemberTable_AndInTheExport()
    {
        Guid? pageId = null;
        try
        {
            await SignInAsAdminOnThePageAsync();
            var key = NewKey();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/new");
            await Page.Locator("#Key").FillAsync(key);
            await Page.Locator("#Name").FillAsync($"E2E join {key}");
            await Page.Locator("form[action$='/new'] button[type=submit]").ClickAsync();
            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");

            // Signed in, so the widget's button joins without the address form.
            pageId = await JoinFromAPublishedPageAsync(key);

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/{key}?status=all");
            var memberRows = Page.Locator("table.govuk-table tbody tr");
            await Expect(memberRows).ToHaveCountAsync(1);

            var download = await Page.RunAndWaitForDownloadAsync(async () =>
            {
                await Page.Locator("a[href*='/export.csv']").ClickAsync();
            });
            var path = await download.PathAsync();
            Assert.NotNull(path);
            var bytes = await File.ReadAllBytesAsync(path!);
            Assert.Equal(0xEF, bytes[0]);
            Assert.Equal(0xBB, bytes[1]);
            Assert.Equal(0xBF, bytes[2]);
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.StartsWith("Email,First name,Last name,Sign-in name,Organisation", lines[0]);
            Assert.Equal(2, lines.Length);
        }
        finally
        {
            if (pageId is { } page) await CmsSeedHelpers.TryDeletePageAsync(_fixture.SeedClient, page);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task JoiningFromAPublishedPage_ShowsThatPageInTheExport()
    {
        Guid? pageId = null;
        try
        {
            await SignInAsAdminOnThePageAsync();
            var key = NewKey();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/new");
            await Page.Locator("#Key").FillAsync(key);
            await Page.Locator("#Name").FillAsync($"E2E source {key}");
            await Page.Locator("form[action$='/new'] button[type=submit]").ClickAsync();
            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");

            pageId = await JoinFromAPublishedPageAsync(key);
            var sourcePath = new Uri(Page.Url).AbsolutePath;

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/{key}?status=all");
            var download = await Page.RunAndWaitForDownloadAsync(async () =>
            {
                await Page.Locator("a[href*='/export.csv']").ClickAsync();
            });
            var text = System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync((await download.PathAsync())!));
            var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.EndsWith(",Source page", lines[0]);
            Assert.EndsWith("," + sourcePath, lines[1]);
        }
        finally
        {
            if (pageId is { } page) await CmsSeedHelpers.TryDeletePageAsync(_fixture.SeedClient, page);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task ClosingAList_ChangesItsTagToClosed()
    {
        try
        {
            await SignInAsAdminOnThePageAsync();
            var key = NewKey();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/new");
            await Page.Locator("#Key").FillAsync(key);
            await Page.Locator("#Name").FillAsync($"E2E close {key}");
            await Page.Locator("form[action$='/new'] button[type=submit]").ClickAsync();
            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");
            await Expect(Page.Locator("h1.govuk-heading-l .govuk-tag")).ToContainTextAsync("Open");

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/{key}/close");
            await Page.Locator("form[action$='/close'] button[type=submit]").ClickAsync();

            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");
            await Expect(Page.Locator("h1.govuk-heading-l .govuk-tag")).ToContainTextAsync("Closed");
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [SkippableFact]
    public async Task DeletingAList_AsksFirst_ThenHidesItFromTheIndexAndDetail()
    {
        try
        {
            await SignInAsAdminOnThePageAsync();
            var key = NewKey();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/new");
            await Page.Locator("#Key").FillAsync(key);
            await Page.Locator("#Name").FillAsync($"E2E delete {key}");
            await Page.Locator("form[action$='/new'] button[type=submit]").ClickAsync();
            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");

            await Page.GetByRole(AriaRole.Button, new() { Name = "Delete list" }).ClickAsync();
            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}/delete");
            await Expect(Page.Locator("h1.govuk-heading-l")).ToContainTextAsync("Delete");

            await Page.Locator($"form[action$='/{key}/delete'] button[type=submit]").ClickAsync();
            await Page.WaitForURLAsync("**/admin/notifications/lists");
            await Expect(Page.Locator(".govuk-notification-banner[aria-labelledby='mailing-lists-flash-title']")).ToContainTextAsync("has been deleted");
            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists?q={key}&closed=true");
            await Expect(Page.Locator($"a[href$='/lists/{key}']")).ToHaveCountAsync(0);

            var response = await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/{key}");
            Assert.Equal(404, response!.Status);
        }
        finally
        {
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
