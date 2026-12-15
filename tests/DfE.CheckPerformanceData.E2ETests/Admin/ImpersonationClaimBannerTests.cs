using DfE.CheckPerformanceData.E2ETests.ContentPages;
using DfE.CheckPerformanceData.E2ETests.Fixtures;
using DfE.CheckPerformanceData.E2ETests.Helpers;
using Microsoft.Playwright;
using Microsoft.Playwright.Xunit;
using Npgsql;

namespace DfE.CheckPerformanceData.E2ETests.Admin;

// A visitor who follows a page without signing in holds an anonymous subscriber row for their
// address. When the impersonated admin takes that address, the reconciler hands the row to the
// admin's account, and the page the admin lands on says so once.
[Collection("E2E")]
public sealed class ImpersonationClaimBannerTests(PlaywrightFixture fixture) : PageTest
{
    private const string AdminSubject = "00000000-0000-0000-0000-000000000003";
    private const string SyntheticEmail = "dev-impersonation-admin@dev.test";

    private readonly PlaywrightFixture _fixture = fixture;

    [SkippableFact]
    public async Task TakingAnAddressThatAnAnonymousFollowerConfirmed_ShowsTheLinkedBannerOnce()
    {
        var address = $"e2e-claim-{Guid.NewGuid():N}@example.test";
        await using var conn = await NotificationSendSeedHelper.ConnectAsync();
        await FollowPageWithoutSigningInE2ETests.ClearRateLimitsAsync(conn);
        try
        {
            // The admin must have no row of their own yet, or the address would be merged into it
            // and not claimed.
            await RemoveAdminRowAsync(conn);

            // An anonymous visitor follows the test page and confirms the address.
            await using var anonymous = await Browser.NewContextAsync();
            var visitor = await anonymous.NewPageAsync();
            visitor.SetDefaultNavigationTimeout(60000);
            await visitor.GotoAsync($"{_fixture.BaseUrl}/notifications/pages/{FollowPageWithoutSigningInE2ETests.TestPageId}/follow");
            await visitor.Locator("#email").FillAsync(address);
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Submit" }).ClickAsync();
            await Expect(visitor.Locator("h1")).ToHaveTextAsync("Check your email");
            var confirmPath = await FollowPageWithoutSigningInE2ETests.ConfirmPathFromTheEmailLogAsync(conn, address);
            await visitor.GotoAsync($"{_fixture.BaseUrl}{confirmPath}");
            await visitor.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
            await Expect(visitor.Locator("h1")).ToHaveTextAsync("You are signed up");

            // The impersonated admin takes the address.
            await AuthHelpers.ImpersonateAsAdminAsync(_fixture);
            var cookie = _fixture.SeedClient.ImpersonationCookieHeader;
            Assert.False(string.IsNullOrEmpty(cookie));
            var parts = cookie!.Split('=', 2);
            await Page.Context.AddCookiesAsync([new Cookie { Name = parts[0], Value = parts[1], Url = _fixture.BaseUrl }]);

            await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/settings/impersonation-email");
            await Page.Locator("#Email").FillAsync(address);
            await Page.GetByRole(AriaRole.Button, new() { Name = "Save email address" }).ClickAsync();
            await Page.WaitForURLAsync("**/admin/notifications/settings");

            var banner = Page.GetByTestId("subscriber-claimed-banner");
            await Expect(banner).ToHaveCountAsync(1);
            await Expect(banner).ToContainTextAsync($"We linked your email updates for {address} to your account");

            // It shows once: the next page load does not repeat it.
            await Page.ReloadAsync();
            await Expect(Page.GetByTestId("subscriber-claimed-banner")).ToHaveCountAsync(0);
        }
        finally
        {
            try
            {
                await Page.GotoAsync($"{_fixture.BaseUrl}/admin/notifications/settings/impersonation-email");
                var back = Page.GetByRole(AriaRole.Button, new() { Name = $"Go back to {SyntheticEmail}" });
                if (await back.CountAsync() > 0)
                {
                    await back.ClickAsync();
                    await Page.WaitForURLAsync("**/admin/notifications/settings");
                }
            }
            finally
            {
                await AuthHelpers.ImpersonateAsEditorAsync(_fixture);
                await FollowPageWithoutSigningInE2ETests.CleanUpAsync(conn, address);
                // The admin's account now holds the claimed row and its follow. Remove it, so the
                // next test starts from the same state as this one.
                await RemoveAdminRowAsync(conn);
            }
        }
    }

    private static async Task RemoveAdminRowAsync(NpgsqlConnection conn)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM page_subscriptions WHERE subscriber_id IN (SELECT id FROM subscribers WHERE user_sub = @sub);
            DELETE FROM list_subscriptions WHERE subscriber_id IN (SELECT id FROM subscribers WHERE user_sub = @sub);
            DELETE FROM subscriber_tokens WHERE subscriber_id IN (SELECT id FROM subscribers WHERE user_sub = @sub);
            DELETE FROM notification_send_recipients WHERE subscriber_id IN (SELECT id FROM subscribers WHERE user_sub = @sub);
            DELETE FROM subscribers WHERE user_sub = @sub;
            """;
        cmd.Parameters.AddWithValue("sub", AdminSubject);
        await cmd.ExecuteNonQueryAsync();
    }
}
