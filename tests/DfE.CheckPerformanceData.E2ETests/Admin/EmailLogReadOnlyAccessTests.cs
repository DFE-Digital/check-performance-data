using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// The email log can be read without the right to resend or delete. An admin gives the editor role
// "email-log" (and not "email-log-manage") in Role settings. The editor then sees the log and an
// entry, with no Resend or Delete controls, and the resend and delete routes give 404. The grant is
// taken back in a finally block. The change is stack-wide, so the test runs in the isolated
// collection, never beside other tests.
[Collection("Isolated")]
public sealed class EmailLogReadOnlyAccessTests(PlaywrightFixture fixture) : PageTest
{
    private const string EditorRole = "cypmd_content_access_user";
    private const string RolesPath = "/admin/system/roles";
    private const string LogPath = "/admin/notifications/email-log";

    private readonly PlaywrightFixture _fixture = fixture;

    private string Url(string path) => $"{_fixture.BaseUrl}{path}";

    private ILocator Grant(string section) => Page.Locator($"#g-{EditorRole}-{section}");

    private async Task SignInAsync(Func<PlaywrightFixture, Task<string?>> impersonate)
    {
        var cookie = await impersonate(_fixture);
        Assert.False(string.IsNullOrEmpty(cookie));
        var parts = cookie!.Split('=', 2);
        await Page.Context.AddCookiesAsync([new Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);
    }

    private async Task SetEditorLogGrantAsync(bool granted)
    {
        await SignInAsync(AuthHelpers.ImpersonateAsAdminAsync);
        await Page.GotoAsync(Url(RolesPath));
        await Grant("email-log").SetCheckedAsync(granted);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save role access" }).ClickAsync();
        await Expect(Page.Locator(".govuk-notification-banner--success")).ToContainTextAsync("Role access saved.");
        await Expect(Grant("email-log")).ToBeCheckedAsync(new() { Checked = granted });
    }

    [SkippableFact]
    public async Task AReaderWithoutTheManageSection_SeesTheLog_ButNoResendOrDelete_AndBothRoutesAre404()
    {
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        var recipient = $"reader-{Guid.NewGuid():N}@e2e-log-reader.test";
        var subject = $"E2E read-only log {Guid.NewGuid():N}";
        var logId = await SendStopAndSuppressionSeedHelper.SeedEmailLogEntryAsync(
            conn, recipient, subject, "A body the log can send again.", "Failed");

        await SignInAsync(AuthHelpers.ImpersonateAsAdminAsync);
        await Page.GotoAsync(Url(RolesPath));
        await Expect(Grant("email-log")).Not.ToBeCheckedAsync();
        await Expect(Grant("email-log-manage")).Not.ToBeCheckedAsync();
        try
        {
            await SetEditorLogGrantAsync(true);
            await Expect(Grant("email-log-manage")).Not.ToBeCheckedAsync();

            await SignInAsync(AuthHelpers.ImpersonateAsEditorAsync);
            await Page.GotoAsync(Url(LogPath));
            await Page.GetByLabel("Search by email address, subject or content").FillAsync(subject);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Search", Exact = true }).ClickAsync();

            var row = Page.Locator("table.govuk-table tbody tr");
            await Expect(row).ToHaveCountAsync(1);
            await Expect(row).ToContainTextAsync(recipient);
            await Expect(Page.Locator($"form[action='{LogPath}/{logId}/resend']")).ToHaveCountAsync(0);
            await Expect(Page.Locator($"a[href^='{LogPath}/{logId}/delete']")).ToHaveCountAsync(0);

            await row.Locator($"a[href^='{LogPath}/{logId}']").First.ClickAsync();
            await Expect(Page.Locator("h1")).ToContainTextAsync(subject);
            await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Resend this email" })).ToHaveCountAsync(0);
            await Expect(Page.Locator($"a[href^='{LogPath}/{logId}/delete']")).ToHaveCountAsync(0);

            var delete = await Page.GotoAsync(Url($"{LogPath}/{logId}/delete"));
            Assert.Equal(404, delete!.Status);

            var resend = await Page.APIRequest.PostAsync(Url($"{LogPath}/{logId}/resend"));
            Assert.Equal(404, resend.Status);

            var deletePost = await Page.APIRequest.PostAsync(Url($"{LogPath}/{logId}/delete"));
            Assert.Equal(404, deletePost.Status);

            await using var resent = conn.CreateCommand();
            resent.CommandText = "SELECT count(*) FROM email_log_entries WHERE recipient = @recipient";
            resent.Parameters.AddWithValue("recipient", recipient);
            Assert.Equal(1L, (long)(await resent.ExecuteScalarAsync())!);
        }
        finally
        {
            await SetEditorLogGrantAsync(false);
            await NotificationSendSeedHelper.CleanupEmailLogEntryAsync(conn, logId);
            await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
        }
    }
}
