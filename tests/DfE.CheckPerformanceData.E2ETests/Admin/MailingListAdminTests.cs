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

    [Fact]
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

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists");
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
    [Fact]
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

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists");
            await Expect(Page.Locator("tr", new PageLocatorOptions { HasText = key })).ToHaveCountAsync(0);
        }
        finally
        {
            await PageFollowerSeedHelper.CleanupAsync(conn, seeded);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
    public async Task SignedInJoin_ShowsUpInTheMemberTable_AndInTheExport()
    {
        try
        {
            await SignInAsAdminOnThePageAsync();
            var key = NewKey();

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/lists/new");
            await Page.Locator("#Key").FillAsync(key);
            await Page.Locator("#Name").FillAsync($"E2E join {key}");
            await Page.Locator("form[action$='/new'] button[type=submit]").ClickAsync();
            await Page.WaitForURLAsync($"**/admin/notifications/lists/{key}");

            // Signed in, so this joins directly rather than showing the address form.
            await Page.GotoAsync($"{_fixture.BaseUrl}/notifications/lists/{key}/join");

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
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }

    [Fact]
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

    [Fact]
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
            await Expect(Page.Locator(".govuk-notification-banner")).ToContainTextAsync("has been deleted");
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
